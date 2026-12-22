using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AutodeployVspc.Seed;

/// <summary>
/// Port of Get-AnswerFileObject, Get-CloudConfigDocument and New-SeedFileSet
/// (autodeploy.ps1 v2.12): the files of the cidata seed ISO, LF line endings.
/// </summary>
public static class SeedFileSetBuilder
{
    /// <summary>Password hashing hook: tests pin the salt to compare with fixed output.</summary>
    public delegate string PasswordHasher(string password);

    public static IReadOnlyList<KeyValuePair<string, string>> Build(SeedConfig c, string timestamp, PasswordHasher? hasher = null)
    {
        hasher ??= p => Sha512Crypt.Hash(p);
        var files = new List<KeyValuePair<string, string>>();

        if (c.InstallMode != "none")
        {
            if (c.IsVsa)
            {
                files.Add(new("veeam-vbr-autoinstall.json", ToLfJson(new JObject { ["install_mode"] = c.InstallMode }) + "\n"));
            }
            else
            {
                files.Add(new("veeam-proxy-autoinstall.json", ToLfJson(new JObject
                {
                    ["install_mode"] = c.InstallMode,
                    ["is_singledisk"] = c.ViaSingleDisk,
                }) + "\n"));
            }
        }

        files.Add(new("user-data", CloudConfig(ToLfJson(AnswerFile(c, hasher)), c.HostsEntries, c.Timezone)));

        // Single-quoted: a hostname such as 12345 or true is not a string in plain YAML.
        files.Add(new("meta-data", $"instance-id: '{c.Hostname}-{timestamp}'\nlocal-hostname: '{c.Hostname}'\n"));

        if (!c.UseDhcp)
        {
            var prefix = SeedValidator.PrefixLength(c.Subnet);
            var lines = new List<string> { "version: 2", "ethernets:" };
            if (!string.IsNullOrWhiteSpace(c.MacAddress))
            {
                lines.AddRange(new[] { "  nic0:", "    match:", $"      macaddress: \"{c.MacAddress.ToLowerInvariant()}\"" });
            }
            else
            {
                lines.AddRange(new[] { $"  \"{c.InterfaceName}\":", "    match:", $"      name: \"{c.InterfaceName}\"" });
            }
            lines.Add($"    addresses: [{c.StaticIp}/{prefix}]");
            lines.Add("    routes:");
            lines.Add("      - to: 0.0.0.0/0");
            lines.Add($"        via: {c.Gateway}");
            lines.Add("    nameservers:");
            lines.Add($"      addresses: [{string.Join(", ", c.DnsServers)}]");
            files.Add(new("network-config", string.Join("\n", lines) + "\n"));
        }

        return files;
    }

