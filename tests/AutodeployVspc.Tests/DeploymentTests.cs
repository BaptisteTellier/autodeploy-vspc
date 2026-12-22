using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using AutodeployVspc.Service.Deployments;
using AutodeployVspc.Service.Engine;
using Microsoft.Extensions.DependencyInjection;

namespace AutodeployVspc.Tests;

/// <summary>A deployment engine that records the calls and answers what the test programs.</summary>
internal sealed class FakeEngine : IEngine, IEngineClient
{
    public EngineState State { get; set; } = EngineState.Running;
    public string? LastError => null;
    public List<(string Method, string Path, Dictionary<string, string> Form)> Calls { get; } = new();
    public Func<string, string, Dictionary<string, string>, EngineResponse>? Answer { get; set; }

    public Task<IEngineClient> ClientAsync(CancellationToken cancellationToken) =>
        State == EngineState.Running ? Task.FromResult<IEngineClient>(this) : throw new EngineUnavailableException("not running");

    public Task<EngineResponse> GetAsync(string path, CancellationToken cancellationToken) => Respond("GET", path, new());
    public Task<EngineResponse> DeleteAsync(string path, CancellationToken cancellationToken) => Respond("DELETE", path, new());
    public Task<EngineResponse> PostFormAsync(string path, IEnumerable<KeyValuePair<string, string>> form, CancellationToken cancellationToken) =>
        Respond("POST", path, form.GroupBy(f => f.Key).ToDictionary(g => g.Key, g => g.Last().Value));

    private Task<EngineResponse> Respond(string method, string path, Dictionary<string, string> form)
    {
        Calls.Add((method, path, form));
        return Task.FromResult(Answer?.Invoke(method, path, form) ?? new EngineResponse(HttpStatusCode.NotFound, "", null));
    }
}

internal sealed class FakeAttach : IVspcAttach
{
    public string? Problem { get; set; }
    public List<AttachRequest> Runs { get; } = new();
    public Task<string?> CheckAsync(CancellationToken cancellationToken) => Task.FromResult(Problem);
    public Task<AttachResult> RunAsync(AttachRequest request, CancellationToken cancellationToken)
    {
        Runs.Add(request);
        return Task.FromResult(new AttachResult(true, "attached"));
    }
}

[Collection(PluginHostCollection.Name)]
public class DeploymentTests : IDisposable
{
    private const string AdminPassword = "Aa1!Bb2@Cc3#Dd4$";

    private const string ServicePassword = "Ss7&Tt6*Uu5^Vv4%";

    private static string VsaConfig(bool externalManagers = true, bool adminMfa = true, bool serviceUser = false, string serviceRole = "\"User\", \"vbrRoles\": [\"Backup Administrator\"]") => $$"""
    {
      "ApplianceType": "VSA", "Hostname": "vsa-dep-01", "InstallMode": "install",
      "UseDHCP": false, "MacAddress": "00:50:56:AA:BB:01", "StaticIP": "10.0.0.5", "Subnet": "255.255.255.0",
      "Gateway": "10.0.0.1", "DNSServers": ["10.0.0.2"],
      "VeeamAdminPassword": "{{AdminPassword}}", "VeeamAdminIsMfaEnabled": {{(adminMfa ? "true" : "false")}}, "VeeamAdminMfaSecretKey": "JBSWY2DPEHPK2PXP",
      "VeeamSoPassword": "Zz9(Yy8)Xx7-Ww6+", "VeeamSoMfaSecretKey": "MFRGGZDFMZTWQ2LK", "VeeamSoRecoveryToken": "12345678-90ab-cdef-1234-567890abcdef",
      "ExternalManagersInstallationEnabled": {{(externalManagers ? "true" : "false")}},
      "Users": [{{(serviceUser ? $$"""{ "name": "svc-vspc", "password": "{{ServicePassword}}", "role": {{serviceRole}}, "isTempPassword": false }""" : "")}}]
    }
    """;

    private readonly PluginFactory _factory = new();
    private readonly HttpClient _client;

