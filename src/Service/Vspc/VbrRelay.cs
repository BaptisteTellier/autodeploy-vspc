using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Veeam.AC.Service.PluginManager;
using Veeam.VSPC.Plugin.SDK.Registration;
using Veeam.VSPC.Plugin.SDK.Rest;
using Veeam.VSPC.Plugin.SDK.ServiceDiscovery;
using Veeam.VSPC.Plugin.SDK.Vspc;

namespace AutodeployVspc.Service.Vspc;

/// <summary>A backup server that VSPC manages. Calls to it go through its management agent.</summary>
public sealed record ManagedBackupServer(Guid AgentUid, string Name, string Version, Guid OrganizationUid);

/// <summary>How the engine reaches a backup server through the relay: as a VBR REST API on this machine.</summary>
public sealed record RelayTarget(string Address, int Port, string User, string Password);

public interface IVbrProxy
{
    Task<IReadOnlyList<ManagedBackupServer>> ListAsync(CancellationToken cancellationToken);
    /// <summary>One call to the VBR REST API of the server through VSPC ("REST API Proxying").</summary>
    Task<HttpResponseMessage> SendAsync(Guid agentUid, HttpMethod method, string pathAndQuery, HttpContent? content, string? apiVersion, CancellationToken cancellationToken);
}

/// <summary>
/// VSPC forwards {REST address}/proxy/{management agent}/vbr/{path} to the backup server; the management agent adds
/// the credentials. The plugin signs in with its own API key, which has the rights of the user who installed it: a
/// Portal Administrator.
/// </summary>
public sealed class VbrProxy : IVbrProxy, IDisposable
{
    private readonly IVspcInfrastructure _infrastructure;
    private readonly IVspcServiceLocator _locator;
    private readonly IVspcApiKeyProvider _key;
    private readonly HttpClient _http;

    public VbrProxy(IVspcInfrastructure infrastructure, IVspcServiceLocator locator, IVspcApiKeyProvider key, IPluginCommunicationCertificate vspc)
        : this(infrastructure, locator, key, new HttpClientHandler
        {
            // VSPC's REST address is on this machine; its certificate may be self-signed: then it has to be VSPC's own.
            ServerCertificateCustomValidationCallback = (_, certificate, _, errors) =>
                errors == System.Net.Security.SslPolicyErrors.None
                || (vspc.ExpectedServerThumbprint is { Length: > 0 } expected && string.Equals(certificate?.Thumbprint, expected, StringComparison.OrdinalIgnoreCase)),
        })
    {
    }

    internal VbrProxy(IVspcInfrastructure infrastructure, IVspcServiceLocator locator, IVspcApiKeyProvider key, HttpMessageHandler handler)
    {
        _infrastructure = infrastructure;
        _locator = locator;
        _key = key;
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(100), MaxResponseContentBufferSize = 64 * 1024 * 1024 };
    }

    public void Dispose() => _http.Dispose();

    public async Task<IReadOnlyList<ManagedBackupServer>> ListAsync(CancellationToken cancellationToken)
    {
        var page = await _infrastructure.ListBackupServersAsync(10_000, cancellationToken).ConfigureAwait(false);
        return page.Items.Select(s => new ManagedBackupServer(s.ManagementAgentUid, s.Name ?? "", s.DisplayVersion ?? s.Version ?? "", s.OrganizationUid)).ToList();
    }

    public async Task<HttpResponseMessage> SendAsync(Guid agentUid, HttpMethod method, string pathAndQuery, HttpContent? content, string? apiVersion, CancellationToken cancellationToken)
    {
        var body = content is null ? null : await content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        for (var attempt = 0; ; attempt++)
        {
            var endpoint = await _locator.GetServiceEndpointAsync(VspcServiceName.Rest, cancellationToken).ConfigureAwait(false);
            var root = $"{endpoint.TrimEnd('/')}/proxy/{agentUid:D}/vbr/";
            var address = new Uri(root + pathAndQuery.TrimStart('/'));
            // With this key, any other address of VSPC would answer as a Portal Administrator.
            if (!address.AbsoluteUri.StartsWith(new Uri(root).AbsoluteUri, StringComparison.Ordinal)) throw new InvalidOperationException("This path leaves the backup server.");
            using var request = new HttpRequestMessage(method, address);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await _key.GetAsync(cancellationToken).ConfigureAwait(false));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (apiVersion is { Length: > 0 }) request.Headers.TryAddWithoutValidation("x-api-version", apiVersion);
            if (body is not null)
            {
                request.Content = new ByteArrayContent(body);
                request.Content.Headers.ContentType = content!.Headers.ContentType;
            }
            var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            // A 401 that comes back is about the plugin's own key: the management agent renews the product's token itself.
            if (response.StatusCode != HttpStatusCode.Unauthorized || attempt > 0) return response;
            response.Dispose();
            _key.Invalidate();
        }
    }
}

