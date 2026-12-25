#Requires -Version 5.1
<#
.SYNOPSIS
    Publishes the mesh rendezvous (src/MindAttic.SideBar.Rendezvous) self-contained for linux-x64 and win-x64 (M.ORCH-T5180).

.DESCRIPTION
    Writes <Out>/<runtime>, replacing what an earlier publish left there. It only builds: installing it on a host is
    docs/electron/rendezvous-runbook.md, and mindattic-01 has its own scripts/deploy-rendezvous.ps1.

.EXAMPLE
    powershell -NoProfile -File tools\publish-rendezvous.ps1
    powershell -NoProfile -File tools\publish-rendezvous.ps1 -Runtime linux-x64 -Out R:\Temp\rendezvous
#>
param(
    [ValidateSet('linux-x64', 'win-x64')]
    [string[]]$Runtime = @('linux-x64', 'win-x64'),
    [string]$Out,
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if (-not $Out) { $Out = Join-Path $repo 'artifacts/rendezvous' }

foreach ($rid in $Runtime) {
    $folder = Join-Path $Out $rid
    if (Test-Path -LiteralPath $folder) { Remove-Item -LiteralPath $folder -Recurse -Force }
    dotnet publish (Join-Path $repo 'src/MindAttic.SideBar.Rendezvous') -c $Configuration -r $rid --self-contained true -o $folder -v q -nologo
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $rid (exit $LASTEXITCODE)" }
    Write-Host "Published $rid to $folder"
}
