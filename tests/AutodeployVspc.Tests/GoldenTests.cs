using System.Text;
using System.Text.RegularExpressions;
using AutodeployVspc.Seed;

namespace AutodeployVspc.Tests;

/// <summary>
/// Parity with autodeploy.ps1: the fixtures under tests/golden were produced by the real
/// script (tools/regen-golden.ps1). Hash salts and the instance-id timestamp are taken
/// from the expected files, so the comparison is byte for byte.
/// </summary>
public class GoldenTests
{
    private static readonly string Golden = Path.Combine(AppContext.BaseDirectory, "golden");

    public static IEnumerable<object[]> ValidCases() =>
        Directory.GetFiles(Path.Combine(Golden, "valid"), "*.json").Select(f => new object[] { Path.GetFileNameWithoutExtension(f) });

    public static IEnumerable<object[]> InvalidCases() =>
        Directory.GetFiles(Path.Combine(Golden, "invalid"), "*.json").Select(f => new object[] { Path.GetFileNameWithoutExtension(f) });

    [Theory]
    [MemberData(nameof(ValidCases))]
    public void Files_match_autodeploy_ps1(string name)
    {
        var json = File.ReadAllText(Path.Combine(Golden, "valid", name + ".json"));
        var expectedDir = Path.Combine(Golden, "expected", name);
        var expected = Directory.GetFiles(expectedDir)
            .Where(f => !Path.GetFileName(f).StartsWith('.'))
            .ToDictionary(f => Path.GetFileName(f)!, f => File.ReadAllText(f, Encoding.UTF8));

        var config = SeedConfig.Parse(json);
        SeedValidator.Validate(config);

        // Salts in the order the script hashed the passwords (order of appearance).
        var salts = new Queue<string>(Regex.Matches(expected["user-data"], @"\$6\$(?<salt>[./0-9A-Za-z]{1,16})\$")
            .Select(m => m.Groups["salt"].Value));
        string Hasher(string password) => Sha512Crypt.Hash(password, salts.Dequeue());

        var timestamp = Regex.Match(expected["meta-data"], @"instance-id: '.+-(?<ts>\d{14})'").Groups["ts"].Value;
        var files = SeedFileSetBuilder.Build(config, timestamp, Hasher).ToDictionary(f => f.Key, f => f.Value);

        Assert.Equal(expected.Keys.OrderBy(k => k), files.Keys.OrderBy(k => k));
        foreach (var (file, content) in expected)
        {
            Assert.Equal(content, files[file]);
        }
        Assert.Empty(salts);

        var isoName = File.ReadAllText(Path.Combine(expectedDir, ".iso-name")).Trim();
        Assert.Equal(isoName, config.SeedIso);
    }

    [Theory]
    [MemberData(nameof(InvalidCases))]
    public void Errors_match_autodeploy_ps1(string name)
    {
        var json = File.ReadAllText(Path.Combine(Golden, "invalid", name + ".json"));
        var expected = File.ReadAllText(Path.Combine(Golden, "expected-errors", name + ".txt")).Trim();
        var error = Assert.Throws<SeedValidationException>(() => SeedBuilder.Check(json));
        Assert.Equal(expected, error.Message);
    }
}
