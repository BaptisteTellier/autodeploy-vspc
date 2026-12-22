using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace AutodeployVspc.Seed;

/// <summary>
/// Port of Test-SeedInput (autodeploy.ps1 v2.12): the pre-write checks of seed mode.
/// Checks run in the script's order and stop at the first error, with the script's message.
/// </summary>
public static class SeedValidator
{
    private const string PasswordRule = "Veeam password rule: at least 15 characters, one upper case, one lower case, one digit, one special character, no more than 4 consecutive characters of the same class";

    private static readonly StringComparer Ci = StringComparer.OrdinalIgnoreCase;

    private sealed record Account(string Key, string Password, string MfaKey, string MfaKeyName, bool Temp);

    public static void Validate(SeedConfig c)
    {
        var isVsa = c.IsVsa;

        // 0. Removed keys
        var removed = new[] { "VeeamAdminIsPasswordCrypted", "VeeamSoIsPasswordCrypted" }.Where(c.Has).ToList();
        if (removed.Count > 0)
        {
            throw Fail($"{string.Join(", ", removed)} is not supported: write the password in cleartext, the script hashes every password itself.");
        }

        // 1. Required keys
        if (!c.Has("VeeamAdminPassword") || string.IsNullOrWhiteSpace(c.VeeamAdminPassword)) throw Fail("VeeamAdminPassword is required in seed mode.");
        if (!c.Has("Hostname") || string.IsNullOrWhiteSpace(c.Hostname)) throw Fail("Hostname is required in seed mode.");

        // 2. ApplianceType rules
        if (isVsa && c.ViaSingleDisk)
        {
            throw Fail("VIASingleDisk=true is only supported for ApplianceType='VIA', 'VIAiscsi', or 'VIAHR'. Current ApplianceType is 'VSA'.");
        }
        if (!isVsa)
        {
            foreach (var (key, value) in new[]
                     {
                         ("HighAvailabilityEnabled", c.HighAvailabilityEnabled),
                         ("ExternalManagersInstallationEnabled", c.ExternalManagersInstallationEnabled),
                         ("LicenseVBRTune", c.LicenseVbrTune),
                     })
            {
                if (value) throw Fail($"{key}=true is only supported for ApplianceType='VSA'. Current ApplianceType is '{c.ApplianceType}'.");
            }
            if (!string.IsNullOrWhiteSpace(c.DomainAddress))
            {
                throw Fail($"DomainAddress (domain join) is only supported for ApplianceType='VSA'. Current ApplianceType is '{c.ApplianceType}'.");
            }
        }

        // 3. Licence (plugin: uploaded content instead of a file in the 'license' folder)
        if (c.LicenseVbrTune)
        {
            if (c.LicenseBase64Invalid) throw Fail($"{SeedConfig.LicenseBase64Key} is not valid Base64.");
            if (c.License is null || c.License.Length == 0) throw Fail("LicenseVBRTune=true requires a licence file (upload the .lic file).");
            if (!string.IsNullOrWhiteSpace(c.LicenseFile) && (Regex.IsMatch(c.LicenseFile, @"[\\/]") || c.LicenseFile.Contains("..")))
            {
                throw Fail("LicenseFile must be a plain file name (no '/', '\\' or '..').");
            }
        }

        // 4. Hostname
        if (!Regex.IsMatch(c.Hostname, @"\A[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?\z", RegexOptions.IgnoreCase))
        {
            throw Fail("Hostname must be a single DNS label: letters, digits and hyphens, 1 to 63 characters, not starting or ending with a hyphen.");
        }
        if (!string.IsNullOrWhiteSpace(c.DomainAddress) && c.Hostname.Length > 15)
        {
            throw Fail("Hostname must be 15 characters or fewer when DomainAddress is set (Veeam domain join rule).");
        }

        // 5. SeedISO (the plugin keeps every build in its own folder: no "already exists" check)
        if (!Regex.IsMatch(c.SeedIso, @"\A[A-Za-z0-9._-]+\.iso\z", RegexOptions.IgnoreCase) || c.SeedIso.Contains(".."))
        {
            throw Fail("SeedISO must be a plain file name ending in .iso (letters, digits, '.', '_', '-'), with no folder.");
        }

        // 6. InstallMode (case-sensitive)
        if (c.InstallMode is not ("install" or "reinstall" or "none"))
        {
            throw Fail("InstallMode must be 'install', 'reinstall' or 'none'.");
        }

        // 7a. Static keys without UseDHCP
        var staticKeys = new[] { "StaticIP", "Subnet", "Gateway", "MacAddress", "InterfaceName" }.Where(c.Has).ToList();
        if (!c.Has("UseDHCP") && staticKeys.Count > 0)
        {
            throw Fail($"UseDHCP is not set but {string.Join(", ", staticKeys)} is present. Seed mode defaults to DHCP: set \"UseDHCP\": false to use the static IP, or \"UseDHCP\": true to ignore it.");
        }

        // 7. Static network
        if (!c.UseDhcp) ValidateStaticNetwork(c);

        // Accounts: veeamadmin, veeamso (when enabled), then Users[]
        var accounts = new List<Account>
        {
            new("VeeamAdminPassword", c.VeeamAdminPassword, c.VeeamAdminMfaSecretKey, "VeeamAdminMfaSecretKey", c.VeeamAdminIsTempPassword),
        };
        if (c.VeeamSoIsEnabled)
        {
            accounts.Add(new("VeeamSoPassword", c.VeeamSoPassword, c.VeeamSoMfaSecretKey, "VeeamSoMfaSecretKey", c.VeeamSoIsTempPassword));
        }

        // 14. Users[] structure
        var userRoles = isVsa
            ? new[] { "Host Administrator", "Security Officer", "User", "Service Account" }
            : new[] { "Host Administrator", "Security Officer", "User" };
        var names = new List<string>();
        var u = 0;
        foreach (var token in c.Users)
        {
            var at = $"Users[{u}]";
            if (token is not JObject user) throw Fail($"{at} must be an object.");
            var props = new HashSet<string>(user.Properties().Select(p => p.Name), Ci);
            JToken? P(string name) => user.GetValue(name, StringComparison.OrdinalIgnoreCase);
            string S(string name) => PsCompat.ToPsString(P(name));

            foreach (var req in new[] { "name", "password", "role" })
            {
                if (!props.Contains(req) || string.IsNullOrWhiteSpace(S(req))) throw Fail($"{at}.{req} is required.");
            }
            if (props.Contains("isPasswordCrypted"))
            {
                throw Fail($"{at}.isPasswordCrypted is not accepted: write the password in cleartext, the script hashes every password itself.");
            }
            foreach (var b in new[] { "isTempPassword", "isMfaEnabled" })
            {
                if (props.Contains(b) && P(b)?.Type != JTokenType.Boolean) throw Fail($"{at}.{b} must be a JSON boolean (true/false).");
            }
            var name = S("name");
            var role = S("role");
            if (Ci.Equals(name, "veeamadmin") || Ci.Equals(name, "veeamso")) throw Fail($"{at}.name cannot be veeamadmin or veeamso.");
            if (names.Contains(name, Ci)) throw Fail($"{at}.name is used by another entry in Users.");
            names.Add(name);
            if (!userRoles.Contains(role, StringComparer.Ordinal))
            {
                throw Fail($"{at}.role must be one of: {string.Join(", ", userRoles)} (for ApplianceType '{c.ApplianceType}').");
            }
            if (role == "Security Officer" && !c.VeeamSoIsEnabled) throw Fail($"{at}.role 'Security Officer' requires VeeamSoIsEnabled=true.");
            var mfaRole = role is "Host Administrator" or "Security Officer";
            if (!mfaRole && (props.Contains("isMfaEnabled") || props.Contains("mfaSecretKey")))
            {
                throw Fail($"{at}.isMfaEnabled and {at}.mfaSecretKey are only allowed for the Host Administrator and Security Officer roles.");
            }
            if (role == "Security Officer" && props.Contains("isMfaEnabled") && (bool)P("isMfaEnabled")! == false)
            {
                throw Fail($"{at}.isMfaEnabled cannot be false for a Security Officer.");
            }
            var temp = props.Contains("isTempPassword") ? (bool)P("isTempPassword")! : role != "Service Account";
            if (props.Contains("vbrRoles"))
            {
                if (!isVsa) throw Fail($"{at}.vbrRoles is only supported for ApplianceType='VSA'.");
                if (role is not ("Host Administrator" or "User")) throw Fail($"{at}.vbrRoles is only allowed for the Host Administrator and User roles.");
                if (role == "Host Administrator"
                    && PsCompat.ToList(P("vbrRoles")).Any(r => !Ci.Equals(PsCompat.ToPsString(r), "Backup Administrator")))
                {
                    throw Fail($"{at}.vbrRoles can only contain 'Backup Administrator' for a Host Administrator.");
                }
            }
            if (props.Contains("apiKeys"))
            {
                if (role != "Host Administrator") throw Fail($"{at}.apiKeys is only allowed for the Host Administrator role.");
                var k = 0;
                foreach (var keyToken in PsCompat.ToList(P("apiKeys")))
                {
                    if (keyToken is not JObject key) throw Fail($"{at}.apiKeys[{k}] must be an object.");
                    var keyProps = new HashSet<string>(key.Properties().Select(p => p.Name), Ci);
                    foreach (var req in new[] { "value", "name", "scopes", "validForDays" })
                    {
                        if (!keyProps.Contains(req)) throw Fail($"{at}.apiKeys[{k}].{req} is required.");
                    }
                    k++;
                }
            }
            accounts.Add(new($"{at}.password", S("password"), props.Contains("mfaSecretKey") ? S("mfaSecretKey") : "", $"{at}.mfaSecretKey", temp));
            u++;
        }

        // 8. Passwords and 9. MFA keys. PowerShell hashtable keys are case-insensitive.
        var seen = new Dictionary<string, string>(Ci);
        foreach (var acc in accounts)
        {
            if (acc.Temp && string.IsNullOrEmpty(acc.Password)) throw Fail($"{acc.Key} is required when its isTempPassword is true (Veeam rule).");
            if (!string.IsNullOrEmpty(acc.Password))
            {
                if (Regex.IsMatch(acc.Password, @"\A\$(1|2[abxy]?|5|6|7|y|gy)\$", RegexOptions.IgnoreCase))
                {
                    throw Fail($"{acc.Key} looks like a crypt hash: write the cleartext password, the script hashes it.");
                }
                CheckPassword(acc.Key, acc.Password);
                if (seen.TryGetValue(acc.Password, out var other)) throw Fail($"{acc.Key} is the same as {other}; Veeam requires different passwords.");
                seen[acc.Password] = acc.Key;
            }
            if (!string.IsNullOrWhiteSpace(acc.MfaKey))
            {
                if (!Regex.IsMatch(acc.MfaKey, @"\A[A-Za-z2-7]{16}\z")) throw Fail($"{acc.MfaKeyName} must be 16 Base32 characters (A-Z, 2-7).");
                if (acc.Temp) throw Fail($"{acc.MfaKeyName} cannot be used together with a temporary password (isTempPassword=true).");
            }
        }

        // 10. Recovery token
        if (c.VeeamSoIsEnabled && !string.IsNullOrWhiteSpace(c.VeeamSoRecoveryToken)
            && !Guid.TryParseExact(c.VeeamSoRecoveryToken, "D", out _))
        {
            throw Fail("VeeamSoRecoveryToken must be a GUID in 8-4-4-4-12 hexadecimal form without braces (New-Guid).");
        }

        // 11. Domain join
        var otp = !string.IsNullOrWhiteSpace(c.DomainOneTimePassword);
        var krb = !string.IsNullOrWhiteSpace(c.DomainKerberosTicketBase64);
        if (string.IsNullOrWhiteSpace(c.DomainAddress))
        {
            if (otp || krb || !string.IsNullOrWhiteSpace(c.DomainComputerOU))
            {
                throw Fail("DomainOneTimePassword, DomainKerberosTicketBase64 and DomainComputerOU require DomainAddress.");
            }
        }
        else if (otp == krb)
        {
            throw Fail("DomainAddress needs exactly one of DomainOneTimePassword or DomainKerberosTicketBase64.");
        }

        // 12. Timeouts
        if (c.HighAvailabilityTimeout <= 0) throw Fail("HighAvailabilityTimeout must be a positive number of seconds.");
        if (c.ExternalManagersInstallationTimeout <= 0) throw Fail("ExternalManagersInstallationTimeout must be a positive number of seconds.");
        if (c.ExternalManagersInstallationTimeout > 604800) throw Fail("ExternalManagersInstallationTimeout must be 604800 seconds (7 days) or less.");

        // 13. Hardened repository without Security Officer
        if (c.ApplianceType == "VIAHR" && !c.VeeamSoIsEnabled)
        {
            if (!c.VeeamAdminIsMfaEnabled) throw Fail("VeeamAdminIsMfaEnabled must be true for ApplianceType 'VIAHR' when VeeamSoIsEnabled is false (Veeam rule).");
            u = 0;
            foreach (var token in c.Users)
            {
                if (token is JObject user
                    && Ci.Equals(PsCompat.ToPsString(user.GetValue("role", StringComparison.OrdinalIgnoreCase)), "Host Administrator")
                    && user.GetValue("isMfaEnabled", StringComparison.OrdinalIgnoreCase) is { Type: JTokenType.Boolean } mfa
                    && (bool)mfa == false)
                {
                    throw Fail($"Users[{u}].isMfaEnabled must be true for ApplianceType 'VIAHR' when VeeamSoIsEnabled is false (Veeam rule).");
                }
                u++;
            }
        }
    }

