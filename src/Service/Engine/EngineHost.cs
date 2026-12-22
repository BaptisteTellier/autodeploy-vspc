using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using AutodeployVspc.Service.Hosting;
using Veeam.VSPC.Plugin.SDK.Data.Migration;

namespace AutodeployVspc.Service.Engine;

public enum EngineState
{
    /// <summary>autodeploy-web.exe is not in the package (or Engine:Enabled is false).</summary>
    NotInstalled,
    Starting,
    Running,
    /// <summary>The process ended; it is started again after a delay.</summary>
    Restarting,
}

public interface IEngine
{
    EngineState State { get; }
    string? LastError { get; }

    /// <summary>The client of the running engine; waits for a start in progress.</summary>
    Task<IEngineClient> ClientAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Runs the deployment engine, autodeploy-web.exe built from the pinned submodule, as a child
/// process of the plugin service:
/// - on 127.0.0.1 and a free port, so only local processes can reach it, and VSPC never relays it
///   (it is not an API path);
/// - with its own data folder (data\engine in the data root, under the restricted ACL);
/// - with an admin password drawn at every start and kept in memory only;
/// - in a Windows job object, so it ends with the service;
/// - started again when it stops.
/// </summary>
public sealed class EngineHost : BackgroundService, IEngine
{
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan[] Backoff = { TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(60) };

    private readonly PluginPaths _paths;
    private readonly ILogger<EngineHost> _logger;
    private readonly string _executable;
    private readonly bool _enabled;
    private readonly int _maxHistory;
    private TaskCompletionSource<EngineClient> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private EngineClient? _client;

    private readonly Security.StorageGuard _guard;
    private readonly IPluginDataImportState _import;

    // A purge pauses the engine: _paused is set until Resume, _running is held while the process lives.
    private readonly SemaphoreSlim _running = new(1, 1);
    private volatile TaskCompletionSource? _paused;
    private volatile CancellationTokenSource? _run;

    public EngineHost(PluginPaths paths, Security.StorageGuard guard, IPluginDataImportState import, IConfiguration configuration, ILogger<EngineHost> logger)
    {
        _paths = paths;
        _guard = guard;
        _import = import;
        _logger = logger;
        _enabled = configuration.GetValue("Engine:Enabled", true);
        _maxHistory = configuration.GetValue("Engine:MaxHistory", 500);
        var configured = configuration["Engine:Executable"];
        _executable = string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(AppContext.BaseDirectory, "engine", "autodeploy-web.exe")
            : Path.GetFullPath(configured);
        State = _enabled && File.Exists(_executable) ? EngineState.Starting : EngineState.NotInstalled;
    }

    public EngineState State { get; private set; }
    public string? LastError { get; private set; }

    public async Task<IEngineClient> ClientAsync(CancellationToken cancellationToken)
    {
        if (State == EngineState.NotInstalled)
        {
            throw new EngineUnavailableException("The deployment engine is not installed with this plugin package.");
        }
        var ready = _ready.Task;
        var finished = await Task.WhenAny(ready, Task.Delay(StartTimeout, cancellationToken)).ConfigureAwait(false);
        if (finished != ready)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new EngineUnavailableException("The deployment engine is not running" + (LastError is null ? "." : $": {LastError}"));
        }
        return await ready.ConfigureAwait(false);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (State == EngineState.NotInstalled)
        {
            _logger.LogInformation("Deployment engine not installed ({Executable}): the Deployments menu is unavailable.", _executable);
            return;
        }
        if (!OperatingSystem.IsWindows())
        {
            State = EngineState.NotInstalled;
            LastError = "The deployment engine runs on Windows only.";
            return;
        }

