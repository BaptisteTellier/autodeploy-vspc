using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AutodeployVspc.Service;
using AutodeployVspc.Service.Appliances;
using AutodeployVspc.Service.Security;
using AutodeployVspc.Service.Vspc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Veeam.VSPC.Plugin.SDK.Data.Migration;
using Veeam.VSPC.Plugin.SDK.Rest;
using Veeam.VSPC.Plugin.SDK.ServiceDiscovery;
using Veeam.VSPC.Plugin.SDK.Vspc;

namespace AutodeployVspc.Tests;

public class Stub : DispatchProxy
{
    private Func<MethodInfo, object?> _answer = _ => null;
    protected override object? Invoke(MethodInfo? method, object?[]? args) => _answer(method!);
    public static T Make<T>(Func<MethodInfo, object?> answer) where T : class
    {
        var stub = Create<T, Stub>();
        ((Stub)(object)stub)._answer = answer;
        return stub;
    }
}

/// <summary>The findings of the security audit of December 2026.</summary>
[Collection(PluginHostCollection.Name)]
public class AuditFixesTests
{
    private sealed class Capture : HttpMessageHandler
    {
        public List<string> Seen { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
        }
    }

    private static VbrProxy Proxy(Capture capture) => new(
        Stub.Make<IVspcInfrastructure>(_ => null),
        Stub.Make<IVspcServiceLocator>(_ => Task.FromResult("https://vspc.test:1280/api/v3")),
        Stub.Make<IVspcApiKeyProvider>(m => m.ReturnType == typeof(Task<string>) ? Task.FromResult("KEY") : m.ReturnType == typeof(ValueTask<string>) ? new ValueTask<string>("KEY") : null),
        capture);

