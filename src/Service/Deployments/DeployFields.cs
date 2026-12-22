using System.Text.RegularExpressions;

namespace AutodeployVspc.Service.Deployments;

/// <summary>
/// The fields of autodeploy-web's deploy form that the plugin forwards to the engine
/// (internal/server/deploy_handlers.go: buildDeploySpec, buildHypervisor, applyAdvancedWiring,
/// resolveTargetVBR; internal/deploy/connections.go). Anything else is refused, so the plugin
/// never forwards a field it did not review. The legacy remote-kickstart fields are left out:
/// the plugin deploys configuration disks only.
/// </summary>
public static partial class DeployFields
{
    public static readonly IReadOnlySet<string> Providers = new HashSet<string>(StringComparer.Ordinal)
    {
        "proxmox", "vsphere", "hyperv", "nutanix", "xcpng", "workstation",
    };

    public static readonly IReadOnlySet<string> Kinds = new HashSet<string>(StringComparer.Ordinal)
    {
        "vsa", "vsa+proxy", "vsa+hr", "vsa+proxy+hr", "vsa-ha+hr", "vsa-ha+proxy+hr", "proxy", "hr",
    };

    /// <summary>The management agent of the backup server to add the nodes to, through VSPC (REST API Proxying).</summary>
    public const string VspcTarget = "target_vspc_agent";
    /// <summary>The deployment whose VSA the nodes are added to.</summary>
    public const string DeploymentTarget = "target_deployment";

    /// <summary>Hypervisor connection and placement fields, per provider.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> ProviderFields = new Dictionary<string, string[]>
    {
        ["proxmox"] = new[] { "pve_url", "pve_user", "pve_password", "pve_token_id", "pve_token_secret", "pve_insecure", "pve_node", "pve_storage", "pve_iso_storage" },
        ["vsphere"] = new[] { "vs_url", "vs_user", "vs_password", "vs_insecure", "vs_datacenter", "vs_cluster", "vs_resource_pool", "vs_folder", "vs_datastore", "vs_iso_datastore", "vs_network" },
        ["hyperv"] = new[] { "hv_host", "hv_port", "hv_user", "hv_password", "hv_https", "hv_insecure", "hv_switch", "hv_vm_path", "hv_iso_path" },
        ["nutanix"] = new[] { "nx_endpoint", "nx_port", "nx_user", "nx_password", "nx_insecure", "nx_cluster", "nx_storage", "nx_subnet" },
        ["xcpng"] = new[] { "xen_host", "xen_user", "xen_password", "xen_insecure", "xen_sr", "xen_iso_sr", "xen_network" },
        ["workstation"] = new[] { "ws_host", "ws_port", "ws_user", "ws_password", "ws_https", "ws_insecure", "ws_install_dir", "ws_vm_dir", "ws_iso_dir", "ws_vnet", "ws_vnc_host", "ws_vnc_port_base" },
    };

    /// <summary>Fields common to every deployment (topology, VM network, installer ISO, wiring, add to an existing VBR).</summary>
    public static readonly IReadOnlySet<string> Common = new HashSet<string>(StringComparer.Ordinal)
    {
        "kind", "provider", "connection", "node_count", "power_on", "skip_ip_check", "boot_wait",
        "vm_bridge", "vm_vlan", "vsa_base_iso", "via_base_iso",
        "wire", "wire_timeout", "wire_advanced", "cluster_dns", "cluster_endpoint", "wire_license",
        "wire_node_exporter", "wire_node_exporter_tls", "wire_node_exporter_user", "wire_node_exporter_pass",
        "wire_syslog_server", "wire_syslog_port", "wire_syslog_protocol",
        "wire_s3", "wire_s3_name", "wire_s3_endpoint", "wire_s3_region", "wire_s3_bucket", "wire_s3_folder",
        "wire_s3_access_key", "wire_s3_secret_key", "wire_s3_compatible", "wire_s3_immutable_days",
        "wire_s3_overwrite", "wire_s3_mount_node",
        "target_connection", "target_deploy_id", "target_address", "target_port", "target_user", "target_password", "target_insecure",
        // Set by the plugin's own form: a backup server reached through VSPC, or a VSA of an earlier deployment.
        VspcTarget, DeploymentTarget,
        // Host settings applied after boot, on the nodes whose build has the automation account.
        "hmc_timezone", "hmc_max_age",
    };

    /// <summary>Secret fields: forwarded to the engine, never logged and never stored by the plugin.</summary>
    public static readonly IReadOnlySet<string> Secrets = new HashSet<string>(StringComparer.Ordinal)
    {
        "pve_password", "pve_token_secret", "vs_password", "hv_password", "nx_password", "xen_password", "ws_password",
        "target_password", "wire_node_exporter_pass", "wire_s3_secret_key", "wire_s3_access_key",
    };

    /// <summary>Per-node fields: node_{i}_role, _cpus, _memory, _disk_0, _disk_1 (the output is set by the plugin).</summary>
    [GeneratedRegex(@"\Anode_(\d{1,2})_(role|cpus|memory|disk_0|disk_1)\z")]
    private static partial Regex NodeField();

    public static bool IsAllowed(string provider, string name) =>
        Common.Contains(name)
        || NodeField().IsMatch(name)
        || (ProviderFields.TryGetValue(provider, out var fields) && fields.Contains(name));

    /// <summary>The hypervisor fields only (connection test, discovery, ISO list).</summary>
    public static bool IsHypervisorField(string provider, string name) =>
        name is "provider" or "connection" || (ProviderFields.TryGetValue(provider, out var fields) && fields.Contains(name));

    /// <summary>The fields without their secrets, for the plugin's record of a deployment.</summary>
    public static Dictionary<string, string> WithoutSecrets(IReadOnlyDictionary<string, string> fields) =>
        fields.Where(f => !Secrets.Contains(f.Key)).ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);
}
