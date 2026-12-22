using System.Net;
using System.Text.Json.Nodes;
using AutodeployVspc.Service.Builds;
using AutodeployVspc.Service.Engine;
using AutodeployVspc.Service.Security;
using AutodeployVspc.Service.Vspc;
using Newtonsoft.Json.Linq;

namespace AutodeployVspc.Service.Deployments;

/// <summary>A failure to report to the UI: HTTP status and message.</summary>
public sealed class DeploymentException : Exception
{
    public DeploymentException(int status, string message) : base(message) => Status = status;
    public int Status { get; }
}

public sealed record NodeRequest(string? BuildId, string? Role, int? Cpus, int? Memory, int? Disk0, int? Disk1);

public sealed record AttachOptions(bool Enabled, string? Gateway, int? Port, string? TenantUser, string? TenantPassword, string? VbrUser, string? VbrPassword, string? GatewayThumbprint = null);

public sealed record StartRequest(
    string? TenantUid,
    Dictionary<string, string>? Fields,
    List<NodeRequest>? Nodes,
    Dictionary<string, string>? AdminPasswords,
    AttachOptions? Attach);

/// <summary>
/// Deployments: the plugin's side of autodeploy-web's Deploy page. The engine runs them; this
/// class checks the request, hands the seed builds to the engine for the run, records the
/// tenant and the VSPC user, follows the run, takes the builds back when it ends, and runs the
/// optional VSPC attachment.
/// </summary>
public sealed class DeploymentService
{
    private readonly IEngine _engine;
    private readonly BuildStore _builds;
    private readonly EngineOutputs _outputs;
    private readonly DeploymentStore _store;
    private readonly DeploymentSecrets _secrets;
    private readonly IVspcAttach _attach;
    private readonly IVbrProxy _vbr;
    private readonly VbrRelay _relay;
    private readonly ILogger<DeploymentService> _logger;
    private readonly SemaphoreSlim _attachLock = new(1, 1);

    public DeploymentService(IEngine engine, BuildStore builds, EngineOutputs outputs, DeploymentStore store,
        DeploymentSecrets secrets, IVspcAttach attach, IVbrProxy vbr, VbrRelay relay, IConfiguration configuration, ILogger<DeploymentService> logger)
    {
        MonitorGrace = TimeSpan.FromSeconds(Math.Max(0, configuration.GetValue("Deployments:OutputGraceSeconds", 120)));
        _engine = engine;
        _builds = builds;
        _outputs = outputs;
        _store = store;
        _secrets = secrets;
        _attach = attach;
        _vbr = vbr;
        _relay = relay;
        _logger = logger;
    }

    // ---- start -------------------------------------------------------------------------

