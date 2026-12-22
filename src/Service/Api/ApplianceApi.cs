using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AutodeployVspc.Service.Appliances;
using AutodeployVspc.Service.Security;

namespace AutodeployVspc.Service.Api;

/// <summary>Appliance Management (/api/v1/appliances/*): the Host Management API of the appliances, for Portal Administrators.</summary>
public static partial class ApplianceApi
{
    public sealed record IdBody(string? Id);
    public sealed record AddBody(string? Name, string? Address, string? Key, string? TenantUid);
    public sealed record KeyBody(string? Id, string? Key);
    public sealed record ActionBody(string? Id, string? Action, string? Value, string? Confirm);
    public sealed record DownloadBody(string? Id, string? Bundle);

    [GeneratedRegex(@"\A[A-Za-z0-9]([A-Za-z0-9.\-:]*[A-Za-z0-9])?\z")]
    private static partial Regex HostPattern();
    [GeneratedRegex(@"\A[A-Za-z0-9_\-]{1,64}\z")]
    private static partial Regex BundlePattern();
    [GeneratedRegex(@"[^A-Za-z0-9._\-]")]
    private static partial Regex UnsafeName();

    public static void Map(WebApplication app)
    {
        var api = app.MapPluginApi("/api/v1/appliances");
        api.MapPost("/list", (ApplianceStore store) => Envelope.Data(store.List()));
        api.MapPost("/summary", (IdBody body, ApplianceStore store, IHostClient host, CancellationToken ct) =>
            Read(body.Id, store, host, ["appliance", "resources", "volumes", "time"], ct));
        api.MapPost("/get", (IdBody body, ApplianceStore store, IHostClient host, CancellationToken ct) => Read(body.Id, store, host, Reads.Keys.ToArray(), ct));
        api.MapPost("/timezones", (IdBody body, ApplianceStore store, IHostClient host, CancellationToken ct) =>
            With(body.Id, store, async (a, key) => Envelope.Data(await host.CallAsync(a.Address, key, HttpMethod.Get, "time/timezones", null, ct))));
        api.MapPost("/action", Act);
        api.MapPost("/add", Add);
        api.MapPost("/remove", Remove);
        api.MapPost("/key", SaveKey);
        api.MapPost("/key/forget", ForgetKey);
        api.MapPost("/download", Download);
    }

    private static readonly Dictionary<string, string> Reads = new()
    {
        ["appliance"] = "appliance",
        ["resources"] = "monitoring/resourceUsage",
        ["volumes"] = "monitoring/volumes",
        ["time"] = "time",
        ["ntp"] = "time/ntp",
        ["key"] = "keys/self",
        ["passwordAge"] = "users/password/maxAge",
        ["syslog"] = "monitoring/syslog",
        ["nodeExporter"] = "monitoring/nodeExporter",
        ["services"] = "services?offset=0&limit=100",
        ["events"] = "events?offset=0&limit=20",
        ["bundles"] = "supportBundles",
        ["hardware"] = "logs/hardware/task",
    };

    /// <summary>Each part is read on its own: one that fails (a missing scope, for one) does not hide the others.</summary>
    private static Task<IResult> Read(string? id, ApplianceStore store, IHostClient host, string[] parts, CancellationToken ct) => With(id, store, async (a, key) =>
    {
        var answers = await Task.WhenAll(parts.Select(async part =>
        {
            try
            {
                return (part, data: await host.CallAsync(a.Address, key, HttpMethod.Get, Reads[part], null, ct), error: (HostException?)null);
            }
            catch (HostException e)
            {
                return (part, data: (JsonNode?)null, error: part == "hardware" && e.Status == 404 ? null : e); // no report was ever asked for
            }
        }));
        // Refused or unreachable for every part: say it once.
        if (answers.All(x => x.error is not null)) return Envelope.Error(StatusCodes.Status502BadGateway, answers[0].error!.Message);
        return Envelope.Data(new
        {
            data = answers.ToDictionary(x => x.part, x => x.data),
            errors = answers.Where(x => x.error is not null).ToDictionary(x => x.part, x => x.error!.Message),
        });
    });

    private static async Task<IResult> With(string? id, ApplianceStore store, Func<Appliance, string, Task<IResult>> use)
    {
        if (store.Get(id) is not { } appliance) return Envelope.Error(404, "This appliance is not in the list any more.");
        if (store.KeyOf(appliance) is not { } key) return Envelope.Error(409, "No Host Management key for this appliance: create one in its Host Management page (API keys) and paste it here.");
        try
        {
            return await use(appliance, key);
        }
        catch (HostException e)
        {
            return Envelope.Error(StatusCodes.Status502BadGateway, e.Message);
        }
    }

