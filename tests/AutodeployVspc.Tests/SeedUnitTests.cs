using AutodeployVspc.Seed;

namespace AutodeployVspc.Tests;

public class Sha512CryptTests
{
    [Theory]
    // glibc crypt-sha512 reference vectors (default 5000 rounds)
    [InlineData("Hello world!", "saltstring", "$6$saltstring$svn8UoSVapNtMuq1ukKS4tPQd8iKwSMHWjl/O817G3uBnIFNjnQJuesI68u4OTLiBFdcbYEdFCoEOfaS35inz1")]
    public void Matches_reference_vectors(string password, string salt, string expected)
    {
        Assert.Equal(expected, Sha512Crypt.Hash(password, salt));
    }

    [Fact]
    public void Random_salt_is_16_crypt_characters()
    {
        var hash = Sha512Crypt.Hash("Aa1!Bb2@Cc3#Dd4$");
        Assert.Matches(@"\A\$6\$[./0-9A-Za-z]{16}\$[./0-9A-Za-z]{86}\z", hash);
    }
}

public class SeedSecretsTests
{
    [Fact]
    public void Fresh_secrets_pass_the_seed_checks()
    {
        for (var i = 0; i < 50; i++)
        {
            var s = SeedSecrets.Fresh();
            var json = $$"""
            {
              "Hostname": "h1",
              "VeeamAdminPassword": {{Newtonsoft.Json.JsonConvert.ToString(s.AdminPassword)}},
              "VeeamAdminMfaSecretKey": "{{s.AdminMfa}}",
              "VeeamSoPassword": {{Newtonsoft.Json.JsonConvert.ToString(s.SoPassword)}},
              "VeeamSoMfaSecretKey": "{{s.SoMfa}}",
              "VeeamSoRecoveryToken": "{{s.RecoveryToken}}"
            }
            """;
            SeedBuilder.Check(json);
        }
    }

    [Fact]
    public void Api_key_has_the_host_management_shape()
    {
        Assert.Matches(@"\Avhmk_[0-9a-f]{64}\z", SeedSecrets.ApiKey());
    }
}

public class SeedConfigTests
{
    private const string Minimal = """{ "Hostname": "vsa01", "VeeamAdminPassword": "Aa1!Bb2@Cc3#Dd4$" }""";

    [Fact]
    public void Legacy_mode_is_refused()
    {
        var e = Assert.Throws<SeedValidationException>(() => SeedBuilder.Check("""{ "LegacyISOPatch": true, "Hostname": "h" }"""));
        Assert.Contains("not supported by this plugin", e.Message);
    }

    [Fact]
    public void Unknown_keys_are_warnings()
    {
        var c = SeedBuilder.Check("""{ "Hostname": "vsa01", "VeeamAdminPassword": "Aa1!Bb2@Cc3#Dd4$", "Foo": 1 }""");
        Assert.Contains(c.Warnings, w => w.Contains("Foo"));
    }

    [Fact]
    public void Default_seed_iso_name_comes_from_hostname()
    {
        Assert.Equal("vsa01_seed.iso", SeedBuilder.Check(Minimal).SeedIso);
    }

    [Fact]
    public void Licence_is_embedded_from_base64()
    {
        var licence = Convert.ToBase64String("licence-bytes"u8.ToArray());
        var c = SeedBuilder.Check($$"""{ "Hostname": "vsa01", "VeeamAdminPassword": "Aa1!Bb2@Cc3#Dd4$", "LicenseVBRTune": true, "LicenseFile": "my.lic", "LicenseBase64": "{{licence}}" }""");
        var answer = SeedFileSetBuilder.AnswerFile(c, p => "hash");
        Assert.Equal(licence, (string?)answer["vbrLicense"]!["licenseBase64"]);
    }

    [Fact]
    public void Licence_tune_without_upload_fails()
    {
        var e = Assert.Throws<SeedValidationException>(() =>
            SeedBuilder.Check("""{ "Hostname": "vsa01", "VeeamAdminPassword": "Aa1!Bb2@Cc3#Dd4$", "LicenseVBRTune": true }"""));
        Assert.Contains("requires a licence file", e.Message);
    }

    [Fact]
    public void Build_returns_iso_and_summary_without_secrets()
    {
        var result = SeedBuilder.Build(Minimal);
        Assert.Equal("vsa01_seed.iso", result.FileName);
        Assert.Equal("DHCP", result.Network);
        Assert.Equal(new[] { "veeam-vbr-autoinstall.json", "user-data", "meta-data" }, result.FileNames);
        Assert.Equal(0, result.Iso.Length % 2048);
    }
}

public class SeedSecretFieldsTests
{
    [Theory]
    // Users and apiKeys as arrays, as single objects (PowerShell @() accepts both), and with other casings.
    [InlineData("""{ "Users": [ { "name": "u", "password": "P1", "mfaSecretKey": "M1", "apiKeys": [ { "name": "k", "value": "V1" } ] } ] }""")]
    [InlineData("""{ "Users": { "name": "u", "password": "P1", "mfaSecretKey": "M1", "apiKeys": { "name": "k", "value": "V1" } } }""")]
    [InlineData("""{ "users": [ { "name": "u", "Password": "P1", "MfaSecretKey": "M1", "ApiKeys": [ { "name": "k", "Value": "V1" } ] } ] }""")]
    [InlineData("""{ "VeeamAdminPassword": "P1", "veeamsopassword": "P1", "DomainOneTimePassword": "M1", "LicenseBase64": "V1" }""")]
    public void No_shape_of_the_configuration_keeps_a_secret(string json)
    {
        var stripped = SeedSecretFields.WithoutSecrets(Newtonsoft.Json.Linq.JObject.Parse(json)).ToString();
        Assert.DoesNotContain("P1", stripped);
        Assert.DoesNotContain("M1", stripped);
        Assert.DoesNotContain("V1", stripped);
    }
}
