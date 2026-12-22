using System.Diagnostics;
using System.Text.Json;

namespace AutodeployVspc.Service.Deployments;

/// <summary>What the attachment script needs. Passwords stay in memory and go to the script on standard input.</summary>
public sealed record AttachRequest(
    string Server, string VbrUser, string VbrPassword,
    string Gateway, int Port, string TenantUser, string TenantPassword, string Description, string GatewayThumbprint = "");

public sealed record AttachResult(bool Ok, string Message);

public interface IVspcAttach
{
    /// <summary>Null when the attachment can run on this server, else why it cannot.</summary>
    Task<string?> CheckAsync(CancellationToken cancellationToken);
    Task<AttachResult> RunAsync(AttachRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// Runs Scripts\attach-vspc.ps1 with PowerShell on the VSPC server (Attach:PowerShell, default:
/// pwsh, else powershell.exe). The request, with its passwords, is written to the script's
/// standard input only; the script's output is logged without it. EXPERIMENTAL (see the script).
/// </summary>
public sealed class VspcAttach : IVspcAttach
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(15);
    private readonly ILogger<VspcAttach> _logger;
    private readonly string? _configuredShell;
    private readonly string _script = Path.Combine(AppContext.BaseDirectory, "Scripts", "attach-vspc.ps1");

    public VspcAttach(IConfiguration configuration, ILogger<VspcAttach> logger)
    {
        _logger = logger;
        _configuredShell = configuration["Attach:PowerShell"];
    }

    public async Task<string?> CheckAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_script)) return "The attachment script is missing from the plugin package.";
        var shell = FindShell();
        if (shell is null) return "PowerShell was not found on the VSPC server.";
        var (code, output) = await RunShellAsync(shell,
            "-NoProfile -NonInteractive -Command \"if (Get-Module -ListAvailable Veeam.Backup.PowerShell) { 'yes' } else { 'no' }\"",
            null, TimeSpan.FromSeconds(20), cancellationToken).ConfigureAwait(false);
        return code == 0 && output.Contains("yes", StringComparison.Ordinal)
            ? null
            : "The Veeam Backup & Replication PowerShell module (Veeam.Backup.PowerShell) is not installed on the VSPC server: install the Veeam Backup & Replication console there.";
    }

    public async Task<AttachResult> RunAsync(AttachRequest request, CancellationToken cancellationToken)
    {
        var shell = FindShell();
        if (shell is null) return new AttachResult(false, "PowerShell was not found on the VSPC server.");
        var input = JsonSerializer.Serialize(new
        {
            server = request.Server,
            vbrUser = request.VbrUser,
            vbrPassword = request.VbrPassword,
            gateway = request.Gateway,
            port = request.Port,
            tenantUser = request.TenantUser,
            tenantPassword = request.TenantPassword,
            description = request.Description,
            thumbprint = request.GatewayThumbprint,
        });
        var (code, output) = await RunShellAsync(shell,
            $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{_script}\"", input, Timeout, cancellationToken).ConfigureAwait(false);
        var last = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault()?.TrimStart('|', ' ') ?? "";
        if (code == 0 && last.StartsWith("OK ", StringComparison.Ordinal)) return new AttachResult(true, last[3..]);
        return new AttachResult(false, string.IsNullOrEmpty(last) ? $"The attachment script failed (code {code})." : last);
    }

    /// <summary>PowerShell 7 colours its errors: the escape codes are unreadable in the portal and the log.</summary>
    internal static string PlainText(string output) =>
        System.Text.RegularExpressions.Regex.Replace(output, @"\x1B\[[0-9;?]*[A-Za-z]", "");

    private string? FindShell()
    {
        if (!string.IsNullOrWhiteSpace(_configuredShell)) return _configuredShell;
        foreach (var candidate in new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe"),
            Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
        })
        {
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private async Task<(int Code, string Output)> RunShellAsync(string shell, string arguments, string? input, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo(shell, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        info.Environment["NO_COLOR"] = "1";
        using var process = Process.Start(info) ?? throw new InvalidOperationException("PowerShell did not start.");
        if (input is not null) await process.StandardInput.WriteAsync(input).ConfigureAwait(false);
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timer.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(timer.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            return (-1, "The attachment script timed out.");
        }
        var output = PlainText((await stdout.ConfigureAwait(false)) + "\n" + (await stderr.ConfigureAwait(false)));
        if (input is not null) _logger.LogInformation("Attachment script ended with code {Code}: {Output}", process.ExitCode, output.Trim());
        return (process.ExitCode, output);
    }
}
