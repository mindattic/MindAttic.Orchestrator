#Requires -Version 5.1
<#
.SYNOPSIS
    Builds the one-exe mesh node installer (M.ORCH-T2621): MindAttic-Orchestrator-Setup-<version>.exe.
.DESCRIPTION
    Compiles installer\MindAttic-Orchestrator-Setup.iss with Inno Setup (7, else 6). The exe carries setup-node.ps1,
    setup-common.ps1 and Setup-Node.cmd from this checkout; the version is the Orchestrator's whole number from
    version.ps1. The repo is public, so the build stops if the payload holds an IPv4 address. With -Publish it uploads
    the exe as an asset of the GitHub release installer-v<version> (made when missing).
.PARAMETER OutputDir
    Where the exe goes. Default <Release folder>\MindAttic.Orchestrator\Installer (R:\Apps on the rig): the installer
    artifact beside the one installed Orchestrator, not a second copy of the app.
.PARAMETER Publish
    Upload the exe to a GitHub release with gh.
#>
[CmdletBinding()]
param(
    [string]$OutputDir,
    [switch]$Publish
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
if (-not $OutputDir) {
    $workspace = Split-Path $repo -Parent
    $paths = Join-Path $workspace 'MindAttic.Agency\shared\paths.ps1'
    if (-not (Test-Path $paths)) { $paths = Join-Path $workspace 'mindattic-agent-standard\shared\paths.ps1' }
    . $paths
    $OutputDir = Join-Path (Get-MindAtticRelease) 'MindAttic.Orchestrator\Installer'
}
$iss = Join-Path $PSScriptRoot 'MindAttic-Orchestrator-Setup.iss'
$payload = 'setup-node.ps1', 'setup-common.ps1', 'Setup-Node.cmd', 'enable-mesh-install.ps1', 'enable-mesh-install.cmd' | ForEach-Object { Join-Path $repo $_ }

$iscc = 'Inno Setup 7', 'Inno Setup 6' |
    ForEach-Object { foreach ($root in $env:ProgramFiles, ${env:ProgramFiles(x86)}) { if ($root) { Join-Path $root "$_\ISCC.exe" } } } |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 7 or 6 (ISCC.exe) is not installed: winget install JRSoftware.InnoSetup' }

# Each mesh overlay's published range (M.ORCH-T3388, MeshOverlayChoice.Range): its network address is the same on every node, so a
# script may name it; a node's own overlay address may not. MindAttic.Mesh's range is added here once M.ORCH-T3364 picks it.
$overlayRanges = [ordered]@{
    'tailscale'      = '100.64.0.0/10' # CGNAT space, the same on every tailnet
    'mindattic-mesh' = $null
}
$overlayNetworks = @($overlayRanges.Values | Where-Object { $_ } | ForEach-Object { ($_ -split '/')[0] })

foreach ($file in $payload) {
    if (-not (Test-Path $file)) { throw "$file is missing." }
    $ips = Select-String -Path $file -Pattern '\b(?:\d{1,3}\.){3}\d{1,3}\b' -AllMatches |
        ForEach-Object { $_.Matches.Value } | Where-Object { $_ -notin (@('127.0.0.1', '0.0.0.0') + $overlayNetworks) }
    if ($ips) { throw "$file holds an IP address ($(@($ips)[0])); the installer is public, so it can't ship one." }
}

$version = ((& (Join-Path $repo 'version.ps1')) | Out-String).Trim().TrimStart('v')
if ($version -notmatch '^\d+$') { throw "version.ps1 gave '$version', not a whole number." }

$null = New-Item -ItemType Directory -Force -Path $OutputDir
& $iscc /Q "/DAppVersion=$version" "/DSourceDir=$repo" "/DOutputDir=$OutputDir" $iss
if ($LASTEXITCODE -ne 0) { throw "ISCC failed (exit $LASTEXITCODE)." }
$exe = Get-Item (Join-Path $OutputDir "MindAttic-Orchestrator-Setup-$version.exe")
Write-Host "Built $($exe.FullName) ($([math]::Round($exe.Length / 1MB, 2)) MB)" -ForegroundColor Green

if ($Publish) {
    $tag = "installer-v$version"
    & gh release view $tag --repo mindattic/MindAttic.Orchestrator *> $null
    if ($LASTEXITCODE -eq 0) {
        & gh release upload $tag $exe.FullName --repo mindattic/MindAttic.Orchestrator --clobber
    } else {
        & gh release create $tag $exe.FullName --repo mindattic/MindAttic.Orchestrator --title "Mesh node installer v$version" `
            --notes 'Download, double-click, and follow the wizard to set up this computer as a MindAttic Orchestrator mesh node. See docs/MESH.md.'
    }
    if ($LASTEXITCODE -ne 0) { throw "gh release failed (exit $LASTEXITCODE)." }
    Write-Host "Published to release $tag." -ForegroundColor Green
}
$exe.FullName
