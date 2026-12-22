using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace AutodeployVspc.Tests;

/// <summary>What the plugin answers to whom, and the import of the 2.x data.</summary>
[Collection(PluginHostCollection.Name)]
public class HostTests
{
    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    /// <summary>Every route the plugin maps itself, read from the host: a new one is covered without touching the tests.</summary>
    private static List<string> PluginRoutes(PluginFactory factory) => factory.Services.GetServices<EndpointDataSource>()
        .SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
        .Select(e => "/" + e.RoutePattern.RawText!.TrimStart('/'))
        .Where(p => p.StartsWith("/api/v1/", StringComparison.Ordinal) && !p.StartsWith("/api/v1/service/", StringComparison.Ordinal))
        .Distinct().ToList();

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("44444444-4444-4444-4444-444444444444", HttpStatusCode.Forbidden)] // Portal Operator
    [InlineData("33333333-aaaa-3333-3333-333333333333", HttpStatusCode.Forbidden)] // unknown to VSPC
    [InlineData("reseller", HttpStatusCode.Forbidden)]
    [InlineData("company", HttpStatusCode.Forbidden)]
    public async Task Every_route_is_for_portal_administrators_only(string? user, HttpStatusCode expected)
    {
        using var factory = new PluginFactory();
        using var client = factory.ClientFor(user switch { "reseller" => TestUsers.ResellerUid, "company" => TestUsers.CompanyUid, _ => user });
        var routes = PluginRoutes(factory);
        Assert.True(routes.Count >= 31, $"{routes.Count} routes");
        foreach (var path in routes)
        {
            using var response = await client.PostAsync(path, Json("{}"));
            Assert.True(expected == response.StatusCode, $"{path}: {(int)response.StatusCode}");
        }
        Assert.Empty(factory.Audit.Events);
        Assert.False(Directory.Exists(Path.Combine(factory.StorageRoot, "builds")));
    }

    [Fact]
    public async Task A_local_process_that_is_not_VSPC_cannot_act_as_a_user()
    {
        // Version 2.x believed X-User-Uid from any local process.
        using var factory = new PluginFactory { Unsigned = false };
        using var client = factory.ClientFor(TestUsers.AdminUid);
        foreach (var path in PluginRoutes(factory))
        {
            using var response = await client.PostAsync(path, Json("{}"));
            Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{path}: {(int)response.StatusCode}");
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/service/logs")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.DeleteAsync("/api/v1/service/localdata")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/service/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/service/ready")).StatusCode);
    }

    [Fact]
    public async Task The_status_report_says_the_plugin_is_ready()
    {
        using var factory = new PluginFactory();
        var report = JsonNode.Parse(await factory.CreateClient().GetStringAsync("/api/v1/service/health"))!;
        Assert.Equal("Configured", (string?)report["status"]);
    }

    [Fact]
    public async Task The_data_of_version_2_is_imported_once_and_left_as_it_was()
    {
        const string config = """
        { "ApplianceType": "VSA", "Hostname": "vsa-old-01", "UseDHCP": true, "VeeamAdminPassword": "Aa1!Bb2@Cc3#Dd4$", "VeeamAdminMfaSecretKey": "JBSWY2DPEHPK2PXP",
          "VeeamSoPassword": "Zz9(Yy8)Xx7-Ww6+", "VeeamSoMfaSecretKey": "MFRGGZDFMZTWQ2LK", "VeeamSoRecoveryToken": "12345678-90ab-cdef-1234-567890abcdef" }
        """;
        var legacy = Directory.CreateTempSubdirectory("autodeploy-vspc-legacy-").FullName;
        try
        {
            // A 2.x folder has the layout of today's data folder: make one with a first host.
            string id;
            using (var old = new PluginFactory())
            {
                var created = await old.ClientFor(TestUsers.AdminUid).PostAsync("/api/v1/builds/create", Json(config));
                id = (string)JsonNode.Parse(await created.Content.ReadAsStringAsync())!["data"]!["id"]!;
                foreach (var file in Directory.GetFiles(old.StorageRoot, "*", SearchOption.AllDirectories))
                {
                    var to = Path.Combine(legacy, Path.GetRelativePath(old.StorageRoot, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Copy(file, to);
                }
            }
            Directory.CreateDirectory(Path.Combine(legacy, "engine", "output", id));
            File.WriteAllText(Path.Combine(legacy, "engine", "output", id, "job-config.json"), "{\"VeeamAdminPassword\":\"clear\"}");
            File.WriteAllText(Path.Combine(legacy, "engine", "settings.json"), "{}");
            var before = Directory.GetFiles(legacy, "*", SearchOption.AllDirectories).Order().ToList();

            using var factory = new PluginFactory { LegacyRoot = legacy };
            var client = factory.ClientFor(TestUsers.AdminUid);
            for (var i = 0; i < 100 && (await client.GetAsync("/api/v1/service/ready")).StatusCode != HttpStatusCode.OK; i++) await Task.Delay(100);

            var download = await client.PostAsync("/api/v1/builds/download", Json($$"""{ "id": "{{id}}" }"""));
            Assert.Equal(HttpStatusCode.OK, download.StatusCode); // the key came along
            Assert.True(File.Exists(Path.Combine(factory.StorageRoot, "engine", "settings.json")));
            Assert.False(Directory.Exists(Path.Combine(factory.StorageRoot, "engine", "output")));
            Assert.Equal(before, Directory.GetFiles(legacy, "*", SearchOption.AllDirectories).Order());

            // A purge does not bring the old data back.
            Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/api/v1/service/localdata")).StatusCode);
            Assert.False(await factory.Services.GetRequiredService<Veeam.VSPC.Plugin.SDK.Data.Migration.IPluginLegacyDataImporter>().IsPendingAsync(CancellationToken.None));
        }
        finally
        {
            Directory.Delete(legacy, recursive: true);
        }
    }
}
