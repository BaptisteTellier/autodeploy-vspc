using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutodeployVspc.Service.Appliances;

/// <summary>Why the appliance did not do it, in words for the administrator. Never the key.</summary>
public sealed class HostException : Exception
{
    public HostException(int status, string message) : base(message) => Status = status;
    /// <summary>The HTTP status of the appliance; 0 when it did not answer.</summary>
    public int Status { get; }
}

public interface IHostClient
{
    /// <summary>A call to the Host Management API of an appliance (port 10443). Null for an empty answer.</summary>
    Task<JsonNode?> CallAsync(string address, string key, HttpMethod method, string path, object? body, CancellationToken cancellationToken);
    /// <summary>A file, as a stream: the caller disposes the response.</summary>
    Task<HttpResponseMessage> OpenAsync(string address, string key, string path, CancellationToken cancellationToken);
}

/// <summary>
/// The Host Management API of Veeam appliances 13.2 and later (autodeploy-web internal/hmc). The appliances have
/// self-signed certificates, so the certificate is not checked, as in the rest of the engine.
/// </summary>
public sealed class HostClient : IHostClient, IDisposable
{
    private const long MaxAnswer = 1 << 20;
    private readonly HttpClient _http;

    public HostClient() : this(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(6),
        SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true },
    })
    {
    }

    internal HostClient(HttpMessageHandler handler) => _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };

    public void Dispose() => _http.Dispose();

    public async Task<JsonNode?> CallAsync(string address, string key, HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(12));
        using var response = await SendAsync(address, key, method, path, body, limit.Token, cancellationToken).ConfigureAwait(false);
        var text = await ReadAsync(response.Content, limit.Token).ConfigureAwait(false) ?? throw new HostException(0, "The answer of the appliance is too large.");
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            return JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return JsonValue.Create(text.Trim());
        }
    }

    public Task<HttpResponseMessage> OpenAsync(string address, string key, string path, CancellationToken cancellationToken) =>
        SendAsync(address, key, HttpMethod.Get, path, null, cancellationToken, cancellationToken);

    private async Task<HttpResponseMessage> SendAsync(string address, string key, HttpMethod method, string path, object? body, CancellationToken limit, CancellationToken cancellationToken)
    {
        var host = address.Contains(':') ? $"[{address}]" : address;
        using var request = new HttpRequestMessage(method, $"https://{host}:10443/api/public/v1/{path}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        if (body is not null) request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new HostException(0, $"{address} does not answer on port 10443.");
        }
        if (response.IsSuccessStatusCode) return response;
        using (response)
        {
            throw await ErrorAsync(response, limit).ConfigureAwait(false);
        }
    }

    /// <summary>The text of an answer; null when it is over the limit, whatever length it announces.</summary>
    private static async Task<string?> ReadAsync(HttpContent content, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var text = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (text.Length + read > MaxAnswer) return null;
            text.Write(buffer, 0, read);
        }
        return Encoding.UTF8.GetString(text.GetBuffer(), 0, (int)text.Length);
    }

    private static async Task<HostException> ErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        JsonNode? details = null;
        try
        {
            details = JsonNode.Parse(await ReadAsync(response.Content, cancellationToken).ConfigureAwait(false) ?? "null");
        }
        catch (Exception e) when (e is JsonException or HttpRequestException or IOException)
        {
            // No details: the status says enough.
        }
        var scopes = (details as JsonObject)?["requiredScopes"] is JsonArray list ? string.Join(", ", list.Select(s => (string?)s)) : "";
        var detail = (details as JsonObject)?["detail"]?.ToString() ?? "";
        if (detail.Length > 300) detail = detail[..300];
        var status = (int)response.StatusCode;
        return new HostException(status, response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "The appliance refused the key: it has expired or was revoked, or its account needs a first sign-in.",
            HttpStatusCode.Forbidden => scopes.Length > 0 ? $"The key does not have the scope this needs: {scopes}." : "The key does not have the scope this needs.",
            HttpStatusCode.NotFound => "Not found on the appliance.",
            HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout => "The Host Management service of the appliance is not ready. Try again in a moment.",
            _ => $"The appliance answered {status}. {detail}".TrimEnd(),
        });
    }
}
