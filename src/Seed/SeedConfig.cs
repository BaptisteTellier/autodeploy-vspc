using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AutodeployVspc.Seed;

/// <summary>
/// A seed-mode configuration in autodeploy's JSON format (same keys as autodeploy.ps1),
/// after the script's loading steps: Update-ParametersFromJSON, Test-ModeKeys,
/// Set-SeedModeDefault, Test-ParameterSafety, Test-HostsEntryShape, Test-TimezoneShape
/// and the ApplianceType check. <see cref="SeedValidator"/> then runs Test-SeedInput.
/// </summary>
public sealed class SeedConfig
{
    /// <summary>
    /// Plugin extension: the licence file content in Base64. autodeploy.ps1 reads
    /// license/&lt;LicenseFile&gt; from disk; the plugin receives the upload instead.
    /// </summary>
    public const string LicenseBase64Key = "LicenseBase64";

    internal static readonly string[] CommonKeys =
    {
        "ApplianceType", "Hostname", "UseDHCP", "StaticIP", "Subnet", "Gateway", "DNSServers",
        "VeeamAdminPassword", "VeeamAdminMfaSecretKey", "VeeamAdminIsMfaEnabled",
        "VeeamSoPassword", "VeeamSoMfaSecretKey", "VeeamSoIsMfaEnabled", "VeeamSoRecoveryToken", "VeeamSoIsEnabled",
        "NtpServer", "NtpRunSync", "ExternalManagersInstallationEnabled", "ExternalManagersInstallationTimeout",
        "HighAvailabilityEnabled", "HighAvailabilityTimeout", "LicenseVBRTune", "LicenseFile", "VIASingleDisk",
        "LegacyISOPatch", "Timezone", "HostsEntries",
    };

    internal static readonly string[] LegacyKeys =
    {
        "SourceISO", "OutputISO", "InPlace", "CreateBackup", "CleanupCFGFiles", "CFGOnly", "GrubTimeout",
        "KeyboardLayout", "Debug", "NodeExporter", "NodeExporterTLSEnabled", "SyslogServer", "VCSPConnection",
        "VCSPUrl", "VCSPLogin", "VCSPPassword", "EnableIPv6",
    };

    internal static readonly string[] SeedKeys =
    {
        "SeedISO", "InstallMode", "MacAddress", "InterfaceName", "NtpStrict", "VeeamAdminIsTempPassword",
        "VeeamSoIsTempPassword", "DomainAddress", "DomainOneTimePassword", "DomainKerberosTicketBase64",
        "DomainComputerOU", "Users",
    };

    internal static readonly string[] SeedBooleanKeys =
    {
        "UseDHCP", "VeeamAdminIsMfaEnabled", "VeeamAdminIsTempPassword",
        "VeeamSoIsEnabled", "VeeamSoIsMfaEnabled", "VeeamSoIsTempPassword",
        "NtpRunSync", "NtpStrict", "HighAvailabilityEnabled", "ExternalManagersInstallationEnabled",
        "LicenseVBRTune", "VIASingleDisk",
    };

    public static readonly string[] ApplianceTypes = { "VSA", "VIA", "VIAiscsi", "VIAHR" };

    /// <summary>The JSON as received (keys are matched case-insensitively, like PowerShell).</summary>
    internal JObject Raw { get; }

    /// <summary>Keys present in the JSON (PowerShell <c>$Config.PSObject.Properties.Name</c>).</summary>
    internal HashSet<string> Present { get; }

    public List<string> Warnings { get; } = new();

    public string ApplianceType { get; private set; } = "VSA";
    public bool IsVsa => ApplianceType == "VSA";
    public string Hostname { get; private set; } = "";
    public string SeedIso { get; private set; } = "";
    public string InstallMode { get; private set; } = "install";
    public bool ViaSingleDisk { get; private set; }

    public bool UseDhcp { get; private set; } = true;
    public string StaticIp { get; private set; } = "";
    public string Subnet { get; private set; } = "";
    public string Gateway { get; private set; } = "";
    public string MacAddress { get; private set; } = "";
    public string InterfaceName { get; private set; } = "";
    /// <summary>True when InterfaceName was given as a JSON string (the script checks <c>-isnot [string]</c>).</summary>
    internal bool InterfaceNameIsString { get; private set; } = true;
    public List<string> DnsServers { get; private set; } = new();

    public string VeeamAdminPassword { get; private set; } = "";
    public string VeeamAdminMfaSecretKey { get; private set; } = "";
    public bool VeeamAdminIsMfaEnabled { get; private set; } = true;
    public bool VeeamAdminIsTempPassword { get; private set; }

