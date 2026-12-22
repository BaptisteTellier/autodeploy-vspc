using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace AutodeployVspc.Tests;

/// <summary>Appliance Management: the appliances added by hand, their keys and the actions on them.</summary>
[Collection(PluginHostCollection.Name)]
public class ApplianceTests : IDisposable
{
    private const string Key = "vhmk_SecretSecretSecret";
    private readonly PluginFactory _factory = new();
    private readonly HttpClient _client;

    public ApplianceTests() => _client = _factory.ClientFor(TestUsers.AdminUid);

    public void Dispose() => _factory.Dispose();

    private Task<HttpResponseMessage> Post(string path, object body) => _client.PostAsJsonAsync("/api/v1/appliances" + path, body);

    private static async Task<JsonNode> Data(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        return JsonNode.Parse(body)!["data"]!;
    }

    private async Task<string> Added() => (string)(await Data(await Post("/add", new { address = "10.0.0.9", key = Key, tenantUid = FakeTenantDirectory.Contoso })))["id"]!;

    [Fact]
    public async Task An_appliance_is_added_with_a_key_that_works_and_the_key_stays_sealed()
    {
        _factory.Host.Answers.Remove("appliance");
        Assert.Equal(HttpStatusCode.BadGateway, (await Post("/add", new { address = "10.0.0.9", key = Key })).StatusCode);
        Assert.Empty((await Data(await Post("/list", new { }))).AsArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await Post("/add", new { address = "10.0.0.9/../x", key = Key })).StatusCode);

        _factory.Host.Answers["appliance"] = """{"hostName":"vsa-live"}""";
        var id = await Added();
        var list = await (await Post("/list", new { })).Content.ReadAsStringAsync();
        Assert.Contains("vsa-live", list);
        Assert.Contains("\"pasted\"", list);
        Assert.DoesNotContain(Key, list);
        foreach (var file in Directory.GetFiles(Path.Combine(_factory.StorageRoot, "appliances")))
        {
            Assert.DoesNotContain(Key, System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(file)));
        }
        Assert.Equal(HttpStatusCode.Conflict, (await Post("/add", new { address = "10.0.0.9", key = Key })).StatusCode);

        await Data(await Post("/remove", new { id }));
        Assert.Empty(Directory.GetFiles(Path.Combine(_factory.StorageRoot, "appliances")));
    }

    [Fact]
    public async Task A_part_the_key_may_not_read_does_not_hide_the_others()
    {
        var id = await Added();
        _factory.Host.Answers["time"] = """{"unixtimeUtc":1,"timezone":"UTC"}""";
        var answer = await Data(await Post("/get", new { id }));
        Assert.Equal("UTC", (string?)answer["data"]!["time"]!["timezone"]);
        Assert.Contains("scope", (string?)answer["errors"]!["services"]);
        Assert.All(_factory.Host.Calls, c => Assert.Equal(("10.0.0.9", Key), (c.Address, c.Key)));

        // Nothing answers: one reason, once.
        _factory.Host.Answers.Clear();
        Assert.Equal(HttpStatusCode.BadGateway, (await Post("/get", new { id })).StatusCode);
    }

    [Fact]
    public async Task Actions_are_checked_confirmed_and_audited()
    {
        var id = await Added();
        _factory.Host.Answers["time/timezones"] = """["UTC","Europe/Paris"]""";
        _factory.Host.Answers["time/ntp"] = """{"servers":[{"type":"server","server":"pool.ntp.org","options":["iburst"]}]}""";
        _factory.Host.Calls.Clear();
        _factory.Audit.Events.Clear();

        Assert.Equal(HttpStatusCode.BadRequest, (await Post("/action", new { id, action = "timezone", value = "Mars/Base" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post("/action", new { id, action = "reboot" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post("/action", new { id, action = "password-age", value = "0", confirm = "vsa-live" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post("/action", new { id, action = "bundle-delete", value = "../x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post("/action", new { id, action = "format" })).StatusCode);
        Assert.DoesNotContain(_factory.Host.Calls, c => !c.Call.StartsWith("GET", StringComparison.Ordinal));
        Assert.Empty(_factory.Audit.Events);

        await Data(await Post("/action", new { id, action = "timezone", value = "Europe/Paris" }));
        await Data(await Post("/action", new { id, action = "ntp", value = "pool.ntp.org, time.nist.gov" }));
        await Data(await Post("/action", new { id, action = "password-age", value = "-1", confirm = "VSA-LIVE" }));
        await Data(await Post("/action", new { id, action = "reboot", confirm = "vsa-live" }));
        var changes = _factory.Host.Calls.Where(c => !c.Call.StartsWith("GET", StringComparison.Ordinal)).Select(c => (c.Call, c.Body)).ToList();
        Assert.Equal(("PUT time/timezone", """{"timezone":"Europe/Paris"}"""), changes[0]);
        Assert.Equal("""{"servers":[{"type":"server","server":"pool.ntp.org","options":["iburst"]},{"type":"server","server":"time.nist.gov","options":[]}]}""", changes[1].Body);
        Assert.Equal(("PUT users/password/maxAge", """{"maxAgeDays":-1}"""), changes[2]);
        Assert.Equal("POST appliance/reboot", changes[3].Call);
        Assert.Equal(4, _factory.Audit.Events.Count);
    }

    [Fact]
    public async Task A_support_bundle_is_passed_on()
    {
        var id = await Added();
        using var response = await Post("/download", new { id, bundle = "b-1" });
        Assert.Equal(new byte[] { 1, 2, 3 }, await response.Content.ReadAsByteArrayAsync());
        Assert.Equal("support-bundle-vsa-live.tar.gz", response.Content.Headers.ContentDisposition!.FileName);
    }
}
