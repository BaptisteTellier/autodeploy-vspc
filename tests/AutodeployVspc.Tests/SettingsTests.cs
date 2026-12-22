using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace AutodeployVspc.Tests;

/// <summary>What the Getting Started page chooses to show.</summary>
[Collection(PluginHostCollection.Name)]
public class SettingsTests
{
    [Fact]
    public async Task The_settings_are_kept_page_by_page_and_one_feature_stays()
    {
        using var factory = new PluginFactory();
        using var client = factory.ClientFor(TestUsers.AdminUid);
        Assert.Equal("111111", await Read(await client.PostAsJsonAsync("/api/v1/settings/get", new { })));

        // Only Appliance Management in the portal's menu, everything used.
        Assert.Equal("101011", await Read(await Save(client, "101011")));
        Assert.Equal("101011", await Read(await client.PostAsJsonAsync("/api/v1/settings/get", new { })));
        Assert.Single(factory.Audit.Events);

        Assert.Equal(HttpStatusCode.BadRequest, (await Save(client, "010101")).StatusCode);
        Assert.Equal("101011", await Read(await client.PostAsJsonAsync("/api/v1/settings/get", new { })));

        // The single switch of 3.1 to 3.3.1.
        File.WriteAllText(Path.Combine(factory.StorageRoot, "settings.json"), """{"showInPortalMenu":false,"seedIso":true,"deployments":false,"management":true}""");
        Assert.Equal("100010", await Read(await client.PostAsJsonAsync("/api/v1/settings/get", new { })));
    }

    private static readonly string[] Names = ["seedIso", "seedIsoInMenu", "deployments", "deploymentsInMenu", "management", "managementInMenu"];

    /// <summary>One digit per setting, in the order of <see cref="Names"/>.</summary>
    private static Task<HttpResponseMessage> Save(HttpClient client, string values) =>
        client.PostAsJsonAsync("/api/v1/settings/save", Names.Select((name, i) => (name, on: values[i] == '1')).ToDictionary(x => x.name, x => x.on));

    private static async Task<string> Read(HttpResponseMessage response)
    {
        var data = JsonNode.Parse(await response.Content.ReadAsStringAsync())!["data"]!;
        return string.Concat(Names.Select(name => (bool)data[name]! ? '1' : '0'));
    }

    [Fact]
    public void The_colours_of_PowerShell_are_removed_from_an_attachment_error() =>
        Assert.Equal("     | Only users with", Service.Deployments.VspcAttach.PlainText("\u001b[31;1m\u001b[0m\u001b[36;1m     | \u001b[31;1mOnly users with\u001b[0m"));
}
