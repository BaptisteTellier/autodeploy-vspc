using AutodeployVspc.Service.Hosting;
using AutodeployVspc.Service.Security;

namespace AutodeployVspc.Service.Api;

/// <summary>The About page (/api/v1/about/*).</summary>
public static class AboutApi
{
    public static void Map(WebApplication app)
    {
        var api = app.MapPluginApi("/api/v1/about");
        api.MapPost("/get", () => Envelope.Data(new { version = GitHubReleases.Current.ToString() }));
        api.MapPost("/check", Check);
    }

    private static async Task<IResult> Check(IReleases releases, CancellationToken ct)
    {
        try
        {
            var latest = await releases.LatestAsync(ct);
            return Envelope.Data(new { version = GitHubReleases.Current.ToString(), latest = latest.ToString(), newer = latest > GitHubReleases.Current });
        }
        catch (ReleaseCheckException e)
        {
            return Envelope.Error(StatusCodes.Status502BadGateway, e.Message);
        }
    }
}
