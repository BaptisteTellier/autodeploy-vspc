using System.Text;
using System.Text.Json;
using AutodeployVspc.Seed;
using AutodeployVspc.Service.Builds;
using AutodeployVspc.Service.Security;

namespace AutodeployVspc.Service.Api;

/// <summary>
/// The plugin REST API used by its UI (VSPC forwards the paths of api.json, which the build exports from these routes).
/// RPC style over POST, like the VSPC UI transport's <c>request</c> method.
/// </summary>
public static class SeedApi
{
    public sealed record IdRequest(string? Id);
    public sealed record TenantsRequest(string? Id, string[]? Tenants);

    public static void Map(WebApplication app)
    {
        var api = app.MapPluginApi("/api/v1");

        api.MapPost("/seed/defaults", Defaults);
        api.MapPost("/seed/secrets", Secrets);
        api.MapPost("/seed/validate", Validate);
        api.MapPost("/builds/list", List);
        api.MapPost("/builds/create", Create);
        api.MapPost("/builds/config", Config);
        api.MapPost("/builds/delete", Delete);
        api.MapPost("/builds/download", Download);
        api.MapPost("/builds/tenants", SetTenants);
        api.MapPost("/tenants/list", Tenants);
    }

    /// <summary>Seed-mode defaults (Set-SeedModeDefault) with fresh random secrets.</summary>
    private static IResult Defaults(IConfiguration configuration)
    {
        var s = SeedSecrets.Fresh();
        var (maxBuilds, maxAge) = BuildRetentionService.Limits(configuration);
        return Envelope.Data(new
        {
            autodeployVersion = SeedBuilder.AutodeployVersion,
            applianceTypes = SeedConfig.ApplianceTypes,
            retention = new { maxBuilds, maxAgeDays = (int)maxAge.TotalDays },
            config = new Dictionary<string, object?>
            {
                ["ApplianceType"] = "VSA",
                ["InstallMode"] = "install",
                ["Hostname"] = "",
                ["UseDHCP"] = true,
                ["VeeamAdminPassword"] = s.AdminPassword,
                ["VeeamAdminIsMfaEnabled"] = true,
                ["VeeamAdminMfaSecretKey"] = s.AdminMfa,
                ["VeeamAdminIsTempPassword"] = false,
                ["VeeamSoIsEnabled"] = true,
                ["VeeamSoPassword"] = s.SoPassword,
                ["VeeamSoIsMfaEnabled"] = true,
                ["VeeamSoMfaSecretKey"] = s.SoMfa,
                ["VeeamSoIsTempPassword"] = false,
                ["VeeamSoRecoveryToken"] = s.RecoveryToken,
                ["NtpServer"] = Array.Empty<string>(),
                ["NtpRunSync"] = false,
                ["NtpStrict"] = true,
                ["HighAvailabilityEnabled"] = false,
                ["HighAvailabilityTimeout"] = 28800,
                ["ExternalManagersInstallationEnabled"] = false,
                ["ExternalManagersInstallationTimeout"] = 1800,
                ["LicenseVBRTune"] = false,
                ["VIASingleDisk"] = false,
                ["Users"] = Array.Empty<object>(),
            },
        });
    }

    /// <summary>New random values for the secret fields (passwords, MFA keys, token, API key).</summary>
    private static IResult Secrets()
    {
        var s = SeedSecrets.Fresh();
        return Envelope.Data(new
        {
            veeamAdminPassword = s.AdminPassword,
            veeamAdminMfaSecretKey = s.AdminMfa,
            veeamSoPassword = s.SoPassword,
            veeamSoMfaSecretKey = s.SoMfa,
            veeamSoRecoveryToken = s.RecoveryToken,
            password = SeedSecrets.Password(),
            mfaSecretKey = SeedSecrets.MfaKey(),
            apiKey = SeedSecrets.ApiKey(),
        });
    }

    /// <summary>Runs every check without building: the form's Review step.</summary>
    private static async Task<IResult> Validate(HttpRequest request)
    {
        var json = await ReadBody(request);
        try
        {
            var config = SeedBuilder.Check(json);
            return Envelope.Data(new
            {
                valid = true,
                error = (string?)null,
                fileName = config.SeedIso,
                network = SeedBuilder.DescribeNetwork(config),
                warnings = config.Warnings,
            });
        }
        catch (SeedValidationException e)
        {
            return Envelope.Data(new { valid = false, error = e.Message, fileName = (string?)null, network = (string?)null, warnings = Array.Empty<string>() });
        }
    }

