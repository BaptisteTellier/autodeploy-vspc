using System.Net;
using System.Text.Json.Nodes;
using AutodeployVspc.Service.Builds;
using AutodeployVspc.Service.Deployments;
using AutodeployVspc.Service.Engine;
using AutodeployVspc.Service.Security;
using AutodeployVspc.Service.Vspc;

namespace AutodeployVspc.Service.Api;

/// <summary>
/// The Deployments menu's API (exported to api.json by the build), Portal Administrators only, POST like the
/// seed API. Hypervisor calls (connections, discovery, ISO lists, connection tests) go to the
/// engine with an allow-listed set of fields; deployments go through <see cref="DeploymentService"/>.
/// </summary>
public static class DeployApi
{
    private const string AttachOff = "The attachment to VSPC is turned off.";

    public sealed record IdBody(string? Id);
    public sealed record ListBody(string? TenantUid);
    public sealed record FieldsBody(Dictionary<string, string>? Fields);
    public sealed record ActionBody(string? Id, Dictionary<string, string>? Fields);
    public sealed record IsoPathBody(string? Id, string? Path);
    public sealed record ConnectionBody(string? Name, string? Provider, Dictionary<string, string>? Fields, bool SavePassword);
    public sealed record StartBody(string? TenantUid, Dictionary<string, string>? Fields, List<NodeRequest>? Nodes,
        Dictionary<string, string>? AdminPasswords, AttachOptions? Attach);
    public sealed record AttachRetryBody(string? Id, string? CloudConnectPassword, string? VbrPassword);

    public static void Map(WebApplication app)
    {
        var api = app.MapPluginApi("/api/v1/deploy");

        api.MapPost("/status", Status);
        api.MapPost("/builds", Builds);
        api.MapPost("/connections/list", ListConnections);
        api.MapPost("/connections/save", SaveConnection);
        api.MapPost("/connections/iso-path", SetIsoPath);
        api.MapPost("/connections/delete", (HttpContext http, IdBody body, IEngine engine, CancellationToken ct) => ConnectionAction(http, body, engine, "delete", ct));
        api.MapPost("/connections/forget", (HttpContext http, IdBody body, IEngine engine, CancellationToken ct) => ConnectionAction(http, body, engine, "forget", ct));
        api.MapPost("/connections/test", (HttpContext http, IdBody body, IEngine engine, CancellationToken ct) => ConnectionAction(http, body, engine, "test", ct));
        api.MapPost("/targets/list", ListTargets);
        api.MapPost("/targets/test", TestTarget);
        api.MapPost("/discover", (FieldsBody body, IEngine engine, CancellationToken ct) => Hypervisor(body, engine, "/deploy/hypervisor/discover", ct));
        api.MapPost("/isos", (FieldsBody body, IEngine engine, CancellationToken ct) => Hypervisor(body, engine, "/deploy/hypervisor/isos", ct));
        api.MapPost("/test", (FieldsBody body, IEngine engine, CancellationToken ct) => Hypervisor(body, engine, "/deploy/test-connection", ct, kind: "hypervisor"));
        api.MapPost("/list", List);
        api.MapPost("/start", Start);
        api.MapPost("/get", Get);
        api.MapPost("/stop", (HttpContext http, ActionBody body, DeploymentService s, DeploymentStore store) => Act(http, body, s, store, "stop"));
        api.MapPost("/remove", (HttpContext http, ActionBody body, DeploymentService s, DeploymentStore store) => Act(http, body, s, store, "remove"));
        api.MapPost("/retry", (HttpContext http, ActionBody body, DeploymentService s, DeploymentStore store) => Act(http, body, s, store, "retry"));
        api.MapPost("/rewire", (HttpContext http, ActionBody body, DeploymentService s, DeploymentStore store) => Act(http, body, s, store, "rewire"));
        api.MapPost("/seed-cleared", (HttpContext http, ActionBody body, DeploymentService s, DeploymentStore store) => Act(http, body, s, store, "seed-cleared"));
        api.MapPost("/delete", Delete);
        api.MapPost("/reveal", Reveal);
        api.MapPost("/attach/retry", AttachRetry);
    }

