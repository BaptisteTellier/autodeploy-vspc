using AutodeployVspc.Service.Hosting;
using AutodeployVspc.Service.Security;

namespace AutodeployVspc.Service.Api;

/// <summary>The settings of the Getting Started page (/api/v1/settings/*).</summary>
public static class SettingsApi
{
    public static void Map(WebApplication app)
    {
        var api = app.MapPluginApi("/api/v1/settings");
        api.MapPost("/get", (PluginSettingsStore store) => Envelope.Data(store.Get()));
        api.MapPost("/save", Save);
    }

    private static async Task<IResult> Save(HttpContext http, PluginSettings body, PluginSettingsStore store)
    {
        if (!body.SeedIso && !body.Deployments && !body.Management) return Envelope.Error(StatusCodes.Status400BadRequest, "Keep at least one feature.");
        store.Save(body);
        static string On(bool used, bool inMenu) => !used ? "hidden" : inMenu ? "shown, in the portal menu" : "shown, not in the portal menu";
        await http.AuditAsync("settings.changed",
            $"Changed the plugin settings: Seed ISO Builds {On(body.SeedIso, body.SeedIsoInMenu)}; Deployments {On(body.Deployments, body.DeploymentsInMenu)}; Appliance Management {On(body.Management, body.ManagementInMenu)}.",
            "Settings", "Autodeploy");
        return Envelope.Data(body);
    }
}
