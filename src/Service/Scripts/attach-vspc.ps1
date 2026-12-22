<#
.SYNOPSIS
  Attaches a freshly deployed VSA to the service provider (VSPC) through Cloud Connect.
.DESCRIPTION
  Run by the autodeploy-vspc plugin on the VSPC server, after a deployment whose admin ticked
  "Attach to VSPC". EXPERIMENTAL: validate it on a lab first.

  Reads a JSON object on standard input (never on the command line, never in the environment):
    { "server": "<VSA address>", "vbrUser": "...", "vbrPassword": "...",
      "gateway": "<Cloud Connect gateway>", "port": 6180,
      "tenantUser": "<Cloud Connect tenant account>", "tenantPassword": "...", "description": "...",
      "thumbprint": "<Cloud Connect gateway certificate thumbprint, optional>" }

  Steps, from the Veeam Backup & Replication 13 PowerShell reference:
    1. Connect-VBRServer to the VSA (its TLS certificate is self-signed: -ForceAcceptTlsCertificate).
    2. Add-VBRCloudProviderCredentials: the Cloud Connect tenant account.
    3. Add-VBRCloudProvider -InstallManagementAgent: adds the service provider and has it manage
       the backup server (installs the management agent). The VSA build must have
       ExternalManagersInstallationEnabled set to true.
  Needs the Veeam Backup & Replication PowerShell module (Veeam.Backup.PowerShell) on this server,
  installed with the Veeam Backup & Replication console.
  Writes one line "OK <message>" on success; any error ends the script with a non-zero code.
#>
$ErrorActionPreference = 'Stop'
$request = [Console]::In.ReadToEnd() | ConvertFrom-Json

Import-Module Veeam.Backup.PowerShell -ErrorAction Stop -WarningAction SilentlyContinue

Connect-VBRServer -Server $request.server -User $request.vbrUser -Password $request.vbrPassword -ForceAcceptTlsCertificate
try {
    $existing = Get-VBRCloudProvider | Where-Object { $_.DNSName -eq $request.gateway }
    if ($existing) {
        Write-Output "OK The service provider $($request.gateway) is already added on $($request.server)."
        return
    }
    $credentials = Add-VBRCloudProviderCredentials -Name $request.tenantUser -Password $request.tenantPassword -Description $request.description
    $port = if ($request.port) { [int]$request.port } else { 6180 }
    if ($request.thumbprint) {
        # The gateway must present this certificate: the tenant password is not sent to anyone else.
        Add-VBRCloudProvider -Address $request.gateway -Port $port -Credentials $credentials -Description $request.description -InstallManagementAgent -VerifyCertificate -CertificateThumbprint $request.thumbprint | Out-Null
    }
    else {
        # No thumbprint given: -Force accepts the gateway certificate without a check.
        Add-VBRCloudProvider -Address $request.gateway -Port $port -Credentials $credentials -Description $request.description -InstallManagementAgent -Force | Out-Null
    }
    Write-Output "OK Service provider $($request.gateway):$port added on $($request.server) with its management agent."
}
finally {
    Disconnect-VBRServer
}