        await _import.WaitUntilCompleteAsync(stoppingToken).ConfigureAwait(false);
        using var job = new WindowsJob();
        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            State = failures == 0 ? EngineState.Starting : EngineState.Restarting;
            var startedAt = DateTimeOffset.UtcNow;
            var paused = false;
            await _running.WaitAsync(stoppingToken).ConfigureAwait(false);
            using var run = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            _run = run;
            try
            {
                // Checked after _run is set: PauseAsync sets _paused, then cancels _run.
                if (_paused is not null) run.Cancel();
                run.Token.ThrowIfCancellationRequested();
                await RunOnceAsync(job, run.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (OperationCanceledException) when (run.IsCancellationRequested)
            {
                paused = true;
            }
            catch (Exception e)
            {
                LastError = e.Message;
                _logger.LogError(e, "The deployment engine failed.");
            }
            finally
            {
                _run = null;
                _client?.Dispose();
                _client = null;
                if (_ready.Task.IsCompleted) _ready = new TaskCompletionSource<EngineClient>(TaskCreationOptions.RunContinuationsAsynchronously);
                _running.Release();
            }
            if (paused)
            {
                if (_paused is { } pause) await pause.Task.WaitAsync(stoppingToken).ConfigureAwait(false);
                failures = 0;
                continue;
            }
            if (stoppingToken.IsCancellationRequested) break;

            failures = DateTimeOffset.UtcNow - startedAt > TimeSpan.FromMinutes(10) ? 1 : failures + 1;
            var delay = Backoff[Math.Min(failures - 1, Backoff.Length - 1)];
            State = EngineState.Restarting;
            _logger.LogWarning("The deployment engine stopped; starting it again in {Delay}.", delay);
            try
            {
                await Task.Delay(delay, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>Stops the engine and keeps it stopped until <see cref="Resume"/>, so that its files can be deleted.</summary>
    public async Task PauseAsync(CancellationToken cancellationToken)
    {
        _paused ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _run?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // that run just ended
        }
        await _running.WaitAsync(cancellationToken).ConfigureAwait(false);
        _running.Release();
    }

    public void Resume()
    {
        var paused = _paused;
        _paused = null;
        paused?.TrySetResult();
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private async Task RunOnceAsync(WindowsJob job, CancellationToken stoppingToken)
    {
        // The engine keeps sealed connections and, during a run, builds in clear: never in an open folder.
        _guard.EnsureSecured();
        Directory.CreateDirectory(_paths.Engine);
        PrepareSettings();
        var port = FreePort();
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(36)); // 48 chars, under bcrypt's 72-byte limit

        var info = new ProcessStartInfo(_executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = _paths.Engine,
        };
        info.Environment["LISTEN_ADDR"] = $"127.0.0.1:{port}";
        info.Environment["DATA_DIR"] = _paths.Engine;
        // No PowerShell script: the engine only deploys, the plugin builds the seed ISOs.
        info.Environment["AUTODEPLOY_DIR"] = Path.Combine(_paths.Engine, "no-script");
        info.Environment["ADMIN_PASSWORD"] = password;
        info.Environment.Remove("ADMIN_PASSWORD_HASH");

        using var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) _logger.LogInformation("[engine] {Line}", e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) _logger.LogInformation("[engine] {Line}", e.Data); };
        if (!process.Start()) throw new InvalidOperationException("The deployment engine process did not start.");
        info.Environment["ADMIN_PASSWORD"] = null;
        try
        {
            job.Assign(process);
        }
        catch (Exception e)
        {
            _logger.LogWarning("Could not tie the engine to the service lifetime: {Error}", e.Message);
        }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        _logger.LogInformation("Deployment engine started (pid {Pid}) on 127.0.0.1:{Port}.", process.Id, port);

        try
        {
            var client = new EngineClient(new Uri($"http://127.0.0.1:{port}"), password);
            var deadline = DateTimeOffset.UtcNow + StartTimeout;
            // Wait until our engine (not another process that took the port) listens, then until it answers.
            while (TcpOwner.ListenerPid(port) != process.Id || !await client.IsHealthyAsync(stoppingToken).ConfigureAwait(false))
            {
                if (TcpOwner.ListenerPid(port) is { } other && other != process.Id)
                {
                    throw new InvalidOperationException($"Another process (pid {other}) listens on the engine's port {port}; the engine is started again on another port.");
                }
                if (process.HasExited) throw new InvalidOperationException($"The deployment engine exited at start-up (code {process.ExitCode}).");
                if (DateTimeOffset.UtcNow > deadline) throw new TimeoutException("The deployment engine did not answer its health check.");
                await Task.Delay(500, stoppingToken).ConfigureAwait(false);
            }
            _client = client;
            LastError = null;
            State = EngineState.Running;
            _ready.TrySetResult(client);

            await process.WaitForExitAsync(stoppingToken).ConfigureAwait(false);
            LastError = $"The deployment engine exited (code {process.ExitCode}).";
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                // Its files are free once it is gone (purge).
                process.WaitForExit(10_000);
            }
        }
    }

    /// <summary>Keeps more finished deployments than autodeploy-web's default (20): the plugin lists them per tenant.</summary>
    private void PrepareSettings()
    {
        var path = Path.Combine(_paths.Engine, "settings.json");
        JsonObject settings;
        try
        {
            settings = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new JsonObject() : new JsonObject();
        }
        catch (JsonException)
        {
            settings = new JsonObject();
        }
        if ((int?)settings["max_history"] is { } current && current >= _maxHistory) return;
        settings["max_history"] = _maxHistory;
        File.WriteAllText(path, settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }
}
