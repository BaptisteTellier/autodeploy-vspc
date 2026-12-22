using AutodeployVspc.Service;
using AutodeployVspc.Service.Api;
using AutodeployVspc.Service.Appliances;
using AutodeployVspc.Service.Builds;
using AutodeployVspc.Service.Deployments;
using AutodeployVspc.Service.Engine;
using AutodeployVspc.Service.Hosting;
using AutodeployVspc.Service.Security;
using AutodeployVspc.Service.Vspc;
using Veeam.VSPC.Plugin.SDK.Data.Migration;
using Veeam.VSPC.Plugin.SDK.Endpoints;
using Veeam.VSPC.Plugin.SDK.Hosting;
using Veeam.VSPC.Plugin.SDK.Status;

var builder = WebApplication.CreateBuilder(args);

// The SDK's host: the port of the manifest with mutual TLS (VSPC's certificate only), registration,
// VSPC users and services, audit log, rotating log files.
builder.AddVspcPlugin();

// The largest request is a seed configuration with its licence file.
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 4 * 1024 * 1024);

builder.Services.AddPortalAdministratorPolicy();
builder.Services.AddSingleton<ITenantDirectory, VspcTenantDirectory>();

// The local data: its folders, their access rights, the import from version 2.x and the purge.
builder.Services.AddSingleton<PluginPaths>();
builder.Services.AddSingleton<StorageGuard>();
builder.Services.AddPluginLegacyDataImporter<LegacyDataImporter>();
builder.Services.AddSingleton<IPluginLocalDataOwner, LocalDataOwner>();
builder.Services.AddSingleton<IPluginStatusSource, StatusSource>();

builder.Services.AddSingleton<PluginSettingsStore>();
builder.Services.AddSingleton<IReleases, GitHubReleases>();

builder.Services.AddSingleton<StoreKey>();
builder.Services.AddSingleton<BuildStore>();
builder.Services.AddHostedService<BuildRetentionService>();

// Deployments: the engine (autodeploy-web.exe, child process), the plugin's records and vaults,
// the VSPC attachment, and the monitor that follows the runs.
builder.Services.AddSingleton<EngineHost>();
builder.Services.AddSingleton<IEngine>(sp => sp.GetRequiredService<EngineHost>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<EngineHost>());
builder.Services.AddSingleton<EngineOutputs>();
builder.Services.AddSingleton<DeploymentStore>();
builder.Services.AddSingleton<DeploymentSecrets>();
builder.Services.AddSingleton<ConnectionIsoStore>();
// Backup servers that VSPC manages, through its REST API Proxying.
builder.Services.AddSingleton<IVbrProxy, VbrProxy>();
builder.Services.AddSingleton<VbrRelay>();
builder.Services.AddSingleton<IVspcAttach, VspcAttach>();
builder.Services.AddSingleton<DeploymentService>();
builder.Services.AddHostedService<DeploymentMonitor>();

// Appliance Management: the Host Management API of the appliances (port 10443).
builder.Services.AddSingleton<ApplianceStore>();
builder.Services.AddSingleton<IHostClient, HostClient>();

var app = builder.Build();

// Health, readiness, logs, purge and the package files, for VSPC only. Not ready until the 2.x data is
// imported, so that an empty history is never shown for a full one.
app.UseVspcPlugin(readinessProbe: services =>
    Task.FromResult(services.GetRequiredService<IPluginDataImportState>().IsComplete));

// The API of the UI, Portal Administrators only (the policy is on each group).
SeedApi.Map(app);
DeployApi.Map(app);
ApplianceApi.Map(app);
SettingsApi.Map(app);
AboutApi.Map(app);

// Also answers --export-openapi, with which the build writes api.json.
app.RunVspcPlugin(args);

/// <summary>Entry point, visible to the integration tests.</summary>
public partial class Program;
