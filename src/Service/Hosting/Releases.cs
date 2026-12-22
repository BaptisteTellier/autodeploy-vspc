using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutodeployVspc.Service.Hosting;

public interface IReleases
{
    /// <summary>The version of the last public release. Throws <see cref="ReleaseCheckException"/> with the reason.</summary>
    Task<Version> LatestAsync(CancellationToken cancellationToken);
}

/// <summary>Why the last release is not known, in words for the administrator.</summary>
public sealed class ReleaseCheckException(string message) : Exception(message);

/// <summary>
/// Asks GitHub for the last release of the plugin, only when an administrator clicks the button. The request says
/// nothing about this server: no version, no name. Nothing is downloaded or installed.
/// </summary>
public sealed class GitHubReleases : IReleases, IDisposable
{
    private static readonly Uri Latest = new("https://api.github.com/repos/BaptisteTellier/autodeploy-vspc/releases/latest");
    private readonly HttpClient _http;

    public GitHubReleases() : this(new HttpClientHandler())
    {
    }

    internal GitHubReleases(HttpMessageHandler handler)
    {
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 1024 * 1024 };
        // GitHub refuses a request without a user agent.
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("autodeploy-vspc");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    /// <summary>The version of this package (PluginVersion in the csproj).</summary>
    public static Version Current { get; } = Version.Parse(typeof(GitHubReleases).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "PluginVersion").Value!);

    public void Dispose() => _http.Dispose();

    public async Task<Version> LatestAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _http.GetAsync(Latest, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests) throw new ReleaseCheckException("GitHub refuses more requests from this address for now. Try again in an hour.");
            if (!response.IsSuccessStatusCode) throw new ReleaseCheckException($"GitHub answered {(int)response.StatusCode}.");
            var release = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)) as JsonObject;
            // Only the number is used: the page builds the link itself.
            if (release?["tag_name"] is JsonValue tag && tag.TryGetValue<string>(out var name) && Version.TryParse(name.TrimStart('v'), out var version)) return version;
            throw new ReleaseCheckException("GitHub gave an answer without a version.");
        }
        catch (JsonException)
        {
            throw new ReleaseCheckException("GitHub gave an answer without a version.");
        }
        catch (Exception e) when (e is HttpRequestException || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new ReleaseCheckException("The VSPC server does not reach api.github.com on port 443. Open the releases page from your browser instead.");
        }
    }
}
