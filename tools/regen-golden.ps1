#requires -Version 7
<#
.SYNOPSIS
Regenerates the golden test fixtures from the real autodeploy.ps1.

.DESCRIPTION
For every tests/golden/valid/*.json, runs autodeploy.ps1 (seed mode) in a scratch
folder, extracts the files of the seed ISO it builds and stores them under
tests/golden/expected/<name>/. For every tests/golden/invalid/*.json, stores the
error message of the script in tests/golden/expected-errors/<name>.txt.

The C# tests compare the plugin's output with these files (password hashes and the
instance-id timestamp are normalised). Run it again when moving to a new autodeploy
version, then update SeedBuilder.AutodeployVersion.

Needs: PowerShell 7, git, and xorriso (native on Linux/macOS, inside WSL on Windows).

.EXAMPLE
pwsh tools/regen-golden.ps1 -AutodeployRef 1655583
#>
param(
    [string]$AutodeployRef = '1655583',
    [string]$AutodeployRepo = 'https://github.com/BaptisteTellier/autodeploy.git'
)
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$golden = Join-Path $root 'tests/golden'
$work = Join-Path ([System.IO.Path]::GetTempPath()) "autodeploy-golden-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $work | Out-Null

function Invoke-Xorriso([string[]]$Arguments) {
    if ($IsWindows) { & wsl xorriso @Arguments 2>&1 | Out-Null } else { & xorriso @Arguments 2>&1 | Out-Null }
    if ($LASTEXITCODE -ne 0) { throw "xorriso failed: $($Arguments -join ' ')" }
}

try {
    git clone --quiet $AutodeployRepo (Join-Path $work 'autodeploy')
    git -C (Join-Path $work 'autodeploy') checkout --quiet $AutodeployRef
    $script = Join-Path $work 'autodeploy/autodeploy.ps1'

    $expected = Join-Path $golden 'expected'
    $expectedErrors = Join-Path $golden 'expected-errors'
    Remove-Item -Recurse -Force $expected, $expectedErrors -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Path $expected, $expectedErrors | Out-Null

    foreach ($kind in 'valid', 'invalid') {
        foreach ($config in Get-ChildItem (Join-Path $golden $kind) -Filter *.json) {
            $name = $config.BaseName
            $run = Join-Path $work "$kind-$name"
            New-Item -ItemType Directory -Path $run | Out-Null
            Copy-Item $config.FullName (Join-Path $run 'config.json')
            Push-Location $run
            try {
                $output = & pwsh -NoProfile -File $script -ConfigFile 'config.json' 2>&1 | Out-String
                $exit = $LASTEXITCODE
            }
            finally { Pop-Location }

            if ($kind -eq 'valid') {
                if ($exit -ne 0) { throw "autodeploy.ps1 failed on valid/$($config.Name):`n$output" }
                $iso = Get-ChildItem $run -Filter *.iso | Select-Object -First 1
                $out = Join-Path $expected $name
                New-Item -ItemType Directory -Path $out | Out-Null
                Push-Location $run
                try { Invoke-Xorriso @('-osirrox', 'on', '-indev', $iso.Name, '-extract', '/', 'extracted') }
                finally { Pop-Location }
                Get-ChildItem (Join-Path $run 'extracted') -File | Copy-Item -Destination $out
                Set-Content -LiteralPath (Join-Path $out '.iso-name') -Value $iso.Name -NoNewline
                Write-Host "valid/$name -> $((Get-ChildItem $out -File).Name -join ', ')"
            }
            else {
                if ($exit -eq 0) { throw "autodeploy.ps1 accepted invalid/$($config.Name)" }
                $match = [regex]::Match($output, 'Script failed: (?<m>.+?)\r?\n')
                if (-not $match.Success) { throw "No error message for invalid/$($config.Name):`n$output" }
                Set-Content -LiteralPath (Join-Path $expectedErrors "$name.txt") -Value $match.Groups['m'].Value.Trim() -NoNewline
                Write-Host "invalid/$name -> $($match.Groups['m'].Value.Trim())"
            }
        }
    }
    Set-Content -LiteralPath (Join-Path $golden 'AUTODEPLOY_REF') -Value $AutodeployRef -NoNewline
}
finally {
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
