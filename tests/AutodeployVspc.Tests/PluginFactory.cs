using AutodeployVspc.Service.Hosting;
using AutodeployVspc.Service.Appliances;
using AutodeployVspc.Service.Deployments;
using AutodeployVspc.Service.Engine;
using AutodeployVspc.Service.Security;
using AutodeployVspc.Service.Vspc;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Veeam.VSPC.Plugin.SDK.Audit;
using Veeam.VSPC.Plugin.SDK.Auth;
using Veeam.VSPC.Plugin.SDK.Scoping;
using Veeam.VSPC.Plugin.SDK.Testing;

namespace AutodeployVspc.Tests;

/// <summary>Hosts run one after another: the SDK's data root is a process-wide environment variable.</summary>
[CollectionDefinition(PluginHostCollection.Name, DisableParallelization = true)]
public sealed class PluginHostCollectionDefinition;

internal static class TestUsers
{
    public static readonly string AdminUid = PluginTestUsers.ProviderAdmin.ToString();
    public static readonly string ResellerUid = PluginTestUsers.ResellerAdmin.ToString();
    public static readonly string CompanyUid = PluginTestUsers.CompanyAdmin.ToString();
    public const string OperatorUid = "44444444-4444-4444-4444-444444444444";
}

/// <summary>The SDK's three users, and a Portal Operator: admitted by the SDK's own policy, not by this plugin's.</summary>
internal sealed class TestUserDirectory : IVspcUserDirectory
{
    private readonly FakeVspcUserDirectory _users = new();

    public async Task<VspcUserInfo?> GetUserAsync(Guid userUid, CancellationToken cancellationToken = default) =>
        userUid.ToString() == TestUsers.OperatorUid
            ? (await _users.GetUserAsync(PluginTestUsers.ProviderAdmin, cancellationToken))! with { Uid = userUid, Role = VspcUserRole.Operator }
            : await _users.GetUserAsync(userUid, cancellationToken);

    public void Invalidate(Guid userUid) { }
}

/// <summary>Two VSPC tenants; <see cref="Down"/> simulates an unreachable VSPC.</summary>
internal sealed class FakeTenantDirectory : ITenantDirectory
{
    public const string Contoso = "aaaaaaaa-0000-0000-0000-000000000001";
    public const string Fabrikam = "aaaaaaaa-0000-0000-0000-000000000002";
    public bool Down { get; set; }

    public Task<IReadOnlyList<Tenant>> ListAsync(CancellationToken cancellationToken) => Down
        ? throw new Grpc.Core.RpcException(new Grpc.Core.Status(Grpc.Core.StatusCode.Unavailable, "down"))
        : Task.FromResult<IReadOnlyList<Tenant>>(new[] { new Tenant(Contoso, "Contoso"), new Tenant(Fabrikam, "Fabrikam") });
}

/// <summary>Backup servers that VSPC manages, and what they are asked through it.</summary>
internal sealed class FakeVbrProxy : IVbrProxy
{
    public static readonly Guid Agent = Guid.Parse("69ca6904-25fd-40e8-86a6-aa16a8bf7723");
    public List<string> Calls { get; } = new();
    public Func<HttpResponseMessage> Answer { get; set; } = () => new(System.Net.HttpStatusCode.OK) { Content = new StringContent("""{"name":"vbr-tenant","buildVersion":"13.2.0.193"}""", System.Text.Encoding.UTF8, "application/json") };

    public Task<IReadOnlyList<ManagedBackupServer>> ListAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ManagedBackupServer>>(new[] { new ManagedBackupServer(Agent, "vbr-tenant", "13.2", Guid.Parse(FakeTenantDirectory.Contoso)) });

    public async Task<HttpResponseMessage> SendAsync(Guid agentUid, HttpMethod method, string pathAndQuery, HttpContent? content, string? apiVersion, CancellationToken cancellationToken)
    {
        Calls.Add($"{agentUid} {method} {pathAndQuery} {apiVersion} {(content is null ? "" : await content.ReadAsStringAsync(cancellationToken))}".TrimEnd());
        return Answer();
    }
}

/// <summary>The Host Management API of an appliance: answers by path, and the calls it got.</summary>
internal sealed class FakeHost : IHostClient
{
    public Dictionary<string, string> Answers { get; } = new() { ["appliance"] = """{"hostName":"vsa-live","productName":"Veeam Backup & Replication","productVersion":"13.2"}""", ["keys/self"] = "{}" };
    /// <summary>The appliance cuts the connection on a change, as a reboot can.</summary>
    public bool NoAnswer { get; set; }
    public List<(string Address, string Key, string Call, string Body)> Calls { get; } = new();

