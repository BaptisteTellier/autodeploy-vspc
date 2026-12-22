using System.Text.Json;
using AutodeployVspc.Service.Hosting;
using AutodeployVspc.Service.Security;

namespace AutodeployVspc.Service.Deployments;

/// <summary>
/// Where each saved hypervisor connection keeps its installer ISOs (connection-isos.json). The engine records how to
/// sign in, not where things are on the host; no secret here.
/// </summary>
public sealed class ConnectionIsoStore
{
    /// <summary>The field that names the place of the ISOs, per hypervisor.</summary>
    public static readonly IReadOnlyDictionary<string, string> Fields = new Dictionary<string, string>
    {
        ["proxmox"] = "pve_iso_storage", ["vsphere"] = "vs_iso_datastore", ["hyperv"] = "hv_iso_path",
        ["xcpng"] = "xen_iso_sr", ["workstation"] = "ws_iso_dir",
    };

    private readonly PluginPaths _paths;
    private readonly StorageGuard _guard;
    private readonly object _lock = new();

    public ConnectionIsoStore(PluginPaths paths, StorageGuard guard)
    {
        _paths = paths;
        _guard = guard;
    }

    private string FilePath => Path.Combine(_paths.Root, "connection-isos.json");

    public IReadOnlyDictionary<string, string> All()
    {
        lock (_lock) return Read();
    }

    /// <summary>An empty path forgets it.</summary>
    public void Set(string connection, string? path)
    {
        lock (_lock)
        {
            var all = Read();
            if (string.IsNullOrWhiteSpace(path) ? !all.Remove(connection) : all.TryGetValue(connection, out var old) && old == path.Trim()) return;
            if (!string.IsNullOrWhiteSpace(path)) all[connection] = path.Trim();
            _guard.EnsureSecured();
            File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(all));
            FileMove.Replace(FilePath + ".tmp", FilePath);
        }
    }

    private Dictionary<string, string> Read()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FilePath)) ?? new();
        }
        catch (JsonException)
        {
            // Unreadable: the administrator types the path again.
        }
        return new();
    }
}
