using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;

namespace AutodeployVspc.Tests;

[Collection(PluginHostCollection.Name)]
public class ServiceApiTests : IDisposable
{
    private const string Config = """
    {
      "ApplianceType": "VSA",
      "Hostname": "vsa-test-01",
      "UseDHCP": false,
      "MacAddress": "00:50:56:AA:BB:CC",
      "StaticIP": "192.168.10.20",
      "Subnet": "255.255.255.0",
      "Gateway": "192.168.10.1",
      "DNSServers": ["192.168.10.2"],
      "VeeamAdminPassword": "Aa1!Bb2@Cc3#Dd4$",
      "VeeamAdminMfaSecretKey": "JBSWY2DPEHPK2PXP",
      "VeeamSoPassword": "Zz9(Yy8)Xx7-Ww6+",
      "VeeamSoMfaSecretKey": "MFRGGZDFMZTWQ2LK",
      "VeeamSoRecoveryToken": "12345678-90ab-cdef-1234-567890abcdef",
      "Users": [ { "name": "api", "password": "Qq1!Rr2@Ss3#Tt4$", "role": "Host Administrator", "isTempPassword": false,
                   "apiKeys": [ { "value": "vhmk_secretsecretsecretsecretsecretsecretsecretsecretsecretsecret00", "name": "k", "scopes": ["monitoring"], "validForDays": 30 } ] } ]
    }
    """;

    private readonly PluginFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    private static async Task<JsonNode> Data(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        return JsonNode.Parse(body)!["data"]!;
    }

    [Fact]
    public async Task Defaults_are_fresh_and_valid_once_a_hostname_is_set()
    {
        var client = _factory.ClientFor(TestUsers.AdminUid);
        var first = await Data(await client.PostAsync("/api/v1/seed/defaults", null));
        var second = await Data(await client.PostAsync("/api/v1/seed/defaults", null));
        Assert.NotEqual((string?)first["config"]!["VeeamAdminPassword"], (string?)second["config"]!["VeeamAdminPassword"]);

        var config = first["config"]!.AsObject();
        config["Hostname"] = "vsa01";
        var check = await Data(await client.PostAsync("/api/v1/seed/validate", Json(config.ToJsonString())));
        Assert.True((bool)check["valid"]!, (string?)check["error"]);
        Assert.Equal("vsa01_seed.iso", (string?)check["fileName"]);
    }

    [Fact]
    public async Task Validate_reports_the_script_message()
    {
        var client = _factory.ClientFor(TestUsers.AdminUid);
        var check = await Data(await client.PostAsync("/api/v1/seed/validate", Json("""{ "config": { "Hostname": "h1", "VeeamAdminPassword": "short" } }""")));
        Assert.False((bool)check["valid"]!);
        Assert.Contains("(too short)", (string?)check["error"]);
    }