    private static Task<IResult> Act(HttpContext http, ActionBody body, ApplianceStore store, IHostClient host, CancellationToken ct) => With(body.Id, store, async (a, key) =>
    {
        var value = body.Value?.Trim() ?? "";
        async Task<JsonNode?> Call(HttpMethod method, string path, object? content = null)
        {
            if (method == HttpMethod.Get) return await host.CallAsync(a.Address, key, method, path, content, ct);
            try
            {
                // A browser that leaves does not stop a change, nor its line in the audit log.
                return await host.CallAsync(a.Address, key, method, path, content, CancellationToken.None);
            }
            catch (Exception e) when (e is not HostException { Status: > 0 })
            {
                // No answer: a reboot can cut the connection. The appliance may have done it.
                await http.AuditAsync("appliance." + body.Action, $"Sent the action {body.Action} to the appliance {a.Name}, which did not confirm it.", "Appliance", a.Name, a.Id, a.Tenant?.Uid);
                throw;
            }
        }
        // What affects everyone on the appliance is confirmed with its name.
        if (body.Action is "reboot" or "shutdown" or "password-age" && !string.Equals(body.Confirm?.Trim(), a.Name, StringComparison.OrdinalIgnoreCase))
        {
            return Envelope.Error(400, $"Type the name of the appliance ({a.Name}) to confirm.");
        }
        string done;
        switch (body.Action)
        {
            case "ntp":
                var names = value.Split([',', ' ', ';', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries);
                if (names.Length is 0 or > 10 || names.Any(n => n.Length > 253 || !HostPattern().IsMatch(n))) return Envelope.Error(400, "Type 1 to 10 NTP servers.");
                var current = (await Call(HttpMethod.Get, "time/ntp"))?["servers"] as JsonArray ?? [];
                // The whole list is replaced: the options of a server that stays are kept.
                await Call(HttpMethod.Put, "time/ntp", new
                {
                    servers = names.Select(n => new
                    {
                        type = "server", server = n,
                        options = current.OfType<JsonObject>().FirstOrDefault(s => string.Equals((string?)s["server"], n, StringComparison.OrdinalIgnoreCase))?["options"]?.DeepClone() ?? new JsonArray(),
                    }),
                });
                done = "Set the NTP servers to " + string.Join(", ", names);
                break;
            case "ntp-sync":
                await Call(HttpMethod.Post, "time/ntp/sync");
                done = "Asked for a time sync";
                break;
            case "timezone":
                if (!((await Call(HttpMethod.Get, "time/timezones")) as JsonArray ?? []).Any(z => (string?)z == value)) return Envelope.Error(400, "The appliance does not know this time zone.");
                await Call(HttpMethod.Put, "time/timezone", new { timezone = value });
                done = "Set the time zone to " + value;
                break;
            case "password-age":
                if (!int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var days) || days is not (-1 or (>= 1 and <= 365)))
                {
                    return Envelope.Error(400, "Type a number of days from 1 to 365, or -1 for passwords that never expire.");
                }
                await Call(HttpMethod.Put, "users/password/maxAge", new { maxAgeDays = days });
                done = days < 0 ? "Set the passwords to never expire" : $"Set the maximum age of the passwords to {days} days";
                break;
            case "rescan":
                await Call(HttpMethod.Post, "storage/rescan");
                done = "Started a storage rescan";
                break;
            case "bundle":
                await Call(HttpMethod.Post, "supportBundles", new { includeConfigDb = false });
                done = "Started a support bundle";
                break;
            case "bundle-delete":
                if (!BundlePattern().IsMatch(value)) return Envelope.Error(400, "Unknown support bundle.");
                await Call(HttpMethod.Delete, "supportBundles/" + value);
                done = "Deleted a support bundle";
                break;
            case "hardware":
                await Call(HttpMethod.Post, "logs/hardware/task");
                done = "Started a hardware report";
                break;
            case "reboot":
                await Call(HttpMethod.Post, "appliance/reboot");
                done = "Asked for a reboot";
                break;
            case "shutdown":
                await Call(HttpMethod.Post, "appliance/shutdown");
                done = "Asked for a shutdown";
                break;
            default:
                return Envelope.Error(400, "Unknown action.");
        }
        await http.AuditAsync("appliance." + body.Action, $"{done} on the appliance {a.Name}.", "Appliance", a.Name, a.Id, a.Tenant?.Uid);
        return Envelope.Data(new { done });
    });