    [Theory]
    [InlineData("/api/v1/sessions/0f8fad5b-d9cb-469f-a165-70867728950e?limit=1", true)]
    [InlineData("/api/v1/sessions/%5C..%5C..%5C..%5C..%5C..%5C..%5Corganizations%3Fx=", false)]
    [InlineData("/api/v1/sessions/%252e%252e", false)]
    [InlineData("/api/v1/sessions/..%2F..%2F..", false)]
    [InlineData("/api/v1/sessions/../../../organizations", false)]
    public async Task Relay_stays_on_the_backup_server(string path, bool passes)
    {
        var capture = new Capture();
        await using var relay = new VbrRelay(Proxy(capture), NullLogger<VbrRelay>.Instance);
        var agent = Guid.NewGuid();
        var target = await relay.TargetAsync(agent, default);
        async Task<string> Raw(string request)
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, target.Port);
            await using var ssl = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
            await ssl.AuthenticateAsClientAsync("127.0.0.1");
            await ssl.WriteAsync(Encoding.ASCII.GetBytes(request));
            using var reader = new StreamReader(ssl);
            return await reader.ReadToEndAsync();
        }
        var form = $"username={target.User}&password={target.Password}";
        var login = await Raw($"POST /api/oauth2/token HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\nContent-Type: application/x-www-form-urlencoded\r\nContent-Length: {form.Length}\r\n\r\n{form}");
        var token = Regex.Match(login, "\"access_token\":\"([^\"]+)\"").Groups[1].Value;
        await Raw($"GET {path} HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\nAuthorization: Bearer {token}\r\n\r\n");

        if (passes) Assert.Equal($"https://vspc.test:1280/api/v3/proxy/{agent}/vbr{path}", Assert.Single(capture.Seen));
        else Assert.Empty(capture.Seen);
    }

    [Theory]
    [InlineData(@"/api/v1/a\..\..\..\..\organizations")]
    [InlineData("/api/v1/../../../../organizations")]
    public async Task Proxy_refuses_an_address_outside_the_backup_server(string path)
    {
        var capture = new Capture();
        using var proxy = Proxy(capture);
        await Assert.ThrowsAsync<InvalidOperationException>(() => proxy.SendAsync(Guid.NewGuid(), HttpMethod.Get, path, null, null, default));
        Assert.Empty(capture.Seen);
    }

    [Fact]
    public async Task A_2x_folder_that_appears_after_the_first_start_is_not_imported()
    {
        var legacy = Path.Combine(Path.GetTempPath(), "autodeploy-planted-" + Guid.NewGuid().ToString("N"));
        using var factory = new PluginFactory { LegacyRoot = legacy };
        factory.ClientFor(TestUsers.AdminUid);
        var importer = factory.Services.GetRequiredService<IPluginLegacyDataImporter>();
        Assert.False(await importer.IsPendingAsync(default));
        Directory.CreateDirectory(legacy);
        try
        {
            File.WriteAllText(Path.Combine(legacy, "store.key"), "planted");
            Assert.False(await importer.IsPendingAsync(default));

            // Without the marker (a 3.x installed before 3.4.1), the key of the store says that it is in use.
            var paths = factory.Services.GetRequiredService<PluginPaths>();
            File.Delete(paths.ImportMarker);
            Directory.CreateDirectory(paths.Root);
            File.WriteAllText(paths.KeyFile, "own");
            Assert.False(await importer.IsPendingAsync(default));
            Assert.Equal("own", File.ReadAllText(paths.KeyFile));
        }
        finally
        {
            Directory.Delete(legacy, recursive: true);
        }
    }

    [Fact]
    public void A_folder_the_service_cannot_list_is_repaired()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("autodeploy-acl-").FullName;
        var engine = Path.Combine(root, "engine");
        var output = Path.Combine(engine, "output");
        Directory.CreateDirectory(output);
        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        var open = new DirectorySecurity();
        open.SetAccessRuleProtection(true, false);
        open.AddAccessRule(new(users, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(output).SetAccessControl(open);
        var hidden = new DirectorySecurity();
        hidden.SetAccessRuleProtection(true, false);
        hidden.AddAccessRule(new(WindowsIdentity.GetCurrent().User!, FileSystemRights.ReadPermissions | FileSystemRights.ReadAttributes | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership | FileSystemRights.Synchronize, AccessControlType.Allow));
        new DirectoryInfo(engine).SetAccessControl(hidden);

        Assert.True(FolderAccess.Restrict(root, NullLogger.Instance));

        var rules = new DirectoryInfo(output).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>();
        Assert.DoesNotContain(rules, r => r.IdentityReference.Equals(users));
        Directory.Delete(root, recursive: true);
    }

    private sealed class Answer(HttpStatusCode status, int size) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new NoLength(Encoding.ASCII.GetBytes("\"" + new string('a', size) + "\"")) });
    }

    private sealed class NoLength(byte[] bytes) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(bytes, 0, bytes.Length);
        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new MemoryStream(bytes));
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
    }

    [Fact]
    public async Task An_answer_without_a_length_is_limited_too()
    {
        using var small = new HostClient(new Answer(HttpStatusCode.OK, 1000));
        Assert.Equal(1000, ((string)(await small.CallAsync("10.0.0.1", "k", HttpMethod.Get, "appliance", null, default))!).Length);
        using var big = new HostClient(new Answer(HttpStatusCode.OK, 2 << 20));
        Assert.Contains("too large", (await Assert.ThrowsAsync<HostException>(() => big.CallAsync("10.0.0.1", "k", HttpMethod.Get, "appliance", null, default))).Message);
        using var error = new HostClient(new Answer(HttpStatusCode.Forbidden, 2 << 20));
        Assert.Equal(403, (await Assert.ThrowsAsync<HostException>(() => error.CallAsync("10.0.0.1", "k", HttpMethod.Get, "appliance", null, default))).Status);
    }

    [Fact]
    public async Task A_reboot_that_cuts_the_connection_is_in_the_audit_log()
    {
        using var factory = new PluginFactory();
        var client = factory.ClientFor(TestUsers.AdminUid);
        StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");
        var added = await client.PostAsync("/api/v1/appliances/add", Json("""{"address":"10.0.0.9","key":"vhmk_x"}"""));
        var id = (string)JsonNode.Parse(await added.Content.ReadAsStringAsync())!["data"]!["id"]!;
        factory.Host.NoAnswer = true;
        var reboot = await client.PostAsync("/api/v1/appliances/action", Json($$"""{"id":"{{id}}","action":"reboot","confirm":"vsa-live"}"""));
        Assert.Equal(HttpStatusCode.BadGateway, reboot.StatusCode);
        Assert.Contains(factory.Audit.Events, e => e.Code == "appliance.reboot" && e.Message.Contains("did not confirm"));
    }

    [Fact]
    public async Task The_attachment_stays_off_when_it_is_turned_off()
    {
        using var factory = new PluginFactory { AttachEnabled = false };
        var answer = await factory.ClientFor(TestUsers.AdminUid).PostAsync("/api/v1/deploy/attach/retry", new StringContent("""{"id":"x"}""", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
        Assert.Contains("turned off", await answer.Content.ReadAsStringAsync());
    }
}