    private static void ValidateStaticNetwork(SeedConfig c)
    {
        foreach (var (name, value) in new[] { ("StaticIP", c.StaticIp), ("Subnet", c.Subnet), ("Gateway", c.Gateway) })
        {
            if (string.IsNullOrWhiteSpace(value)) throw Fail($"{name} is required when UseDHCP is false.");
        }
        var hasMac = !string.IsNullOrWhiteSpace(c.MacAddress);
        var hasName = !string.IsNullOrWhiteSpace(c.InterfaceName);
        if (hasMac && hasName) throw Fail("Set MacAddress or InterfaceName, not both.");
        if (!hasMac && !hasName) throw Fail("MacAddress (or, experimental, InterfaceName) is required when UseDHCP is false.");
        if (c.DnsServers.Count == 0) throw Fail("DNSServers needs at least one entry when UseDHCP is false.");
        if (!IsIPv4(c.StaticIp)) throw Fail("StaticIP is not a valid IPv4 address.");
        if (!IsIPv4(c.Gateway)) throw Fail("Gateway is not a valid IPv4 address.");
        for (var i = 0; i < c.DnsServers.Count; i++)
        {
            if (!IsIPv4(c.DnsServers[i])) throw Fail($"DNSServers[{i}] is not a valid IPv4 address.");
        }
        var prefix = PrefixLength(c.Subnet);
        var mask = prefix == 0 ? 0u : uint.MaxValue << (32 - prefix);
        var ip = ToUInt(c.StaticIp);
        var gw = ToUInt(c.Gateway);
        if ((ip & mask) != (gw & mask)) throw Fail("Gateway is not inside the StaticIP/Subnet network.");
        if (c.StaticIp == c.Gateway) throw Fail("Gateway must differ from StaticIP.");
        if (prefix <= 30)
        {
            var hostBits = ip & ~mask;
            if (hostBits == 0 || hostBits == ~mask) throw Fail("StaticIP is the network or broadcast address of its subnet.");
        }
        if (hasMac && !Regex.IsMatch(c.MacAddress, @"\A([0-9A-Fa-f]{2}:){5}[0-9A-Fa-f]{2}\z"))
        {
            throw Fail("MacAddress must be six hexadecimal pairs separated by ':' (for example 00:50:56:00:00:01).");
        }
        if (hasName && (!c.InterfaceNameIsString || !Regex.IsMatch(c.InterfaceName, @"\A[A-Za-z0-9._-]{1,15}\z") || c.InterfaceName is "." or ".."))
        {
            throw Fail("InterfaceName must be 1 to 15 characters: letters, digits, '.', '_' or '-' (for example eth0 or ens192).");
        }
    }

