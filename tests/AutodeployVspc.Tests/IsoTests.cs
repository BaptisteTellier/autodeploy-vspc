using System.Diagnostics;
using System.Text;
using AutodeployVspc.Seed.Iso;

namespace AutodeployVspc.Tests;

public class IsoTests
{
    private static readonly KeyValuePair<string, string>[] Files =
    {
        new("veeam-vbr-autoinstall.json", "{\n  \"install_mode\": \"install\"\n}\n"),
        new("user-data", "#cloud-config\n" + new string('x', 5000) + "\n"),
        new("meta-data", "instance-id: 'vsa01-20261217000000'\nlocal-hostname: 'vsa01'\n"),
        new("network-config", "version: 2\n"),
    };

    private static readonly DateTimeOffset When = new(2026, 12, 17, 9, 46, 37, TimeSpan.Zero);

    [Fact]
    public void Volume_descriptors_are_well_formed()
    {
        var iso = CidataIsoWriter.Write(Files, When);
        Assert.Equal(0, iso.Length % 2048);
        Assert.Equal(1, iso[16 * 2048]);
        Assert.Equal("CD001", Encoding.ASCII.GetString(iso, 16 * 2048 + 1, 5));
        Assert.Equal("cidata", Encoding.ASCII.GetString(iso, 16 * 2048 + 40, 32).TrimEnd());
        Assert.Equal(2, iso[17 * 2048]);
        Assert.Equal("cidata", Encoding.BigEndianUnicode.GetString(iso, 17 * 2048 + 40, 32).TrimEnd());
        Assert.Equal(255, iso[18 * 2048]);
        var sectors = BitConverter.ToInt32(iso, 16 * 2048 + 80);
        Assert.Equal(iso.Length / 2048, sectors);
    }

    [Theory]
    [InlineData("user-data", "USER_DAT.;1")]
    [InlineData("meta-data", "META_DAT.;1")]
    [InlineData("network-config", "NETWORK_.;1")]
    [InlineData("veeam-vbr-autoinstall.json", "VEEAM_VB.JSO;1")]
    [InlineData("veeam-proxy-autoinstall.json", "VEEAM_PR.JSO;1")]
    public void Level1_names_match_xorriso(string name, string expected)
    {
        Assert.Equal(expected, CidataIsoWriter.Level1Name(name));
    }

    /// <summary>
    /// Reads the image back with xorriso and isoinfo (native on Linux, through WSL on
    /// Windows): the Rock Ridge and Joliet trees must both give the original names and
    /// contents. Skipped when the tools are not installed.
    /// </summary>
    [SkippableFact]
    public void Xorriso_reads_rock_ridge_and_joliet_trees()
    {
        Skip.IfNot(Tool.Available("xorriso"), "xorriso not available");
        var dir = Directory.CreateTempSubdirectory("cidata-test-").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "seed.iso"), CidataIsoWriter.Write(Files, When));

            var rr = Tool.Run(dir, "xorriso", "-indev seed.iso -ls");
            foreach (var (name, _) in Files) Assert.Contains($"'{name}'", rr);
            Assert.Contains("Volume id    : 'cidata'", rr);

            Tool.Run(dir, "xorriso", "-osirrox on -indev seed.iso -extract / out");
            foreach (var (name, content) in Files)
            {
                Assert.Equal(content, File.ReadAllText(Path.Combine(dir, "out", name)));
            }

            if (Tool.Available("isoinfo"))
            {
                var info = Tool.Run(dir, "isoinfo", "-d -i seed.iso");
                Assert.Contains("Joliet", info);
                Assert.Contains("Rock Ridge", info);
                var joliet = Tool.Run(dir, "isoinfo", "-J -l -i seed.iso");
                foreach (var (name, _) in Files) Assert.Contains(name, joliet);
                var rock = Tool.Run(dir, "isoinfo", "-R -l -i seed.iso");
                foreach (var (name, _) in Files) Assert.Contains(name, rock);
            }
        }
        finally
        {
            // WSL can hold the folder for a moment after the tool exits.
            for (var attempt = 0; attempt < 10 && Directory.Exists(dir); attempt++)
            {
                try { Directory.Delete(dir, recursive: true); }
                catch (IOException) { Thread.Sleep(300); }
                catch (UnauthorizedAccessException) { Thread.Sleep(300); }
            }
        }
    }
}

/// <summary>Runs Linux tools natively, or through WSL on Windows.</summary>
internal static class Tool
{
    public static bool Available(string name)
    {
        try
        {
            Run(Directory.GetCurrentDirectory(), "which", name);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string Run(string workDir, string tool, string args)
    {
        var psi = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("wsl", $"{tool} {args}")
            : new ProcessStartInfo(tool, args);
        psi.WorkingDirectory = workDir;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(60_000)) { p.Kill(); throw new TimeoutException(tool); }
        var output = stdout.Result + stderr.Result;
        if (p.ExitCode != 0) throw new InvalidOperationException($"{tool} {args} failed ({p.ExitCode}): {output}");
        return output;
    }
}