    private static async Task<IResult> Status(IEngine engine, DeploymentService service, IConfiguration configuration, CancellationToken ct)
    {
        string? attachProblem;
        try
        {
            // Set aside (docs/ARCHITECTURE.md): the check starts PowerShell, so it does not run for nothing.
            attachProblem = configuration.GetValue("Attach:Enabled", false) ? await service.AttachCheckAsync(ct) : AttachOff;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            attachProblem = e.Message;
        }
        return Envelope.Data(new
        {
            engine = engine.State.ToString(),
            engineError = engine.LastError,
            attachAvailable = attachProblem is null,
            attachProblem,
            providers = DeployFields.Providers,
            kinds = DeployFields.Kinds,
        });
    }

    /// <summary>The backup servers that standalone nodes can be added to: those VSPC manages, and the VSAs deployed here.</summary>
    private static async Task<IResult> ListTargets(IVbrProxy vbr, DeploymentStore store, ITenantDirectory tenants, ILogger<DeploymentService> logger, CancellationToken ct)
    {
        string? problem = null;
        IReadOnlyList<ManagedBackupServer> servers = Array.Empty<ManagedBackupServer>();
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var limit = Limited(ct);
            servers = await vbr.ListAsync(limit.Token);
            foreach (var t in await tenants.ListAsync(limit.Token)) names[t.Uid] = t.Name;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(e, "The backup servers could not be read from VSPC.");
            problem = "The backup servers could not be read from VSPC. The plugin needs a VSPC API key of a Portal Administrator: Configuration, Catalog, the gear of the plugin, Change REST API Key. " + e.Message;
        }
        return Envelope.Data(new
        {
            problem,
            servers = servers.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).Select(s => new
            {
                agentUid = s.AgentUid, name = s.Name, version = s.Version, organizationUid = s.OrganizationUid,
                tenant = names.GetValueOrDefault(s.OrganizationUid.ToString()),
            }),
            deployed = store.List().Where(d => d.State == "done").SelectMany(d => d.Nodes.Where(n => n.Role.StartsWith("VSA", StringComparison.Ordinal) && n.Ip.Length > 0).Take(1)
                .Select(n => new { deploymentId = d.Id, name = n.Hostname, address = n.Ip, tenant = d.Tenant?.Name, tenantUid = d.Tenant?.Uid })),
        });
    }

    /// <summary>Asks the backup server for its version through VSPC: proves the proxying is allowed and works.</summary>
    private static async Task<IResult> TestTarget(IdBody body, IVbrProxy vbr, CancellationToken ct)
    {
        if (!Guid.TryParse(body.Id, out var agent)) return Envelope.Error(400, "Choose the backup server.");
        try
        {
            using var limit = Limited(ct);
            using var response = await vbr.SendAsync(agent, HttpMethod.Get, "/api/v1/serverInfo", null, "1.3-rev2", limit.Token);
            var text = await response.Content.ReadAsStringAsync(limit.Token);
            if (response.IsSuccessStatusCode && JsonNode.Parse(text) is JsonObject info)
            {
                return Envelope.Data(new { ok = true, message = $"{(string?)info["name"]} answers through VSPC (version {(string?)info["buildVersion"]})." });
            }
            if (text.Length > 300) text = text[..300];
            return Envelope.Data(new { ok = false, message = $"VSPC answered {(int)response.StatusCode}. Check that REST API Proxying is on, and that the management agent of the server is version 9.4 or later. {text}".TrimEnd() });
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            return Envelope.Data(new { ok = false, message = "The server could not be asked through VSPC: " + e.Message });
        }
    }

    /// <summary>The seed builds a node can use: install mode only, optionally those of a tenant.</summary>
    private static IResult Builds(ListBody body, BuildStore store)
    {
        var builds = store.List()
            .Where(b => string.Equals(b.InstallMode, "install", StringComparison.OrdinalIgnoreCase))
            .Where(b => string.IsNullOrEmpty(body.TenantUid) || b.Tenants.Any(t => string.Equals(t.Uid, body.TenantUid, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        return Envelope.Data(builds, builds.Count);
    }

    private static async Task<IResult> ListConnections(IEngine engine, ConnectionIsoStore isos, CancellationToken ct) =>
        await EngineCall(engine, async client =>
        {
            var answer = await client.GetAsync("/connections", ct);
            var list = answer.Json() as JsonArray ?? new JsonArray();
            var paths = isos.All();
            foreach (var connection in list.OfType<JsonObject>())
            {
                if (paths.TryGetValue((string?)connection["name"] ?? "", out var path)
                    && ConnectionIsoStore.Fields.TryGetValue((string?)connection["provider"] ?? "", out var field)
                    && connection["fields"] is JsonObject fields)
                {
                    fields[field] = path;
                }
            }
            return Envelope.Data(list, list.Count);
        });

    /// <summary>Where the ISOs of a saved connection are, filled in the next time it is picked.</summary>
    private static async Task<IResult> SetIsoPath(HttpContext http, IsoPathBody body, IEngine engine, ConnectionIsoStore isos, CancellationToken ct)
    {
        var name = body.Id?.Trim() ?? "";
        var path = body.Path?.Trim() ?? "";
        if (path.Length > 400 || path.Any(char.IsControl)) return Envelope.Error(400, "Invalid ISO path.");
        return await EngineCall(engine, async client =>
        {
            var known = (await client.GetAsync("/connections", ct)).Json() as JsonArray ?? new JsonArray();
            if (!known.OfType<JsonObject>().Any(c => (string?)c["name"] == name)) return Envelope.Error(404, "This connection does not exist any more.");
            if (isos.All().GetValueOrDefault(name, "") != path)
            {
                isos.Set(name, path);
                await http.AuditAsync("connection.iso-path", $"Changed the ISO path of the hypervisor connection {name}.", "HypervisorConnection", name);
            }
            return Envelope.Data(new { name, path });
        });
    }

    private static async Task<IResult> SaveConnection(HttpContext http, ConnectionBody body, IEngine engine, ConnectionIsoStore isos, ILogger<DeploymentService> logger, CancellationToken ct)
    {
        var provider = body.Provider ?? "";
        if (!DeployFields.Providers.Contains(provider)) return Envelope.Error(400, "Choose a hypervisor.");
        var form = new List<KeyValuePair<string, string>>
        {
            new("connection_name", body.Name?.Trim() ?? ""),
            new("kind", "hypervisor"),
            new("provider", provider),
        };
        string? isoPath = null;
        foreach (var (name, value) in body.Fields ?? new Dictionary<string, string>())
        {
            if (!DeployFields.IsHypervisorField(provider, name) || name is "provider" or "connection") return Envelope.Error(400, $"Unknown field: {name}.");
            if (ConnectionIsoStore.Fields.GetValueOrDefault(provider) == name) isoPath = value;
            else form.Add(new(name, value));
        }
        if (body.SavePassword) form.Add(new("save_password", "on"));
        var user = PortalAdministrators.CurrentUser(http);
        return await EngineCall(engine, async client =>
        {
            var answer = await client.PostFormAsync("/connections", form, ct);
            if (!answer.IsSuccess) return Envelope.Error(400, Message(answer));
            isos.Set(body.Name?.Trim() ?? "", isoPath);
            logger.LogInformation("Hypervisor connection {Name} ({Provider}) saved by {User} ({UserRef}), password saved: {Saved}.", body.Name, provider, user.Name, user.Ref, body.SavePassword);
            await http.AuditAsync("connection.saved", $"Saved the hypervisor connection {body.Name} ({provider}).", "HypervisorConnection", body.Name?.Trim() ?? "");
            return Envelope.Data(answer.Json());
        });
    }

    private static async Task<IResult> ConnectionAction(HttpContext http, IdBody body, IEngine engine, string action, CancellationToken ct)
    {
        var name = body.Id?.Trim() ?? "";
        if (name.Length is 0 or > 64 || name.Any(c => !(char.IsLetterOrDigit(c) || c is ' ' or '-' or '.' or '_')))
        {
            return Envelope.Error(400, "Invalid connection name.");
        }
        var user = PortalAdministrators.CurrentUser(http);
        var logger = http.RequestServices.GetRequiredService<ILogger<DeploymentService>>();
        return await EngineCall(engine, async client =>
        {
            var path = "/connections/" + Uri.EscapeDataString(name);
            using var limit = Limited(ct);
            var answer = action == "delete"
                ? await client.DeleteAsync(path, ct)
                : await client.PostFormAsync($"{path}/{action}", Array.Empty<KeyValuePair<string, string>>(), action == "test" ? limit.Token : ct);
            if (!answer.IsSuccess) return Envelope.Error(answer.Status == HttpStatusCode.NotFound ? 404 : 400, Message(answer));
            if (action == "delete") http.RequestServices.GetRequiredService<ConnectionIsoStore>().Set(name, null);
            if (action != "test")
            {
                logger.LogInformation("Hypervisor connection {Name}: {Action} by {User} ({UserRef}).", name, action, user.Name, user.Ref);
                await http.AuditAsync(action == "delete" ? "connection.deleted" : "connection.password-forgotten",
                    action == "delete" ? $"Deleted the hypervisor connection {name}." : $"Removed the saved password of the hypervisor connection {name}.", "HypervisorConnection", name);
            }
            return Envelope.Data(answer.Json() ?? new JsonObject { ["ok"] = true });
        });
    }

    /// <summary>Connection test, discovery, ISO list: hypervisor fields only.</summary>
    private static async Task<IResult> Hypervisor(FieldsBody body, IEngine engine, string path, CancellationToken ct, string? kind = null)
    {
        var fields = body.Fields ?? new Dictionary<string, string>();
        var provider = fields.GetValueOrDefault("provider") ?? "";
        if (!DeployFields.Providers.Contains(provider)) return Envelope.Error(400, "Choose a hypervisor.");
        var form = new List<KeyValuePair<string, string>>();
        foreach (var (name, value) in fields)
        {
            if (!DeployFields.IsHypervisorField(provider, name)) return Envelope.Error(400, $"Unknown field: {name}.");
            form.Add(new(name, value));
        }
        if (kind is not null) form.Add(new("kind", kind));
        return await EngineCall(engine, async client =>
        {
            using var limit = Limited(ct);
            var answer = await client.PostFormAsync(path, form, limit.Token);
            return answer.IsSuccess ? Envelope.Data(answer.Json()) : Envelope.Error(400, Message(answer));
        });
    }

    private static IResult List(ListBody body, DeploymentStore store)
    {
        var list = store.List()
            .Where(r => string.IsNullOrEmpty(body.TenantUid) || string.Equals(r.Tenant?.Uid, body.TenantUid, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return Envelope.Data(list, list.Count);
    }

    private static async Task<IResult> Start(HttpContext http, StartBody body, DeploymentService service, ITenantDirectory tenants, IConfiguration configuration, ILogger<DeploymentService> logger, CancellationToken ct)
    {
        if (body.Attach is not null && !configuration.GetValue("Attach:Enabled", false)) return Envelope.Error(400, AttachOff);
        var user = PortalAdministrators.CurrentUser(http);
        Tenant? tenant = null;
        if (!string.IsNullOrWhiteSpace(body.TenantUid))
        {
            var (resolved, error) = await SeedApi.ResolveTenants(new[] { body.TenantUid }, tenants, logger, ct);
            if (error is not null) return error;
            tenant = resolved![0];
        }
        return await Run(async () =>
        {
            var record = await service.StartAsync(new StartRequest(body.TenantUid, body.Fields, body.Nodes, body.AdminPasswords, body.Attach), user, tenant, ct);
            await Audit(http, record, "started", "Started");
            return record;
        });
    }

    private static Task<IResult> Get(IdBody body, DeploymentService service, CancellationToken ct) =>
        Run(async () =>
        {
            var (record, view) = await service.GetAsync(body.Id ?? "", ct);
            return new
            {
                record,
                // The engine writes the times of its log in the time of the server, without a date or a zone.
                logUtcOffsetMinutes = (int)DateTimeOffset.Now.Offset.TotalMinutes,
                engine = view is null ? null : new
                {
                    lines = view["lines"],
                    wireStages = view["wire_stages"],
                    hasHv = (bool?)view["has_hv"] ?? false,
                    seed = (bool?)view["seed"] ?? false,
                    lastLineAt = (string?)view["last_line_at"],
                    nodes = view["deployment"]?["nodes"],
                },
            };
        });

    private static Task<IResult> Act(HttpContext http, ActionBody body, DeploymentService service, DeploymentStore store, string action) =>
        Run(async () =>
        {
            DeploymentRecord record;
            try
            {
                // A browser that leaves does not stop the action, nor its line in the audit log.
                record = await service.ActAsync(body.Id ?? "", action, body.Fields, PortalAdministrators.CurrentUser(http), CancellationToken.None);
            }
            catch (Exception) when (action == "remove" && store.Get(body.Id ?? "") is not null)
            {
                // Some machines may be gone already.
                await Audit(http, store.Get(body.Id ?? "")!, "vms-removed", "Tried to remove the virtual machines, without a confirmation, of");
                throw;
            }
            var (code, done) = action switch
            {
                "stop" => ("stopped", "Stopped"),
                "remove" => ("vms-removed", "Removed the virtual machines of"),
                "retry" => ("retried", "Retried"),
                "rewire" => ("wired-again", "Ran the wiring again of"),
                _ => ("seed-cleared", "Removed the seed ISO of"),
            };
            await Audit(http, record, code, done);
            return record;
        });

    private static Task Audit(HttpContext http, DeploymentRecord record, string code, string done)
    {
        var name = string.Join(", ", record.Nodes.Select(n => n.Hostname));
        return http.AuditAsync("deployment." + code, $"{done} the deployment of {name} on {record.Provider}.", "Deployment", name, record.Id, record.Tenant?.Uid);
    }

    private static Task<IResult> Delete(HttpContext http, IdBody body, DeploymentService service, DeploymentStore store, CancellationToken ct) =>
        Run(async () =>
        {
            var record = store.Get(body.Id ?? "");
            await service.DeleteAsync(body.Id ?? "", PortalAdministrators.CurrentUser(http), ct);
            if (record is not null) await Audit(http, record, "deleted", "Deleted from the history");
            return new { deleted = body.Id };
        });

    private static Task<IResult> Reveal(HttpContext http, IdBody body, DeploymentService service, DeploymentStore store)
    {
        http.Response.Headers.CacheControl = "no-store";
        return Run(async () =>
        {
            var (address, user, password, temporary) = service.Reveal(body.Id ?? "", PortalAdministrators.CurrentUser(http));
            if (store.Get(body.Id ?? "") is { } record) await Audit(http, record, "password-shown", "Showed the VSA administrator password of");
            return new { address, user, password, temporary };
        });
    }

    private static Task<IResult> AttachRetry(HttpContext http, AttachRetryBody body, DeploymentService service, IConfiguration configuration, ILogger<DeploymentService> logger)
    {
        if (!configuration.GetValue("Attach:Enabled", false)) return Task.FromResult(Envelope.Error(400, AttachOff));
        var user = PortalAdministrators.CurrentUser(http);
        return Run(async () =>
        {
            var record = service.RetryAttach(body.Id ?? "", body.CloudConnectPassword, body.VbrPassword);
            logger.LogInformation("Deployment {Id}: VSPC attachment asked again by {User} ({UserRef}).", record.Id, user.Name, user.Ref);
            await Audit(http, record, "attachment-retried", "Ran the VSPC attachment again of");
            return record;
        });
    }

    // ---- helpers -------------------------------------------------------------------------

    private static async Task<IResult> Run<T>(Func<Task<T>> action)
    {
        try
        {
            var data = await action();
            return Envelope.Data(data);
        }
        catch (DeploymentException e)
        {
            return Envelope.Error(e.Status, e.Message);
        }
        catch (EngineUnavailableException e)
        {
            return Envelope.Error(503, e.Message);
        }
        catch (HttpRequestException)
        {
            return Envelope.Error(503, "The deployment engine did not answer. Try again in a moment.");
        }
    }

    /// <summary>VSPC gives up on a request after 30 seconds (502): answer before it, with a message that says why.</summary>
    private static CancellationTokenSource Limited(CancellationToken request)
    {
        var limit = CancellationTokenSource.CreateLinkedTokenSource(request);
        limit.CancelAfter(TimeSpan.FromSeconds(25));
        return limit;
    }

    private static async Task<IResult> EngineCall(IEngine engine, Func<IEngineClient, Task<IResult>> call)
    {
        try
        {
            return await call(await engine.ClientAsync(CancellationToken.None));
        }
        catch (EngineUnavailableException e)
        {
            return Envelope.Error(503, e.Message);
        }
        catch (OperationCanceledException)
        {
            return Envelope.Error(504, "The hypervisor did not answer within 25 seconds. Check its address and that the VSPC server reaches it, then try again.");
        }
        catch (HttpRequestException)
        {
            return Envelope.Error(503, "The deployment engine did not answer. Try again in a moment.");
        }
    }

    private static string Message(EngineResponse answer)
    {
        if (answer.Json() is JsonObject o && ((string?)o["error"] ?? (string?)o["message"]) is { Length: > 0 } m) return m;
        var text = answer.Body.Trim();
        return text.Length is > 0 and < 600 && !text.StartsWith('<') ? text : $"The deployment engine refused the request ({(int)answer.Status}).";
    }
}
