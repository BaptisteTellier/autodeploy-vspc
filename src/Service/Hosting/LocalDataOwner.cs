using AutodeployVspc.Service.Builds;
using AutodeployVspc.Service.Engine;
using AutodeployVspc.Service.Security;
using Veeam.VSPC.Plugin.SDK.Endpoints;

namespace AutodeployVspc.Service.Hosting;

/// <summary>
/// The purge (VSPC, when an administrator uninstalls the plugin with its data): stops the engine, which
/// holds its databases open, and forgets the store key; the SDK then empties the "data" folder.
/// </summary>
public sealed class LocalDataOwner : IPluginLocalDataOwner
{
    private readonly EngineHost _engine;
    private readonly StoreKey _key;
    private readonly StorageGuard _guard;

    public LocalDataOwner(EngineHost engine, StoreKey key, StorageGuard guard)
    {
        _engine = engine;
        _key = key;
        _guard = guard;
    }

    public async Task ReleaseLocalDataAsync(CancellationToken ct = default)
    {
        await _engine.PauseAsync(ct).ConfigureAwait(false);
        _key.Forget();
        _guard.Reset();
    }

    public Task RestoreLocalDataAsync(CancellationToken ct = default)
    {
        _key.Forget(); // a request may have read it during the purge
        _guard.Reset();
        _engine.Resume();
        return Task.CompletedTask;
    }
}
