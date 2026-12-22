namespace AutodeployVspc.Service.Security;

/// <summary>
/// Restricts the data folder (FolderAccess.Restrict) the first time a secret is about to be stored
/// or read there. When it cannot, the build store key and the deployment engine refuse to work: no
/// secret is written to a folder other users may read. A failure is tried again on the next call.
/// </summary>
public sealed class StorageGuard
{
    private readonly PluginPaths _paths;
    private readonly ILogger<StorageGuard> _logger;
    private readonly object _lock = new();
    private bool _secured;

    public StorageGuard(PluginPaths paths, ILogger<StorageGuard> logger)
    {
        _paths = paths;
        _logger = logger;
    }

    /// <summary>True when the last attempt failed.</summary>
    public bool Failed { get; private set; }

    public void EnsureSecured()
    {
        lock (_lock)
        {
            if (_secured) return;
            // ACLs do not apply on other systems (tests only: the store needs Windows).
            _secured = !OperatingSystem.IsWindows() || FolderAccess.Restrict(_paths.Root, _logger);
            Failed = !_secured;
        }
        if (!_secured)
        {
            throw new UnauthorizedAccessException(
                $"The plugin's data folder ({_paths.Root}) could not be restricted to SYSTEM, Administrators and the service account; see the plugin log. Secrets are not stored until it is.");
        }
    }

    /// <summary>The folder was emptied (purge): restrict it again before the next write.</summary>
    public void Reset()
    {
        lock (_lock) _secured = false;
    }
}