    private static async Task<IResult> Add(HttpContext http, AddBody body, ApplianceStore store, IHostClient host, ITenantDirectory tenants, ILogger<ApplianceStore> logger, CancellationToken ct)
    {
        var address = body.Address?.Trim() ?? "";
        var key = body.Key?.Trim() ?? "";
        if (address.Length > 253 || !HostPattern().IsMatch(address)) return Envelope.Error(400, "Type the IP address or the name of the appliance.");
        if (key.Length is 0 or > 512) return Envelope.Error(400, "Paste a Host Management API key of the appliance.");
        if (store.List().Any(a => string.Equals(a.Address, address, StringComparison.OrdinalIgnoreCase))) return Envelope.Error(409, "This appliance is already in the list.");
        Tenant? tenant = null;
        if (!string.IsNullOrWhiteSpace(body.TenantUid))
        {
            var (resolved, error) = await SeedApi.ResolveTenants([body.TenantUid], tenants, logger, ct);
            if (error is not null) return error;
            tenant = resolved![0];
        }
        try
        {
            // The key is tried before anything is kept, and the appliance says its own name.
            var info = await host.CallAsync(address, key, HttpMethod.Get, "appliance", null, ct);
            var name = body.Name?.Trim() is { Length: > 0 and <= 64 } typed ? typed : (string?)info?["hostName"] is { Length: > 0 } own ? own : address;
            var appliance = store.Add(name, address, tenant);
            store.SaveKey(appliance, key);
            await http.AuditAsync("appliance.added", $"Added the appliance {name} ({address}).", "Appliance", name, appliance.Id, tenant?.Uid);
            return Envelope.Data(appliance with { Key = "pasted" });
        }
        catch (HostException e)
        {
            return Envelope.Error(StatusCodes.Status502BadGateway, e.Message);
        }
    }

    private static async Task<IResult> Remove(HttpContext http, IdBody body, ApplianceStore store)
    {
        if (store.Get(body.Id) is not { } a) return Envelope.Error(404, "This appliance is not in the list any more.");
        if (!store.Remove(a)) return Envelope.Error(409, "This appliance comes from a deployment: delete the deployment from the history to remove it from the list.");
        await http.AuditAsync("appliance.removed", $"Removed the appliance {a.Name} from the list.", "Appliance", a.Name, a.Id, a.Tenant?.Uid);
        return Envelope.Data(new { removed = a.Id });
    }

    private static async Task<IResult> SaveKey(HttpContext http, KeyBody body, ApplianceStore store, IHostClient host, CancellationToken ct)
    {
        if (store.Get(body.Id) is not { } a) return Envelope.Error(404, "This appliance is not in the list any more.");
        var key = body.Key?.Trim() ?? "";
        if (key.Length is 0 or > 512) return Envelope.Error(400, "Paste a Host Management API key of the appliance.");
        try
        {
            await host.CallAsync(a.Address, key, HttpMethod.Get, "keys/self", null, ct);
        }
        catch (HostException e)
        {
            return Envelope.Error(StatusCodes.Status502BadGateway, e.Message);
        }
        store.SaveKey(a, key);
        await http.AuditAsync("appliance.key-saved", $"Saved a Host Management key for the appliance {a.Name}.", "Appliance", a.Name, a.Id, a.Tenant?.Uid);
        return Envelope.Data(new { saved = a.Id });
    }

    private static async Task<IResult> ForgetKey(HttpContext http, IdBody body, ApplianceStore store)
    {
        if (store.Get(body.Id) is not { } a) return Envelope.Error(404, "This appliance is not in the list any more.");
        store.ForgetKey(a);
        await http.AuditAsync("appliance.key-forgotten", $"Removed the saved Host Management key of the appliance {a.Name}.", "Appliance", a.Name, a.Id, a.Tenant?.Uid);
        return Envelope.Data(new { forgotten = a.Id });
    }

    /// <summary>A support bundle, or the hardware report without one; passed on as it comes, never held in memory.</summary>
    private static Task<IResult> Download(HttpContext http, DownloadBody body, ApplianceStore store, IHostClient host, CancellationToken ct) => With(body.Id, store, async (a, key) =>
    {
        if (body.Bundle is not null && !BundlePattern().IsMatch(body.Bundle)) return Envelope.Error(400, "Unknown support bundle.");
        var response = await host.OpenAsync(a.Address, key, body.Bundle is null ? "logs/hardware/file" : $"supportBundles/{body.Bundle}/content", ct);
        http.Response.RegisterForDispose(response);
        var type = response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream";
        var extension = type.Contains("gzip", StringComparison.Ordinal) ? ".tar.gz" : type.Contains("zip", StringComparison.Ordinal) ? ".zip"
            : type.Contains("json", StringComparison.Ordinal) ? ".json" : type.Contains("text", StringComparison.Ordinal) ? ".txt" : ".bin";
        var name = UnsafeName().Replace((body.Bundle is null ? "hardware-report-" : "support-bundle-") + a.Name, "_") + extension;
        await http.AuditAsync("appliance.downloaded", $"Downloaded {name} from the appliance {a.Name}.", "Appliance", a.Name, a.Id, a.Tenant?.Uid);
        http.Response.Headers.CacheControl = "no-store";
        if (response.Content.Headers.ContentLength is { } length) http.Response.ContentLength = length;
        return Results.Stream(await response.Content.ReadAsStreamAsync(ct), MediaTypeHeaderValue.Parse(type).ToString(), name);
    });
}
