using Veeam.VSPC.Plugin.SDK.Hosting;

namespace AutodeployVspc.Service;

/// <summary>
/// Folders of the plugin's local data, under the "data" folder of the data root that VSPC gives
/// the plugin (VSPC_PLUGIN_DATA_ROOT): the SDK's purge empties that folder and only that one.
/// </summary>
public sealed class PluginPaths
{
    public PluginPaths(IVspcPluginContext plugin, IConfiguration configuration)
    {
        DataRoot = VspcPluginPaths.GetDataRoot(plugin.PluginName);
        var legacy = configuration["Storage:LegacyRoot"];
        LegacyRoot = string.IsNullOrWhiteSpace(legacy)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AutodeployVspc")
            : Path.GetFullPath(legacy);
    }

    public string DataRoot { get; }
    public string Root => Path.Combine(DataRoot, "data");
    public string Builds => Path.Combine(Root, "builds");
    public string KeyFile => Path.Combine(Root, "store.key");
    /// <summary>DATA_DIR of the deployment engine (autodeploy-web): connections, deployment history, outputs of a run.</summary>
    public string Engine => Path.Combine(Root, "engine");
    /// <summary>The plugin's record of each deployment (tenant, author, builds used, VSPC attachment).</summary>
    public string Deployments => Path.Combine(Root, "deployments");

    /// <summary>Where the plugin kept its data up to version 2.x. Only read, never changed.</summary>
    public string LegacyRoot { get; }
    /// <summary>Written once the 2.x data is imported. Outside "data": a purge must not bring the old data back.</summary>
    public string ImportMarker => Path.Combine(DataRoot, "import-2.x.done");
}