    [Fact]
    public async Task Create_list_download_duplicate_delete()
    {
        var client = _factory.ClientFor(TestUsers.AdminUid);

        var info = await Data(await client.PostAsync("/api/v1/builds/create", Json(Config)));
        var id = (string)info["id"]!;
        Assert.Equal("vsa-test-01_seed.iso", (string?)info["fileName"]);
        Assert.Equal("provider", (string?)info["createdBy"]);
        Assert.Equal("192.168.10.20/24 via 192.168.10.1 on MAC 00:50:56:aa:bb:cc", (string?)info["network"]);

        var list = JsonNode.Parse(await (await client.PostAsync("/api/v1/builds/list", null)).Content.ReadAsStringAsync())!;
        Assert.Equal(1, (int)list["meta"]!["pagingInfo"]!["total"]!);
        Assert.Equal(id, (string?)list["data"]![0]!["id"]);

        // Download: the ISO, as an attachment.
        var download = await client.PostAsync("/api/v1/builds/download", JsonContent.Create(new { id }));
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("vsa-test-01_seed.iso", download.Content.Headers.ContentDisposition!.FileName?.Trim('"'));
        var iso = await download.Content.ReadAsByteArrayAsync();
        Assert.Equal((long)info["size"]!, iso.LongLength);
        Assert.Equal("cidata", Encoding.ASCII.GetString(iso, 16 * 2048 + 40, 6));
        Assert.Contains("#cloud-config", Encoding.UTF8.GetString(iso));

        // On disk: the ISO is sealed, the stored configuration has no secret.
        var folder = Path.Combine(_factory.StorageRoot, "builds", id);
        var sealedIso = File.ReadAllBytes(Path.Combine(folder, "seed.iso.enc"));
        Assert.DoesNotContain("#cloud-config", Encoding.UTF8.GetString(sealedIso));
        Assert.DoesNotContain("JBSWY2DPEHPK2PXP", Encoding.UTF8.GetString(sealedIso));
        var stored = File.ReadAllText(Path.Combine(folder, "config.json")) + File.ReadAllText(Path.Combine(folder, "meta.json"));
        foreach (var secret in new[] { "Aa1!Bb2@Cc3#Dd4$", "Zz9(Yy8)Xx7-Ww6+", "Qq1!Rr2@Ss3#Tt4$", "JBSWY2DPEHPK2PXP", "MFRGGZDFMZTWQ2LK", "12345678-90ab", "vhmk_secret" })
        {
            Assert.DoesNotContain(secret, stored);
        }

        // Duplicate: the configuration comes back without its secrets.
        var config = await Data(await client.PostAsync("/api/v1/builds/config", JsonContent.Create(new { id })));
        Assert.Equal("vsa-test-01", (string?)config["Hostname"]);
        Assert.Null(config["VeeamAdminPassword"]);
        Assert.Null(config["Users"]![0]!["password"]);
        Assert.Equal("k", (string?)config["Users"]![0]!["apiKeys"]![0]!["name"]);

        // Delete
        await Data(await client.PostAsync("/api/v1/builds/delete", JsonContent.Create(new { id })));
        Assert.False(Directory.Exists(folder));
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/v1/builds/download", JsonContent.Create(new { id }))).StatusCode);

        // Each action is in the VSPC audit log, once, without a secret.
        Assert.Equal(new[] { "build.created", "build.downloaded", "build.deleted" }, _factory.Audit.Events.Select(e => e.Code));
        Assert.All(_factory.Audit.Events, e => Assert.DoesNotContain("Aa1!", e.Message + string.Join(' ', e.Metadata?.Values ?? [])));
    }

    [Fact]
    public async Task Invalid_configuration_is_refused_with_the_script_message()
    {
        var client = _factory.ClientFor(TestUsers.AdminUid);
        var response = await client.PostAsync("/api/v1/builds/create", Json("""{ "Hostname": "h1", "VeeamAdminPassword": "Aa1!Bb2@Cc3#Dd4$", "InstallMode": "Install" }"""));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal("InstallMode must be 'install', 'reinstall' or 'none'.", (string?)body["errors"]![0]!["message"]);

        var broken = await client.PostAsync("/api/v1/builds/create", Json("{ not json"));
        Assert.Equal(HttpStatusCode.BadRequest, broken.StatusCode);
    }

