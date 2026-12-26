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
or this machine's name, it runs it here. run.ps1 -Redeploy stops the dashboard and the Orchestrator's daemon by their exact
paths, never a powershell.exe, so this script outlives SideBar's deploy updating them.

The log is <Temp and Cache folder>\MindAttic\Setup\update-<app>.log unless -Log names another.

Exit codes: 0 done; 1 bad arguments or no workspace; 2 no checkout of the app; 3 uncommitted changes; 4 not on main;
5 git fetch failed; 6 the commit isn't on origin/main; 7 not a fast-forward; 8 no run.ps1; 9 run.ps1 -Redeploy failed;
10 SideBar redeployed but its 'MindAttic.SideBar v<N>' desktop shortcut isn't there; 11 run over SSH on a member's own machine.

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
# This repo's earlier names (M.ORCH-T5276): taken as -App, and looked for as its checkout's folder after MindAttic.Orchestrator.
$LegacyRepos = @('MindAttic.SideBar', 'MindAttic.Helm')
if ($LegacyRepos -contains $App) { $App = 'MindAttic.Orchestrator' }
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
# A member's own machine takes no update over SSH (docs/MESH_ARCHITECTURE.md section l, M.ORCH-T5007): its keeper updates it there. Whose it
# is, is in the signed node certificate of whichever Windows user joined it; one that can't be read counts as a member's.
if ($env:SSH_CONNECTION -or $env:SSH_CLIENT) {
    $profiles = Split-Path $env:PUBLIC -Parent
    foreach ($file in @(Get-ChildItem -Path (Join-Path $profiles '*\AppData\Local\MindAttic\Orchestrator\mesh\node.cer') -Force -ErrorAction SilentlyContinue)) {
        $san = try {
            $cert = New-Object Security.Cryptography.X509Certificates.X509Certificate2 (,[IO.File]::ReadAllBytes($file.FullName))
            @($cert.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.17' } | ForEach-Object { [Text.Encoding]::ASCII.GetString($_.RawData) }) -join ''
        } catch { '/keeper/unreadable' }
        if ($san -match '/keeper/') { Stop-Update 11 "$env:COMPUTERNAME is a member's own machine in the mesh: only its keeper updates it, there; nothing was touched." }
    }
}
if ($CoreRepos -notcontains $App) { Stop-Update 1 "'$App' isn't a core app ($($CoreRepos -join ', '))." }
if ($Commit -notmatch '^[0-9A-Fa-f]{7,40}$') { Stop-Update 1 "'$Commit' isn't a commit hash (7 to 40 hex digits)." }
$workspace = if ($env:MINDATTIC_WORKSPACE) { $env:MINDATTIC_WORKSPACE } else { $setup.Workspace }
if (-not $workspace) { Stop-Update 1 'No workspace: MINDATTIC_WORKSPACE is unset and setup.json has no Workspace (run setup-node.ps1).' }
$checkout = Join-Path $workspace $App
if ($App -eq 'MindAttic.Orchestrator') {
    # The checkout holding the solution, so an archived MindAttic.Orchestrator.Legacy still named MindAttic.Orchestrator isn't taken for it.
    $found = @(@($App) + $LegacyRepos | ForEach-Object { Join-Path $workspace $_ } | Where-Object { Test-Path (Join-Path $_ 'MindAttic.SideBar.slnx') })
    if ($found) { $checkout = $found[0] }
}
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

# M.ORCH-T4829: what SideBar's build needs beside its checkout, which a fresh node lacks: MindAttic.Components cloned
# next to it (the Electron check and the Contract read its kit) and its NuGet packages in the local feed (the csprojs take them
# from there). Each was missing in turn on Omni. A staged build needs neither. Nothing here stops the update: run.ps1 names
# whatever is still missing.
function Initialize-OrchestratorBuild([string]$checkout) {
    $components = Join-Path (Split-Path $checkout -Parent) 'MindAttic.Components'
    if (-not (Test-Path -LiteralPath (Join-Path $components '.git'))) {
        $origin = (& git -C $checkout remote get-url origin 2>$null | Select-Object -First 1)
        if (-not $origin) { Say '  MindAttic.Components is missing and the checkout has no origin to clone it beside' 'Yellow'; return }
        $url = $origin -replace '[^/:]+?(\.git)?$', 'MindAttic.Components.git'
        Say "  cloning MindAttic.Components beside it ($url)"
        Invoke-Logged { git clone --quiet $url $components }
        if ($LASTEXITCODE -ne 0) { Say '  cloning MindAttic.Components failed; the build will say what it lacks' 'Yellow'; return }
    } elseif ((& git -C $components rev-parse --abbrev-ref HEAD 2>$null) -eq 'main' -and -not (& git -C $components status --porcelain 2>$null)) {
        Invoke-Logged { git -C $components fetch --quiet origin }
        Invoke-Logged { git -C $components merge --quiet --ff-only origin/main }
        Say "  MindAttic.Components at $(& git -C $components rev-parse --short HEAD 2>$null)"
    } else { Say '  MindAttic.Components has local work or isn''t on main; left as it is' 'Yellow' }

    $config = Join-Path $checkout 'nuget.config'
    $feed = if (Test-Path -LiteralPath $config) { ([xml](Get-Content -LiteralPath $config -Raw)).configuration.packageSources.add | Where-Object { $_.key -eq 'local' } | ForEach-Object value } else { $null }
    $publish = Join-Path $components 'dotnet\tools\publish-wpf.ps1'
    if (-not $feed -or -not (Test-Path -LiteralPath $publish)) { return }
    $null = New-Item -ItemType Directory -Force -Path $feed
    $wanted = @{}
    foreach ($proj in Get-ChildItem -LiteralPath (Join-Path $checkout 'src') -Filter *.csproj -Recurse -ErrorAction SilentlyContinue) {
        foreach ($m in [regex]::Matches([IO.File]::ReadAllText($proj.FullName), 'PackageReference Include="(MindAttic\.Components\.[^"]+)"[^>]*?Version="(\d+(?:\.\d+){1,3})"')) {
            $v = [version]$m.Groups[2].Value
            if (-not $wanted.ContainsKey($m.Groups[1].Value) -or $wanted[$m.Groups[1].Value] -lt $v) { $wanted[$m.Groups[1].Value] = $v }
        }
    }
    # Every package publish-wpf.ps1 makes: one a referenced package depends on (Bridge.Client under Electron.Host) counts too.
    foreach ($id in 'MindAttic.Components.Wpf', 'MindAttic.Components.Electron.Host', 'MindAttic.Components.Maui', 'MindAttic.Components.Bridge.Client',
                    'MindAttic.Components.WebView2.Host', 'MindAttic.Components.WebView2.Host.WinUI') {
        $min = if ($wanted.ContainsKey($id)) { $wanted[$id] } else { [version]'0.0' }
        $have = @(Get-ChildItem -LiteralPath $feed -Filter "$id.*.nupkg" -ErrorAction SilentlyContinue | ForEach-Object {
            if ($_.Name -match ('^' + [regex]::Escape($id) + '\.(\d+\.\d+\.\d+)\.nupkg$')) { [version]$Matches[1] } } | Where-Object { $_ -ge $min })
        if ($have.Count) { continue }
        Say "  $id $(if ($min -gt [version]'0.0') { ">= $min " })isn't in $feed`: publishing it from MindAttic.Components"
        Invoke-Logged { powershell -NoProfile -ExecutionPolicy Bypass -File $publish -Package $id -Feed $feed }
        if ($LASTEXITCODE -ne 0) { Say "  publishing $id failed; the build will name it" 'Yellow' }
    }
}

# M.ORCH-T5214: check-electron.ps1's npm ci is --offline and a fresh npm cache holds none of the pinned packages, so each
# lockfile is installed once with --prefer-offline. The mark sits in the cache itself: a cleared cache or a changed lock warms again.
function Initialize-NpmCache([string]$checkout) {
    $cache = Get-NativeOutput { cmd.exe /d /c 'npm config get cache' } | Select-Object -First 1
    if (-not $cache) { Say '  npm gave no cache folder; not warming it' 'Yellow'; return }
    foreach ($part in 'Contract', 'Electron', 'ChatHost') {
        $dir = Join-Path $checkout "src\MindAttic.SideBar.$part"
        $lock = Join-Path $dir 'package-lock.json'
        if (-not (Test-Path -LiteralPath $lock)) { continue }
        $mark = Join-Path $cache "_cacache\mindattic-warmed-$((Get-FileHash -LiteralPath $lock).Hash)"
        if (Test-Path -LiteralPath $mark) { continue }
        Say "  warming the npm cache from $part's lockfile"
        Push-Location -LiteralPath $dir
        try { Invoke-Logged { cmd.exe /d /c 'npm ci --prefer-offline --no-audit --no-fund' }; $code = $LASTEXITCODE } finally { Pop-Location }
        if ($code -ne 0) { Say "  warming from $part's lockfile failed; the build will say what it lacks" 'Yellow'; continue }
        $null = New-Item -ItemType Directory -Force -Path (Split-Path $mark -Parent)
        $null = New-Item -ItemType File -Force -Path $mark
    }
}

$run = Join-Path $checkout 'run.ps1'
if (-not (Test-Path $run)) { Stop-Update 8 "$App has no run.ps1." }
if ($App -eq 'MindAttic.Orchestrator' -and -not $Staged) {
    Initialize-OrchestratorBuild $checkout
    Initialize-NpmCache $checkout
}
$runArgs = @('-Redeploy')
# A run.ps1 that builds origin/main rather than its checkout (SideBar's) builds exactly -Commit (M.ORCH-T2739).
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

# SideBar's deploy leaves a 'MindAttic.SideBar v<N>.lnk' on this user's desktop (run.ps1 Write-VersionShortcut,
# M.ORCH-T2744), N the installed exe's version; run.ps1's own output isn't seen over ssh, so it is confirmed here (M.ORCH-T2910).
if ($App -eq 'MindAttic.Orchestrator') {
    $desktops = @([Environment]::GetFolderPath('DesktopDirectory'), [Environment]::GetFolderPath('CommonDesktopDirectory')) |
        Where-Object { $_ -and (Test-Path -LiteralPath $_) }
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $null
    foreach ($lnk in @($desktops | ForEach-Object { Get-ChildItem -LiteralPath $_ -Filter 'MindAttic.SideBar v*.lnk' -File -ErrorAction SilentlyContinue })) {
        $target = $shell.CreateShortcut($lnk.FullName).TargetPath
        if (-not $target -or -not (Test-Path -LiteralPath $target)) { Say "  $($lnk.FullName) points at $target, which isn't there" 'Yellow'; continue }
        if ($lnk.BaseName -ne "MindAttic.SideBar v$((Get-Item -LiteralPath $target).VersionInfo.FileMajorPart)") {
            Say "  $($lnk.FullName) doesn't name its target's version ($target)" 'Yellow'; continue
        }
        $shortcut = $lnk
    }
    if (-not $shortcut) { Stop-Update 10 "$App redeployed, but no 'MindAttic.SideBar v<N>.lnk' naming the installed version is on the desktop ($($desktops -join ', '))." }
    Say "Desktop shortcut: $($shortcut.BaseName)" 'Green'
}
Say "$App is at $Commit and redeployed." 'Green'
exit 0