    public async Task<DeploymentRecord> StartAsync(StartRequest request, VspcUser user, Tenant? tenant, CancellationToken cancellationToken)
    {
        var fields = request.Fields ?? new Dictionary<string, string>();
        var nodes = request.Nodes ?? new List<NodeRequest>();
        var provider = Value(fields, "provider");
        var kind = Value(fields, "kind");
        if (!DeployFields.Providers.Contains(provider)) throw new DeploymentException(400, "Choose a hypervisor.");
        if (!DeployFields.Kinds.Contains(kind)) throw new DeploymentException(400, "Choose a topology.");
        foreach (var name in fields.Keys)
        {
            if (!DeployFields.IsAllowed(provider, name)) throw new DeploymentException(400, $"Unknown deployment field: {name}.");
        }
        if (nodes.Count is 0 or > 16) throw new DeploymentException(400, "A deployment has 1 to 16 nodes.");

        var wire = IsOn(fields, "wire");
        var adminPasswords = (request.AdminPasswords ?? new Dictionary<string, string>())
            .Where(p => !string.IsNullOrEmpty(p.Value))
            .ToDictionary(p => p.Key, p => p.Value);

        var builds = new List<(NodeRequest Node, BuildInfo Info, JObject Config)>();
        foreach (var (node, i) in nodes.Select((n, i) => (n, i)))
        {
            var info = _builds.Get(node.BuildId ?? "") ?? throw new DeploymentException(400, $"Node {i + 1}: choose a seed ISO build.");
            if (!string.Equals(info.InstallMode, "install", StringComparison.OrdinalIgnoreCase))
            {
                throw new DeploymentException(400, $"Node {i + 1}: {info.FileName} was built with the install mode \"{info.InstallMode}\"; only install builds can be deployed.");
            }
            var config = JObject.Parse(_builds.GetConfig(info.Id) ?? "{}");
            var vsa = (node.Role ?? "").StartsWith("VSA", StringComparison.Ordinal);
            if (wire && vsa && !info.KeepsSecrets && !adminPasswords.ContainsKey(info.Id))
            {
                throw new DeploymentException(400, $"Node {i + 1}: the wiring signs in to {info.Hostname} as veeamadmin. Type its password, or use a build that keeps its secrets for deployment.");
            }
            builds.Add((node, info, config));
        }
        if (builds.Select(b => b.Info.Id).Distinct().Count() != builds.Count) throw new DeploymentException(400, "Each node needs its own seed ISO build.");

        var target = await TargetAsync(fields, cancellationToken).ConfigureAwait(false);
        var attach = request.Attach is { Enabled: true } a ? CheckAttach(a, tenant, wire, builds) : null;

        // Hand the builds to the engine, then start the run. Until the engine has accepted the run,
        // any failure (refusal, engine down, request aborted, IO or crypto error) takes them back.
        var engine = await _engine.ClientAsync(cancellationToken).ConfigureAwait(false);
        var buildIds = builds.Select(b => b.Info.Id).ToList();
        string id;
        var accepted = false;
        try
        {
            foreach (var (_, info, _) in builds)
            {
                var problem = _outputs.Materialize(info.Id, adminPasswords.GetValueOrDefault(info.Id));
                if (problem is not null) throw new DeploymentException(400, problem);
            }

            var form = new List<KeyValuePair<string, string>>(fields.Where(f => !f.Key.StartsWith("node_", StringComparison.Ordinal) && !(target.Count > 0 && f.Key.StartsWith("target_", StringComparison.Ordinal))));
            form.AddRange(target);
            form.Add(new("node_count", nodes.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            var invariant = System.Globalization.CultureInfo.InvariantCulture;
            for (var i = 0; i < builds.Count; i++)
            {
                var (node, info, _) = builds[i];
                form.Add(new($"node_{i}_output", info.Id));
                form.Add(new($"node_{i}_role", node.Role ?? ""));
                if (node.Cpus is > 0) form.Add(new($"node_{i}_cpus", node.Cpus.Value.ToString(invariant)));
                if (node.Memory is > 0) form.Add(new($"node_{i}_memory", node.Memory.Value.ToString(invariant)));
                if (node.Disk0 is > 0) form.Add(new($"node_{i}_disk_0", node.Disk0.Value.ToString(invariant)));
                if (node.Disk1 is > 0) form.Add(new($"node_{i}_disk_1", node.Disk1.Value.ToString(invariant)));
            }

            // Not tied to the browser request: once posted, the run must be recorded even if the UI goes away.
            var answer = await engine.PostFormAsync("/deploy", form, CancellationToken.None).ConfigureAwait(false);
            if (answer.Status != HttpStatusCode.SeeOther || answer.DeploymentId is not { } started || !DeploymentStore.IsValidId(started))
            {
                throw new DeploymentException(answer.Status == HttpStatusCode.Conflict ? 409 : 400, EngineMessage(answer));
            }
            id = started;
            accepted = true;
        }
        finally
        {
            if (!accepted) CleanOutputs(buildIds, null);
        }

        var record = new DeploymentRecord
        {
            Id = id,
            CreatedAt = DateTimeOffset.UtcNow,
            CreatedBy = user.Name,
            CreatedByUid = user.Uid,
            Tenant = tenant,
            Kind = kind,
            Provider = provider,
            Wire = wire,
            Form = DeployFields.WithoutSecrets(fields),
            Nodes = builds.Select((b, i) => new DeploymentNode { Index = i, Role = b.Node.Role ?? "", BuildId = b.Info.Id, Hostname = b.Info.Hostname }).ToList(),
            State = "pending",
            Attach = attach?.Info ?? new AttachInfo(),
        };
        _store.Save(record);
        _secrets.Save(id, new DeploymentSecretValues
        {
            AdminPasswords = adminPasswords.Where(p => builds.Any(b => b.Info.Id == p.Key)).ToDictionary(p => p.Key, p => p.Value),
            CloudConnectPassword = attach?.TenantPassword,
            VbrPassword = attach?.VbrPassword,
        });
        _logger.LogInformation("Deployment {Id} ({Kind} on {Provider}, {Count} node(s), wiring {Wire}, VSPC attachment {Attach}) started by {User} ({UserRef}) for tenant {Tenant}.",
            id, kind, provider, nodes.Count, wire, record.Attach.Requested, user.Name, user.Ref, tenant?.Uid ?? "-");
        return record;
    }

    /// <summary>
    /// The engine's fields for the backup server that standalone nodes are added to, when it is reached through VSPC or
    /// is the VSA of an earlier deployment. Empty when its address was typed.
    /// </summary>
    private async Task<IReadOnlyList<KeyValuePair<string, string>>> TargetAsync(IReadOnlyDictionary<string, string> fields, CancellationToken cancellationToken)
    {
        if (Value(fields, DeployFields.VspcTarget) is { Length: > 0 } agent)
        {
            if (!Guid.TryParse(agent, out var uid)) throw new DeploymentException(400, "Choose the backup server.");
            ManagedBackupServer? server;
            try
            {
                server = (await _vbr.ListAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(s => s.AgentUid == uid);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _logger.LogWarning(e, "The backup servers could not be read from VSPC.");
                throw new DeploymentException(503, "The backup servers could not be read from VSPC: " + e.Message);
            }
            if (server is null) throw new DeploymentException(400, "VSPC does not manage this backup server any more.");
            var relay = await _relay.TargetAsync(uid, cancellationToken).ConfigureAwait(false);
            return new KeyValuePair<string, string>[]
            {
                new("target_address", relay.Address), new("target_port", relay.Port.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new("target_user", relay.User), new("target_password", relay.Password), new("target_insecure", "on"),
                // The network of the tenant is out of reach from here: the engine asks the backup server about the nodes.
                new("target_indirect", "on"), new("target_name", server.Name),
            };
        }
        if (Value(fields, DeployFields.DeploymentTarget) is { Length: > 0 } earlier)
        {
            var record = _store.Get(earlier);
            var node = record?.State == "done" ? record.Nodes.FirstOrDefault(n => n.Role.StartsWith("VSA", StringComparison.Ordinal)) : null;
            if (node is null || node.Ip.Length == 0) throw new DeploymentException(400, "The VSA of this deployment is not known any more: type its address.");
            if (AdminPasswordOf(earlier, node.BuildId) is not { Length: > 0 } password)
            {
                throw new DeploymentException(400, $"The plugin does not keep the veeamadmin password of {node.Hostname}: type its address and password.");
            }
            return new KeyValuePair<string, string>[]
            {
                new("target_address", node.Ip), new("target_user", "veeamadmin"), new("target_password", password), new("target_insecure", "on"),
            };
        }
        return Array.Empty<KeyValuePair<string, string>>();
    }

    private sealed record CheckedAttach(AttachInfo Info, string TenantPassword, string? VbrPassword);

    private static CheckedAttach CheckAttach(AttachOptions a, Tenant? tenant, bool wire, List<(NodeRequest Node, BuildInfo Info, JObject Config)> builds)
    {
        if (tenant is null) throw new DeploymentException(400, "Attaching to VSPC needs a tenant.");
        if (!wire) throw new DeploymentException(400, "Attaching to VSPC needs the wiring: the VSPC server must reach the VSA.");
        var vsa = builds.FirstOrDefault(b => (b.Node.Role ?? "").StartsWith("VSA", StringComparison.Ordinal));
        if (vsa.Info is null) throw new DeploymentException(400, "Attaching to VSPC needs a VSA in the topology.");
        if (!IsTrue(vsa.Config, "ExternalManagersInstallationEnabled"))
        {
            throw new DeploymentException(400, $"Attaching to VSPC needs External managers enabled in the VSA build ({vsa.Info.FileName}): set it in Options → External managers + High availability, and build again.");
        }
        if (string.IsNullOrWhiteSpace(a.Gateway) || string.IsNullOrWhiteSpace(a.TenantUser) || string.IsNullOrEmpty(a.TenantPassword))
        {
            throw new DeploymentException(400, "Attaching to VSPC needs the Cloud Connect gateway and the tenant's Cloud Connect account and password.");
        }
        // Default: the account the build has for this, else veeamadmin.
        var vbrUser = string.IsNullOrWhiteSpace(a.VbrUser) ? vsa.Info.AttachUser ?? "veeamadmin" : a.VbrUser.Trim();
        if (UserHasMfa(vsa.Config, vbrUser))
        {
            throw new DeploymentException(400, $"{vbrUser} has MFA, and PowerShell cannot sign in with it. Choose an account of the VSA build without MFA: tick \"VSPC attachment account\" when you create the seed ISO, and build again.");
        }
        if (RoleProblem(vsa.Config, vbrUser) is { } problem) throw new DeploymentException(400, problem);
        if (!vsa.Info.KeepsSecrets && string.IsNullOrEmpty(a.VbrPassword))
        {
            throw new DeploymentException(400, $"Type the password of {vbrUser}, or use a VSA build that keeps its secrets for deployment.");
        }
        var info = new AttachInfo
        {
            Requested = true,
            GatewayAddress = a.Gateway.Trim(),
            GatewayPort = a.Port is > 0 and < 65536 ? a.Port.Value : 6180,
            CloudConnectUser = a.TenantUser.Trim(),
            GatewayThumbprint = NormalizeThumbprint(a.GatewayThumbprint),
            VbrUser = vbrUser,
            State = "pending",
        };
        return new CheckedAttach(info, a.TenantPassword, string.IsNullOrEmpty(a.VbrPassword) ? null : a.VbrPassword);
    }

    /// <summary>A SHA-1 or SHA-256 certificate thumbprint as hex (spaces and colons removed), or "" when none was given.</summary>
    private static string NormalizeThumbprint(string? value)
    {
        var hex = new string((value ?? "").Where(char.IsAsciiHexDigit).ToArray()).ToUpperInvariant();
        if (hex.Length == 0) return "";
        if (hex.Length is not (40 or 64)) throw new DeploymentException(400, "The gateway certificate thumbprint must be 40 (SHA-1) or 64 (SHA-256) hexadecimal characters.");
        return hex;
    }

    private static JObject? UserOf(JObject config, string name)
    {
        var users = Get(config, "Users");
        var list = users is JArray arr ? arr.OfType<JObject>() : users is JObject one ? new[] { one } : Enumerable.Empty<JObject>();
        return list.FirstOrDefault(u => string.Equals((string?)Get(u, "name"), name, StringComparison.Ordinal));
    }

    /// <summary>Why PowerShell would refuse the account for its role, or null. Builds of 2.0.4 to 3.1.0 have such a svc-vspc.</summary>
    private static string? RoleProblem(JObject config, string user) =>
        UserOf(config, user) is { } match && (string?)Get(match, "role") == "Service Account"
            ? $"{user} has the Service Account role in this build: Veeam PowerShell only accepts a Backup Administrator, which a Service Account cannot be. Build the seed ISO again, or type an account of the VSA that has that role."
            : null;

    private static bool UserHasMfa(JObject config, string user)
    {
        if (string.Equals(user, "veeamadmin", StringComparison.OrdinalIgnoreCase))
        {
            return !IsTrue(config, "VeeamAdminIsTempPassword") && (Get(config, "VeeamAdminIsMfaEnabled") is not { } v || IsTrueToken(v));
        }
        return UserOf(config, user) is { } match && Get(match, "isMfaEnabled") is { } m && IsTrueToken(m);
    }

    // ---- follow --------------------------------------------------------------------------

    /// <summary>The engine's view of a deployment (null when the engine no longer has it), synced into the record.</summary>
    public async Task<(DeploymentRecord Record, JsonNode? View)> GetAsync(string id, CancellationToken cancellationToken)
    {
        var record = _store.Get(id) ?? throw new DeploymentException(404, "This deployment does not exist any more.");
        JsonNode? view = null;
        if (_engine.State == EngineState.Running)
        {
            var engine = await _engine.ClientAsync(cancellationToken).ConfigureAwait(false);
            var answer = await engine.GetAsync($"/deploy/{id}/view.json", cancellationToken).ConfigureAwait(false);
            if (answer.Status == HttpStatusCode.OK)
            {
                view = answer.Json();
                record = Sync(record, view?["deployment"]);
            }
        }
        return (record, view);
    }

    /// <summary>Copies the engine's state and node statuses into the record.</summary>
    private DeploymentRecord Sync(DeploymentRecord record, JsonNode? deployment)
    {
        if (deployment is null) return record;
        var state = (string?)deployment["state"] ?? record.State;
        var nodes = deployment["nodes"] as JsonArray;
        var updated = record with
        {
            State = state,
            Error = (string?)deployment["error"] ?? "",
            FinishedAt = DateTimeOffset.TryParse((string?)deployment["finished_at"], out var f) && f.Year > 1 ? f : record.FinishedAt,
            Nodes = record.Nodes.Select(n =>
            {
                var e = nodes is not null && n.Index < nodes.Count ? nodes[n.Index] : null;
                return e is null ? n : n with
                {
                    Hostname = (string?)e["hostname"] is { Length: > 0 } h ? h : n.Hostname,
                    Step = (string?)e["step"] ?? n.Step,
                    VmId = (string?)e["vm_id"] ?? n.VmId,
                    Ip = (string?)e["ip"] ?? n.Ip,
                    Error = (string?)e["error"] ?? "",
                };
            }).ToList(),
        };
        if (updated != record) _store.Save(updated);
        return updated;
    }

    /// <summary>One pass of the monitor over the deployments that still need something.</summary>
    public async Task MonitorAsync(TimeSpan secretsLifetime, CancellationToken cancellationToken)
    {
        try
        {
            SweepOutputs();
        }
        catch (IOException e)
        {
            _logger.LogWarning("Could not sweep the engine's build folder: {Error}", e.Message);
        }
        foreach (var record in _store.List())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = record;
            try
            {
                if (!current.IsFinal || !current.OutputsCleaned || (current.Attach.Requested && current.Attach.State == "pending"))
                {
                    if (_engine.State != EngineState.Running) continue;
                    (current, _) = await GetAsync(current.Id, cancellationToken).ConfigureAwait(false);
                }
                if (current.IsFinal && !current.OutputsCleaned)
                {
                    CleanOutputs(current.Nodes.Select(n => n.BuildId), current.Id, MonitorGrace);
                    if (current.Nodes.All(n => !_outputs.IsPresent(n.BuildId) || IsUsedElsewhere(n.BuildId, current.Id)))
                    {
                        current = _store.Update(current.Id, r => r with { OutputsCleaned = true }) ?? current;
                    }
                }
                if (current.State == "done" && current.Attach.Requested && current.Attach.State == "pending")
                {
                    await AttachAsync(current.Id, cancellationToken).ConfigureAwait(false);
                    current = _store.Get(current.Id) ?? current;
                }
                if (current.IsFinal && current.FinishedAt is { } finished && DateTimeOffset.UtcNow - finished > secretsLifetime
                    && current.Attach.State != "pending" && _secrets.Exists(current.Id))
                {
                    _secrets.Delete(current.Id);
                    _logger.LogInformation("Secrets of deployment {Id} deleted ({Days} days after it ended).", current.Id, (int)secretsLifetime.TotalDays);
                }
            }
            catch (DeploymentException)
            {
                // the record is gone
            }
            catch (Exception e) when (e is HttpRequestException or EngineUnavailableException or IOException)
            {
                _logger.LogDebug("Monitor could not follow deployment {Id}: {Error}", current.Id, e.Message);
            }
        }
    }

    /// <summary>Builds handed for a run are kept at least this long by the monitor (a retry may have just handed them).</summary>
    private readonly TimeSpan MonitorGrace;

    /// <summary>
    /// Deletes the builds handed to the engine, except those another unfinished deployment still uses.
    /// The monitor passes a grace period; a failed start cleans at once.
    /// </summary>
    private void CleanOutputs(IEnumerable<string> buildIds, string? exceptDeployment, TimeSpan? grace = null)
    {
        var busy = _store.List()
            .Where(r => r.Id != exceptDeployment && !r.IsFinal)
            .SelectMany(r => r.Nodes.Select(n => n.BuildId))
            .ToHashSet();
        foreach (var buildId in buildIds.Where(b => !busy.Contains(b))) _outputs.Remove(buildId, grace ?? TimeSpan.Zero);
    }

    /// <summary>Deletes any build left in the engine's folder that no unfinished deployment uses (crash, old version).</summary>
    private void SweepOutputs()
    {
        var wanted = _store.List()
            .Where(r => !r.IsFinal || !r.OutputsCleaned)
            .SelectMany(r => r.Nodes.Select(n => n.BuildId))
            .ToHashSet();
        foreach (var buildId in _outputs.Present().Where(b => !wanted.Contains(b))) _outputs.Remove(buildId, MonitorGrace);
    }

    // ---- actions -------------------------------------------------------------------------

    /// <summary>stop | remove | retry | rewire | seed-cleared. Retry answers the new deployment.</summary>
    public async Task<DeploymentRecord> ActAsync(string id, string action, Dictionary<string, string>? fields, VspcUser user, CancellationToken cancellationToken)
    {
        var record = _store.Get(id) ?? throw new DeploymentException(404, "This deployment does not exist any more.");
        var form = new List<KeyValuePair<string, string>>();
        foreach (var (name, value) in fields ?? new Dictionary<string, string>())
        {
            // After an engine restart the hypervisor password is asked again (the engine keeps none in memory).
            var targetField = name.StartsWith("target_", StringComparison.Ordinal) && DeployFields.Common.Contains(name);
            if (!DeployFields.IsHypervisorField(record.Provider, name) && name != "wire_timeout" && !targetField)
            {
                throw new DeploymentException(400, $"Unknown field: {name}.");
            }
            form.Add(new(name, value));
        }
        if (!form.Any(f => f.Key == "provider")) form.Add(new("provider", record.Provider));

        if (action is "retry" or "rewire")
        {
            // The relay and its password live as long as the service: the engine gets the current ones when it has to reconnect.
            var target = await TargetAsync(record.Form, cancellationToken).ConfigureAwait(false);
            if (target.Count > 0) form.RemoveAll(f => f.Key.StartsWith("target_", StringComparison.Ordinal));
            form.AddRange(target);
            // Marked first: whatever happens next, the monitor takes the builds back once the record is final.
            record = _store.Update(id, r => r with { OutputsCleaned = false }) ?? record;
            RematerializeOutputs(record);
        }

        var engine = await _engine.ClientAsync(cancellationToken).ConfigureAwait(false);
        var answer = await engine.PostFormAsync($"/deploy/{id}/{action}", form, cancellationToken).ConfigureAwait(false);
        if (answer.Location is { } l && l.StartsWith("/deploy?copy=", StringComparison.Ordinal))
        {
            throw new DeploymentException(409, "The deployment engine restarted since this deployment ran: type the hypervisor password again.");
        }
        if (answer.Status != HttpStatusCode.SeeOther) throw new DeploymentException((int)answer.Status is 404 ? 404 : 400, EngineMessage(answer));
        _logger.LogInformation("Deployment {Id}: {Action} by {User} ({UserRef}).", id, action, user.Name, user.Ref);

        if (action == "retry" && answer.DeploymentId is { } newId && newId != id)
        {
            var retry = record with
            {
                Id = newId,
                CreatedAt = DateTimeOffset.UtcNow,
                CreatedBy = user.Name,
                CreatedByUid = user.Uid,
                RetriedFrom = id,
                State = "pending",
                Error = "",
                FinishedAt = null,
                OutputsCleaned = false,
                Nodes = record.Nodes.Select(n => n with { Step = "", VmId = "", Ip = "", Error = "" }).ToList(),
                Attach = record.Attach.Requested ? record.Attach with { State = "pending", Message = "", At = null } : record.Attach,
            };
            _store.Save(retry);
            _secrets.Save(newId, _secrets.Get(id));
            return retry;
        }
        _store.Update(id, r => r with { OutputsCleaned = action is "retry" or "rewire" ? false : r.OutputsCleaned, State = action is "rewire" ? "running" : r.State });
        return (await GetAsync(id, cancellationToken).ConfigureAwait(false)).Record;
    }

    private bool IsUsedElsewhere(string buildId, string deploymentId) =>
        _store.List().Any(r => r.Id != deploymentId && !r.IsFinal && r.Nodes.Any(n => n.BuildId == buildId));

    private void RematerializeOutputs(DeploymentRecord record)
    {
        var secrets = _secrets.Get(record.Id);
        foreach (var node in record.Nodes)
        {
            var problem = _outputs.Materialize(node.BuildId, secrets.AdminPasswords.GetValueOrDefault(node.BuildId));
            if (problem is not null) throw new DeploymentException(409, problem);
        }
    }

    /// <summary>Deletes the deployment from the engine (VMs are not touched) and from the plugin.</summary>
    public async Task DeleteAsync(string id, VspcUser user, CancellationToken cancellationToken)
    {
        var record = _store.Get(id) ?? throw new DeploymentException(404, "This deployment does not exist any more.");
        if (!record.IsFinal) throw new DeploymentException(409, "Stop the deployment before removing it from the history.");
        if (_engine.State == EngineState.Running)
        {
            var engine = await _engine.ClientAsync(cancellationToken).ConfigureAwait(false);
            var answer = await engine.DeleteAsync($"/deploy/{id}", cancellationToken).ConfigureAwait(false);
            if (!answer.IsSuccess && answer.Status != HttpStatusCode.NotFound) throw new DeploymentException(400, EngineMessage(answer));
        }
        CleanOutputs(record.Nodes.Select(n => n.BuildId), id);
        _secrets.Delete(id);
        _store.Delete(id);
        _logger.LogInformation("Deployment {Id} removed from the history by {User} ({UserRef}).", id, user.Name, user.Ref);
    }

    /// <summary>The VSA admin sign-in of a finished deployment, for the result card. Audited.</summary>
    public (string Address, string User, string Password, bool Temporary) Reveal(string id, VspcUser user)
    {
        var record = _store.Get(id) ?? throw new DeploymentException(404, "This deployment does not exist any more.");
        if (record.State != "done") throw new DeploymentException(409, "The password is shown once the deployment succeeded.");
        var node = record.Nodes.FirstOrDefault(n => n.Role.StartsWith("VSA", StringComparison.Ordinal))
            ?? throw new DeploymentException(404, "This deployment has no VSA.");
        var config = _builds.OpenSecrets(node.BuildId) is { } full ? JObject.Parse(full) : null;
        var password = AdminPasswordOf(id, node.BuildId);
        if (string.IsNullOrEmpty(password)) throw new DeploymentException(404, "The plugin does not keep this password: see the secrets sheet of the build.");
        _logger.LogWarning("VSA admin password of deployment {Id} shown to {User} ({UserRef}).", id, user.Name, user.Ref);
        return (node.Ip, "veeamadmin", password, config is not null && IsTrue(config, "VeeamAdminIsTempPassword"));
    }

    // ---- VSPC attachment -----------------------------------------------------------------

    public Task<string?> AttachCheckAsync(CancellationToken cancellationToken) => _attach.CheckAsync(cancellationToken);

    /// <summary>Runs the attachment script for a finished deployment (by the monitor, or again from the UI).</summary>
    public async Task<DeploymentRecord> AttachAsync(string id, CancellationToken cancellationToken)
    {
        await _attachLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var record = _store.Get(id) ?? throw new DeploymentException(404, "This deployment does not exist any more.");
            if (!record.Attach.Requested) throw new DeploymentException(400, "This deployment was not set to attach to VSPC.");
            if (record.State != "done") throw new DeploymentException(409, "The VSA is attached once the deployment succeeded.");
            var node = record.Nodes.FirstOrDefault(n => n.Role.StartsWith("VSA", StringComparison.Ordinal));
            var secrets = _secrets.Get(id);
            string? problem = null;
            string? vbrPassword = secrets.VbrPassword;
            if (node is not null && _builds.GetConfig(node.BuildId) is { } config && RoleProblem(JObject.Parse(config), record.Attach.VbrUser) is { } refused)
            {
                // A build of 2.0.4 to 3.1.0: another account of the build that PowerShell accepts does, when there is one.
                if (_builds.Get(node.BuildId)?.AttachUser is { } other)
                {
                    _logger.LogInformation("Deployment {Id}: the VSPC attachment signs in as {Account}, not {Refused}.", id, other, record.Attach.VbrUser);
                    record = _store.Update(id, r => r with { Attach = r.Attach with { VbrUser = other } })!;
                    vbrPassword = null;
                }
                else
                {
                    problem = refused;
                }
            }
            // The static IP of the build, when it has one, rather than the address the hypervisor reports.
            var address = node is null ? "" : StaticIpOf(node.BuildId) ?? node.Ip;
            if (problem is not null) { /* said above */ }
            else if (node is null || string.IsNullOrEmpty(address)) problem = "The address of the VSA is not known.";
            else if (secrets.CloudConnectPassword is null) problem = "The Cloud Connect password is no longer kept: start the attachment again with it.";
            else if (vbrPassword is null && _builds.OpenSecrets(node.BuildId) is { } full)
            {
                vbrPassword = PasswordOf(JObject.Parse(full), record.Attach.VbrUser);
            }
            problem ??= vbrPassword is null ? $"The password of {record.Attach.VbrUser} is not known." : await _attach.CheckAsync(cancellationToken).ConfigureAwait(false);
            if (problem is not null)
            {
                return _store.Update(id, r => r with { Attach = r.Attach with { State = "failed", Message = problem, At = DateTimeOffset.UtcNow } })!;
            }

            _store.Update(id, r => r with { Attach = r.Attach with { State = "running", Message = "", At = DateTimeOffset.UtcNow } });
            var result = await _attach.RunAsync(new AttachRequest(address, record.Attach.VbrUser, vbrPassword!, record.Attach.GatewayAddress,
                record.Attach.GatewayPort, record.Attach.CloudConnectUser, secrets.CloudConnectPassword!,
                $"Attached by autodeploy-vspc for {record.Tenant?.Name ?? "tenant"}", record.Attach.GatewayThumbprint), cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Deployment {Id}: VSPC attachment of {Server} {Result}: {Message}", id, address, result.Ok ? "succeeded" : "failed", result.Message);
            return _store.Update(id, r => r with { Attach = r.Attach with { State = result.Ok ? "done" : "failed", Message = result.Message, At = DateTimeOffset.UtcNow } })!;
        }
        finally
        {
            _attachLock.Release();
        }
    }

    /// <summary>Sets the attachment back to pending (optionally with a new Cloud Connect password); the monitor runs it.</summary>
    public DeploymentRecord RetryAttach(string id, string? cloudConnectPassword, string? vbrPassword)
    {
        var record = _store.Get(id) ?? throw new DeploymentException(404, "This deployment does not exist any more.");
        if (!record.Attach.Requested) throw new DeploymentException(400, "This deployment was not set to attach to VSPC.");
        if (!string.IsNullOrEmpty(cloudConnectPassword) || !string.IsNullOrEmpty(vbrPassword))
        {
            var secrets = _secrets.Get(id);
            _secrets.Save(id, secrets with
            {
                CloudConnectPassword = string.IsNullOrEmpty(cloudConnectPassword) ? secrets.CloudConnectPassword : cloudConnectPassword,
                VbrPassword = string.IsNullOrEmpty(vbrPassword) ? secrets.VbrPassword : vbrPassword,
            });
        }
        return _store.Update(id, r => r with { Attach = r.Attach with { State = "pending", Message = "", At = null } })!;
    }

    /// <summary>The veeamadmin password: from the build's kept secrets, else as typed for the deployment.</summary>
    private string? AdminPasswordOf(string id, string buildId) =>
        (_builds.OpenSecrets(buildId) is { } full ? (string?)Get(JObject.Parse(full), "VeeamAdminPassword") : null)
        ?? _secrets.Get(id).AdminPasswords.GetValueOrDefault(buildId);

    private string? StaticIpOf(string buildId)
    {
        var config = _builds.GetConfig(buildId) is { } json ? JObject.Parse(json) : null;
        if (config is null || Get(config, "UseDHCP") is not { } dhcp || IsTrueToken(dhcp)) return null;
        return (string?)Get(config, "StaticIP") is { Length: > 0 } ip ? ip : null;
    }

    private static string? PasswordOf(JObject config, string user)
    {
        if (string.Equals(user, "veeamadmin", StringComparison.OrdinalIgnoreCase)) return (string?)Get(config, "VeeamAdminPassword");
        return UserOf(config, user) is { } match ? (string?)Get(match, "password") : null;
    }

    // ---- helpers -------------------------------------------------------------------------

    private static string Value(IReadOnlyDictionary<string, string> fields, string name) =>
        fields.TryGetValue(name, out var v) ? v.Trim() : "";

    private static bool IsOn(IReadOnlyDictionary<string, string> fields, string name) =>
        fields.TryGetValue(name, out var v) && !string.IsNullOrEmpty(v);

    private static JToken? Get(JObject o, string name) =>
        o.Properties().FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))?.Value;

    private static bool IsTrue(JObject o, string name) => Get(o, name) is { } v && IsTrueToken(v);

    private static bool IsTrueToken(JToken v) =>
        v.Type == JTokenType.Boolean ? (bool)v : string.Equals((string?)v, "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>The engine's error text (http.Error writes text/plain), shortened.</summary>
    private static string EngineMessage(EngineResponse answer)
    {
        var text = answer.Body.Trim();
        if (text.StartsWith('<')) text = "";
        if (text.Length > 600) text = text[..600] + "…";
        return string.IsNullOrEmpty(text) ? $"The deployment engine refused the request ({(int)answer.Status})." : text;
    }
}
