using System.Security.Cryptography;

namespace AutodeployVspc.Seed;

/// <summary>
/// Fresh credentials for a new build form, as autodeploy-web does (FreshSeedSecrets):
/// two distinct compliant passwords, two distinct 16-character Base32 MFA keys and a
/// version-4 GUID recovery token. A new form never starts from public example values.
/// </summary>
public sealed record SeedSecrets(string AdminPassword, string SoPassword, string AdminMfa, string SoMfa, string RecoveryToken)
{
    // Ambiguous glyphs removed (same alphabets as autodeploy-web).
    private const string Upper = "ABCDEFGHJKLMNPQRSTUVWXYZ";
    private const string Lower = "abcdefghijkmnpqrstuvwxyz";
    private const string Digit = "23456789";
    private const string Symbol = "!@#$%^&*()-_=+";
    private const string Base32 = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static SeedSecrets Fresh()
    {
        var admin = Password();
        var so = Password();
        while (so == admin) so = Password();
        var adminMfa = MfaKey();
        var soMfa = MfaKey();
        while (soMfa == adminMfa) soMfa = MfaKey();
        return new SeedSecrets(admin, so, adminMfa, soMfa, Guid.NewGuid().ToString("D"));
    }

    /// <summary>A 20-character password that passes the Veeam policy.</summary>
    public static string Password()
    {
        const string all = Upper + Lower + Digit + Symbol;
        while (true)
        {
            var chars = new char[20];
            for (var i = 0; i < chars.Length; i++) chars[i] = all[RandomNumberGenerator.GetInt32(all.Length)];
            var candidate = new string(chars);
            try
            {
                SeedValidator.CheckPassword("password", candidate);
                return candidate;
            }
            catch (SeedValidationException)
            {
                // draw again
            }
        }
    }

    /// <summary>16 Base32 characters (80 random bits), the length the Veeam MFA check expects.</summary>
    public static string MfaKey()
    {
        var chars = new char[16];
        for (var i = 0; i < chars.Length; i++) chars[i] = Base32[RandomNumberGenerator.GetInt32(32)];
        return new string(chars);
    }

    /// <summary>A Host Management API key value: "vhmk_" and 64 hexadecimal characters.</summary>
    public static string ApiKey() => "vhmk_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
}