    public bool VeeamSoIsEnabled { get; private set; } = true;
    public string VeeamSoPassword { get; private set; } = "";
    public string VeeamSoMfaSecretKey { get; private set; } = "";
    public bool VeeamSoIsMfaEnabled { get; private set; } = true;
    public bool VeeamSoIsTempPassword { get; private set; }
    public string VeeamSoRecoveryToken { get; private set; } = "";

    public List<JToken?> NtpServer { get; private set; } = new();
    public bool NtpRunSync { get; private set; }
    public bool NtpStrict { get; private set; } = true;
    public string Timezone { get; private set; } = "";
    public List<string> HostsEntries { get; private set; } = new();

    public string DomainAddress { get; private set; } = "";
    public string DomainOneTimePassword { get; private set; } = "";
    public string DomainKerberosTicketBase64 { get; private set; } = "";
    public string DomainComputerOU { get; private set; } = "";

    public bool HighAvailabilityEnabled { get; private set; }
    public long HighAvailabilityTimeout { get; private set; } = 28800;
    public bool ExternalManagersInstallationEnabled { get; private set; }
    public long ExternalManagersInstallationTimeout { get; private set; } = 1800;

    public bool LicenseVbrTune { get; private set; }
    public string LicenseFile { get; private set; } = "";
    public byte[]? License { get; private set; }
    internal bool LicenseBase64Invalid { get; private set; }

    public List<JToken?> Users { get; private set; } = new();

    private SeedConfig(JObject raw)
    {
        Raw = raw;
        Present = new HashSet<string>(raw.Properties().Select(p => p.Name), StringComparer.OrdinalIgnoreCase);
    }

    public static SeedConfig Parse(string json) => FromJObject(ParseObject(json));

    /// <summary>Reads a JSON configuration (comments allowed, dates kept as text).</summary>
    public static JObject ParseObject(string json)
    {
        JToken token;
        try
        {
            using var reader = new JsonTextReader(new StringReader(json))
            {
                DateParseHandling = DateParseHandling.None,
                FloatParseHandling = FloatParseHandling.Double,
            };
            token = JToken.ReadFrom(reader, new JsonLoadSettings { CommentHandling = CommentHandling.Ignore });
        }
        catch (JsonException e)
        {
            throw new SeedValidationException($"JSON configuration error: {e.Message}");
        }
        if (token is not JObject obj) throw new SeedValidationException("JSON configuration error: the configuration must be a JSON object.");
        return obj;
    }

    public static SeedConfig FromJObject(JObject raw)
    {
        var c = new SeedConfig(raw);
        c.Load();
        return c;
    }

    internal JToken? Get(string key) => Raw.GetValue(key, StringComparison.OrdinalIgnoreCase);
    internal bool Has(string key) => Present.Contains(key);