    /// <summary>Test-SeedPassword: Veeam 13.2 password policy.</summary>
    public static void CheckPassword(string key, string value)
    {
        if (Regex.IsMatch(value, @"[\x00-\x1F\x7F-\x9F]")) throw Fail($"{key} contains a control character, which would break the cloud-init user-data.");
        if (value.Length < 15) throw Fail($"{key} does not meet the {PasswordRule} (too short).");
        if (!Regex.IsMatch(value, "[A-Z]")) throw Fail($"{key} does not meet the {PasswordRule} (no upper case).");
        if (!Regex.IsMatch(value, "[a-z]")) throw Fail($"{key} does not meet the {PasswordRule} (no lower case).");
        if (!Regex.IsMatch(value, "[0-9]")) throw Fail($"{key} does not meet the {PasswordRule} (no digit).");
        if (!Regex.IsMatch(value, "[^A-Za-z0-9]")) throw Fail($"{key} does not meet the {PasswordRule} (no special character).");

        var run = 0;
        var prev = '\0';
        foreach (var ch in value)
        {
            var cls = ch is >= 'A' and <= 'Z' ? 'U' : ch is >= 'a' and <= 'z' ? 'L' : ch is >= '0' and <= '9' ? 'D' : 'S';
            if (cls == prev) run++; else { run = 1; prev = cls; }
            if (run > 4) throw Fail($"{key} does not meet the {PasswordRule} (more than 4 consecutive characters of the same class).");
        }
    }

