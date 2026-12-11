#Requires -Version 5.1
<#
.SYNOPSIS
    Checks the Tauri app on its own (M.ORCH-T4187): its packages, its TypeScript, its page bundle and CSP, and its Rust shell.

.DESCRIPTION
    In src\MindAttic.Orchestrator.Tauri: npm ci --offline (when node_modules lacks the Tauri CLI or holds another build of a kit package than package-lock.json names), npm run typecheck,
    npm run build (the CSP check, then the Vite bundle of the shared renderer) and, where Rust's cargo is installed,
    cargo check on src-tauri. Fails with exit 1 naming the first step that failed. Without cargo the Rust step is skipped
    and said so, as run.ps1 skips the Tauri build there. run.ps1 builds and installs the app itself (Install-Tauri); this is
    the same checks without building the exe. Each npm step runs through cmd with stderr merged, so tools that print
    progress on stderr don't count as failing.

.PARAMETER Repo
    The checkout to check; defaults to the one this script sits in.
#>
param([string]$Repo = (Split-Path -Parent $PSScriptRoot))

$project = Join-Path $Repo 'src\MindAttic.Orchestrator.Tauri'
if (-not (Test-Path -LiteralPath (Join-Path $project 'package.json'))) { Write-Host "The Tauri app isn't at $project." -ForegroundColor Red; exit 1 }

function Invoke-Step([string]$Name, [string]$Command, [string]$In) {
    Write-Host "  Tauri app : $Name" -ForegroundColor DarkGray
    Push-Location $In
    try { cmd /c "$Command 2>&1" | Out-Host; $code = $LASTEXITCODE } finally { Pop-Location }
    if ($code -ne 0) { Write-Host "The Tauri check failed at: $Name (exit $code)." -ForegroundColor Red; exit 1 }
}

# M.ORCH-T4815: a kit tgz refreshed under the same version (@mindattic/tauri-shell 1.0.0) changes only its integrity in
# package-lock.json; node_modules still holds the old one when its hidden lockfile names another, so that installs again too.
function Get-KitIntegrity([string]$File) {  # Windows PowerShell's ConvertFrom-Json refuses the lockfile's "" key, so a regex reads it
    $found = @{}
    $pattern = '"(node_modules/@mindattic/[^"/]+)":\s*\{[^{}]*?"integrity":\s*"([^"]+)"'
    foreach ($m in [regex]::Matches((Get-Content -LiteralPath $File -Raw), $pattern)) { $found[$m.Groups[1].Value] = $m.Groups[2].Value }
    $found
}
function Test-KitStale([string]$Dir) {
    $installed = Join-Path $Dir 'node_modules\.package-lock.json'
    if (-not (Test-Path -LiteralPath $installed)) { return $true }
    $have = Get-KitIntegrity $installed
    $want = Get-KitIntegrity (Join-Path $Dir 'package-lock.json')
    foreach ($name in $want.Keys) { if ($have[$name] -ne $want[$name]) { return $true } }
    return $false
}

if (-not (Test-Path -LiteralPath (Join-Path $project 'node_modules\@tauri-apps\cli')) -or (Test-KitStale $project)) {
    Invoke-Step 'npm ci --offline' 'npm ci --offline --no-audit --no-fund' $project
}
Invoke-Step 'npm run typecheck' 'npm run typecheck' $project
Invoke-Step 'npm run build' 'npm run build' $project

$cargoBin = Join-Path $env:USERPROFILE '.cargo\bin'
if (-not (Get-Command cargo -ErrorAction SilentlyContinue) -and (Test-Path -LiteralPath (Join-Path $cargoBin 'cargo.exe'))) { $env:PATH = "$cargoBin;$env:PATH" }
if (Get-Command cargo -ErrorAction SilentlyContinue) { Invoke-Step 'cargo check' 'cargo check --quiet' (Join-Path $project 'src-tauri') }
else { Write-Host '  Tauri app : cargo check skipped (no Rust toolchain on this machine)' -ForegroundColor DarkYellow }

Write-Host 'The Tauri check passed.' -ForegroundColor Green
exit 0