    public Task<System.Text.Json.Nodes.JsonNode?> CallAsync(string address, string key, HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        lock (Calls) Calls.Add((address, key, $"{method} {path}", body is null ? "" : System.Text.Json.JsonSerializer.Serialize(body)));
        if (method != HttpMethod.Get && NoAnswer) throw new HostException(0, "no answer");
        if (method != HttpMethod.Get) return Task.FromResult<System.Text.Json.Nodes.JsonNode?>(null);
        return Answers.TryGetValue(path, out var json) ? Task.FromResult(System.Text.Json.Nodes.JsonNode.Parse(json)) : throw new HostException(403, "The key does not have the scope this needs.");
    }

    public Task<HttpResponseMessage> OpenAsync(string address, string key, string path, CancellationToken cancellationToken)
    {
        var content = new ByteArrayContent(new byte[] { 1, 2, 3 });
        content.Headers.ContentType = new("application/gzip");
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = content });
    }
}

internal sealed class FakeReleases : IReleases
{
    public Version Latest { get; set; } = new(1, 0, 0);
    public Task<Version> LatestAsync(CancellationToken cancellationToken) => Task.FromResult(Latest);
}

internal sealed class FakeAudit : IVspcAuditLog
{
    public List<VspcAuditEvent> Events { get; } = new();

    public Task RecordAsync(VspcAuditEvent auditEvent, CancellationToken cancellationToken = default)
    {
        Events.Add(auditEvent);
        return Task.CompletedTask;
    }

    public Task RecordAsync(IReadOnlyCollection<VspcAuditEvent> auditEvents, CancellationToken cancellationToken = default)
    {
        Events.AddRange(auditEvents);
        return Task.CompletedTask;
    }
}

/// <summary>
/// The real host with the fakes above. <see cref="Unsigned"/> (the default) lets the tests send X-User-Uid
/// as VSPC does; without it, the host treats them as the unsigned local process they are.
/// </summary>
internal sealed class PluginFactory : PluginHostFixtureBase<Program>
{
    public PluginFactory()
        : base("28023b32-d86c-4d8a-87bf-674070b7fa30", "Autodeploy for VSPC", "Autodeploy.Vspc.SeedIso",
            "AutodeployVspc.Service.exe", "autodeploy-vspc-tests")
    {
    }

    public bool Unsigned { get; init; } = true;
    public int MaxBuilds { get; init; } = 50;
    /// <summary>The attachment is set aside in the product; its tests turn it on.</summary>
    public bool AttachEnabled { get; init; } = true;
    /// <summary>The 2.x data folder: a folder that does not exist unless a test fills it.</summary>
    public string LegacyRoot { get; init; } = Path.Combine(Path.GetTempPath(), "autodeploy-vspc-no-legacy-data");
    public string StorageRoot => Path.Combine(DataRoot, "data");
    public FakeTenantDirectory Tenants { get; } = new();
    public FakeEngine Engine { get; } = new();
    public FakeAttach Attach { get; } = new();
    public FakeVbrProxy Vbr { get; } = new();
    public FakeHost Host { get; } = new();
    public FakeAudit Audit { get; } = new();
    public FakeReleases Releases { get; } = new();

    protected override bool TrustUnsignedCallers => Unsigned;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("Storage:LegacyRoot", LegacyRoot);
        builder.UseSetting("Storage:MaxBuilds", MaxBuilds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.UseSetting("Engine:Enabled", "false");
        builder.UseSetting("Attach:Enabled", AttachEnabled ? "true" : "false");
        builder.UseSetting("Deployments:MonitorSeconds", "3600"); // tests run the monitor themselves
        builder.UseSetting("Deployments:OutputGraceSeconds", "0");
    }

    protected override void ConfigureTestServices(IServiceCollection services)
    {
        services.RemoveAll<IVspcUserDirectory>();
        services.AddSingleton<IVspcUserDirectory, TestUserDirectory>();
        services.RemoveAll<IPluginOwnerDirectory>();
        services.AddSingleton<IPluginOwnerDirectory, FakeOwnerDirectory>();
        services.RemoveAll<IVspcAuditLog>();
        services.AddSingleton<IVspcAuditLog>(Audit);
        services.AddSingleton<ITenantDirectory>(Tenants);
        services.AddSingleton<IEngine>(Engine);
        services.AddSingleton<IVspcAttach>(Attach);
        services.AddSingleton<IVbrProxy>(Vbr);
        services.AddSingleton<IHostClient>(Host);
        services.AddSingleton<IReleases>(Releases);
        // No VSPC plugin registry in tests: unregistering at shutdown would wait four seconds for it.
        services.Remove(services.First(d => d.ServiceType == typeof(IHostedService)
            && d.ImplementationFactory?.Method.DeclaringType?.FullName?.Contains("VspcPluginHostBuilderExtensions") == true));
    }

    public HttpClient ClientFor(string? uid)
    {
        var client = CreateClient();
        if (uid is not null) client.DefaultRequestHeaders.Add("X-User-Uid", uid);
        return client;
    }
}
