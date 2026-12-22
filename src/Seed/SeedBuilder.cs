using AutodeployVspc.Seed.Iso;

namespace AutodeployVspc.Seed;

/// <summary>Result of a seed build: the ISO and what the UI shows about it (no secret).</summary>
public sealed record SeedBuildResult(
    string FileName,
    byte[] Iso,
    IReadOnlyList<string> FileNames,
    string ApplianceType,
    string Hostname,
    string InstallMode,
    string Network,
    IReadOnlyList<string> Warnings);

/// <summary>Invoke-SeedISO without the shell: load, check, generate the files, write the ISO.</summary>
public static class SeedBuilder
{
    /// <summary>Version of autodeploy.ps1 whose seed mode this library reproduces.</summary>
    public const string AutodeployVersion = "2.12";

    public static SeedConfig Check(string json)
    {
        var config = SeedConfig.Parse(json);
        SeedValidator.Validate(config);
        return config;
    }

    public static SeedBuildResult Build(string json, DateTimeOffset? now = null)
    {
        var config = Check(json);
        var when = now ?? DateTimeOffset.Now;
        // Get-Date -Format 'yyyyMMddHHmmss': local time of the build host.
        var timestamp = when.ToLocalTime().ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
        var files = SeedFileSetBuilder.Build(config, timestamp);
        var iso = CidataIsoWriter.Write(files, when);
        return new SeedBuildResult(
            config.SeedIso,
            iso,
            files.Select(f => f.Key).ToList(),
            config.ApplianceType,
            config.Hostname,
            config.InstallMode,
            DescribeNetwork(config),
            config.Warnings);
    }

    public static string DescribeNetwork(SeedConfig c)
    {
        if (c.UseDhcp) return "DHCP";
        var prefix = SeedValidator.PrefixLength(c.Subnet);
        return string.IsNullOrWhiteSpace(c.MacAddress)
            ? $"{c.StaticIp}/{prefix} via {c.Gateway} on interface {c.InterfaceName}"
            : $"{c.StaticIp}/{prefix} via {c.Gateway} on MAC {c.MacAddress.ToLowerInvariant()}";
    }
}
