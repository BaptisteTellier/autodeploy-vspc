using AutodeployVspc.Service.Security;
using Veeam.VSPC.Plugin.SDK.Data.Migration;

namespace AutodeployVspc.Service.Hosting;

/// <summary>
/// Copies the data of the plugin's 2.x versions (%ProgramData%\AutodeployVspc) to the data folder that
/// VSPC 9.4 gives the plugin: the build history and its key, the deployments, the engine's connections
/// and history. The old folder is only read. The copy can start again at any point: the marker is
/// written last, and the API and the engine stay closed until then.
/// Any user of the server can create a folder in %ProgramData%: the import is offered once, at the first
/// start of an empty 3.x, and takes only what SYSTEM, an administrator or the service account owns.
/// </summary>
public sealed class LegacyDataImporter : IPluginLegacyDataImporter
{
    /// <summary>What a 2.x run left in clear for the engine (builds handed to a run, licences): never copied.</summary>
    private static readonly string[] EngineLeftovers = { "output", "license" };

    private readonly PluginPaths _paths;
    private readonly StorageGuard _guard;
    private readonly ILogger<LegacyDataImporter> _logger;

    public LegacyDataImporter(PluginPaths paths, StorageGuard guard, ILogger<LegacyDataImporter> logger)
    {
        _paths = paths;
        _guard = guard;
        _logger = logger;
    }

    public string Name => "Autodeploy for VSPC 2.x";

    public Task<bool> IsPendingAsync(CancellationToken ct = default)
    {
        if (File.Exists(_paths.ImportMarker)) return Task.FromResult(false);
        var legacy = new DirectoryInfo(_paths.LegacyRoot);
        // The key is copied last: with a key here, the store is in use or the copy was complete.
        if (!legacy.Exists || File.Exists(_paths.KeyFile))
        {
            Directory.CreateDirectory(_paths.DataRoot);
            File.WriteAllText(_paths.ImportMarker, $"{DateTimeOffset.UtcNow:O} nothing to import");
            return Task.FromResult(false);
        }
        if (IsTrusted(legacy)) return Task.FromResult(true);
        _logger.LogError("{Folder} is not imported: it is a link, or it does not belong to SYSTEM, the Administrators group or the service account.", _paths.LegacyRoot);
        return Task.FromResult(false);
    }

    public Task ImportAsync(CancellationToken ct = default)
    {
        _guard.EnsureSecured();
        var files = 0;
        foreach (var folder in new[] { "builds", "deployments", "engine" })
        {
            files += Copy(new DirectoryInfo(Path.Combine(_paths.LegacyRoot, folder)), Path.Combine(_paths.Root, folder),
                folder == "engine" ? EngineLeftovers : Array.Empty<string>(), ct);
        }
        var key = new FileInfo(Path.Combine(_paths.LegacyRoot, "store.key"));
        if (key.Exists && IsTrusted(key))
        {
            // Under another name first: a key that exists is a whole key. It never replaces one.
            key.CopyTo(_paths.KeyFile + ".tmp", overwrite: true);
            FileMove.New(_paths.KeyFile + ".tmp", _paths.KeyFile);
            files++;
        }
        File.WriteAllText(_paths.ImportMarker, $"{DateTimeOffset.UtcNow:O} {files} file(s) from {_paths.LegacyRoot}");
        _logger.LogInformation("Imported {Files} file(s) of version 2.x from {Folder}. The old folder is unchanged.", files, _paths.LegacyRoot);
        return Task.CompletedTask;
    }

    private static bool IsTrusted(FileSystemInfo entry)
    {
        if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        return !OperatingSystem.IsWindows() || FolderAccess.IsOwnedByAdministrators(entry);
    }

    private int Copy(DirectoryInfo from, string to, IReadOnlyCollection<string> except, CancellationToken ct)
    {
        if (!from.Exists) return 0;
        if (!IsTrusted(from))
        {
            _logger.LogWarning("{Folder} is not imported: another user owns it, or it is a link.", from.FullName);
            return 0;
        }
        Directory.CreateDirectory(to);
        var count = 0;
        foreach (var file in from.EnumerateFiles())
        {
            ct.ThrowIfCancellationRequested();
            if (!IsTrusted(file))
            {
                _logger.LogWarning("{File} is not imported: another user owns it, or it is a link.", file.FullName);
                continue;
            }
            file.CopyTo(Path.Combine(to, file.Name), overwrite: true);
            count++;
        }
        foreach (var dir in from.EnumerateDirectories().Where(d => !except.Contains(d.Name, StringComparer.OrdinalIgnoreCase)))
        {
            count += Copy(dir, Path.Combine(to, dir.Name), Array.Empty<string>(), ct);
        }
        return count;
    }
}

public static class PluginDataImportStateExtensions
{
    /// <summary>Background work on the plugin's data waits here until the import is over.</summary>
    public static async Task WaitUntilCompleteAsync(this IPluginDataImportState import, CancellationToken cancellationToken)
    {
        while (!import.IsComplete) await Task.Delay(500, cancellationToken).ConfigureAwait(false);
    }
}
