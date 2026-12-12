<#
.SYNOPSIS
Runs every frontend's and host's test suite and writes one pass and fail table (M.ORCH-T4276, part of the frontend
comparison M.ORCH-T3944).

.DESCRIPTION
Each suite runs in turn, in its own folder, with its time and exit code kept; a failing suite does not stop the rest. The
table goes to the console and to -Out (markdown). Electron, Tauri, MAUI and the WPF shell show one React renderer
(M.ORCH-T4578), so the renderer's suites (Electron unit and e2e) cover what all four draw; each host's own shell has the
suite listed for it, and MAUI and the WPF shell, which have none of their own, are listed as covered by the renderer's.
Start it yourself: it builds and runs everything, so it is not run while a stress run measures.

.PARAMETER Only
Run only the suites whose names match one of these (wildcards allowed), e.g. -Only electron*,chathost.

.PARAMETER Out
Where the markdown table is written. Default: frontend-tests.md in the workspace temp folder.
#>
[CmdletBinding()]
param(
    [string[]] $Only = @('*'),
    [string] $Out = ''
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$src = Join-Path $repo 'src'
$tests = Join-Path $repo 'tests'

# Name, folder, command, what it covers. npm suites run their package's own script; .NET suites one project each.
$suites = @(
    @{ Name = 'electron-unit'; Folder = "$src\MindAttic.Orchestrator.Electron"; Run = 'npm test'; Covers = 'the renderer all four frontends show, and Electron main' },
    @{ Name = 'electron-e2e'; Folder = "$src\MindAttic.Orchestrator.Electron"; Run = 'npm run test:e2e'; Covers = 'the packaged Electron app against fake hosts' },
    @{ Name = 'tauri'; Folder = "$src\MindAttic.Orchestrator.Tauri"; Run = 'npm test'; Covers = 'the Tauri shell' },
    @{ Name = 'chathost'; Folder = "$src\MindAttic.Orchestrator.ChatHost"; Run = 'npm test'; Covers = 'ChatHost, every frontend''s chats' },
    @{ Name = 'contract'; Folder = "$src\MindAttic.Orchestrator.Contract"; Run = 'npm test'; Covers = 'the UiHost protocol contract' },
    @{ Name = 'core'; Folder = $repo; Run = "dotnet test `"$tests\MindAttic.Orchestrator.Tests`" -m:1 --nologo"; Covers = 'Core and UiHost, every frontend''s backend' },
    @{ Name = 'platform'; Folder = $repo; Run = "dotnet test `"$tests\MindAttic.Orchestrator.Platform.Tests`" -m:1 --nologo"; Covers = 'the platform layer' }
)
$shared = @(
    @{ Name = 'maui'; Covers = 'no suite of its own: the renderer''s (electron-unit) and the hosts''' },
    @{ Name = 'wpfshell'; Covers = 'no suite of its own: the renderer''s (electron-unit) and the hosts''' }
)

if (-not $Out) {
    $temp = if ($env:MINDATTIC_TEMP) { Join-Path $env:MINDATTIC_TEMP 'Temp' } else { [IO.Path]::GetTempPath() }
    $Out = Join-Path $temp 'frontend-tests.md'
}

$rows = @()
foreach ($suite in $suites) {
    if (-not ($Only | Where-Object { $suite.Name -like $_ })) { continue }
    Write-Host "== $($suite.Name): $($suite.Run)" -ForegroundColor Cyan
    $watch = [Diagnostics.Stopwatch]::StartNew()
    Push-Location $suite.Folder
    try {
        & cmd.exe /d /c $suite.Run
        $code = $LASTEXITCODE
    } catch {
        Write-Host $_ -ForegroundColor Red
        $code = -1
    } finally {
        Pop-Location
    }
    $watch.Stop()
    $result = if ($code -eq 0) { 'pass' } else { "fail ($code)" }
    $rows += [pscustomobject]@{ Suite = $suite.Name; Result = $result; Seconds = [math]::Round($watch.Elapsed.TotalSeconds, 1); Covers = $suite.Covers }
}
foreach ($s in $shared) {
    if ($Only | Where-Object { $s.Name -like $_ }) { $rows += [pscustomobject]@{ Suite = $s.Name; Result = 'shared'; Seconds = ''; Covers = $s.Covers } }
}

$lines = @("# Frontend test suites, $(Get-Date -Format 'yyyy-MM-dd HH:mm')", '', '| Suite | Result | Seconds | Covers |', '|---|---|---:|---|')
$lines += $rows | ForEach-Object { "| $($_.Suite) | $($_.Result) | $($_.Seconds) | $($_.Covers) |" }
New-Item -ItemType Directory -Force (Split-Path -Parent $Out) | Out-Null
$lines | Set-Content -Path $Out -Encoding utf8
$lines | ForEach-Object { Write-Host $_ }
Write-Host "Written to $Out"
if ($rows | Where-Object { $_.Result -like 'fail*' }) { exit 1 }
exit 0
