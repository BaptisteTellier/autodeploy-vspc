using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutodeployVspc.Service.Engine;

/// <summary>An answer of the deployment engine: status code, body and redirect target.</summary>
public sealed record EngineResponse(HttpStatusCode Status, string Body, string? Location)
{
    public bool IsSuccess => (int)Status is >= 200 and < 400;

    /// <summary>The deployment id of a "303 See Other /deploy/{id}" answer (start, retry, rewire).</summary>
    public string? DeploymentId =>
        Location is { } l && l.StartsWith("/deploy/", StringComparison.Ordinal) && !l.Contains('?')
            ? l["/deploy/".Length..]
            : null;

    public JsonNode? Json() => string.IsNullOrWhiteSpace(Body) ? null : JsonNode.Parse(Body);
}

public interface IEngineClient
{
    Task<EngineResponse> GetAsync(string path, CancellationToken cancellationToken);
    Task<EngineResponse> PostFormAsync(string path, IEnumerable<KeyValuePair<string, string>> form, CancellationToken cancellationToken);
    Task<EngineResponse> DeleteAsync(string path, CancellationToken cancellationToken);
}

/// <summary>
/// Calls the deployment engine (autodeploy-web) on its loopback address, with the session of
/// its admin password. The engine authenticates every route; the client signs in again when
/// the session is refused (engine restarted, cookie expired).
/// </summary>
public sealed class EngineClient : IEngineClient, IDisposable
{
    private readonly HttpClient _http;
    private readonly string _password;
    private readonly SemaphoreSlim _login = new(1, 1);
    private bool _signedIn;

    public EngineClient(Uri baseAddress, string password, HttpMessageHandler? handler = null)
    {
        _password = password;
        _http = new HttpClient(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = true,
            CookieContainer = new CookieContainer(),
            UseProxy = false,
        })
        {
            BaseAddress = baseAddress,
            // Remove and upload calls can take minutes (the engine bounds them itself).
            Timeout = TimeSpan.FromMinutes(10),
        };
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }

    public Task<EngineResponse> GetAsync(string path, CancellationToken cancellationToken) =>
        SendAsync(() => new HttpRequestMessage(HttpMethod.Get, path), cancellationToken);

    public Task<EngineResponse> PostFormAsync(string path, IEnumerable<KeyValuePair<string, string>> form, CancellationToken cancellationToken)
    {
        var fields = form.ToList();
        return SendAsync(() => new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(fields) }, cancellationToken);
    }

    public Task<EngineResponse> DeleteAsync(string path, CancellationToken cancellationToken) =>
        SendAsync(() => new HttpRequestMessage(HttpMethod.Delete, path), cancellationToken);

    /// <summary>Waits until the engine answers its health check.</summary>
    public async Task<bool> IsHealthyAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _http.GetAsync("/healthz", cancellationToken).ConfigureAwait(false);
            return response.StatusCode == HttpStatusCode.OK;
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }

    private async Task<EngineResponse> SendAsync(Func<HttpRequestMessage> request, CancellationToken cancellationToken)
    {
        if (!_signedIn) await SignInAsync(cancellationToken).ConfigureAwait(false);
        var answer = await RawAsync(request(), cancellationToken).ConfigureAwait(false);
        if (IsLoginRequired(answer))
        {
            _signedIn = false;
            await SignInAsync(cancellationToken).ConfigureAwait(false);
            answer = await RawAsync(request(), cancellationToken).ConfigureAwait(false);
        }
        return answer;
    }

    private static bool IsLoginRequired(EngineResponse r) =>
        r.Status == HttpStatusCode.Unauthorized
        || (r.Location is { } l && l.StartsWith("/login", StringComparison.Ordinal));

    private async Task SignInAsync(CancellationToken cancellationToken)
    {
        await _login.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_signedIn) return;
            using var request = new HttpRequestMessage(HttpMethod.Post, "/login")
            {
                Content = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("password", _password) }),
            };
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var location = response.Headers.Location?.OriginalString;
            if (response.StatusCode != HttpStatusCode.SeeOther || (location?.StartsWith("/login", StringComparison.Ordinal) ?? false))
            {
                throw new EngineUnavailableException($"The deployment engine refused the plugin's sign-in ({(int)response.StatusCode}).");
            }
            _signedIn = true;
        }
        finally
        {
            _login.Release();
        }
    }

    private async Task<EngineResponse> RawAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using (request)
        {
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var location = response.Headers.Location is { } uri
                ? (uri.IsAbsoluteUri ? uri.PathAndQuery : uri.OriginalString)
                : null;
            return new EngineResponse(response.StatusCode, body, location);
        }
    }

    public void Dispose()
    {
        _http.Dispose();
        _login.Dispose();
    }
}

/// <summary>The engine is not installed, not started yet, or refused the plugin.</summary>
public sealed class EngineUnavailableException : Exception
{
    public EngineUnavailableException(string message) : base(message) { }
}