    [Theory]
    [InlineData("../../store.key")]
    [InlineData("ABCDEF")]
    [InlineData("")]
    public async Task Unknown_or_malformed_ids_are_not_found(string id)
    {
        var client = _factory.ClientFor(TestUsers.AdminUid);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/v1/builds/download", JsonContent.Create(new { id }))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/v1/builds/delete", JsonContent.Create(new { id }))).StatusCode);
    }

    [Fact]
    public async Task Retention_keeps_the_newest_builds()
    {
        using var factory = new PluginFactory { MaxBuilds = 2 };
        var client = factory.ClientFor(TestUsers.AdminUid);
        var ids = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            ids.Add((string)(await Data(await client.PostAsync("/api/v1/builds/create", Json(Config))))["id"]!);
            await Task.Delay(20);
        }
        var list = await Data(await client.PostAsync("/api/v1/builds/list", null));
        var kept = list.AsArray().Select(b => (string)b!["id"]!).ToList();
        Assert.Equal(new[] { ids[2], ids[1] }, kept);
    }

    [Fact]
    public async Task Purge_deletes_builds_and_key()
    {
        var client = _factory.ClientFor(TestUsers.AdminUid);
        await Data(await client.PostAsync("/api/v1/builds/create", Json(Config)));
        Assert.True(File.Exists(Path.Combine(_factory.StorageRoot, "store.key")));

        var purge = await _factory.CreateClient().DeleteAsync("/api/v1/service/localdata");
        Assert.Equal(HttpStatusCode.NoContent, purge.StatusCode);
        Assert.False(File.Exists(Path.Combine(_factory.StorageRoot, "store.key")));
        Assert.Empty((await Data(await client.PostAsync("/api/v1/builds/list", null))).AsArray());

        Assert.Equal(HttpStatusCode.OK, (await _factory.CreateClient().GetAsync("/api/v1/service/ready")).StatusCode);

        // Purging twice is fine, and builds work again afterwards with a new key.
        Assert.Equal(HttpStatusCode.NoContent, (await _factory.CreateClient().DeleteAsync("/api/v1/service/localdata")).StatusCode);
        var info = await Data(await client.PostAsync("/api/v1/builds/create", Json(Config)));
        var download = await client.PostAsync("/api/v1/builds/download", JsonContent.Create(new { id = (string)info["id"]! }));
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
    }

    [Fact]
    public async Task Logs_download_is_a_zip()
    {
        var client = _factory.ClientFor(TestUsers.AdminUid);
        await Data(await client.PostAsync("/api/v1/builds/create", Json(Config)));
        var logs = await _factory.CreateClient().GetAsync("/api/v1/service/logs");
        Assert.Equal(HttpStatusCode.OK, logs.StatusCode);
        Assert.Equal("application/zip", logs.Content.Headers.ContentType!.MediaType);
        var bytes = await logs.Content.ReadAsByteArrayAsync();
        Assert.Equal((byte)'P', bytes[0]);
        Assert.Equal((byte)'K', bytes[1]);
    }

    [Fact]
    public async Task Tenants_are_listed_and_assigned_at_build_time_and_later()
    {
        var client = _factory.ClientFor(TestUsers.AdminUid);
        var tenants = await Data(await client.PostAsync("/api/v1/tenants/list", null));
        Assert.Equal(2, tenants.AsArray().Count);

        var body = $$"""{ "config": {{Config}}, "tenants": ["{{FakeTenantDirectory.Fabrikam}}"] }""";
        var info = await Data(await client.PostAsync("/api/v1/builds/create", Json(body)));
        var id = (string)info["id"]!;
        Assert.Equal("Fabrikam", (string?)info["tenants"]![0]!["name"]);
        await Data(await client.PostAsync("/api/v1/builds/create", Json(Config)));

        var onlyFabrikam = await Data(await client.PostAsync("/api/v1/builds/list", JsonContent.Create(new { tenantUid = FakeTenantDirectory.Fabrikam })));
        Assert.Single(onlyFabrikam.AsArray());
        Assert.Equal(2, (await Data(await client.PostAsync("/api/v1/builds/list", null))).AsArray().Count);

        var updated = await Data(await client.PostAsync("/api/v1/builds/tenants",
            JsonContent.Create(new { id, tenants = new[] { FakeTenantDirectory.Fabrikam, FakeTenantDirectory.Contoso } })));
        Assert.Equal(new[] { "Contoso", "Fabrikam" }, updated["tenants"]!.AsArray().Select(t => (string)t!["name"]!).ToArray());
        var onlyContoso = await Data(await client.PostAsync("/api/v1/builds/list", JsonContent.Create(new { tenantUid = FakeTenantDirectory.Contoso })));
        Assert.Equal(id, (string?)onlyContoso[0]!["id"]);

        var cleared = await Data(await client.PostAsync("/api/v1/builds/tenants", JsonContent.Create(new { id, tenants = Array.Empty<string>() })));
        Assert.Empty(cleared["tenants"]!.AsArray());
    }

    [Fact]
    public async Task Unknown_or_unreachable_tenants_are_refused()
    {
        var client = _factory.ClientFor(TestUsers.AdminUid);
        var unknown = await client.PostAsync("/api/v1/builds/create", Json($$"""{ "config": {{Config}}, "tenants": ["bbbbbbbb-0000-0000-0000-000000000009"] }"""));
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Empty(Directory.Exists(Path.Combine(_factory.StorageRoot, "builds")) ? Directory.GetDirectories(Path.Combine(_factory.StorageRoot, "builds")) : Array.Empty<string>());

        var id = (string)(await Data(await client.PostAsync("/api/v1/builds/create", Json(Config))))["id"]!;
        _factory.Tenants.Down = true;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.PostAsync("/api/v1/tenants/list", null)).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable,
            (await client.PostAsync("/api/v1/builds/tenants", JsonContent.Create(new { id, tenants = new[] { FakeTenantDirectory.Contoso } }))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.PostAsync("/api/v1/builds/tenants", JsonContent.Create(new { id = "0123456789abcdef0123456789abcdef", tenants = Array.Empty<string>() }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await _factory.ClientFor(TestUsers.CompanyUid).PostAsync("/api/v1/tenants/list", null)).StatusCode);
    }
}
