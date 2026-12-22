using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AutodeployVspc.Service.Hosting;
using AutodeployVspc.Service.Builds;

namespace AutodeployVspc.Service.Deployments;

/// <summary>Secrets typed for one deployment (never shown again, never logged).</summary>
public sealed record DeploymentSecretValues
{
    /// <summary>VSA admin password per build id, for builds whose secrets were not kept.</summary>
    public Dictionary<string, string> AdminPasswords { get; init; } = new();
    /// <summary>Cloud Connect tenant password for the VSPC attachment.</summary>
    public string? CloudConnectPassword { get; init; }
    /// <summary>Password of the VBR account used for the attachment, when it is not in the build's vault.</summary>
    public string? VbrPassword { get; init; }

    public bool IsEmpty => AdminPasswords.Count == 0 && CloudConnectPassword is null && VbrPassword is null;
}

/// <summary>
/// deployments\&lt;id&gt;.secrets.enc: the values above, sealed with AES-256-GCM and the build
/// store key (DPAPI), the deployment id as associated data. Kept while a retry, re-wire or
/// the VSPC attachment may need them; deleted with the deployment, or by the monitor once the
/// deployment has been finished for Deployments:SecretsDays (7 by default).
/// </summary>
public sealed class DeploymentSecrets
{
    private static readonly byte[] Magic = "ADS1"u8.ToArray();
    private readonly PluginPaths _paths;
    private readonly StoreKey _key;

    public DeploymentSecrets(PluginPaths paths, StoreKey key)
    {
        _paths = paths;
        _key = key;
    }

    private string PathOf(string id) => Path.Combine(_paths.Deployments, id + ".secrets.enc");

    public void Save(string id, DeploymentSecretValues values)
    {
        if (!DeploymentStore.IsValidId(id)) throw new ArgumentException("Invalid deployment id.", nameof(id));
        if (values.IsEmpty)
        {
            Delete(id);
            return;
        }
        var plain = JsonSerializer.SerializeToUtf8Bytes(values);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var cipher = new byte[plain.Length];
        using (var aes = new AesGcm(_key.Get(), 16))
        {
            aes.Encrypt(nonce, plain, cipher, tag, Encoding.ASCII.GetBytes(id));
        }
        CryptographicOperations.ZeroMemory(plain);
        Directory.CreateDirectory(_paths.Deployments);
        var path = PathOf(id);
        File.WriteAllBytes(path + ".tmp", Magic.Concat(nonce).Concat(tag).Concat(cipher).ToArray());
        FileMove.Replace(path + ".tmp", path);
    }

    public DeploymentSecretValues Get(string id)
    {
        if (!DeploymentStore.IsValidId(id)) return new DeploymentSecretValues();
        var path = PathOf(id);
        if (!File.Exists(path)) return new DeploymentSecretValues();
        var data = File.ReadAllBytes(path);
        if (data.Length < 32 || !data.AsSpan(0, 4).SequenceEqual(Magic)) throw new CryptographicException("Unknown deployment secrets format.");
        var plain = new byte[data.Length - 32];
        using (var aes = new AesGcm(_key.Get(), 16))
        {
            aes.Decrypt(data.AsSpan(4, 12), data.AsSpan(32), data.AsSpan(16, 16), plain, Encoding.ASCII.GetBytes(id));
        }
        try
        {
            return JsonSerializer.Deserialize<DeploymentSecretValues>(plain) ?? new DeploymentSecretValues();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    public bool Exists(string id) => DeploymentStore.IsValidId(id) && File.Exists(PathOf(id));

    public void Delete(string id)
    {
        if (!DeploymentStore.IsValidId(id)) return;
        var path = PathOf(id);
        if (File.Exists(path)) File.Delete(path);
    }
}
