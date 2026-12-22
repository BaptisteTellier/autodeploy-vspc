using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using AutodeployVspc.Seed;
using AutodeployVspc.Service.Deployments;
using AutodeployVspc.Service.Engine;
using AutodeployVspc.Service.Security;
using Microsoft.Extensions.DependencyInjection;

namespace AutodeployVspc.Tests;

/// <summary>Fixes of the security review.</summary>
[Collection(PluginHostCollection.Name)]
public class SecurityTests : IDisposable
{
    private const string Config = """
    {
      "ApplianceType": "VSA", "Hostname": "vsa-sec-01", "InstallMode": "install", "UseDHCP": true,
      "VeeamAdminPassword": "Aa1!Bb2@Cc3#Dd4$", "VeeamAdminMfaSecretKey": "JBSWY2DPEHPK2PXP",
      "VeeamSoPassword": "Zz9(Yy8)Xx7-Ww6+", "VeeamSoMfaSecretKey": "MFRGGZDFMZTWQ2LK", "VeeamSoRecoveryToken": "12345678-90ab-cdef-1234-567890abcdef"
    }
    """;

    private readonly PluginFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    [Fact]
    public async Task Logs_do_not_hold_administrator_uids()
    {
        var client = _factory.ClientFor(TestUsers.AdminUid);
        var created = await client.PostAsync("/api/v1/builds/create", Json(Config));
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        await client.PostAsJsonAsync("/api/v1/builds/delete", new { id = "0123456789abcdef0123456789abcdef" });

        var zip = await _factory.CreateClient().GetByteArrayAsync("/api/v1/service/logs");
        using var archive = new ZipArchive(new MemoryStream(zip));
        var text = string.Concat(archive.Entries.Select(e => new StreamReader(e.Open()).ReadToEnd()));
        Assert.Contains(VspcUser.UidRef(TestUsers.AdminUid), text);
        Assert.DoesNotContain(TestUsers.AdminUid, text);
    }

    [Theory]
    [InlineData("\u2028")]
    [InlineData("\u2029")]
    [InlineData("\u0085")]
    [InlineData("\u200B")]
    public void Hosts_entries_with_unicode_line_breaks_are_refused(string separator)
    {
        var json = Config.Replace("\"UseDHCP\": true,", $"\"UseDHCP\": true, \"HostsEntries\": [\"10.0.0.1 x{separator}runcmd: [[sh, -c, id]]\"],");
        var e = Assert.Throws<SeedValidationException>(() => SeedBuilder.Check(json));
        Assert.Contains("HostsEntries entry 1", e.Message);
    }

    [Fact]
    public void Unicode_line_breaks_in_the_answer_file_are_escaped()
    {
        var json = Config.Replace("\"UseDHCP\": true,", "\"UseDHCP\": true, \"Users\": [ { \"name\": \"ops\", \"password\": \"Qq1!Rr2@Ss3#Tt4$\", \"role\": \"User\", \"description\": \"a\u0085b\u2028c\u2029d\" } ],");
        var config = SeedConfig.Parse(json);
        SeedValidator.Validate(config);
        var userData = SeedFileSetBuilder.Build(config, "20260101000000").Single(f => f.Key == "user-data").Value;
        Assert.DoesNotContain('\u0085', userData);
        Assert.DoesNotContain('\u2028', userData);
        Assert.DoesNotContain('\u2029', userData);
        Assert.Contains("a\\u0085b\\u2028c\\u2029d", userData);
    }

    [Fact]
    public async Task A_start_that_fails_on_the_way_takes_the_builds_back()
    {
        var client = _factory.ClientFor(TestUsers.AdminUid);
        var build = JsonNode.Parse(await (await client.PostAsync("/api/v1/builds/create",
            Json($$"""{ "config": {{Config}}, "keepSecrets": true }"""))).Content.ReadAsStringAsync())!["data"]!;
        var buildId = (string)build["id"]!;
        _factory.Engine.Answer = (_, path, _) => path == "/deploy" ? throw new HttpRequestException("engine went away") : new EngineResponse(HttpStatusCode.NotFound, "", null);

        var response = await client.PostAsJsonAsync("/api/v1/deploy/start", new
        {
            fields = new Dictionary<string, string> { ["kind"] = "vsa", ["provider"] = "proxmox", ["pve_url"] = "https://pve", ["vsa_base_iso"] = "v.iso" },
            nodes = new[] { new { buildId, role = "VSA" } },
        });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.False(Directory.Exists(Path.Combine(_factory.StorageRoot, "engine", "output", buildId)));
    }

    [Fact]
    public async Task Leftover_builds_in_the_engine_folder_are_swept()
    {
        var leftover = Path.Combine(_factory.StorageRoot, "engine", "output", "0123456789abcdef0123456789abcdef");
        Directory.CreateDirectory(leftover);
        File.WriteAllText(Path.Combine(leftover, "job-config.json"), "{\"VeeamAdminPassword\":\"x\"}");
        _ = _factory.CreateClient(); // start the host
        await _factory.Services.GetRequiredService<DeploymentService>().MonitorAsync(TimeSpan.FromDays(7), CancellationToken.None);
        Assert.False(Directory.Exists(leftover));
    }
}
