using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AutodeployVspc.Service.Hosting;
using AutodeployVspc.Seed;
using AutodeployVspc.Service.Security;

namespace AutodeployVspc.Service.Builds;

/// <summary>What the history shows about a build. Holds no secret.</summary>
public sealed record BuildInfo
{
    public required string Id { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required string CreatedBy { get; init; }
    public required string CreatedByUid { get; init; }
    public required string Hostname { get; init; }
    public required string ApplianceType { get; init; }
    public required string InstallMode { get; init; }
    public required string Network { get; init; }
    public required string FileName { get; init; }
    public required long Size { get; init; }
    public required string Sha256 { get; init; }
    public required IReadOnlyList<string> Files { get; init; }
    public required IReadOnlyList<string> Warnings { get; init; }
    public required string AutodeployVersion { get; init; }
    /// <summary>The VSPC tenants the build is for (UID and name when assigned). Empty for older builds.</summary>
    public IReadOnlyList<Tenant> Tenants { get; init; } = Array.Empty<Tenant>();
    /// <summary>True when the full configuration (with its secrets) is kept, sealed, for a deployment.</summary>
    public bool KeepsSecrets { get; init; }
    /// <summary>
    /// The build's account that can attach the VSA to VSPC (<see cref="BuildStore.AttachUserOf"/>), the plugin's
    /// one first. Null when there is none.
    /// </summary>
    public string? AttachUser { get; init; }
    /// <summary>External managers are enabled in the build: the VSPC attachment needs them. Read from the configuration.</summary>
    public bool ExternalManagers { get; init; }
    /// <summary>The build has the automation account whose key manages the appliance (Appliance Management, host settings of a deployment).</summary>
    public bool HostManagement { get; init; }
}

/// <summary>
/// The build history on disk: one folder per build with meta.json (no secret),
/// config.json (the configuration without its secrets) and seed.iso.enc
/// (the ISO sealed with AES-256-GCM, the build id as associated data) and, when the
/// admin keeps the secrets for a deployment, secrets.enc (the full configuration, sealed
/// the same way with "&lt;id&gt;|config" as associated data).
/// </summary>
public sealed partial class BuildStore
{
    private static readonly byte[] Magic = "ADV1"u8.ToArray();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly PluginPaths _paths;
    private readonly StoreKey _key;
    private readonly ILogger<BuildStore> _logger;
    private readonly object _lock = new();

    public BuildStore(PluginPaths paths, StoreKey key, ILogger<BuildStore> logger)
    {
        _paths = paths;
        _key = key;
        _logger = logger;
    }

    [GeneratedRegex(@"\A[0-9a-f]{32}\z")]
    private static partial Regex IdPattern();

    public static bool IsValidId(string? id) => id is not null && IdPattern().IsMatch(id);

    public BuildInfo Save(SeedBuildResult result, string configWithoutSecrets, string userUid, string userName, IReadOnlyList<Tenant>? tenants = null, string? fullConfig = null)
    {
        var id = Guid.NewGuid().ToString("N");
        var info = new BuildInfo
        {
            Id = id,
            CreatedAt = DateTimeOffset.UtcNow,
            CreatedBy = userName,
            CreatedByUid = userUid,
            Hostname = result.Hostname,
            ApplianceType = result.ApplianceType,
            InstallMode = result.InstallMode,
            Network = result.Network,
            FileName = result.FileName,
            Size = result.Iso.LongLength,
            Sha256 = Convert.ToHexString(SHA256.HashData(result.Iso)).ToLowerInvariant(),
            Files = result.FileNames,
            Warnings = result.Warnings,
            AutodeployVersion = SeedBuilder.AutodeployVersion,
            Tenants = tenants ?? Array.Empty<Tenant>(),
            KeepsSecrets = fullConfig is not null,
            AttachUser = AttachUserOf(configWithoutSecrets),
            ExternalManagers = HasExternalManagers(configWithoutSecrets),
            HostManagement = HasAutomationUser(configWithoutSecrets),
        };

        var sealedIso = Seal(result.Iso, id);
        var sealedConfig = fullConfig is null ? null : Seal(Encoding.UTF8.GetBytes(fullConfig), ConfigAad(id));
        lock (_lock)
        {
            var dir = Folder(id);
            var temp = dir + ".tmp";
            Directory.CreateDirectory(temp);
            File.WriteAllBytes(Path.Combine(temp, "seed.iso.enc"), sealedIso);
            if (sealedConfig is not null) File.WriteAllBytes(Path.Combine(temp, "secrets.enc"), sealedConfig);
            File.WriteAllText(Path.Combine(temp, "config.json"), configWithoutSecrets, new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(temp, "meta.json"), JsonSerializer.Serialize(info, Json), new UTF8Encoding(false));
            FileMove.Folder(temp, dir);
        }
        return info;
    }