    /// <summary>The history, optionally only the builds of one tenant: <c>{ "tenantUid": "..." }</c>.</summary>
    private static async Task<IResult> List(HttpRequest request, BuildStore store)
    {
        var tenantUid = await ReadString(request, "tenantUid");
        IEnumerable<BuildInfo> builds = store.List();
        if (!string.IsNullOrEmpty(tenantUid))
        {
            builds = builds.Where(b => b.Tenants.Any(t => string.Equals(t.Uid, tenantUid, StringComparison.OrdinalIgnoreCase)));
        }
        var list = builds.ToList();
        return Envelope.Data(list, list.Count);
    }

    /// <summary>The VSPC tenants (companies) a build can be assigned to.</summary>
    private static async Task<IResult> Tenants(ITenantDirectory directory, ILogger<BuildStore> logger, CancellationToken cancellationToken)
    {
        try
        {
            var tenants = await directory.ListAsync(cancellationToken);
            return Envelope.Data(tenants, tenants.Count);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "Could not read the VSPC tenants.");
            return Envelope.Error(StatusCodes.Status503ServiceUnavailable, TenantsUnavailable);
        }
    }

    /// <summary>Replaces the tenants of a build: <c>{ "id": "...", "tenants": ["uid", ...] }</c>.</summary>
    private static async Task<IResult> SetTenants(HttpContext http, TenantsRequest body, BuildStore store, ITenantDirectory directory, ILogger<BuildStore> logger)
    {
        var user = PortalAdministrators.CurrentUser(http);
        if (store.Get(body.Id ?? "") is null) return Envelope.Error(StatusCodes.Status404NotFound, "This build does not exist any more.");
        var (tenants, error) = await ResolveTenants(body.Tenants, directory, logger, http.RequestAborted);
        if (error is not null) return error;
        var info = store.SetTenants(body.Id!, tenants!);
        if (info is null) return Envelope.Error(StatusCodes.Status404NotFound, "This build does not exist any more.");
        logger.LogInformation("Build {Id} assigned to tenant(s) [{Tenants}] by {User} ({UserRef}).",
            info.Id, string.Join(", ", info.Tenants.Select(t => t.Uid)), user.Name, user.Ref);
        await http.AuditAsync("build.tenants-changed", $"Assigned the seed build {info.FileName} to {info.Tenants.Count} tenant(s).", "SeedBuild", info.FileName, info.Id, SingleTenant(info));
        return Envelope.Data(info);
    }

    /// <summary>The tenant an audit record is filed under: that tenant's administrators see it, so only when it is the only one.</summary>
    private static string? SingleTenant(BuildInfo info) => info.Tenants.Count == 1 ? info.Tenants[0].Uid : null;

    private const string TenantsUnavailable = "The plugin could not read the VSPC tenants. Try again in a moment.";

    /// <summary>The tenants of these UIDs with their current names, or the error to return.</summary>
    internal static async Task<(IReadOnlyList<Tenant>? Tenants, IResult? Error)> ResolveTenants(
        IEnumerable<string>? uids, ITenantDirectory directory, ILogger logger, CancellationToken cancellationToken)
    {
        var wanted = (uids ?? Array.Empty<string>()).Where(u => !string.IsNullOrWhiteSpace(u)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (wanted.Count == 0) return (Array.Empty<Tenant>(), null);
        if (wanted.Count > 500) return (null, Envelope.Error(StatusCodes.Status400BadRequest, "Too many tenants."));

        IReadOnlyList<Tenant> all;
        try
        {
            all = await directory.ListAsync(cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "Could not read the VSPC tenants.");
            return (null, Envelope.Error(StatusCodes.Status503ServiceUnavailable, TenantsUnavailable));
        }

        var result = new List<Tenant>();
        foreach (var uid in wanted)
        {
            var tenant = all.FirstOrDefault(t => string.Equals(t.Uid, uid, StringComparison.OrdinalIgnoreCase));
            if (tenant is null) return (null, Envelope.Error(StatusCodes.Status400BadRequest, "One of the selected tenants does not exist any more. Reload the list and try again."));
            result.Add(tenant);
        }
        return (result.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList(), null);
    }

    private static async Task<IResult> Create(HttpContext http, BuildStore store, ITenantDirectory directory, IConfiguration configuration, ILogger<BuildStore> logger)
    {
        var user = PortalAdministrators.CurrentUser(http);
        var (json, tenantUids, keepSecrets) = await ReadCreateBody(http.Request);
        var (tenants, tenantError) = await ResolveTenants(tenantUids, directory, logger, http.RequestAborted);
        if (tenantError is not null) return tenantError;

        SeedBuildResult result;
        string configWithoutSecrets;
        try
        {
            result = SeedBuilder.Build(json);
            configWithoutSecrets = SeedSecretFields.WithoutSecrets(SeedConfig.ParseObject(json)).ToString(Newtonsoft.Json.Formatting.Indented);
        }
        catch (SeedValidationException e)
        {
            logger.LogInformation("Build refused for {User} ({UserRef}): {Error}", user.Name, user.Ref, e.Message);
            return Envelope.Error(StatusCodes.Status400BadRequest, e.Message);
        }

        var info = store.Save(result, configWithoutSecrets, user.Uid, user.Name, tenants, keepSecrets ? json : null);
        logger.LogInformation("Build {Id} created by {User} ({UserRef}): {Type} {Hostname}, {Network}, {Size} bytes, tenant(s) [{Tenants}], secrets kept for deployment: {Kept}.",
            info.Id, user.Name, user.Ref, info.ApplianceType, info.Hostname, info.Network, info.Size, string.Join(", ", info.Tenants.Select(t => t.Uid)), info.KeepsSecrets);
        await http.AuditAsync("build.created", $"Created the seed build {info.FileName}.", "SeedBuild", info.FileName, info.Id, SingleTenant(info));

        var (maxBuilds, maxAge) = BuildRetentionService.Limits(configuration);
        store.ApplyRetention(maxBuilds, maxAge);
        return Envelope.Data(info);
    }

    /// <summary>The configuration of a build, without its secrets, to start a new one from it.</summary>
    private static IResult Config(IdRequest body, BuildStore store)
    {
        var config = store.GetConfig(body.Id ?? "");
        if (config is null) return Envelope.Error(StatusCodes.Status404NotFound, "This build does not exist any more.");
        return Results.Text($"{{\"data\":{config}}}", "application/json", Encoding.UTF8);
    }

    private static async Task<IResult> Delete(HttpContext http, IdRequest body, BuildStore store, ILogger<BuildStore> logger)
    {
        var user = PortalAdministrators.CurrentUser(http);
        var info = store.Get(body.Id ?? "");
        if (info is null || !store.Delete(info.Id)) return Envelope.Error(StatusCodes.Status404NotFound, "This build does not exist any more.");
        logger.LogInformation("Build {Id} deleted by {User} ({UserRef}).", info.Id, user.Name, user.Ref);
        await http.AuditAsync("build.deleted", $"Deleted the seed build {info.FileName}.", "SeedBuild", info.FileName, info.Id, SingleTenant(info));
        return Envelope.Data(new { deleted = body.Id });
    }

    private static async Task<IResult> Download(HttpContext http, IdRequest body, BuildStore store, ILogger<BuildStore> logger)
    {
        var user = PortalAdministrators.CurrentUser(http);
        var opened = store.OpenIso(body.Id ?? "");
        if (opened is null) return Envelope.Error(StatusCodes.Status404NotFound, "This build does not exist any more.");
        var (info, iso) = opened.Value;
        logger.LogInformation("Build {Id} ({File}) downloaded by {User} ({UserRef}).", info.Id, info.FileName, user.Name, user.Ref);
        await http.AuditAsync("build.downloaded", $"Downloaded the seed ISO {info.FileName}.", "SeedBuild", info.FileName, info.Id, SingleTenant(info));
        http.Response.Headers.CacheControl = "no-store";
        return Results.File(iso, "application/octet-stream", info.FileName);
    }

    /// <summary>
    /// The configuration and, when the UI wraps it as { "config": {...}, "tenants": [...], "keepSecrets": true },
    /// the tenant UIDs and whether to keep the full configuration (sealed) for a deployment.
    /// </summary>
    private static async Task<(string Json, IReadOnlyList<string> Tenants, bool KeepSecrets)> ReadCreateBody(HttpRequest request)
    {
        using var reader = new StreamReader(request.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync();
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("config", out var inner)
                && inner.ValueKind == JsonValueKind.Object)
            {
                var tenants = doc.RootElement.TryGetProperty("tenants", out var list) && list.ValueKind == JsonValueKind.Array
                    ? list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList()
                    : new List<string>();
                var keep = doc.RootElement.TryGetProperty("keepSecrets", out var k) && k.ValueKind == JsonValueKind.True;
                return (inner.GetRawText(), tenants, keep);
            }
        }
        catch (JsonException)
        {
            // SeedConfig.Parse reports it
        }
        return (body, Array.Empty<string>(), false);
    }

    /// <summary>A string property of an optional JSON object body, or null.</summary>
    private static async Task<string?> ReadString(HttpRequest request, string name)
    {
        using var reader = new StreamReader(request.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync();
        if (string.IsNullOrWhiteSpace(body)) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty(name, out var value)
                && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<string> ReadBody(HttpRequest request)
    {
        using var reader = new StreamReader(request.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync();
        // The UI may wrap the configuration as { "config": {...} }.
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("config", out var inner)
                && inner.ValueKind == JsonValueKind.Object)
            {
                return inner.GetRawText();
            }
        }
        catch (JsonException)
        {
            // SeedConfig.Parse reports it
        }
        return body;
    }
}
