using AutodeployVspc.Service.Api;
using Microsoft.AspNetCore.Authorization;
using Veeam.VSPC.Plugin.SDK.Audit;
using Veeam.VSPC.Plugin.SDK.Auth;
using Veeam.VSPC.Plugin.SDK.Data.Migration;
using Veeam.VSPC.Plugin.SDK.Scoping;

namespace AutodeployVspc.Service.Security;

/// <summary>The VSPC user of a request as the plugin records it.</summary>
public sealed record VspcUser(string Uid, string Name)
{
    /// <summary>How logs name the user: a short hash of the UID, never the UID itself.</summary>
    public string Ref => UidRef(Uid);

    /// <summary>"uid#" and 8 hex characters of SHA-256(UID): an auditor can still match a user's lines.</summary>
    public static string UidRef(string uid) =>
        "uid#" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(uid)))[..8].ToLowerInvariant();
}

/// <summary>
/// Every route of the plugin's API is for VSPC Portal Administrators: it reads and writes the secrets
/// of whole infrastructures. The SDK authenticates the user (X-User-Uid, believed only on a connection
/// that VSPC opened with its certificate) and reads the role from VSPC; this policy narrows the SDK's
/// own one, which also admits operators and resellers.
/// </summary>
public static class PortalAdministrators
{
    public const string PolicyName = "PortalAdministratorOnly";

    public static IServiceCollection AddPortalAdministratorPolicy(this IServiceCollection services) =>
        services.AddAuthorization(options => options.AddPolicy(PolicyName,
            new AuthorizationPolicyBuilder(VspcUserAuthenticationOptions.DefaultScheme)
                .RequireAuthenticatedUser()
                .AddRequirements(new PluginOwnerScopeRequirement())
                .RequireRole(nameof(VspcUserRole.Administrator))
                .Build()));

    /// <summary>A group of plugin routes: Portal Administrators only, closed until the 2.x data is imported.</summary>
    public static RouteGroupBuilder MapPluginApi(this WebApplication app, string prefix)
    {
        var group = app.MapGroup(prefix);
        group.RequireAuthorization(PolicyName);
        group.AddEndpointFilter(async (context, next) =>
            context.HttpContext.RequestServices.GetRequiredService<IPluginDataImportState>().IsComplete
                ? await next(context)
                : Envelope.Error(StatusCodes.Status503ServiceUnavailable, "The plugin is importing the data of its previous version. Try again in a moment."));
        return group;
    }

    public static VspcUser CurrentUser(HttpContext http)
    {
        var user = http.RequestServices.GetRequiredService<IVspcUserContextAccessor>().Current
            ?? throw new InvalidOperationException("No VSPC user on this request.");
        return new VspcUser(user.UserUid.ToString(), user.UserName ?? "");
    }

    /// <summary>Records what the user did in the VSPC audit log, under the tenant concerned if there is one. No secret.</summary>
    public static Task AuditAsync(this HttpContext http, string code, string message, string kind, string name, string? id = null, string? tenantUid = null)
    {
        var record = new VspcAuditEvent(code, message)
        {
            OrganizationUid = Guid.TryParse(tenantUid, out var uid) ? uid : null,
        }.With(VspcAuditFields.ObjectKind, kind).With(VspcAuditFields.ObjectName, name).With("ObjectId", id);
        return http.RequestServices.GetRequiredService<IVspcAuditLog>().RecordAsync(record, CancellationToken.None);
    }
}