    public IReadOnlyList<BuildInfo> List()
    {
        lock (_lock)
        {
            if (!Directory.Exists(_paths.Builds)) return Array.Empty<BuildInfo>();
            var list = new List<BuildInfo>();
            foreach (var dir in Directory.GetDirectories(_paths.Builds))
            {
                var info = ReadInfo(dir);
                if (info is not null) list.Add(info);
            }
            return list.OrderByDescending(b => b.CreatedAt).ToList();
        }
    }

    public BuildInfo? Get(string id)
    {
        if (!IsValidId(id)) return null;
        lock (_lock)
        {
            return ReadInfo(Folder(id));
        }
    }

    public string? GetConfig(string id)
    {
        if (!IsValidId(id)) return null;
        lock (_lock)
        {
            var path = Path.Combine(Folder(id), "config.json");
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
    }

    /// <summary>The decrypted ISO, checked against the hash recorded at build time.</summary>
    public (BuildInfo Info, byte[] Iso)? OpenIso(string id)
    {
        if (!IsValidId(id)) return null;
        lock (_lock)
        {
            var info = ReadInfo(Folder(id));
            var path = Path.Combine(Folder(id), "seed.iso.enc");
            if (info is null || !File.Exists(path)) return null;
            var iso = Unseal(File.ReadAllBytes(path), id);
            var hash = Convert.ToHexString(SHA256.HashData(iso)).ToLowerInvariant();
            if (hash != info.Sha256) throw new CryptographicException("Stored ISO does not match its recorded hash.");
            return (info, iso);
        }
    }

    /// <summary>The full configuration of a build, secrets included, or null when it was not kept.</summary>
    public string? OpenSecrets(string id)
    {
        if (!IsValidId(id)) return null;
        lock (_lock)
        {
            var path = Path.Combine(Folder(id), "secrets.enc");
            return File.Exists(path) ? Encoding.UTF8.GetString(Unseal(File.ReadAllBytes(path), ConfigAad(id))) : null;
        }
    }

    /// <summary>Deletes the kept configuration of a build (the build itself stays).</summary>
    public BuildInfo? ForgetSecrets(string id)
    {
        if (!IsValidId(id)) return null;
        lock (_lock)
        {
            var dir = Folder(id);
            var info = ReadInfo(dir);
            if (info is null) return null;
            var path = Path.Combine(dir, "secrets.enc");
            if (File.Exists(path)) File.Delete(path);
            var updated = info with { KeepsSecrets = false };
            WriteInfo(dir, updated);
            return updated;
        }
    }

    private static string ConfigAad(string id) => id + "|config";

    /// <summary>The name of the account the seed wizard adds to a VSA build for the VSPC attachment.</summary>
    public const string VspcServiceUser = "svc-vspc";

    /// <summary>
    /// An account of a configuration that Veeam PowerShell accepts (svc-vspc first), or null: Backup Administrator in
    /// Veeam Backup &amp; Replication, without MFA nor a password to change first. The Service Account role of the
    /// appliance does not do: it cannot come with a backup server role.
    /// </summary>
    public static string? AttachUserOf(string config)
    {
        try
        {
            if (JsonNode.Parse(config) is not JsonObject root) return null;
            var users = Property(root, "Users") switch
            {
                JsonArray array => array.OfType<JsonObject>().ToList(),
                JsonObject one => new List<JsonObject> { one },
                _ => new List<JsonObject>(),
            };
            var names = users
                .Where(u => Roles(Property(u, "vbrRoles")).Contains("Backup Administrator", StringComparer.OrdinalIgnoreCase)
                    && Flag(Property(u, "isTempPassword")) == false
                    && (Text(Property(u, "role")) == "User" || Flag(Property(u, "isMfaEnabled")) == false))
                .Select(u => Text(Property(u, "name")))
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .ToList();
            return names.FirstOrDefault(n => n == VspcServiceUser) ?? names.FirstOrDefault();
        }
        catch (JsonException)
        {
            return null;
        }

        static JsonNode? Property(JsonObject o, string name) =>
            o.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Value;
        static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var t) ? t : null;
        static bool? Flag(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var t) ? t : null;
        static IEnumerable<string?> Roles(JsonNode? n) => n is JsonArray list ? list.Select(Text) : new[] { Text(n) };
    }

