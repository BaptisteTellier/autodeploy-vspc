using Veeam.VSPC.Plugin.SDK.OrgStructure;

namespace AutodeployVspc.Service.Security;

/// <summary>A VSPC tenant (company): its organization UID and its name.</summary>
public sealed record Tenant(string Uid, string Name);

public interface ITenantDirectory
{
    /// <summary>Every company of the VSPC, sorted by name.</summary>
    Task<IReadOnlyList<Tenant>> ListAsync(CancellationToken cancellationToken);
}

/// <summary>Reads the companies from the VSPC organizational structure (the SDK caches the answer).</summary>
public sealed class VspcTenantDirectory : ITenantDirectory
{
    private readonly IVspcOrgStructure _organizations;

    public VspcTenantDirectory(IVspcOrgStructure organizations) => _organizations = organizations;

    public async Task<IReadOnlyList<Tenant>> ListAsync(CancellationToken cancellationToken) =>
        (await _organizations.GetOrganizationsAsync(cancellationToken).ConfigureAwait(false))
            .Where(o => o.Kind == VspcOrganizationKind.Company)
            .Select(o => new Tenant(o.Uid.ToString(), o.Name))
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
}