    /// <summary>Get-AnswerFileObject: the Veeam Host Management answer file.</summary>
    public static JObject AnswerFile(SeedConfig c, PasswordHasher hasher)
    {
        var answer = new JObject();

        if (!c.IsVsa)
        {
            var role = new JObject { ["role"] = c.ApplianceType == "VIAHR" ? "veeam-lhr" : "vbproxy" };
            if (c.ApplianceType == "VIAiscsi") role["iSCSI"] = true;
            answer["applianceRole"] = role;
        }

        var admin = new JObject
        {
            ["password"] = hasher(c.VeeamAdminPassword),
            ["isPasswordCrypted"] = true,
            ["isMfaEnabled"] = c.VeeamAdminIsMfaEnabled,
        };
        if (!string.IsNullOrWhiteSpace(c.VeeamAdminMfaSecretKey)) admin["mfaSecretKey"] = c.VeeamAdminMfaSecretKey.ToUpperInvariant();
        admin["isTempPassword"] = c.VeeamAdminIsTempPassword;
        answer["veeamadmin"] = admin;

        if (c.VeeamSoIsEnabled)
        {
            var so = new JObject { ["isEnabled"] = true };
            if (!string.IsNullOrWhiteSpace(c.VeeamSoPassword))
            {
                so["password"] = hasher(c.VeeamSoPassword);
                so["isPasswordCrypted"] = true;
            }
            so["isMfaEnabled"] = c.VeeamSoIsMfaEnabled;
            if (!string.IsNullOrWhiteSpace(c.VeeamSoMfaSecretKey)) so["mfaSecretKey"] = c.VeeamSoMfaSecretKey.ToUpperInvariant();
            so["isTempPassword"] = c.VeeamSoIsTempPassword;
            if (!string.IsNullOrWhiteSpace(c.VeeamSoRecoveryToken)) so["recoveryToken"] = c.VeeamSoRecoveryToken;
            answer["veeamso"] = so;
        }
        else
        {
            answer["veeamso"] = new JObject { ["isEnabled"] = false };
        }

        if (c.NtpServer.Count > 0)
        {
            answer["ntp"] = new JObject
            {
                ["servers"] = new JArray(c.NtpServer.Select(t => t?.DeepClone() ?? JValue.CreateNull())),
                ["runSync"] = c.NtpRunSync,
                ["strict"] = c.NtpStrict,
            };
        }

        if (!string.IsNullOrWhiteSpace(c.DomainAddress))
        {
            var domain = new JObject { ["address"] = c.DomainAddress };
            if (!string.IsNullOrWhiteSpace(c.DomainOneTimePassword)) domain["oneTimePassword"] = c.DomainOneTimePassword;
            if (!string.IsNullOrWhiteSpace(c.DomainKerberosTicketBase64)) domain["kerberosTicketBase64"] = c.DomainKerberosTicketBase64;
            if (!string.IsNullOrWhiteSpace(c.DomainComputerOU)) domain["computerOU"] = c.DomainComputerOU;
            answer["domain"] = domain;
        }

        if (c.Users.Count > 0)
        {
            var users = new JArray();
            foreach (var token in c.Users)
            {
                var user = (JObject)token!;
                // PowerShell [ordered] dictionaries match keys case-insensitively.
                var copy = new OrderedCi();
                foreach (var prop in user.Properties())
                {
                    copy.Set(prop.Name, prop.Value.DeepClone());
                    if (string.Equals(prop.Name, "password", StringComparison.OrdinalIgnoreCase)) copy.Set("isPasswordCrypted", true);
                }
                copy.Set("password", hasher(PsCompat.ToPsString(user.GetValue("password", StringComparison.OrdinalIgnoreCase))));
                if (copy.TryGet("mfaSecretKey", out var mfa) && mfa.Type == JTokenType.String)
                {
                    copy.Set("mfaSecretKey", ((string)mfa!).ToUpperInvariant());
                }
                users.Add(copy.ToJObject());
            }
            answer["users"] = users;
        }

        if (c.IsVsa)
        {
            answer["highAvailability"] = new JObject { ["enabled"] = c.HighAvailabilityEnabled, ["timeout"] = c.HighAvailabilityTimeout };
            answer["externalManagersInstallation"] = new JObject
            {
                ["enabled"] = c.ExternalManagersInstallationEnabled,
                ["timeout"] = c.ExternalManagersInstallationTimeout,
            };
            if (c.LicenseVbrTune && c.License is not null)
            {
                answer["vbrLicense"] = new JObject { ["licenseBase64"] = Convert.ToBase64String(c.License) };
            }
        }

        return answer;
    }

    /// <summary>Get-CloudConfigDocument: the cloud-init user-data.</summary>
    public static string CloudConfig(string answerJson, IReadOnlyList<string> hostsEntries, string timezone)
    {
        static string Indent(string text) => string.Join("\n", text.Split('\n').Select(l => "      " + l));

        var lines = new List<string>
        {
            "#cloud-config",
            "write_files:",
            "  - path: /opt/veeam/hostmanager/veeamhostmanager-init.cfg",
            "    permissions: '0600'",
            "    content: |",
            Indent(answerJson),
        };
        if (hostsEntries.Count > 0)
        {
            var block = new List<string> { "# --- autodeploy: custom entries (begin) ---" };
            block.AddRange(hostsEntries);
            block.Add("# --- autodeploy: custom entries (end) ---");
            lines.AddRange(new[]
            {
                "  - path: /etc/hosts",
                "    append: true",
                "    owner: 'root:root'",
                "    permissions: '0644'",
                "    content: |",
                Indent(string.Join("\n", block)),
            });
        }
        if (!string.IsNullOrEmpty(timezone)) lines.Add($"timezone: '{timezone}'");
        return string.Join("\n", lines) + "\n";
    }

    /// <summary>ConvertTo-LFJson: PowerShell 7 ConvertTo-Json output with LF line endings.</summary>
    /// <summary>
    /// Indented JSON with LF line ends. U+0085, U+2028 and U+2029 are written as \u escapes (they are
    /// only ever inside JSON strings): the answer file is embedded in the cloud-init YAML, whose
    /// parser takes them as line breaks.
    /// </summary>
    public static string ToLfJson(JToken token) =>
        token.ToString(Formatting.Indented).Replace("\r\n", "\n")
            .Replace("\u0085", "\\u0085").Replace("\u2028", "\\u2028").Replace("\u2029", "\\u2029");

    private sealed class OrderedCi
    {
        private readonly List<string> _keys = new();
        private readonly Dictionary<string, JToken> _values = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Like <c>$dict.key = value</c> on a PowerShell [ordered] dictionary: an existing
        /// key keeps its position but takes the casing of this assignment.
        /// </summary>
        public void Set(string key, JToken value)
        {
            var index = _keys.FindIndex(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
            if (index < 0) _keys.Add(key);
            else
            {
                _values.Remove(_keys[index]);
                _keys[index] = key;
            }
            _values[key] = value;
        }

        public bool TryGet(string key, out JToken value) => _values.TryGetValue(key, out value!);

        public JObject ToJObject()
        {
            var o = new JObject();
            foreach (var k in _keys) o[k] = _values[k];
            return o;
        }
    }
}