    public DeploymentTests() => _client = _factory.ClientFor(TestUsers.AdminUid);

    public void Dispose() => _factory.Dispose();

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    private async Task<JsonNode> Data(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        return JsonNode.Parse(body)!["data"]!;
    }

    private static async Task<string> Error(HttpResponseMessage response) =>
        (string)JsonNode.Parse(await response.Content.ReadAsStringAsync())!["errors"]![0]!["message"]!;

    private async Task<string> Build(string config, bool keepSecrets, string? tenant = FakeTenantDirectory.Contoso)
    {
        var body = $$"""{ "config": {{config}}, "tenants": [{{(tenant is null ? "" : $"\"{tenant}\"")}}], "keepSecrets": {{(keepSecrets ? "true" : "false")}} }""";
        return (string)(await Data(await _client.PostAsync("/api/v1/builds/create", Json(body))))["id"]!;
    }

    private static object StartBody(string buildId, bool wire = false, object? attach = null, Dictionary<string, string>? adminPasswords = null, Dictionary<string, string>? extra = null)
    {
        var fields = new Dictionary<string, string>
        {
            ["kind"] = "vsa", ["provider"] = "vsphere", ["vs_url"] = "https://vc.lab", ["vs_user"] = "svc", ["vs_password"] = "VcSecret!1",
            ["vs_datastore"] = "ds1", ["vs_network"] = "VM Network", ["vsa_base_iso"] = "VeeamSoftwareAppliance.iso",
        };
        if (wire) fields["wire"] = "on";
        foreach (var (k, v) in extra ?? new()) fields[k] = v;
        return new
        {
            tenantUid = FakeTenantDirectory.Contoso,
            fields,
            nodes = new[] { new { buildId, role = "VSA", cpus = 8, memory = 16384 } },
            adminPasswords,
            attach,
        };
    }

    private void EngineAcceptsStart(string id = "dep0001")
    {
        _factory.Engine.Answer = (method, path, form) => (method, path) switch
        {
            ("POST", "/deploy") => new EngineResponse(HttpStatusCode.SeeOther, "", "/deploy/" + id),
            ("GET", var p) when p == $"/deploy/{id}/view.json" => new EngineResponse(HttpStatusCode.OK, $$"""
                { "deployment": { "id": "{{id}}", "state": "{{_engineState}}", "finished_at": "2026-12-17T10:00:00Z",
                  "nodes": [ { "hostname": "vsa-dep-01", "role": "VSA", "step": "ready", "vm_id": "vm-42", "ip": "10.0.0.5" } ] },
                  "lines": ["a line"], "wire_stages": [], "has_hv": true, "seed": true }
                """, null),
            _ => new EngineResponse(HttpStatusCode.NotFound, "404 page not found", null),
        };
    }

    private string _engineState = "running";

    private string OutputDir(string buildId) => Path.Combine(_factory.StorageRoot, "engine", "output", buildId);