    private void Load()
    {
        // Update-ParametersFromJSON: removed RestoreConfig, unknown keys.
        if (Has("RestoreConfig") && PsCompat.IsTruthy(Get("RestoreConfig")))
        {
            throw new SeedValidationException("RestoreConfig was removed in version 2.10 (configuration restore is no longer supported). Set it to false or remove it from the JSON, then restore the configuration manually after deployment.");
        }
        var known = new HashSet<string>(CommonKeys.Concat(LegacyKeys).Concat(SeedKeys).Append(LicenseBase64Key), StringComparer.OrdinalIgnoreCase);
        var unknown = Raw.Properties().Select(p => p.Name).Where(n => !known.Contains(n)).ToList();
        if (unknown.Count > 0) Warnings.Add($"JSON contains unknown keys (ignored): {string.Join(", ", unknown)}");

        // LegacyISOPatch: the plugin only builds seed ISOs.
        if (Has("LegacyISOPatch") && StrictBool("LegacyISOPatch", Get("LegacyISOPatch")))
        {
            throw new SeedValidationException("LegacyISOPatch=true (patched Veeam ISO) is not supported by this plugin: it only builds cloud-init seed ISOs (Veeam 13.2.0.193 or later).");
        }

        // Test-ModeKeys
        var offending = Raw.Properties().Select(p => p.Name)
            .Where(n => LegacyKeys.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
        if (offending.Count > 0)
        {
            throw new SeedValidationException($"Seed mode (LegacyISOPatch false or absent) does not accept: {string.Join(", ", offending)}. Set \"LegacyISOPatch\": true to keep the patched-ISO flow, or remove these keys.");
        }

        // Set-SeedModeDefault (absent keys keep the defaults set on the properties)
        ApplianceType = Has("ApplianceType") ? PsCompat.ToPsString(Get("ApplianceType")) : "VSA";
        Hostname = Str("Hostname");
        VeeamAdminPassword = Str("VeeamAdminPassword");
        VeeamAdminMfaSecretKey = Str("VeeamAdminMfaSecretKey");
        VeeamSoPassword = Str("VeeamSoPassword");
        VeeamSoMfaSecretKey = Str("VeeamSoMfaSecretKey");
        VeeamSoRecoveryToken = Str("VeeamSoRecoveryToken");
        DomainAddress = Str("DomainAddress");
        DomainOneTimePassword = Str("DomainOneTimePassword");
        DomainKerberosTicketBase64 = Str("DomainKerberosTicketBase64");
        DomainComputerOU = Str("DomainComputerOU");
        StaticIp = Str("StaticIP");
        Subnet = Str("Subnet");
        Gateway = Str("Gateway");
        MacAddress = Str("MacAddress");
        InterfaceName = Str("InterfaceName");
        InterfaceNameIsString = !Has("InterfaceName") || Get("InterfaceName")?.Type == JTokenType.String;
        InstallMode = Has("InstallMode") ? Str("InstallMode") : "install";
        LicenseFile = Str("LicenseFile");
        Timezone = Str("Timezone");

        if (Has("SeedISO")) SeedIso = Str("SeedISO");
        else if (Regex.IsMatch(Hostname, @"\A[A-Za-z0-9-]{1,63}\z")) SeedIso = $"{Hostname}_seed.iso";

        UseDhcp = Bool("UseDHCP", true);
        VeeamAdminIsMfaEnabled = Bool("VeeamAdminIsMfaEnabled", true);
        VeeamAdminIsTempPassword = Bool("VeeamAdminIsTempPassword", false);
        VeeamSoIsEnabled = Bool("VeeamSoIsEnabled", true);
        VeeamSoIsMfaEnabled = Bool("VeeamSoIsMfaEnabled", true);
        VeeamSoIsTempPassword = Bool("VeeamSoIsTempPassword", false);
        NtpRunSync = Bool("NtpRunSync", false);
        NtpStrict = Bool("NtpStrict", true);
        HighAvailabilityEnabled = Bool("HighAvailabilityEnabled", false);
        ExternalManagersInstallationEnabled = Bool("ExternalManagersInstallationEnabled", false);
        LicenseVbrTune = Bool("LicenseVBRTune", false);
        ViaSingleDisk = Bool("VIASingleDisk", false);

        HighAvailabilityTimeout = Seconds("HighAvailabilityTimeout", 28800);
        ExternalManagersInstallationTimeout = Seconds("ExternalManagersInstallationTimeout", 1800);

        DnsServers = PsCompat.ToList(Get("DNSServers")).Select(PsCompat.ToPsString)
            .Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
        NtpServer = PsCompat.ToList(Get("NtpServer"))
            .Where(t => !string.IsNullOrWhiteSpace(PsCompat.ToPsString(t))).ToList();
        Users = PsCompat.ToList(Get("Users"));

        // Plugin extension: uploaded licence
        var licence = Str(LicenseBase64Key);
        if (!string.IsNullOrWhiteSpace(licence))
        {
            try { License = Convert.FromBase64String(licence.Trim()); }
            catch (FormatException) { LicenseBase64Invalid = true; }
        }

        CheckParameterSafety();
        CheckHostsEntryShape();
        CheckTimezoneShape();

        var type = ApplianceTypes.FirstOrDefault(t => string.Equals(t, ApplianceType, StringComparison.OrdinalIgnoreCase));
        if (type is null)
        {
            throw new SeedValidationException($"Invalid ApplianceType '{ApplianceType}' in JSON. Must be one of: {string.Join(", ", ApplianceTypes)}");
        }
        ApplianceType = type;
    }

    private string Str(string key) => Has(key) ? PsCompat.ToPsString(Get(key)) : "";

    private bool Bool(string key, bool fallback) => Has(key) ? StrictBool(key, Get(key)) : fallback;

    /// <summary>ConvertTo-StrictBoolean.</summary>
    private static bool StrictBool(string name, JToken? value)
    {
        if (value?.Type == JTokenType.Boolean) return (bool)value;
        if (value?.Type == JTokenType.String)
        {
            var s = (string)value!;
            if (s == "true") return true;
            if (s == "false") return false;
        }
        throw new SeedValidationException($"{name} must be true or false (JSON boolean or the string \"true\"/\"false\").");
    }

    private long Seconds(string key, long fallback)
    {
        if (!Has(key)) return fallback;
        var value = Get(key);
        if (value?.Type == JTokenType.String && Regex.IsMatch((string)value!, @"\A\d+\z")
            && long.TryParse((string)value!, out var parsed)) return parsed;
        if (value?.Type == JTokenType.Integer && ((JValue)value).Value is long l) return l;
        if (value?.Type == JTokenType.Integer && ((JValue)value).Value is int i) return i;
        throw new SeedValidationException($"{key} must be a whole number of seconds.");
    }

    /// <summary>Test-ParameterSafety, seed part: file names and HostsEntries.</summary>
    private void CheckParameterSafety()
    {
        var forbidden = "'\"`$;&|<>\r\n".ToCharArray();
        foreach (var (name, value) in new[] { ("LicenseFile", LicenseFile), ("SeedISO", SeedIso) })
        {
            if (string.IsNullOrEmpty(value)) continue;
            if (value.IndexOfAny(forbidden) >= 0)
            {
                throw new SeedValidationException($"Parameter '{name}' contains a disallowed character. Its value is interpolated into a filename in a shell command in the generated kickstart, where a quote, backtick, dollar sign or control character would break or alter the command. Please remove such characters.");
            }
        }

        var clean = new List<string>();
        foreach (var entry in PsCompat.ToList(Get("HostsEntries")))
        {
            var line = PsCompat.ToPsString(entry);
            if (line.IndexOfAny(new[] { '\r', '\n' }) >= 0)
            {
                throw new SeedValidationException($"HostsEntries contains an entry with an embedded line break: '{line}'. Each array element must be a single /etc/hosts line -- split it into separate elements.");
            }
            line = line.Replace('\t', ' ').Trim();
            if (line == "EOF")
            {
                throw new SeedValidationException("HostsEntries contains an entry equal to 'EOF'. Legacy mode writes /etc/hosts through an EOF heredoc in the kickstart, so it would truncate the block. Remove that entry.");
            }
            foreach (var ch in line)
            {
                // As in the script since 2.12: U+0085, U+2028 and U+2029 are line breaks for the YAML parser of
                // cloud-init, so they would end the write_files block and inject cloud-config keys;
                // C1 controls and Unicode format characters are refused with them.
                if (ch < 0x20 || ch == 0x7F || ch == 0xFEFF || (ch >= 0x80 && ch <= 0x9F) || ch == '\u2028' || ch == '\u2029'
                    || char.GetUnicodeCategory(ch) is System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.LineSeparator
                        or System.Globalization.UnicodeCategory.ParagraphSeparator or System.Globalization.UnicodeCategory.Control)
                {
                    throw new SeedValidationException($"HostsEntries entry {clean.Count + 1} contains a control character or a byte order mark (U+{(int)ch:X4}). Each entry must be plain text: '<ip> <name> [alias...]'.");
                }
            }
            clean.Add(line);
        }
        HostsEntries = clean;
    }

    /// <summary>Test-HostsEntryShape: advisory warnings only.</summary>
    private void CheckHostsEntryShape()
    {
        foreach (var entry in HostsEntries)
        {
            var line = entry.Trim();
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#')) continue;
            var parts = Regex.Split(line, @"\s+");
            if (!System.Net.IPAddress.TryParse(parts[0], out _))
            {
                Warnings.Add($"HostsEntries: '{line}' does not start with an IP address -- /etc/hosts expects '<ip> <name> [alias...]'. Writing it anyway.");
            }
            else if (parts.Length < 2)
            {
                Warnings.Add($"HostsEntries: '{line}' has an IP but no hostname -- the appliance will ignore this line. Writing it anyway.");
            }
        }
    }

    /// <summary>Test-TimezoneShape -Strict.</summary>
    private void CheckTimezoneShape()
    {
        if (string.IsNullOrEmpty(Timezone)) return;
        if (Regex.IsMatch(Timezone, @"\A(UTC|[A-Za-z][A-Za-z0-9_+\-]*(/[A-Za-z0-9_+\-]+){1,2})\z") && !Timezone.Contains("..")) return;
        throw new SeedValidationException($"Timezone '{Timezone}' is not an IANA time zone name such as 'Europe/Paris', 'America/New_York' or 'UTC' (Windows names such as 'Romance Standard Time' are not accepted).");
    }
}
