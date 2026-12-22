using AutodeployVspc.Service.Hosting;
using Veeam.VSPC.Plugin.SDK.Data.Migration;

namespace AutodeployVspc.Service.Deployments;

/// <summary>
/// Follows the deployments every few seconds: syncs their state from the engine, takes the
/// builds back from the engine when a run ends, runs the VSPC attachment of a successful one,
/// and deletes a deployment's kept secrets Deployments:SecretsDays after it ended.
/// </summary>
public sealed class DeploymentMonitor : BackgroundService
{
    private readonly DeploymentService _service;
    private readonly IPluginDataImportState _import;
    private readonly ILogger<DeploymentMonitor> _logger;
    private readonly TimeSpan _interval;
    private readonly TimeSpan _secretsLifetime;

    public DeploymentMonitor(DeploymentService service, IPluginDataImportState import, IConfiguration configuration, ILogger<DeploymentMonitor> logger)
    {
        _service = service;
        _import = import;
        _logger = logger;
        _interval = TimeSpan.FromSeconds(Math.Max(1, configuration.GetValue("Deployments:MonitorSeconds", 5)));
        _secretsLifetime = TimeSpan.FromDays(Math.Max(0, configuration.GetValue("Deployments:SecretsDays", 7)));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await _import.WaitUntilCompleteAsync(stoppingToken).ConfigureAwait(false);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _service.MonitorAsync(_secretsLifetime, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Deployment monitor pass failed.");
            }
            try
            {
                await Task.Delay(_interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