    [Fact]
    public async Task A_deployment_hands_the_build_to_the_engine_and_takes_it_back()
    {
        var buildId = await Build(VsaConfig(), keepSecrets: true);
        EngineAcceptsStart();

        var record = await Data(await _client.PostAsJsonAsync("/api/v1/deploy/start", StartBody(buildId, wire: true)));
        Assert.Equal("dep0001", (string?)record["id"]);
        Assert.Equal("Contoso", (string?)record["tenant"]!["name"]);
        Assert.Null(record["form"]!["vs_password"]); // secrets are not recorded

        // The engine got the form, with the build as node 0's output, and the build in its layout.
        var start = _factory.Engine.Calls.Single(c => c.Path == "/deploy");
        Assert.Equal(buildId, start.Form["node_0_output"]);
        Assert.Equal("VSA", start.Form["node_0_role"]);
        Assert.Equal("16384", start.Form["node_0_memory"]);
        Assert.Equal("1", start.Form["node_count"]);
        Assert.Equal("VcSecret!1", start.Form["vs_password"]);
        var jobConfig = JsonNode.Parse(File.ReadAllText(Path.Combine(OutputDir(buildId), "job-config.json")))!;
        Assert.Equal(AdminPassword, (string?)jobConfig["VeeamAdminPassword"]); // the wiring signs in with it
        Assert.Equal("vsa-dep-01_seed.iso", (string?)jobConfig["SeedISO"]);
        Assert.True(File.Exists(Path.Combine(OutputDir(buildId), "vsa-dep-01_seed.iso")));

        // The monitor follows the run; once it is over, the build leaves the engine's folder.
        var service = _factory.Services.GetRequiredService<DeploymentService>();
        await service.MonitorAsync(TimeSpan.FromDays(7), CancellationToken.None);
        Assert.True(Directory.Exists(OutputDir(buildId)));
        _engineState = "done";
        await service.MonitorAsync(TimeSpan.FromDays(7), CancellationToken.None);
        Assert.False(Directory.Exists(OutputDir(buildId)));

        var got = await Data(await _client.PostAsJsonAsync("/api/v1/deploy/get", new { id = "dep0001" }));
        Assert.Equal("done", (string?)got["record"]!["state"]);
        Assert.Equal("10.0.0.5", (string?)got["record"]!["nodes"]![0]!["ip"]);
        Assert.Equal("vm-42", (string?)got["record"]!["nodes"]![0]!["vmId"]);
        Assert.Equal("a line", (string?)got["engine"]!["lines"]![0]);

        var list = await Data(await _client.PostAsJsonAsync("/api/v1/deploy/list", new { tenantUid = FakeTenantDirectory.Contoso }));
        Assert.Single(list.AsArray());
        Assert.Empty((await Data(await _client.PostAsJsonAsync("/api/v1/deploy/list", new { tenantUid = FakeTenantDirectory.Fabrikam }))).AsArray());

        // The result card's password comes from the build's vault, and the reveal is refused until the run succeeded.
        var reveal = await Data(await _client.PostAsJsonAsync("/api/v1/deploy/reveal", new { id = "dep0001" }));
        Assert.Equal(AdminPassword, (string?)reveal["password"]);

        // No secret in the plugin's records.
        foreach (var file in Directory.GetFiles(Path.Combine(_factory.StorageRoot, "deployments"), "*.json"))
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain(AdminPassword, text);
            Assert.DoesNotContain("VcSecret!1", text);
        }
    }

    [Fact]
    public async Task Wiring_needs_the_vsa_password()
    {
        var buildId = await Build(VsaConfig(), keepSecrets: false);
        EngineAcceptsStart();
        var refused = await _client.PostAsJsonAsync("/api/v1/deploy/start", StartBody(buildId, wire: true));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("veeamadmin", await Error(refused));
        Assert.DoesNotContain(_factory.Engine.Calls, c => c.Path == "/deploy");

        // Typed for this run: given to the engine and sealed for a retry, never in clear in the records.
        await Data(await _client.PostAsJsonAsync("/api/v1/deploy/start",
            StartBody(buildId, wire: true, adminPasswords: new() { [buildId] = "Typed!Pass123456" })));
        var jobConfig = JsonNode.Parse(File.ReadAllText(Path.Combine(OutputDir(buildId), "job-config.json")))!;
        Assert.Equal("Typed!Pass123456", (string?)jobConfig["VeeamAdminPassword"]);
        Assert.True(File.Exists(Path.Combine(_factory.StorageRoot, "deployments", "dep0001.secrets.enc")));
        Assert.DoesNotContain("Typed!Pass123456", File.ReadAllText(Path.Combine(_factory.StorageRoot, "deployments", "dep0001.secrets.enc")));
    }

    [Fact]
    public async Task Unknown_fields_and_engine_refusals_are_reported()
    {
        var buildId = await Build(VsaConfig(), keepSecrets: true);
        var unknown = await _client.PostAsJsonAsync("/api/v1/deploy/start", StartBody(buildId, extra: new() { ["remote_ks"] = "on" }));
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Contains("remote_ks", await Error(unknown));

        _factory.Engine.Answer = (_, path, _) => path == "/deploy"
            ? new EngineResponse(HttpStatusCode.BadRequest, "vsphere: datastore ds1 not found\n", null)
            : new EngineResponse(HttpStatusCode.NotFound, "", null);
        var refused = await _client.PostAsJsonAsync("/api/v1/deploy/start", StartBody(buildId));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal("vsphere: datastore ds1 not found", await Error(refused));
        Assert.False(Directory.Exists(OutputDir(buildId))); // taken back at once

        _factory.Engine.State = EngineState.NotInstalled;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await _client.PostAsJsonAsync("/api/v1/deploy/start", StartBody(buildId))).StatusCode);
    }

    [Fact]
    public async Task Vspc_attachment_runs_after_a_successful_deployment()
    {
        var attach = new { enabled = true, gateway = "cc.provider.example", port = 6180, tenantUser = "contoso", tenantPassword = "CcSecret!1", vbrUser = "veeamadmin" };

        // Needs External managers in the VSA build, and an account without MFA.
        var noEm = await Build(VsaConfig(externalManagers: false, adminMfa: false), keepSecrets: true);
        var r1 = await _client.PostAsJsonAsync("/api/v1/deploy/start", StartBody(noEm, wire: true, attach: attach));
        Assert.Equal(HttpStatusCode.BadRequest, r1.StatusCode);
        Assert.Contains("External managers", await Error(r1));
        var mfa = await Build(VsaConfig(externalManagers: true, adminMfa: true), keepSecrets: true);
        var r2 = await _client.PostAsJsonAsync("/api/v1/deploy/start", StartBody(mfa, wire: true, attach: attach));
        Assert.Equal(HttpStatusCode.BadRequest, r2.StatusCode);
        Assert.Contains("MFA", await Error(r2));
        var noWire = await _client.PostAsJsonAsync("/api/v1/deploy/start", StartBody(mfa, wire: false, attach: attach));
        Assert.Contains("wiring", await Error(noWire));

        var ok = await Build(VsaConfig(externalManagers: true, adminMfa: false), keepSecrets: true);
        EngineAcceptsStart();
        await Data(await _client.PostAsJsonAsync("/api/v1/deploy/start", StartBody(ok, wire: true, attach: attach)));
        var service = _factory.Services.GetRequiredService<DeploymentService>();
        _engineState = "done";
        await service.MonitorAsync(TimeSpan.FromDays(7), CancellationToken.None);

        var run = Assert.Single(_factory.Attach.Runs);
        Assert.Equal("10.0.0.5", run.Server);
        Assert.Equal(AdminPassword, run.VbrPassword);
        Assert.Equal("CcSecret!1", run.TenantPassword);
        Assert.Equal("cc.provider.example", run.Gateway);
        var record = await Data(await _client.PostAsJsonAsync("/api/v1/deploy/get", new { id = "dep0001" }));
        Assert.Equal("done", (string?)record["record"]!["attach"]!["state"]);
        Assert.DoesNotContain("CcSecret!1", File.ReadAllText(Path.Combine(_factory.StorageRoot, "deployments", "dep0001.json")));
    }

    [Fact]
    public async Task The_attachment_account_of_the_build_attaches_by_default()
    {
        var withService = await Build(VsaConfig(externalManagers: true, adminMfa: true, serviceUser: true), keepSecrets: true);
        var without = await Build(VsaConfig(externalManagers: true, adminMfa: true), keepSecrets: true);
        var builds = (await Data(await _client.PostAsync("/api/v1/deploy/builds", Json("{}")))).AsArray();
        Assert.Equal("svc-vspc", (string?)builds.Single(b => (string?)b!["id"] == withService)!["attachUser"]);
        Assert.Null((string?)builds.Single(b => (string?)b!["id"] == without)!["attachUser"]);

        // No account given: the build's attachment account, not veeamadmin (MFA), signs in.
        var attach = new { enabled = true, gateway = "cc.provider.example", port = 6180, tenantUser = "contoso", tenantPassword = "CcSecret!1", vbrUser = "" };
        var refused = await _client.PostAsJsonAsync("/api/v1/deploy/start", StartBody(without, wire: true, attach: attach));
        Assert.Contains("VSPC attachment account", await Error(refused));

        // A build of 2.0.4 to 3.1.0: its svc-vspc is a Service Account, which PowerShell refuses.
        var old = await Build(VsaConfig(externalManagers: true, adminMfa: true, serviceUser: true, serviceRole: "\"Service Account\""), keepSecrets: true);
        var meta = Path.Combine(_factory.StorageRoot, "builds", old, "meta.json");
        var written = JsonNode.Parse(File.ReadAllText(meta))!;
        written["attachUser"] = "svc-vspc"; // as those versions recorded it
        File.WriteAllText(meta, written.ToJsonString());
        builds = (await Data(await _client.PostAsync("/api/v1/deploy/builds", Json("{}")))).AsArray();
        Assert.Null((string?)builds.Single(b => (string?)b!["id"] == old)!["attachUser"]);
        var typed = new { enabled = true, gateway = "cc.provider.example", port = 6180, tenantUser = "contoso", tenantPassword = "CcSecret!1", vbrUser = "svc-vspc" };
        Assert.Contains("Service Account role", await Error(await _client.PostAsJsonAsync("/api/v1/deploy/start", StartBody(old, wire: true, attach: typed))));

        EngineAcceptsStart();
        await Data(await _client.PostAsJsonAsync("/api/v1/deploy/start", StartBody(withService, wire: true, attach: attach)));
        _engineState = "done";
        var service = _factory.Services.GetRequiredService<DeploymentService>();

        await service.MonitorAsync(TimeSpan.FromDays(7), CancellationToken.None);

        var run = Assert.Single(_factory.Attach.Runs);
        Assert.Equal("svc-vspc", run.VbrUser);
        Assert.Equal(ServicePassword, run.VbrPassword);
    }

    [Fact]
    public async Task An_older_build_attaches_with_another_account_that_PowerShell_accepts()
    {
        // svc-vspc is a Service Account (2.0.4 to 3.1.0); the administrator also added a Backup Administrator.
        var config = VsaConfig(externalManagers: true, adminMfa: true, serviceUser: true).Replace("\"Users\": [",
            "\"Users\": [{ \"name\": \"ops\", \"password\": \"Qq1!Ww2@Ee3#Rr4$\", \"role\": \"User\", \"vbrRoles\": [\"Backup Administrator\"], \"isTempPassword\": false },");
        var id = await Build(config, keepSecrets: true);
        EngineAcceptsStart();
        await Data(await _client.PostAsJsonAsync("/api/v1/deploy/start", StartBody(id, wire: true,
            attach: new { enabled = true, gateway = "cc.provider.example", port = 6180, tenantUser = "contoso", tenantPassword = "CcSecret!1", vbrUser = "" })));
        var file = Path.Combine(_factory.StorageRoot, "builds", id, "config.json");
        var stored = JsonNode.Parse(File.ReadAllText(file))!;
        var service = stored["Users"]!.AsArray().Single(u => (string?)u!["name"] == "svc-vspc")!.AsObject();
        service["role"] = "Service Account";
        service.Remove("vbrRoles");
        File.WriteAllText(file, stored.ToJsonString());

        _engineState = "done";
        await _factory.Services.GetRequiredService<DeploymentService>().MonitorAsync(TimeSpan.FromDays(7), CancellationToken.None);
        var run = Assert.Single(_factory.Attach.Runs);
        Assert.Equal(("ops", "Qq1!Ww2@Ee3#Rr4$"), (run.VbrUser, run.VbrPassword));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_proxy_is_added_to_a_backup_server_through_VSPC_or_to_a_deployed_VSA(bool throughVspc)
    {
        IReadOnlyList<KeyValuePair<string, string>>? sent = null;
        var number = 0;
        _factory.Engine.Answer = (method, path, form) =>
        {
            if (method == "POST" && (path == "/deploy" || path.EndsWith("/rewire", StringComparison.Ordinal))) sent = form!.ToList();
            return method == "POST" && path == "/deploy" ? new EngineResponse(HttpStatusCode.SeeOther, "", $"/deploy/dep000{++number}")
                : method == "POST" ? new EngineResponse(HttpStatusCode.SeeOther, "", path)
                : new EngineResponse(HttpStatusCode.OK, """{"deployment":{"state":"done","nodes":[{"index":0,"step":"ready","ip":"10.0.0.5","vm_id":"1"}]},"lines":[]}""", null);
        };
        string Sent(string name) => sent!.Single(f => f.Key == name).Value;
        var service = _factory.Services.GetRequiredService<DeploymentService>();
        if (!throughVspc)
        {
            var vsa = await Build(VsaConfig(), keepSecrets: true);
            await Data(await _client.PostAsJsonAsync("/api/v1/deploy/start", StartBody(vsa, wire: true)));
            await service.MonitorAsync(TimeSpan.FromDays(7), CancellationToken.None);
        }
        var targets = await Data(await _client.PostAsJsonAsync("/api/v1/deploy/targets/list", new { }));
        Assert.Equal("Contoso", (string?)targets["servers"]![0]!["tenant"]);
        Assert.Equal(throughVspc ? 0 : 1, targets["deployed"]!.AsArray().Count);

        var via = await Build("""
            { "ApplianceType": "VIA", "Hostname": "via01", "InstallMode": "install", "UseDHCP": true,
              "VeeamAdminPassword": "Aa1!Bb2@Cc3#Dd4$", "VeeamAdminIsMfaEnabled": false, "VeeamSoIsEnabled": false, "Users": [] }
            """, keepSecrets: true);
        var fields = new Dictionary<string, string> { ["provider"] = "vsphere", ["kind"] = "proxy", ["wire"] = "on" };
        if (throughVspc) fields["target_vspc_agent"] = FakeVbrProxy.Agent.ToString();
        else fields["target_deployment"] = "dep0001";
        var started = await Data(await _client.PostAsJsonAsync("/api/v1/deploy/start",
            new { tenantUid = FakeTenantDirectory.Contoso, fields, nodes = new[] { new { buildId = via, role = "VIA-Proxy" } } }));

        if (!throughVspc)
        {
            Assert.Equal(("10.0.0.5", "veeamadmin", AdminPassword), (Sent("target_address"), Sent("target_user"), Sent("target_password")));
            Assert.DoesNotContain(sent!, f => f.Key is "target_indirect" or "target_deployment");
            return;
        }
        Assert.Equal(("127.0.0.1", "on", "vbr-tenant"), (Sent("target_address"), Sent("target_indirect"), Sent("target_name")));
        Assert.DoesNotContain(sent!, f => f.Key == "target_vspc_agent");
        Assert.DoesNotContain(Sent("target_password"), File.ReadAllText(Path.Combine(_factory.StorageRoot, "deployments", "dep0001.json")));

        // What the engine does with it: sign in, call, and VSPC gets the call. Nothing works without the password.
        using var engine = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true })
        {
            BaseAddress = new Uri($"https://127.0.0.1:{Sent("target_port")}"),
        };
        FormUrlEncodedContent Login(string password) => new(new Dictionary<string, string> { ["grant_type"] = "Password", ["username"] = Sent("target_user"), ["password"] = password });
        Assert.Equal(HttpStatusCode.Unauthorized, (await engine.PostAsync("/api/oauth2/token", Login("wrong"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await engine.GetAsync("/api/v1/serverInfo")).StatusCode);
        Assert.Empty(_factory.Vbr.Calls);
        var token = (string?)JsonNode.Parse(await (await engine.PostAsync("/api/oauth2/token", Login(Sent("target_password")))).Content.ReadAsStringAsync())!["access_token"];
        engine.DefaultRequestHeaders.Authorization = new("Bearer", token);
        engine.DefaultRequestHeaders.Add("x-api-version", "1.3-rev2");
        var answer = await engine.PostAsync("/api/v1/connectionCertificate?x=1", Json("""{"serverName":"10.9.9.9"}"""));
        Assert.Equal("vbr-tenant", (string?)JsonNode.Parse(await answer.Content.ReadAsStringAsync())!["name"]);
        Assert.Equal($"""{FakeVbrProxy.Agent} POST /api/v1/connectionCertificate?x=1 1.3-rev2 {"{"}"serverName":"10.9.9.9"{"}"}""", Assert.Single(_factory.Vbr.Calls));
        Assert.Equal(HttpStatusCode.NotFound, (await engine.GetAsync("/other")).StatusCode);

        // A re-wire hands the engine the same way in.
        await service.MonitorAsync(TimeSpan.FromDays(7), CancellationToken.None);
        sent = null;
        await Data(await _client.PostAsJsonAsync("/api/v1/deploy/rewire", new { id = "dep0001" }));
        Assert.Equal("127.0.0.1", Sent("target_address"));
        Assert.NotEmpty(Sent("target_password"));
    }

    [Fact]
    public async Task A_deployed_node_is_managed_with_the_key_of_its_build()
    {
        var key = "vhmk_" + new string('A', 64);
        // As seed-form.ts writes it.
        var stored = JsonNode.Parse(VsaConfig(adminMfa: true))!;
        stored["Users"] = new JsonArray(new JsonObject
        {
            ["name"] = "autodeploy-api", ["password"] = "Qq1!Ww2@Ee3#Rr4$", ["role"] = "Host Administrator", ["isTempPassword"] = false, ["isMfaEnabled"] = false,
            ["apiKeys"] = new JsonArray(new JsonObject
            {
                ["value"] = key, ["name"] = "autodeploy-web", ["description"] = "d", ["scopes"] = new JsonArray("monitoring", "power"), ["validForDays"] = 365,
            }),
        });
        var config = stored.ToJsonString();
        var id = await Build(config, keepSecrets: true);
        EngineAcceptsStart();
        await Data(await _client.PostAsJsonAsync("/api/v1/deploy/start", StartBody(id, wire: false)));
        Assert.Empty((await Data(await _client.PostAsJsonAsync("/api/v1/appliances/list", new { }))).AsArray());
        _engineState = "done";
        await _factory.Services.GetRequiredService<DeploymentService>().MonitorAsync(TimeSpan.FromDays(7), CancellationToken.None);

        var appliance = Assert.Single((await Data(await _client.PostAsJsonAsync("/api/v1/appliances/list", new { }))).AsArray())!;
        Assert.Equal(("vsa-dep-01", "build", "Contoso"), ((string?)appliance["name"], (string?)appliance["key"], (string?)appliance["tenant"]!["name"]));
        await Data(await _client.PostAsJsonAsync("/api/v1/appliances/summary", new { id = (string?)appliance["id"] }));
        Assert.All(_factory.Host.Calls, c => Assert.Equal(key, c.Key));
        Assert.Equal(HttpStatusCode.Conflict, (await _client.PostAsJsonAsync("/api/v1/appliances/remove", new { id = (string?)appliance["id"] })).StatusCode);
    }

    [Fact]
    public async Task Builds_say_whether_external_managers_are_enabled()
    {
        var on = await Build(VsaConfig(externalManagers: true), keepSecrets: false);
        var off = await Build(VsaConfig(externalManagers: false), keepSecrets: false);
        var builds = (await Data(await _client.PostAsync("/api/v1/deploy/builds", Json("{}")))).AsArray();
        Assert.True((bool)builds.Single(b => (string?)b!["id"] == on)!["externalManagers"]!);
        Assert.False((bool)builds.Single(b => (string?)b!["id"] == off)!["externalManagers"]!);
    }

    [Fact]
    public async Task A_saved_connection_keeps_the_place_of_its_ISOs()
    {
        IReadOnlyList<KeyValuePair<string, string>>? sent = null;
        _factory.Engine.Answer = (method, path, form) =>
        {
            if (method == "POST" && path == "/connections") sent = form!.ToList();
            return new EngineResponse(HttpStatusCode.OK, method == "GET"
                ? """[{"name":"lab","kind":"hypervisor","provider":"hyperv","fields":{"hv_host":"10.0.0.3"}}]""" : """{"ok":true}""", null);
        };
        async Task<string?> IsoPath() => (string?)(await Data(await _client.PostAsJsonAsync("/api/v1/deploy/connections/list", new { })))[0]!["fields"]!["hv_iso_path"];

        await Data(await _client.PostAsJsonAsync("/api/v1/deploy/connections/save",
            new { name = "lab", provider = "hyperv", fields = new { hv_host = "10.0.0.3", hv_iso_path = @"D:\ISO" }, savePassword = false }));
        Assert.DoesNotContain(sent!, f => f.Key == "hv_iso_path"); // the engine only records how to sign in
        Assert.Equal(@"D:\ISO", await IsoPath());
        await Data(await _client.PostAsJsonAsync("/api/v1/deploy/connections/iso-path", new { id = "lab", path = @"\\nas\iso" }));
        Assert.Equal(@"\\nas\iso", await IsoPath());
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsJsonAsync("/api/v1/deploy/connections/iso-path", new { id = "other", path = "x" })).StatusCode);
        await Data(await _client.PostAsJsonAsync("/api/v1/deploy/connections/delete", new { id = "lab" }));
        Assert.Null(await IsoPath());
    }

    [Fact]
    public async Task Deployments_are_for_portal_administrators_and_can_be_removed_from_the_history()
    {
        var company = _factory.ClientFor(TestUsers.CompanyUid);
        Assert.Equal(HttpStatusCode.Forbidden, (await company.PostAsJsonAsync("/api/v1/deploy/list", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await company.PostAsJsonAsync("/api/v1/deploy/start", new { })).StatusCode);

        var buildId = await Build(VsaConfig(), keepSecrets: true);
        EngineAcceptsStart();
        await Data(await _client.PostAsJsonAsync("/api/v1/deploy/start", StartBody(buildId)));
        Assert.Equal(HttpStatusCode.Conflict, (await _client.PostAsJsonAsync("/api/v1/deploy/delete", new { id = "dep0001" })).StatusCode);

        _engineState = "failed";
        var previous = _factory.Engine.Answer!;
        _factory.Engine.Answer = (m, p, f) => m == "DELETE" ? new EngineResponse(HttpStatusCode.SeeOther, "", "/deployments") : previous(m, p, f);
        await _factory.Services.GetRequiredService<DeploymentService>().MonitorAsync(TimeSpan.FromDays(7), CancellationToken.None);
        await Data(await _client.PostAsJsonAsync("/api/v1/deploy/delete", new { id = "dep0001" }));
        Assert.Empty((await Data(await _client.PostAsJsonAsync("/api/v1/deploy/list", new { }))).AsArray());
        Assert.False(File.Exists(Path.Combine(_factory.StorageRoot, "deployments", "dep0001.secrets.enc")));
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsJsonAsync("/api/v1/deploy/get", new { id = "dep0001" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsJsonAsync("/api/v1/deploy/get", new { id = "../x" })).StatusCode);
    }

    [Fact]
    public async Task Hypervisor_calls_forward_only_hypervisor_fields()
    {
        _factory.Engine.Answer = (_, path, _) => path == "/deploy/hypervisor/discover"
            ? new EngineResponse(HttpStatusCode.OK, """{"ok":true,"message":"","resources":{"datastores":[{"value":"ds1"}]}}""", null)
            : new EngineResponse(HttpStatusCode.NotFound, "", null);
        var found = await Data(await _client.PostAsJsonAsync("/api/v1/deploy/discover",
            new { fields = new Dictionary<string, string> { ["provider"] = "vsphere", ["vs_url"] = "https://vc", ["vs_user"] = "u", ["vs_password"] = "p" } }));
        Assert.Equal("ds1", (string?)found["resources"]!["datastores"]![0]!["value"]);

        var wrong = await _client.PostAsJsonAsync("/api/v1/deploy/discover",
            new { fields = new Dictionary<string, string> { ["provider"] = "vsphere", ["wire"] = "on" } });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync("/api/v1/deploy/connections/delete", new { id = "../../x" })).StatusCode);
    }
}
