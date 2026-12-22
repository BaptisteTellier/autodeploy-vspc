using AutodeployVspc.Service.Hosting;
using Veeam.VSPC.Plugin.SDK.Data.Migration;

namespace AutodeployVspc.Service.Builds;

/// <summary>Applies the retention rules at start-up and then every hour.</summary>
public sealed class BuildRetentionService : BackgroundService
{
    private readonly BuildStore _store;
    private readonly IPluginDataImportState _import;
    private readonly IConfiguration _configuration;
    private readonly ILogger<BuildRetentionService> _logger;

    public BuildRetentionService(BuildStore store, IPluginDataImportState import, IConfiguration configuration, ILogger<BuildRetentionService> logger)
    {
        _store = store;
        _import = import;
        _configuration = configuration;
        _logger = logger;
    }

    public static (int MaxBuilds, TimeSpan MaxAge) Limits(IConfiguration configuration) => (
        configuration.GetValue("Storage:MaxBuilds", 50),
        TimeSpan.FromDays(configuration.GetValue("Storage:MaxAgeDays", 30)));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await _import.WaitUntilCompleteAsync(stoppingToken).ConfigureAwait(false);
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        do
        {
            try
            {
                var (maxBuilds, maxAge) = Limits(_configuration);
                _store.ApplyRetention(maxBuilds, maxAge);
            }
            catch (Exception e)
            {
                _logger.LogWarning(e, "Build retention failed.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}
