using AutodeployVspc.Service.Engine;
using AutodeployVspc.Service.Security;
using Veeam.VSPC.Plugin.SDK.Data.Migration;
using Veeam.VSPC.Plugin.SDK.Status;

namespace AutodeployVspc.Service.Hosting;

/// <summary>What the plugin's card in VSPC says. Local state only: VSPC asks every few seconds.</summary>
public sealed class StatusSource : IPluginStatusSource
{
    public const string ImportFailedCode = "autodeploy.import-failed";
    public const string StorageNotSecuredCode = "autodeploy.storage-not-secured";
    public const string EngineStoppedCode = "autodeploy.engine-stopped";

    private readonly IEngine _engine;
    private readonly StorageGuard _guard;
    private readonly IPluginDataImportState _import;

    public StatusSource(IEngine engine, StorageGuard guard, IPluginDataImportState import)
    {
        _engine = engine;
        _guard = guard;
        _import = import;
    }

    public ValueTask<PluginStatusReport> GetStatusAsync(CancellationToken ct = default)
    {
        var issues = new List<PluginStatusIssue>();
        if (_import.Error is { Length: > 0 } error)
        {
            issues.Add(new(ImportFailedCode, $"The data of version 2.x could not be imported: {error}", PluginIssueLevel.Error, null));
        }
        if (_guard.Failed)
        {
            issues.Add(new(StorageNotSecuredCode, "The access to the plugin's data folder could not be restricted: builds and deployments are unavailable. See the plugin log.", PluginIssueLevel.Error, null));
        }
        if (_engine.State == EngineState.Restarting && _engine.LastError is { Length: > 0 } engineError)
        {
            issues.Add(new(EngineStoppedCode, $"The deployment engine stopped and is started again: {engineError}", PluginIssueLevel.Warning, null));
        }
        return ValueTask.FromResult(issues.Count == 0
            ? PluginStatusReport.Configured("The plugin is ready.")
            : PluginStatusReport.ConfiguredWithIssues("The plugin has problems.", issues.ToArray()));
    }
}
