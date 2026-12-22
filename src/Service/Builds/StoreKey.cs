using System.Security.Cryptography;
using System.Text;
using AutodeployVspc.Service.Hosting;

namespace AutodeployVspc.Service.Builds;

/// <summary>
/// The AES-256 key that seals the stored seed ISOs. Kept in store.key, protected with
/// DPAPI (LocalMachine scope): the file is useless when copied to another machine.
/// Losing it only makes the stored builds unreadable.
/// </summary>
public sealed class StoreKey
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("AutodeployVspc.BuildStore.v1");
    private readonly PluginPaths _paths;
    private readonly Security.StorageGuard _guard;
    private readonly object _lock = new();
    private byte[]? _key;

    public StoreKey(PluginPaths paths, Security.StorageGuard guard)
    {
        _paths = paths;
        _guard = guard;
    }

    public byte[] Get()
    {
        lock (_lock)
        {
            return _key ??= LoadOrCreate();
        }
    }

    public void Forget()
    {
        lock (_lock)
        {
            if (_key is not null) CryptographicOperations.ZeroMemory(_key);
            _key = null;
        }
    }

    private byte[] LoadOrCreate()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("The build store needs Windows DPAPI (the plugin runs on the VSPC server).");
        }
        _guard.EnsureSecured();

        if (File.Exists(_paths.KeyFile))
        {
            return ProtectedData.Unprotect(File.ReadAllBytes(_paths.KeyFile), Entropy, DataProtectionScope.LocalMachine);
        }

        var key = RandomNumberGenerator.GetBytes(32);
        var sealedKey = ProtectedData.Protect(key, Entropy, DataProtectionScope.LocalMachine);
        var temp = _paths.KeyFile + ".tmp";
        File.WriteAllBytes(temp, sealedKey);
        FileMove.New(temp, _paths.KeyFile);
        return key;
    }
}
