using System.Security.Cryptography;
using System.Text;

namespace AutodeployVspc.Seed;

/// <summary>
/// SHA-512 crypt ("$6$"), Ulrich Drepper's algorithm used by glibc and libxcrypt for
/// /etc/shadow. 5000 rounds (no "rounds=" field), password hashed as UTF-8.
/// Port of ConvertTo-Sha512Crypt (autodeploy.ps1). Same output as
/// "openssl passwd -6 -salt &lt;salt&gt; &lt;password&gt;".
/// </summary>
public static class Sha512Crypt
{
    private const string Itoa = "./0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";

    private static readonly int[] Order =
    {
        0, 21, 42, 22, 43, 1, 44, 2, 23, 3, 24, 45, 25, 46, 4, 47, 5, 26, 6, 27, 48,
        28, 49, 7, 50, 8, 29, 9, 30, 51, 31, 52, 10, 53, 11, 32, 12, 33, 54, 34, 55, 13,
        56, 14, 35, 15, 36, 57, 37, 58, 16, 59, 17, 38, 18, 39, 60, 40, 61, 19, 62, 20, 41,
    };

    /// <summary>A random 16-character salt from the crypt alphabet.</summary>
    public static string NewSalt()
    {
        var chars = new char[16];
        for (var i = 0; i < chars.Length; i++) chars[i] = Itoa[RandomNumberGenerator.GetInt32(64)];
        return new string(chars);
    }

    public static string Hash(string password, string? salt = null)
    {
        if (string.IsNullOrEmpty(salt)) salt = NewSalt();
        if (salt.Length > 16) salt = salt[..16];

        var p = Encoding.UTF8.GetBytes(password);
        var s = Encoding.UTF8.GetBytes(salt);
        using var ctx = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);

        // Digest B = H(password, salt, password)
        ctx.AppendData(p); ctx.AppendData(s); ctx.AppendData(p);
        var b = ctx.GetHashAndReset();

        // Digest A
        ctx.AppendData(p); ctx.AppendData(s);
        int n;
        for (n = p.Length; n > 64; n -= 64) ctx.AppendData(b);
        ctx.AppendData(b, 0, n);
        for (n = p.Length; n > 0; n >>= 1)
        {
            if ((n & 1) != 0) ctx.AppendData(b); else ctx.AppendData(p);
        }
        var a = ctx.GetHashAndReset();

        // P sequence
        for (var i = 0; i < p.Length; i++) ctx.AppendData(p);
        var dp = ctx.GetHashAndReset();
        var pSeq = new byte[p.Length];
        for (var i = 0; i < p.Length; i++) pSeq[i] = dp[i % 64];

        // S sequence
        for (var i = 0; i < 16 + a[0]; i++) ctx.AppendData(s);
        var ds = ctx.GetHashAndReset();
        var sSeq = new byte[s.Length];
        for (var i = 0; i < s.Length; i++) sSeq[i] = ds[i % 64];

        // 5000 rounds
        var c = a;
        for (var r = 0; r < 5000; r++)
        {
            if ((r & 1) != 0) ctx.AppendData(pSeq); else ctx.AppendData(c);
            if (r % 3 != 0) ctx.AppendData(sSeq);
            if (r % 7 != 0) ctx.AppendData(pSeq);
            if ((r & 1) != 0) ctx.AppendData(c); else ctx.AppendData(pSeq);
            c = ctx.GetHashAndReset();
        }

        var sb = new StringBuilder(86);
        for (var i = 0; i < Order.Length; i += 3)
        {
            var w = (c[Order[i]] << 16) | (c[Order[i + 1]] << 8) | c[Order[i + 2]];
            for (var k = 0; k < 4; k++) { sb.Append(Itoa[w & 0x3f]); w >>= 6; }
        }
        var last = (int)c[63];
        for (var k = 0; k < 2; k++) { sb.Append(Itoa[last & 0x3f]); last >>= 6; }
        return "$6$" + salt + "$" + sb;
    }
}
