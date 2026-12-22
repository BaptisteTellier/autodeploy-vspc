using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AutodeployVspc.Service.Hosting;
using AutodeployVspc.Service.Builds;
using AutodeployVspc.Service.Deployments;
using AutodeployVspc.Service.Security;
using Newtonsoft.Json.Linq;

namespace AutodeployVspc.Service.Appliances;

/// <summary>An appliance the plugin can manage: a node it deployed, or one an administrator added.</summary>
public sealed record Appliance
{
    /// <summary>"{deployment}.{node}", or the id of an added appliance.</summary>
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Address { get; init; }
    /// <summary>VSA, VIA-Proxy, VIA-HR; empty when added by hand.</summary>
    public string Role { get; init; } = "";
    public Tenant? Tenant { get; init; }
    public string? DeploymentId { get; init; }
    public DateTimeOffset AddedAt { get; init; }
    /// <summary>Where the Host Management key comes from: build, pasted, or none.</summary>
    public string Key { get; init; } = "none";
}

/// <summary>
/// The appliances added by hand (appliances\{id}.json, no secret) and the pasted keys (appliances\{id}.key.enc, sealed
/// with the store key). Deployed nodes come from the deployment records, their key from the kept secrets of the build.
/// </summary>
public sealed partial class ApplianceStore
{
    /// <summary>The Host Administrator that a seed build adds for this (same name as autodeploy-web).</summary>
    public const string AutomationUser = "autodeploy-api";
    private static readonly byte[] Magic = "AAK1"u8.ToArray();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly PluginPaths _paths;
    private readonly StorageGuard _guard;
    private readonly StoreKey _key;
    private readonly BuildStore _builds;
    private readonly DeploymentStore _deployments;
    private readonly object _lock = new();

    public ApplianceStore(PluginPaths paths, StorageGuard guard, StoreKey key, BuildStore builds, DeploymentStore deployments)
    {
        _paths = paths;
        _guard = guard;
        _key = key;
        _builds = builds;
        _deployments = deployments;
    }

    [GeneratedRegex(@"\A[0-9A-Za-z_-]{1,64}(\.\d{1,2})?\z")]
    private static partial Regex IdPattern();

    private string Folder => Path.Combine(_paths.Root, "appliances");
    private string KeyPath(string id) => Path.Combine(Folder, id + ".key.enc");

    public IReadOnlyList<Appliance> List() => Known()
        .Select(a => a with { Key = File.Exists(KeyPath(a.Id)) ? "pasted" : BuildKey(a) is null ? "none" : "build" })
        .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();

    private IEnumerable<Appliance> Known()
    {
        var deployed = _deployments.List()
            .Where(d => d.State is "done" or "failed")
            .OrderByDescending(d => d.CreatedAt)
            .SelectMany(d => d.Nodes.Where(n => n.Ip.Length > 0 && (d.State == "done" || n.Step == "ready")).Select(n => new Appliance
            {
                Id = $"{d.Id}.{n.Index}", Name = n.Hostname, Address = n.Ip, Role = n.Role, Tenant = d.Tenant, DeploymentId = d.Id, AddedAt = d.CreatedAt,
            }))
            .DistinctBy(a => a.Address); // a retry is another record of the same machines: the latest one
        var added = new List<Appliance>();
        lock (_lock)
        {
            if (Directory.Exists(Folder))
            {
                foreach (var file in Directory.GetFiles(Folder, "*.json"))
                {
                    if (JsonSerializer.Deserialize<Appliance>(File.ReadAllText(file), Json) is { } a) added.Add(a);
                }
            }
        }
        return added.Concat(deployed.Where(d => added.All(a => a.Address != d.Address)));
    }

    public Appliance? Get(string? id) => id is null || !IdPattern().IsMatch(id) ? null : Known().FirstOrDefault(a => a.Id == id);

    public Appliance Add(string name, string address, Tenant? tenant)
    {
        var appliance = new Appliance { Id = Guid.NewGuid().ToString("N"), Name = name, Address = address, Tenant = tenant, AddedAt = DateTimeOffset.UtcNow };
        lock (_lock)
        {
            _guard.EnsureSecured();
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Path.Combine(Folder, appliance.Id + ".json"), JsonSerializer.Serialize(appliance, Json));
        }
        return appliance;
    }

    /// <summary>Forgets an appliance added by hand, with its key. False for a deployed node.</summary>
    public bool Remove(Appliance appliance)
    {
        lock (_lock)
        {
            var path = Path.Combine(Folder, appliance.Id + ".json");
            if (!File.Exists(path)) return false;
            File.Delete(path);
            if (File.Exists(KeyPath(appliance.Id))) File.Delete(KeyPath(appliance.Id));
            return true;
        }
    }

    public string? KeyOf(Appliance appliance)
    {
        lock (_lock)
        {
            var path = KeyPath(appliance.Id);
            if (File.Exists(path))
            {
                var data = File.ReadAllBytes(path);
                if (data.Length < 32 || !data.AsSpan(0, 4).SequenceEqual(Magic)) throw new CryptographicException("Unknown key file format.");
                var plain = new byte[data.Length - 32];
                using var aes = new AesGcm(_key.Get(), 16);
                aes.Decrypt(data.AsSpan(4, 12), data.AsSpan(32), data.AsSpan(16, 16), plain, Encoding.ASCII.GetBytes("appliance|" + appliance.Id));
                return Encoding.UTF8.GetString(plain);
            }
        }
        return BuildKey(appliance);
    }

    public void SaveKey(Appliance appliance, string key)
    {
        var plain = Encoding.UTF8.GetBytes(key);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var cipher = new byte[plain.Length];
        using (var aes = new AesGcm(_key.Get(), 16)) aes.Encrypt(nonce, plain, cipher, tag, Encoding.ASCII.GetBytes("appliance|" + appliance.Id));
        CryptographicOperations.ZeroMemory(plain);
        lock (_lock)
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllBytes(KeyPath(appliance.Id) + ".tmp", Magic.Concat(nonce).Concat(tag).Concat(cipher).ToArray());
            FileMove.Replace(KeyPath(appliance.Id) + ".tmp", KeyPath(appliance.Id));
        }
    }

    public void ForgetKey(Appliance appliance)
    {
        lock (_lock)
        {
            if (File.Exists(KeyPath(appliance.Id))) File.Delete(KeyPath(appliance.Id));
        }
    }

    /// <summary>The key that the seed build gave its automation account, from the kept secrets.</summary>
    private string? BuildKey(Appliance appliance)
    {
        if (appliance.DeploymentId is null || _deployments.Get(appliance.DeploymentId) is not { } deployment) return null;
        var node = deployment.Nodes.FirstOrDefault(n => $"{deployment.Id}.{n.Index}" == appliance.Id);
        if (node is null || _builds.Get(node.BuildId) is not { KeepsSecrets: true, HostManagement: true } || _builds.OpenSecrets(node.BuildId) is not { } config) return null;
        var user = (JObject.Parse(config).GetValue("Users", StringComparison.OrdinalIgnoreCase) as JArray)?.OfType<JObject>()
            .FirstOrDefault(u => string.Equals((string?)u.GetValue("name", StringComparison.OrdinalIgnoreCase), AutomationUser, StringComparison.OrdinalIgnoreCase));
        var value = (string?)(user?.GetValue("apiKeys", StringComparison.OrdinalIgnoreCase) as JArray)?.OfType<JObject>().FirstOrDefault()?.GetValue("value", StringComparison.OrdinalIgnoreCase);
        return string.IsNullOrEmpty(value) ? null : value;
    }
}