    /// <summary>Test-IPv4Address.</summary>
    public static bool IsIPv4(string? value)
    {
        const string octet = @"(25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)";
        if (string.IsNullOrWhiteSpace(value) || !Regex.IsMatch(value, $@"\A{octet}(\.{octet}){{3}}\z")) return false;
        return IPAddress.TryParse(value, out var parsed) && parsed.AddressFamily == AddressFamily.InterNetwork;
    }

    /// <summary>ConvertTo-PrefixLength: 255.255.255.0 gives 24.</summary>
    public static int PrefixLength(string mask)
    {
        if (!Regex.IsMatch(mask, @"\A\d{1,3}(\.\d{1,3}){3}\z")) throw Fail("Subnet must be a dotted mask such as 255.255.255.0.");
        var bits = "";
        foreach (var octet in mask.Split('.'))
        {
            var n = int.Parse(octet, System.Globalization.CultureInfo.InvariantCulture);
            if (n > 255) throw Fail("Subnet must be a dotted mask such as 255.255.255.0.");
            bits += Convert.ToString(n, 2).PadLeft(8, '0');
        }
        if (!Regex.IsMatch(bits, @"\A1*0*\z")) throw Fail("Subnet is not a contiguous mask (all 1 bits must come before the 0 bits).");
        var prefix = bits.IndexOf('0') < 0 ? 32 : bits.IndexOf('0');
        if (prefix < 1) throw Fail("Subnet 0.0.0.0 is not a usable mask.");
        return prefix;
    }

    private static uint ToUInt(string ip)
    {
        var b = IPAddress.Parse(ip).GetAddressBytes();
        return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
    }

    private static SeedValidationException Fail(string message) => new(message);
}