/// <summary>
/// The engine only speaks to a VBR REST API over HTTPS with a user and a password. This listens on 127.0.0.1, on a port
/// and with a certificate drawn at each start, and passes the calls to VSPC. The password names one backup server and
/// is an HMAC under a key that never leaves this process, so another local process cannot use the relay.
/// </summary>
public sealed class VbrRelay : IAsyncDisposable
{
    private readonly IVbrProxy _proxy;
    private readonly ILogger<VbrRelay> _logger;
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
    private readonly SemaphoreSlim _starting = new(1, 1);
    private WebApplication? _app;
    private int _port;

    public VbrRelay(IVbrProxy proxy, ILogger<VbrRelay> logger)
    {
        _proxy = proxy;
        _logger = logger;
    }

    public async Task<RelayTarget> TargetAsync(Guid agentUid, CancellationToken cancellationToken)
    {
        await _starting.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_app is null) await StartAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _starting.Release();
        }
        return new RelayTarget("127.0.0.1", _port, agentUid.ToString("D"), Secret("password", agentUid));
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null) await _app.DisposeAsync().ConfigureAwait(false);
        _starting.Dispose();
    }

    private string Secret(string use, Guid agentUid) => Convert.ToHexString(HMACSHA256.HashData(_key, Encoding.ASCII.GetBytes($"{use}|{agentUid:D}")));

    private bool Matches(string given, string use, Guid agentUid) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(given), Encoding.ASCII.GetBytes(Secret(use, agentUid)));

    private async Task StartAsync(CancellationToken cancellationToken)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        var certificate = Certificate();
        builder.WebHost.UseKestrelHttpsConfiguration().ConfigureKestrel(kestrel =>
        {
            kestrel.Limits.MaxRequestBodySize = 8 * 1024 * 1024;
            kestrel.Listen(IPAddress.Loopback, 0, listen => { listen.Protocols = HttpProtocols.Http1; listen.UseHttps(certificate); });
        });
        var app = builder.Build();
        app.Run(HandleAsync);
        await app.StartAsync(cancellationToken).ConfigureAwait(false);
        _port = new Uri(app.Urls.First()).Port;
        _app = app;
    }

    private async Task HandleAsync(HttpContext http)
    {
        var path = http.Request.Path.Value ?? "";
        if (path == "/api/oauth2/token" && HttpMethods.IsPost(http.Request.Method))
        {
            var form = await http.Request.ReadFormAsync(http.RequestAborted).ConfigureAwait(false);
            if (Guid.TryParse(form["username"], out var user) && Matches(form["password"].ToString(), "password", user))
            {
                await http.Response.WriteAsJsonAsync(new { access_token = $"{user:N}{Secret("token", user)}", token_type = "bearer", expires_in = 86400 }).ConfigureAwait(false);
                return;
            }
            http.Response.StatusCode = 401;
            return;
        }

        var token = http.Request.Headers.Authorization.ToString();
        token = token.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? token[7..] : "";
        if (token.Length < 32 || !Guid.TryParseExact(token[..32], "N", out var agent) || !Matches(token[32..], "token", agent))
        {
            http.Response.StatusCode = 401;
            return;
        }
        // The sign-out of the engine ends nothing: the session belongs to the management agent.
        if (path == "/api/oauth2/logout")
        {
            http.Response.StatusCode = 200;
            return;
        }
        if (!path.StartsWith("/api/v1/", StringComparison.Ordinal))
        {
            http.Response.StatusCode = 404;
            return;
        }

        // An id of the path can come from the backup server: it must not lead to another address of VSPC.
        if (path.AsSpan().IndexOfAny("\\%?#") >= 0 || path.Split('/').Any(part => part is "." or ".."))
        {
            http.Response.StatusCode = 400;
            return;
        }

        try
        {
            StreamContent? body = null;
            if (http.Request.ContentLength is > 0 || http.Request.Headers.TransferEncoding.Count > 0)
            {
                body = new StreamContent(http.Request.Body);
                if (http.Request.ContentType is { } type) body.Headers.ContentType = MediaTypeHeaderValue.Parse(type);
            }
            using var response = await _proxy.SendAsync(agent, new HttpMethod(http.Request.Method), path + http.Request.QueryString, body,
                http.Request.Headers["x-api-version"].ToString(), http.RequestAborted).ConfigureAwait(false);
            http.Response.StatusCode = (int)response.StatusCode;
            if (response.Content.Headers.ContentType is { } contentType) http.Response.ContentType = contentType.ToString();
            await response.Content.CopyToAsync(http.Response.Body, http.RequestAborted).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException && !http.Response.HasStarted)
        {
            _logger.LogWarning(e, "A call to backup server {Agent} through VSPC failed.", agent);
            http.Response.StatusCode = 502;
            await http.Response.WriteAsJsonAsync(new { message = "VSPC could not pass the call to the backup server: " + e.Message }).ConfigureAwait(false);
        }
    }

    private static X509Certificate2 Certificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=autodeploy-vspc relay", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
        // Windows wants the private key in a key store: through PKCS#12.
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
    }
}
