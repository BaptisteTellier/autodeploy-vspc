using System.Text;
using AutodeployVspc.Service.Builds;
using Newtonsoft.Json.Linq;

namespace AutodeployVspc.Service.Deployments;

/// <summary>
/// Hands seed builds to the engine for the time of a run, in autodeploy-web's output layout:
/// engine\output\&lt;build id&gt;\job-config.json (the configuration) and &lt;hostname&gt;_seed.iso.
///
/// The configuration comes from the build's sealed vault when the admin kept the secrets, else
/// from the history (no secret) plus the VSA admin password typed for this run. It is in clear
/// text in that folder while the run needs it (readiness check and wiring read it); the folder
/// is under the restricted ACL and is deleted when the run ends (<see cref="Remove"/>).
/// A licence carried by the build is written to engine\license for the wiring step.
/// </summary>
public sealed class EngineOutputs
{
    private readonly PluginPaths _paths;
    private readonly BuildStore _builds;

    public EngineOutputs(PluginPaths paths, BuildStore builds)
    {
        _paths = paths;
        _builds = builds;
    }

    public string OutputDir(string buildId) => Path.Combine(_paths.Engine, "output", buildId);

    /// <summary>Writes the build for the engine. Returns the problem as a message, or null.</summary>
    public string? Materialize(string buildId, string? adminPassword)
    {
        var opened = _builds.OpenIso(buildId);
        if (opened is null) return $"Build {buildId} does not exist any more.";
        var (info, iso) = opened.Value;

        var json = _builds.OpenSecrets(buildId) ?? _builds.GetConfig(buildId);
        if (json is null) return $"The configuration of build {info.FileName} is missing.";
        var config = JObject.Parse(json);

        if (!string.IsNullOrEmpty(adminPassword)) Set(config, "VeeamAdminPassword", adminPassword);
        Set(config, "SeedISO", info.FileName);

        var licence = Take(config, "LicenseBase64");
        var licenceFile = (string?)Get(config, "LicenseFile");
        if (!string.IsNullOrEmpty(licence) && !string.IsNullOrWhiteSpace(licenceFile))
        {
            var licenceDir = Path.Combine(_paths.Engine, "license");
            Directory.CreateDirectory(licenceDir);
            File.WriteAllBytes(Path.Combine(licenceDir, Path.GetFileName(licenceFile)), Convert.FromBase64String(licence));
        }

        var dir = OutputDir(buildId);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "job-config.json"), config.ToString(Newtonsoft.Json.Formatting.Indented), new UTF8Encoding(false));
        File.WriteAllBytes(Path.Combine(dir, Path.GetFileName(info.FileName)), iso);
        return null;
    }

    /// <summary>
    /// Deletes what <see cref="Materialize"/> wrote for this build, with its licence file when no other
    /// handed build uses it. Folders written less than <paramref name="grace"/> ago are kept.
    /// </summary>
    public void Remove(string buildId, TimeSpan grace)
    {
        if (!BuildStore.IsValidId(buildId)) return;
        var dir = OutputDir(buildId);
        if (!Directory.Exists(dir)) return;
        if (grace > TimeSpan.Zero && DateTime.UtcNow - Directory.GetLastWriteTimeUtc(dir) < grace) return;
        var licence = LicenceOf(dir);
        Directory.Delete(dir, recursive: true);
        if (licence is not null && !Present().Any(other => LicenceOf(OutputDir(other)) == licence))
        {
            var path = Path.Combine(_paths.Engine, "license", licence);
            if (File.Exists(path)) File.Delete(path);
        }
    }

    public bool IsPresent(string buildId) => BuildStore.IsValidId(buildId) && Directory.Exists(OutputDir(buildId));

    /// <summary>The build ids currently handed to the engine.</summary>
    public IReadOnlyList<string> Present()
    {
        var root = Path.Combine(_paths.Engine, "output");
        return Directory.Exists(root)
            ? Directory.GetDirectories(root).Select(Path.GetFileName).OfType<string>().Where(BuildStore.IsValidId).ToList()
            : Array.Empty<string>();
    }

    private static string? LicenceOf(string dir)
    {
        var path = Path.Combine(dir, "job-config.json");
        if (!File.Exists(path)) return null;
        try
        {
            var config = JObject.Parse(File.ReadAllText(path));
            return (string?)Get(config, "LicenseFile") is { Length: > 0 } name ? Path.GetFileName(name) : null;
        }
        catch (Newtonsoft.Json.JsonException)
        {
            return null;
        }
    }

    private static JToken? Get(JObject o, string name) =>
        o.Properties().FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))?.Value;

    private static void Set(JObject o, string name, JToken value)
    {
        foreach (var p in o.Properties().Where(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).ToList()) p.Remove();
        o[name] = value;
    }

    private static string? Take(JObject o, string name)
    {
        var value = Get(o, name);
        foreach (var p in o.Properties().Where(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).ToList()) p.Remove();
        return value?.Type == JTokenType.String ? (string?)value : null;
    }
}
