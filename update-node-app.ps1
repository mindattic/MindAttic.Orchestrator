#Requires -Version 5.1
<#
.SYNOPSIS
Brings one core app on this machine to a given commit and redeploys it (M.ORCH-T2738).

.DESCRIPTION
In this machine's workspace checkout of -App (MINDATTIC_WORKSPACE, else setup.json's Workspace): refuses a dirty working tree or
a branch other than main, fetches origin, fast-forwards main to -Commit (never a merge, reset or discard: a commit that isn't on
origin/main or isn't ahead of what is checked out stops it), then runs the repo's run.ps1 -Redeploy with MINDATTIC_MESH_SYNC=1 so
that deploy never fans out to the mesh again (M.ORCH-T2735).

`orchestrator node update <node> --app <repo> --commit <sha>` copies this script to a node and runs it over SSH; with no node,
or this machine's name, it runs it here. run.ps1 -Redeploy stops the Orchestrator's dashboard and daemon by their exact paths,
never a powershell.exe, so this script outlives the Orchestrator updating itself.

The log is <Temp and Cache folder>\MindAttic\Setup\update-<app>.log unless -Log names another.

Exit codes: 0 done; 1 bad arguments or no workspace; 2 no checkout of the app; 3 uncommitted changes; 4 not on main;
5 git fetch failed; 6 the commit isn't on origin/main; 7 not a fast-forward; 8 no run.ps1; 9 run.ps1 -Redeploy failed.

.EXAMPLE
.\update-node-app.ps1 -App MindAttic.Tickets -Commit 1a2b3c4d
#>
param(
    [Parameter(Mandatory)][string]$App,
    [Parameter(Mandatory)][string]$Commit,
    [string]$Log
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$CoreRepos = @('MindAttic.Vault', 'MindAttic.Tickets', 'MindAttic.Launcher', 'MindAttic.Orchestrator', 'MindAttic.Scheduler')
$SetupFile = Join-Path $env:LOCALAPPDATA 'MindAttic\Setup\setup.json'
$setup = try { if (Test-Path $SetupFile) { Get-Content $SetupFile -Raw | ConvertFrom-Json } } catch { $null }

$temp = if ($env:MINDATTIC_TEMP) { $env:MINDATTIC_TEMP } elseif ($setup.TempFolder) { $setup.TempFolder } else { $env:TEMP }
$logDir = Join-Path $temp 'MindAttic\Setup'
if (-not $Log) { $Log = Join-Path $logDir "update-$App.log" }
$null = New-Item -ItemType Directory -Force -Path (Split-Path $Log -Parent)
. (Join-Path $PSScriptRoot 'setup-common.ps1')

function Stop-Update([int]$code, [string]$text) { Say "FAILED: $text" 'Red'; exit $code }
function Invoke-Git([string[]]$arguments) {
    $ErrorActionPreference = 'Continue'
    & git -C $checkout @arguments 2>&1 | ForEach-Object { "$_" } | Add-Content -Path $Log -Encoding UTF8
    $LASTEXITCODE
}
function Get-Git([string[]]$arguments) {
    $ErrorActionPreference = 'Continue'
    (& git -C $checkout @arguments 2>$null | Out-String).Trim()
}

Say ''
Say "== Update $App to $Commit on $env:COMPUTERNAME" 'Cyan'
if ($CoreRepos -notcontains $App) { Stop-Update 1 "'$App' isn't a core app ($($CoreRepos -join ', '))." }
if ($Commit -notmatch '^[0-9A-Fa-f]{7,40}$') { Stop-Update 1 "'$Commit' isn't a commit hash (7 to 40 hex digits)." }
$workspace = if ($env:MINDATTIC_WORKSPACE) { $env:MINDATTIC_WORKSPACE } else { $setup.Workspace }
if (-not $workspace) { Stop-Update 1 'No workspace: MINDATTIC_WORKSPACE is unset and setup.json has no Workspace (run setup-node.ps1).' }
$checkout = Join-Path $workspace $App
if (-not (Test-Path (Join-Path $checkout '.git'))) { Stop-Update 2 "$checkout isn't a git checkout of $App." }

if (Get-Git @('status', '--porcelain', '--untracked-files=no')) { Stop-Update 3 "$checkout has uncommitted changes; commit or remove them there, nothing was touched." }
$branch = Get-Git @('rev-parse', '--abbrev-ref', 'HEAD')
if ($branch -ne 'main') { Stop-Update 4 "$checkout is on '$branch', not main; nothing was touched." }

Say "  git fetch origin ($checkout)"
if ((Invoke-Git @('fetch', '-q', 'origin')) -ne 0) { Stop-Update 5 "git fetch failed in $checkout (see $Log)." }
$sha = Get-Git @('rev-parse', '--verify', '-q', "$Commit^{commit}")
if (-not $sha) { Stop-Update 6 "$Commit isn't a commit origin has for $App." }
if ((Invoke-Git @('merge-base', '--is-ancestor', $sha, 'origin/main')) -ne 0) { Stop-Update 6 "$Commit isn't on origin/main of $App." }
$head = Get-Git @('rev-parse', 'HEAD')
if ((Invoke-Git @('merge-base', '--is-ancestor', $sha, 'HEAD')) -eq 0) { Say "  main is at $($head.Substring(0, 8)), already at or past $Commit." }
else {
    if ((Invoke-Git @('merge-base', '--is-ancestor', 'HEAD', $sha)) -ne 0) { Stop-Update 7 "main ($($head.Substring(0, 8))) isn't behind $Commit (local commits?); a fast-forward can't reach it, nothing was touched." }
    Say "  git merge --ff-only $Commit"
    if ((Invoke-Git @('merge', '--ff-only', '-q', $sha)) -ne 0) { Stop-Update 7 "git merge --ff-only $Commit failed in $checkout (see $Log)." }
}

$run = Join-Path $checkout 'run.ps1'
if (-not (Test-Path $run)) { Stop-Update 8 "$App has no run.ps1." }
$runArgs = @('-Redeploy')
# A run.ps1 that builds origin/main rather than its checkout (the Orchestrator's) builds exactly -Commit (M.ORCH-T2739).
if ((Get-Command $run).Parameters.ContainsKey('Commit')) { $runArgs += @('-Commit', $sha) }
Say "  $App run.ps1 $($runArgs -join ' ') (MINDATTIC_MESH_SYNC=1)"
$env:MINDATTIC_MESH_SYNC = '1'
Invoke-Logged { powershell -NoProfile -ExecutionPolicy Bypass -File $run @runArgs }
if ($LASTEXITCODE -ne 0) { Stop-Update 9 "$App's run.ps1 -Redeploy failed (exit $LASTEXITCODE); the log is $Log." }
Say "$App is at $Commit and redeployed." 'Green'
exit 0
