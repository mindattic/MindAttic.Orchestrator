#Requires -Version 5.1
<#
.SYNOPSIS
Brings one core app on this machine to a given commit and redeploys it (M.ORCH-T2738).

.DESCRIPTION
In this machine's workspace checkout of -App (MINDATTIC_WORKSPACE, else setup.json's Workspace): refuses a dirty working tree or
a branch other than main, fetches origin, fast-forwards main to -Commit (never a merge, reset or discard: a commit that isn't on
origin/main or isn't ahead of what is checked out stops it), then runs the repo's run.ps1 -Redeploy with MINDATTIC_MESH_SYNC=1 so
that deploy never fans out to the mesh again (M.ORCH-T2735).

-Staged names a build the mesh deploy channel delivered and verified (<Gateway data>\mesh-deploy\<app>-<commit>, M.ORCH-T3703):
a run.ps1 that takes -Staged installs it, checked against its manifest again, instead of building the commit (M.ORCH-T3799). The
checkout is still fast-forwarded, and run.ps1's busy gate and everything after it are the same. A folder that isn't there, or an
app whose run.ps1 has no -Staged, builds the commit as before.

`orchestrator node update <node> --app <repo> --commit <sha>` copies this script to a node and runs it over SSH; with no node,
or this machine's name, it runs it here. run.ps1 -Redeploy stops the Orchestrator's dashboard and daemon by their exact paths,
never a powershell.exe, so this script outlives the Orchestrator updating itself.

The log is <Temp and Cache folder>\MindAttic\Setup\update-<app>.log unless -Log names another.

Exit codes: 0 done; 1 bad arguments or no workspace; 2 no checkout of the app; 3 uncommitted changes; 4 not on main;
5 git fetch failed; 6 the commit isn't on origin/main; 7 not a fast-forward; 8 no run.ps1; 9 run.ps1 -Redeploy failed;
10 the Orchestrator redeployed but its 'MindAttic.Orchestrator v<N>' desktop shortcut isn't there.

.EXAMPLE
.\update-node-app.ps1 -App MindAttic.Tickets -Commit 1a2b3c4d
#>
param(
    [Parameter(Mandatory)][string]$App,
    [Parameter(Mandatory)][string]$Commit,
    [string]$Staged,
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

# Files the app writes itself (M.ORCH-T2815): its own live database, the dump of its shared tables (M.ORCH-T524) and the user
# stories regenerated from the tickets. They aren't anyone's uncommitted work, so they never stop an update; the regenerated text
# ones are reset to HEAD before the fast-forward, and the live database is never overwritten (in a mesh it is never committed,
# M.ORCH-T2586, so upstream doesn't change it).
$MachineWritten = @('data/orchestrator.db', 'data/orchestrator.sql', 'docs/USER_STORIES.md')
$LiveDatabase = 'data/orchestrator.db'
$dirty = @((Get-Git @('diff', '--name-only', 'HEAD', '--')) -split "`r?`n" | Where-Object { $_ })
$machineDirty = @($dirty | Where-Object { $MachineWritten -contains $_ })
$workDirty = @($dirty | Where-Object { $MachineWritten -notcontains $_ })
if ($workDirty.Count -gt 0) { Stop-Update 3 "$checkout has uncommitted changes ($($workDirty -join ', ')); commit or remove them there, nothing was touched." }
foreach ($path in $machineDirty) { Say "  $path is written by the app itself here; not counted as uncommitted work" }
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
    # The live database is this machine's own data. Upstream shouldn't change it (M.ORCH-T2586), but when a commit does
    # (e91fa926), it's kept through the fast-forward instead of stopping the update (M.ORCH-T3300): copied aside, reset to HEAD
    # so the merge can run, then put back byte for byte, whatever the merge did.
    # The running daemon and dashboard hold it open, so they stop first (run.ps1 -Redeploy stops and restarts them anyway); if the
    # update stops before run.ps1, the daemon's logon task brings it back.
    $keptLive = $null
    $stoppedForLive = $false
    function Resume-Daemon { if ($stoppedForLive) { try { Start-ScheduledTask -TaskName 'Orchestrator.Daemon' -ErrorAction Stop; Say "  daemon restarted (Orchestrator.Daemon task)" } catch { Say "  couldn't restart the daemon: $($_.Exception.Message)" 'Yellow' } } }
    foreach ($path in $machineDirty) {
        $changed = Get-Git @('diff', '--name-only', 'HEAD', $sha, '--', $path)
        if (-not $changed) { continue }
        if ($path -eq $LiveDatabase) {
            $holders = @(Get-Process -Name 'MindAttic.Orchestrator.Daemon', 'MindAttic.Orchestrator.Wpf', 'MindAttic.Orchestrator.Desktop' -ErrorAction SilentlyContinue)
            foreach ($p in $holders) { try { Stop-Process -Id $p.Id -Force -ErrorAction Stop; [void]$p.WaitForExit(5000) } catch { } }
            if ($holders.Count -gt 0) { $stoppedForLive = $true; Say "  stopped the daemon and dashboard ($($holders.Count)), which hold $path open" }
            $live = Join-Path $checkout $path
            $keptLive = Join-Path ([IO.Path]::GetTempPath()) ("orchestrator-live-" + [Guid]::NewGuid().ToString('N') + '.db')
            try { Copy-Item -LiteralPath $live -Destination $keptLive -ErrorAction Stop }
            catch { Resume-Daemon; Stop-Update 3 "Couldn't copy $path aside in $checkout ($($_.Exception.Message)); nothing was touched." }
            Say "  $path changes upstream; this machine's own copy is kept aside ($keptLive) and put back after the fast-forward"
        }
        else { Say "  $path changes upstream and is regenerated here: reset to HEAD before the fast-forward" }
        if ((Invoke-Git @('checkout', '--', $path)) -ne 0) {
            if ($keptLive) { Copy-Item -LiteralPath $keptLive -Destination (Join-Path $checkout $LiveDatabase) -Force }
            Resume-Daemon
            Stop-Update 3 "Couldn't reset $path in $checkout (see $Log); the live database is as it was."
        }
    }
    Say "  git merge --ff-only $Commit"
    $merged = Invoke-Git @('merge', '--ff-only', '-q', $sha)
    if ($keptLive) {
        try { Copy-Item -LiteralPath $keptLive -Destination (Join-Path $checkout $LiveDatabase) -Force -ErrorAction Stop; Remove-Item -LiteralPath $keptLive -Force }
        catch { Resume-Daemon; Stop-Update 3 "Couldn't put this machine's $LiveDatabase back from $keptLive ($($_.Exception.Message)); copy it back by hand before starting the app." }
        Say "  $LiveDatabase put back: this machine's own copy, unchanged"
    }
    if ($merged -ne 0) { Resume-Daemon; Stop-Update 7 "git merge --ff-only $Commit failed in $checkout (see $Log)." }
}

$run = Join-Path $checkout 'run.ps1'
if (-not (Test-Path $run)) { Stop-Update 8 "$App has no run.ps1." }
$runArgs = @('-Redeploy')
# A run.ps1 that builds origin/main rather than its checkout (the Orchestrator's) builds exactly -Commit (M.ORCH-T2739).
if ((Get-Command $run).Parameters.ContainsKey('Commit')) { $runArgs += @('-Commit', $sha) }
if ($Staged) {
    if (-not (Test-Path -LiteralPath $Staged -PathType Container)) { Say "  no staged build at $Staged; $App builds $Commit here" 'Yellow' }
    elseif (-not (Get-Command $run).Parameters.ContainsKey('Staged')) { Say "  $App's run.ps1 takes no -Staged; it builds $Commit here" 'Yellow' }
    else { $runArgs += @('-Staged', $Staged) }
}
Say "  $App run.ps1 $($runArgs -join ' ') (MINDATTIC_MESH_SYNC=1)"
$env:MINDATTIC_MESH_SYNC = '1'
Invoke-Logged { powershell -NoProfile -ExecutionPolicy Bypass -File $run @runArgs }
if ($LASTEXITCODE -ne 0) { Stop-Update 9 "$App's run.ps1 -Redeploy failed (exit $LASTEXITCODE); the log is $Log." }

# The Orchestrator's deploy leaves a 'MindAttic.Orchestrator v<N>.lnk' on this user's desktop (run.ps1 Write-VersionShortcut,
# M.ORCH-T2744), N the installed exe's version; run.ps1's own output isn't seen over ssh, so it is confirmed here (M.ORCH-T2910).
if ($App -eq 'MindAttic.Orchestrator') {
    $desktops = @([Environment]::GetFolderPath('DesktopDirectory'), [Environment]::GetFolderPath('CommonDesktopDirectory')) |
        Where-Object { $_ -and (Test-Path -LiteralPath $_) }
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $null
    foreach ($lnk in @($desktops | ForEach-Object { Get-ChildItem -LiteralPath $_ -Filter 'MindAttic.Orchestrator v*.lnk' -File -ErrorAction SilentlyContinue })) {
        $target = $shell.CreateShortcut($lnk.FullName).TargetPath
        if (-not $target -or -not (Test-Path -LiteralPath $target)) { Say "  $($lnk.FullName) points at $target, which isn't there" 'Yellow'; continue }
        if ($lnk.BaseName -ne "MindAttic.Orchestrator v$((Get-Item -LiteralPath $target).VersionInfo.FileMajorPart)") {
            Say "  $($lnk.FullName) doesn't name its target's version ($target)" 'Yellow'; continue
        }
        $shortcut = $lnk
    }
    if (-not $shortcut) { Stop-Update 10 "$App redeployed, but no 'MindAttic.Orchestrator v<N>.lnk' naming the installed version is on the desktop ($($desktops -join ', '))." }
    Say "Desktop shortcut: $($shortcut.BaseName)" 'Green'
}
Say "$App is at $Commit and redeployed." 'Green'
exit 0