    private static bool HasAutomationUser(string config)
    {
        try
        {
            return (JsonNode.Parse(config) as JsonObject)?.FirstOrDefault(p => string.Equals(p.Key, "Users", StringComparison.OrdinalIgnoreCase)).Value is JsonArray users
                && users.OfType<JsonObject>().Any(u => string.Equals(u["name"]?.ToString(), Appliances.ApplianceStore.AutomationUser, StringComparison.OrdinalIgnoreCase));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool HasExternalManagers(string config)
    {
        try
        {
            var value = (JsonNode.Parse(config) as JsonObject)?
                .FirstOrDefault(p => string.Equals(p.Key, "ExternalManagersInstallationEnabled", StringComparison.OrdinalIgnoreCase)).Value;
            return string.Equals(value?.ToString(), "true", StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static void WriteInfo(string dir, BuildInfo info)
    {
        var meta = Path.Combine(dir, "meta.json");
        var temp = meta + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(info, Json), new UTF8Encoding(false));
        FileMove.Replace(temp, meta);
    }

    /// <summary>Replaces the tenants of a build. Null when the build does not exist.</summary>
    public BuildInfo? SetTenants(string id, IReadOnlyList<Tenant> tenants)
    {
        if (!IsValidId(id)) return null;
        lock (_lock)
        {
            var dir = Folder(id);
            var info = ReadInfo(dir);
            if (info is null) return null;
            var updated = info with { Tenants = tenants };
            WriteInfo(dir, updated);
            return updated;
        }
    }

    public bool Delete(string id)
    {
        if (!IsValidId(id)) return false;
        lock (_lock)
        {
            var dir = Folder(id);
            if (!Directory.Exists(dir)) return false;
            Directory.Delete(dir, recursive: true);
            return true;
        }
    }

    /// <summary>Keeps at most <paramref name="maxBuilds"/> builds, none older than <paramref name="maxAge"/>.</summary>
    public int ApplyRetention(int maxBuilds, TimeSpan maxAge)
    {
        var removed = 0;
        var limit = DateTimeOffset.UtcNow - maxAge;
        var builds = List();
        for (var i = 0; i < builds.Count; i++)
        {
            if ((maxBuilds > 0 && i >= maxBuilds) || (maxAge > TimeSpan.Zero && builds[i].CreatedAt < limit))
            {
                if (Delete(builds[i].Id)) removed++;
            }
        }
        lock (_lock)
        {
            // leftovers of an interrupted save
            if (Directory.Exists(_paths.Builds))
            {
                foreach (var temp in Directory.GetDirectories(_paths.Builds, "*.tmp")) Directory.Delete(temp, recursive: true);
            }
        }
        if (removed > 0) _logger.LogInformation("Retention removed {Count} build(s).", removed);
        return removed;
    }

    /// <summary>Deletes every build and the store key (VSPC purge, uninstall).</summary>
    public void PurgeAll()
    {
        lock (_lock)
        {
            if (Directory.Exists(_paths.Builds)) Directory.Delete(_paths.Builds, recursive: true);
            _key.Forget();
            if (File.Exists(_paths.KeyFile)) File.Delete(_paths.KeyFile);
        }
    }

    private string Folder(string id) => Path.Combine(_paths.Builds, id);

    private BuildInfo? ReadInfo(string dir)
    {
        var meta = Path.Combine(dir, "meta.json");
        if (!File.Exists(meta)) return null;
        try
        {
            var info = JsonSerializer.Deserialize<BuildInfo>(File.ReadAllText(meta), Json);
            var config = Path.Combine(dir, "config.json");
            if (info is null || !File.Exists(config)) return info;
            // Read again from the configuration: older builds do not record these, or name an account that PowerShell refuses.
            var json = File.ReadAllText(config);
            return info with { AttachUser = AttachUserOf(json), ExternalManagers = HasExternalManagers(json), HostManagement = HasAutomationUser(json) };
        }
        catch (JsonException e)
        {
            _logger.LogWarning(e, "Unreadable build metadata in {Folder}.", Path.GetFileName(dir));
            return null;
        }
    }

    private byte[] Seal(byte[] plain, string aad)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var cipher = new byte[plain.Length];
        using (var aes = new AesGcm(_key.Get(), 16))
        {
            aes.Encrypt(nonce, plain, cipher, tag, Encoding.ASCII.GetBytes(aad));
        }
        return Magic.Concat(nonce).Concat(tag).Concat(cipher).ToArray();
    }

    private byte[] Unseal(byte[] data, string aad)
    {
        if (data.Length < 32 || !data.AsSpan(0, 4).SequenceEqual(Magic)) throw new CryptographicException("Unknown stored ISO format.");
        var nonce = data.AsSpan(4, 12);
        var tag = data.AsSpan(16, 16);
        var cipher = data.AsSpan(32);
        var plain = new byte[cipher.Length];
        using var aes = new AesGcm(_key.Get(), 16);
        aes.Decrypt(nonce, cipher, tag, plain, Encoding.ASCII.GetBytes(aad));
        return plain;
    }
}
