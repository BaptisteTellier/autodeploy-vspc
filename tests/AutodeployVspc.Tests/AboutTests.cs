using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using AutodeployVspc.Service.Hosting;

namespace AutodeployVspc.Tests;

[Collection(PluginHostCollection.Name)]
public class AboutTests
{
    private sealed class GitHub(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public HttpRequestMessage? Seen { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen = request;
            return status == 0 ? throw new HttpRequestException("no route") : Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }

    [Fact]
    public async Task Reads_the_last_release_and_says_nothing_about_the_server()
    {
        var github = new GitHub(HttpStatusCode.OK, """{"tag_name":"v9.8.7","html_url":"https://example.org/other"}""");
        using var releases = new GitHubReleases(github);
        Assert.Equal(new Version(9, 8, 7), await releases.LatestAsync(default));
        Assert.Equal("https://api.github.com/repos/BaptisteTellier/autodeploy-vspc/releases/latest", github.Seen!.RequestUri!.AbsoluteUri);
        Assert.Equal("autodeploy-vspc", github.Seen.Headers.UserAgent.ToString());
        Assert.Null(github.Seen.Headers.Authorization);
    }

    [Theory]
    [InlineData(0, "", "api.github.com")]
    [InlineData(403, "", "hour")]
    [InlineData(500, "", "500")]
    [InlineData(200, "<html>", "without a version")]
    [InlineData(200, """{"tag_name":"latest"}""", "without a version")]
    [InlineData(200, """{"tag_name":5}""", "without a version")]
    public async Task Says_why_it_does_not_know(int status, string body, string reason)
    {
        using var releases = new GitHubReleases(new GitHub((HttpStatusCode)status, body));
        Assert.Contains(reason, (await Assert.ThrowsAsync<ReleaseCheckException>(() => releases.LatestAsync(default))).Message);
    }

    [Theory]
    [InlineData("999.0.0", true)]
    [InlineData("1.0.0", false)]
    public async Task Compares_with_the_installed_version(string latest, bool newer)
    {
        using var factory = new PluginFactory();
        factory.Releases.Latest = Version.Parse(latest);
        var client = factory.ClientFor(TestUsers.AdminUid);
        async Task<JsonNode> Post(string path) => JsonNode.Parse(await (await client.PostAsync(path, new StringContent("{}", Encoding.UTF8, "application/json"))).Content.ReadAsStringAsync())!["data"]!;

        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "AutodeployVspc.sln"))) root = Path.GetDirectoryName(root)!;
        var version = XDocument.Load(Path.Combine(root, "src", "Service", "AutodeployVspc.Service.csproj")).Descendants("PluginVersion").Single().Value;
        Assert.Equal(version, (string)(await Post("/api/v1/about/get"))["version"]!);
        var check = await Post("/api/v1/about/check");
        Assert.Equal(latest, (string)check["latest"]!);
        Assert.Equal(newer, (bool)check["newer"]!);
    }
}
