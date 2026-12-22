using System.Text.Json;
using System.Text.Json.Nodes;
using AutodeployVspc.Service.Security;

namespace AutodeployVspc.Service.Hosting;

/// <summary>
/// What the plugin shows, chosen on its Getting Started page. Only the display: a hidden feature keeps its data and its API.
/// </summary>
public sealed record PluginSettings
{
    // Each page: used or not, and with an entry in the portal's Home menu or not.
    public bool SeedIso { get; init; } = true;
    public bool SeedIsoInMenu { get; init; } = true;
    public bool Deployments { get; init; } = true;
    public bool DeploymentsInMenu { get; init; } = true;
    /// <summary>The Appliance Management page.</summary>
    public bool Management { get; init; } = true;
    public bool ManagementInMenu { get; init; } = true;
}

/// <summary>settings.json in the data folder. Everything is shown until it is written.</summary>
public sealed class PluginSettingsStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly PluginPaths _paths;
    private readonly StorageGuard _guard;
    private readonly ILogger<PluginSettingsStore> _logger;
    private readonly object _lock = new();

    public PluginSettingsStore(PluginPaths paths, StorageGuard guard, ILogger<PluginSettingsStore> logger)
    {
        _paths = paths;
        _guard = guard;
        _logger = logger;
    }

    private string File => Path.Combine(_paths.Root, "settings.json");

    public PluginSettings Get()
    {
        lock (_lock)
        {
            try
            {
                if (System.IO.File.Exists(File))
                {
                    var json = System.IO.File.ReadAllText(File);
                    var settings = JsonSerializer.Deserialize<PluginSettings>(json, Json) ?? new PluginSettings();
                    // Up to 3.3.1 one switch hid all the entries of the menu.
                    return JsonNode.Parse(json) is JsonObject old && old["seedIsoInMenu"] is null && old["showInPortalMenu"]?.GetValue<bool>() == false
                        ? settings with { SeedIsoInMenu = false, DeploymentsInMenu = false, ManagementInMenu = false }
                        : settings;
                }
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(e, "The plugin settings could not be read: everything is shown.");
            }
            return new PluginSettings();
        }
    }

    public void Save(PluginSettings settings)
    {
        lock (_lock)
        {
            _guard.EnsureSecured();
            System.IO.File.WriteAllText(File + ".tmp", JsonSerializer.Serialize(settings, Json));
            FileMove.Replace(File + ".tmp", File);
        }
    }
}
