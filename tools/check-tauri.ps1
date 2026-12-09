#Requires -Version 5.1
<#
.SYNOPSIS
    Checks the Tauri app on its own (M.ORCH-T4187): its packages, its TypeScript, its page bundle and CSP, and its Rust shell.

.DESCRIPTION
    In src\MindAttic.Orchestrator.Tauri: npm ci --offline (only when node_modules lacks the Tauri CLI), npm run typecheck,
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

if (-not (Test-Path -LiteralPath (Join-Path $project 'node_modules\@tauri-apps\cli'))) {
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
