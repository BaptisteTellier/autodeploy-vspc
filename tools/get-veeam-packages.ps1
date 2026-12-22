<#
Copies Veeam's packages from the VSPC plugin template into redist\ and npm_packages\, after checking them against
the CHECKSUMS.txt of each folder. The template comes from Veeam; this project does not distribute its packages.
#>
param(
    [Parameter(Mandatory)] [string] $Template
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

foreach ($folder in 'redist', 'npm_packages') {
    foreach ($line in Get-Content (Join-Path $root "$folder\CHECKSUMS.txt")) {
        if (-not $line.Trim()) { continue }
        $expected, $name = $line.Trim() -split '\s+', 2
        $name = $name.TrimStart('*')
        $source = Join-Path $Template "$folder\$name"
        if (-not (Test-Path -LiteralPath $source)) { throw "Not found: $source. Is it the template 9.4.0.37477?" }
        if ((Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne $expected) { throw "Wrong checksum: $source." }
        Copy-Item -LiteralPath $source -Destination (Join-Path $root "$folder\$name") -Force
        Write-Host "$folder\$name"
    }
}
