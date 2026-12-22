using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AutodeployVspc.Service.Hosting;
using AutodeployVspc.Service.Security;

namespace AutodeployVspc.Service.Deployments;

/// <summary>One node of a deployment as the plugin records it.</summary>
public sealed record DeploymentNode
{
    public int Index { get; init; }
    public string Role { get; init; } = "";
    public string BuildId { get; init; } = "";
    public string Hostname { get; init; } = "";
    public string Step { get; init; } = "";
    public string VmId { get; init; } = "";
    public string Ip { get; init; } = "";
    public string Error { get; init; } = "";
}

/// <summary>The "attach to VSPC" step: Cloud Connect provider added on the VSA with its management agent.</summary>
public sealed record AttachInfo
{
    public bool Requested { get; init; }
    public string GatewayAddress { get; init; } = "";
    public int GatewayPort { get; init; } = 6180;
    public string CloudConnectUser { get; init; } = "";
    /// <summary>Expected certificate thumbprint of the Cloud Connect gateway; empty: accepted without check (-Force).</summary>
    public string GatewayThumbprint { get; init; } = "";
    public string VbrUser { get; init; } = "veeamadmin";
    /// <summary>pending | running | done | failed | skipped</summary>
    public string State { get; init; } = "pending";
    public string Message { get; init; } = "";
    public DateTimeOffset? At { get; init; }
}

/// <summary>
/// The plugin's record of a deployment. The engine keeps the run itself (log, VM ids, retry);
/// the plugin adds the tenant, the VSPC user, the builds and the VSPC attachment, and keeps the
/// last known state so the history stays readable after the engine prunes the run. No secret.
/// </summary>
public sealed record DeploymentRecord
{
    public required string Id { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required string CreatedBy { get; init; }
    public required string CreatedByUid { get; init; }
    public Tenant? Tenant { get; init; }
    public string Kind { get; init; } = "";
    public string Provider { get; init; } = "";
    public bool Wire { get; init; }
    public string? RetriedFrom { get; init; }
    /// <summary>The form without its secrets, to copy a deployment into a new one.</summary>
    public Dictionary<string, string> Form { get; init; } = new();
    public IReadOnlyList<DeploymentNode> Nodes { get; init; } = Array.Empty<DeploymentNode>();
    public string State { get; init; } = "pending";
    public string Error { get; init; } = "";
    public DateTimeOffset? FinishedAt { get; init; }
    /// <summary>True once the builds handed to the engine for this run were taken back.</summary>
    public bool OutputsCleaned { get; init; }
    public AttachInfo Attach { get; init; } = new();

    public static readonly IReadOnlySet<string> FinalStates = new HashSet<string> { "done", "failed", "canceled", "removed" };
    public bool IsFinal => FinalStates.Contains(State);
}

/// <summary>deployments\&lt;id&gt;.json, written atomically.</summary>
public sealed partial class DeploymentStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly PluginPaths _paths;
    private readonly object _lock = new();

    public DeploymentStore(PluginPaths paths) => _paths = paths;

    [GeneratedRegex(@"\A[A-Za-z0-9_-]{1,64}\z")]
    private static partial Regex IdPattern();

    public static bool IsValidId(string? id) => id is not null && IdPattern().IsMatch(id);

    public void Save(DeploymentRecord record)
    {
        if (!IsValidId(record.Id)) throw new ArgumentException("Invalid deployment id.", nameof(record));
        lock (_lock)
        {
            Directory.CreateDirectory(_paths.Deployments);
            var path = Path.Combine(_paths.Deployments, record.Id + ".json");
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(record, Json), new UTF8Encoding(false));
            FileMove.Replace(path + ".tmp", path);
        }
    }

    public DeploymentRecord? Get(string id)
    {
        if (!IsValidId(id)) return null;
        lock (_lock)
        {
            return Read(Path.Combine(_paths.Deployments, id + ".json"));
        }
    }

    public IReadOnlyList<DeploymentRecord> List()
    {
        lock (_lock)
        {
            if (!Directory.Exists(_paths.Deployments)) return Array.Empty<DeploymentRecord>();
            return Directory.GetFiles(_paths.Deployments, "*.json")
                .Select(Read)
                .OfType<DeploymentRecord>()
                .OrderByDescending(r => r.CreatedAt)
                .ToList();
        }
    }

    /// <summary>Applies <paramref name="change"/> to the stored record; null when it does not exist.</summary>
    public DeploymentRecord? Update(string id, Func<DeploymentRecord, DeploymentRecord> change)
    {
        lock (_lock)
        {
            var current = Get(id);
            if (current is null) return null;
            var updated = change(current);
            Save(updated);
            return updated;
        }
    }

    public bool Delete(string id)
    {
        if (!IsValidId(id)) return false;
        lock (_lock)
        {
            var path = Path.Combine(_paths.Deployments, id + ".json");
            if (!File.Exists(path)) return false;
            File.Delete(path);
            return true;
        }
    }

    private static DeploymentRecord? Read(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<DeploymentRecord>(File.ReadAllText(path), Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
