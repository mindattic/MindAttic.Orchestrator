#Requires -Version 5.1
<#
.SYNOPSIS
    MindAttic.Orchestrator's run menu: 1) Redeploy  2) Run Debug  3) Run Release  (the MindAttic standard, MAT-T279),
    with the Orchestrator's busy gate and redeploy guarantees kept (MAT-T298).

.DESCRIPTION
    A wrapper over the shared deploy-lib.ps1 (Invoke-AppRun). run.bat beside it, and the shortcuts' launcher
    <Release folder>\MindAttic.Orchestrator\run.bat, are deploy-lib's Write-RunBat and open the same menu on a double-click.
    Like every app, the Orchestrator has one deployed copy, its Release build in <Release folder>\MindAttic.Orchestrator
    (R:\Apps on the rig, MAT-T550, M.ORCH-T2669):
      1) Release  builds the dashboard and its headless daemon Release (self-contained single files,
                  MindAttic.Orchestrator.Wpf.exe and MindAttic.Orchestrator.Daemon.exe) into a stage in the Temp
                  folder, <Temp folder>\MindAttic\Stage\MindAttic.SideBar, then installs them to <Release folder>\
                  MindAttic.Orchestrator as a double-click would (below); the menu names that install folder
      2) Run      opens the installed build
      3) Quit
    12 is Release, then Run (MAT-T564). -RunDebug, not on the menu, builds Debug and runs it from the repo's bin folder.

    The app installs itself: MindAttic.Orchestrator.Wpf.exe is one self-contained file that installs to
    <Release folder>\MindAttic.Orchestrator (or per-user Programs), registers its logon daemon, makes Start menu and desktop shortcuts
    (to the run.bat launcher there) and opens. The Release PostBuild does what the old run.ps1 did after publishing:
      - publishes the orchestrator CLI to <install>\Cli.staging and swaps it into Cli\ file by file
        (a running orchestrator.exe is renamed aside, never fails the deploy, M.ORCH-T765), and deletes every file the new
        build no longer has, so Cli\ ends up the new build alone (M.ORCH-T2744);
      - publishes CliHost, Gateway and TermViewer side by side, each into its own <part>\<version>\ folder; nothing stops a
        CliHost, so every hosted CLI survives (M.ORCH-T932, M.ORCH-T1944);
      - publishes UiHost self-contained to <install>\UiHost.staging and swaps it into UiHost\ as the CLI is (M.ORCH-T3712), the
        one backend the frontends (Electron, the WPF shell, Tauri, MAUI) find beside their own folder; a running UiHost is
        then restarted on the new build at once (host.shutdown, forced after 10 s, the new exe started hidden; from session 0
        the next frontend starts it), and the frontends reconnect (M.ORCH-T4711);
      - copies the WPF shell, MindAttic.Orchestrator.WpfShell.exe (self-contained, one file, version vN) with the renderer\ bundle
        its window loads (built from src\MindAttic.Orchestrator.WebView by check-electron.ps1, M.ORCH-T4602), into
        <install>\WpfShell\ beside UiHost\ (M.ORCH-T4535); only when it differs from the installed copy, a running shell keeps its
        files (renamed aside), and the old dashboard's install is untouched;
      - publishes the MAUI app, MindAttic.Orchestrator.Maui.exe, self-contained and unpackaged with its renderer\ bundle, into
        <install>\Maui\ beside UiHost\ (M.ORCH-T4191), only when its sources or the bundle changed;
      - builds the Tauri app (npm run app:release, where Rust's cargo is installed) and copies its one exe into <install>\Tauri\
        beside UiHost\ (M.ORCH-T4192), only when its sources or the shared renderer changed;
      - copies SideBar's packaged Electron app (check-electron.ps1's artifacts\Release\MindAttic.SideBar.Electron) into
        <Release folder>\MindAttic.SideBar\Electron\, where M.ORCH-T4950 puts it (it finds the Orchestrator's UiHost in
        ..\..\MindAttic.Orchestrator\UiHost), and ChatHost's one exe into <install>\ChatHost\ (M.ORCH-T3713); each only when
        it differs from the installed copy, and a running one keeps its files (renamed aside);
      - runs `MindAttic.Orchestrator.Wpf.exe --install` from the Release folder: it stops the running dashboard and daemon
        by their exact paths and the daemon restarts from the new build;
      - writes the MindAttic Vault settings manifest (--write-settings-manifest, M.ORCH-T1308);
      - moves a machine off the old install, C:\Apps\MindAttic.Orchestrator (M.ORCH-T2669): before installing it stops the
        dashboard, daemon and gateway running from there (never a CliHost or TermViewer, so running CLIs keep going); after,
        it points the user PATH's Cli entry, every scheduled task and shortcut that ran from there at the new install, and
        starts the dashboard again if it stopped one. The old folder is left for the owner to delete;
      - starts the dashboard again whenever one was up before the install and isn't after, whatever stopped it;
      - run over SSH (session 0, a mesh deploy; M.ORCH-T2817): stops the dashboard, daemon, gateway, TermViewers and test hosts
        an earlier remote run left in session 0 (never a CliHost), starts the daemon and dashboard in the signed-in user's
        desktop session through a one-shot Interactive scheduled task (interactive-session.ps1; with nobody signed in, at the
        next logon), and checks one daemon and one gateway are left;
      - leaves one desktop shortcut, 'MindAttic.Orchestrator v{N}', opening the installed dashboard, after deleting every older
        'MindAttic.Orchestrator v*' one on this user's and the Public desktop (M.ORCH-T2744).

    Before the Release build, tools\check-electron.ps1 -Package installs (npm ci --offline), typechecks, lints and packages the
    Electron app and ChatHost with the kit's scripts, and any failure stops the deploy before anything is built or installed
    (M.ORCH-T3712). No test suite runs. The packaged Electron app and ChatHost are installed after the busy gate (M.ORCH-T3713).

    The busy gate (M.ORCH-T873, M.ORCH-T1007): installing restarts the dashboard, and every unhosted CLI its Terminals panels
    run loses its state. So before anything is installed, `orchestrator busy` must say every other Claude CLI on this machine
    (any login) is idle; if any is working, or its state can't be read, nothing at all is installed (not the CLI, CliHost,
    Gateway or TermViewer either) and the deploy exits 1. The CLI running this deploy is left out. A dashboard running from a
    Debug or Release deploy folder is gated the same way before Redeploy stops it.

    It always deploys the latest checked-in code (M.ORCH-T1067): Redeploy fetches origin and builds a dedicated clean worktree
    at origin/main (..\MindAttic.worktrees\MindAttic.Orchestrator\deploy), never the checkout it was run from.

.PARAMETER FromHere
    Build this folder as it is instead of origin/main.

.PARAMETER Commit
    Build exactly this commit of origin/main instead of its tip (M.ORCH-T2739): `orchestrator node update` and
    `orchestrator mesh deploy` pass it so every node ends up on the same commit. Not with -FromHere.

.PARAMETER Force
    Clean bin/obj before building, republish every side-by-side part, and let the install replace a newer installed exe.

.PARAMETER UiOnly
    Install only the dashboard: the CLI, the daemon exe, UiHost, the WPF shell, the Electron app, ChatHost, CliHost, Gateway and
    TermViewer are neither built nor installed
    (nor the Electron stack checked), so
    their installed copies stay as they are (M.ORCH-T1323). The busy gate still runs, since installing restarts the dashboard.

.PARAMETER LauncherOnly
    Only (re)write the shortcuts' launcher, <Release folder>\MindAttic.Orchestrator\run.bat, and exit: nothing is fetched, built,
    stopped or installed. Every other run rewrites it too.

.PARAMETER CliOnly
    Install only the CLI (M.ORCH-T4949, M.ORCH-T4972): orchestrator.exe with its sidebar.exe alias beside it is published into
    <Release folder>\MindAttic.Orchestrator\Cli, the engine's own Cli folder, swapped in file by file as a full deploy does, and
    that folder is added to the user PATH when it isn't there. Nothing is stopped, retired or migrated, and no launcher, shortcut,
    firewall rule, logon start, daemon or other part is written or started. It builds origin/main as Redeploy does, or this
    folder with -FromHere.

.PARAMETER DashboardOnly
    Install only SideBar's Electron dashboard, beside the running Orchestrator (M.ORCH-T4950): the Electron stack is checked and
    packaged, and the app goes into <Release folder>\MindAttic.SideBar\Electron with one Start menu shortcut, 'MindAttic SideBar (side by
    side)'. It is one more window on the Orchestrator's UiHost and ChatHost (the running ones, or the ones installed in
    <Release folder>\MindAttic.Orchestrator when none runs), so no UiHost or ChatHost is installed. Nothing is stopped but a SideBar
    dashboard running from that folder, and nothing is retired, migrated or registered: no launcher, desktop shortcut, logon start,
    firewall rule or daemon. It builds origin/main as Redeploy does, or this folder with -FromHere.

.PARAMETER IgnoreBusyClis
    Install even while other Claude CLIs are still working; they lose their state.

.PARAMETER WaitForIdle
    Instead of refusing while CLIs are working, poll until every one is idle, then install.

.PARAMETER WaitTimeoutMinutes
    With -WaitForIdle: give up (and refuse) after this many minutes; 0 waits for as long as it takes.

.PARAMETER KeepPreviousBuilds
    How many earlier builds to keep under <Release folder>\MindAttic.Orchestrator\Previous. Defaults to the Vault setting
    keepPreviousBuilds (2 when it has none).

.PARAMETER ChatHostDrainMinutes
    How long a deploy that replaces ChatHost waits for the running one to finish its turns (no turn running, no message held)
    before it gives up and leaves it running on the old build (M.ORCH-T3714). Default 10.

.PARAMETER ForceChatHost
    Stop a ChatHost still busy after -ChatHostDrainMinutes anyway; its running turns end there.

.PARAMETER AppStopGraceSeconds
    How long a deploy that replaces SideBar Electron waits after asking its windows to close before it force-stops what is left
    (M.ORCH-T5208). Default 5.

.PARAMETER AppStopTimeoutSeconds
    How long it keeps force-stopping SideBar Electron's processes (main and children, MindAttic.SideBar.Electron or
    MindAttic.Orchestrator.Electron, from its install folders only) until none is left. Default 20.

.PARAMETER CopyRetries
    How many more times a packaged app's copy is tried when a file is still in use (a sharing violation), stopping the app's
    processes again before each. Default 3.

.PARAMETER Staged
    A build the mesh deploy channel delivered (<Gateway data>\mesh-deploy\<app>-<commit>, M.ORCH-T3703) is installed as it is
    instead of building the commit here (M.ORCH-T3799). The folder is laid out as the install is: the dashboard and daemon exes
    at the top, Cli\, UiHost\, TermHost\, Gateway\ and TermViewer\ each a published folder, Electron\ the packaged Electron app and
    ChatHost\ ChatHost's exe (one that isn't there is left as installed).
    <folder>.manifest.json beside it (app, commit, version, files with path, size and sha256) is checked file by file first;
    a file that doesn't match it, or that it doesn't name, installs nothing. The busy gate and everything after it are the same.

.PARAMETER Republish
    The old launcher's spelling of -Redeploy (C:\Apps\MindAttic.Orchestrator\run.bat from before the shared menu).

.PARAMETER Launch
    The old launcher's spelling of -RunRelease.

.PARAMETER Uninstall
    macOS and Linux only (M.ORCH-T3987): stops what runs from the install, removes the install folder, the login start
    (~/Library/LaunchAgents/com.mindattic.orchestrator.electron.plist, or ~/.config/autostart/mindattic-orchestrator.desktop)
    and the Linux menu entry (~/.local/share/applications/mindattic-orchestrator.desktop). With -DryRun it only prints them.
    On Windows it does nothing.

.PARAMETER NodeBundle
    Build the headless node bundle for this runtime (linux-x64) into artifacts\node-bundle with scripts\build-node-bundle.ps1
    (M.ORCH-T5481), then exit: the daemon, CLI, CliHost and gateway self-contained, Node with ChatHost, a manifest.
    Installs and deploys nothing.

.EXAMPLE
    .\run.ps1                              the menu
    .\run.ps1 -Redeploy                    build and install, open nothing (what /deploy runs)
    .\run.ps1 -Redeploy -RunRelease        Deploy & Run
    .\run.ps1 -Redeploy -UiOnly -WaitForIdle
    .\run.ps1 -Redeploy -DryRun            print what would be built and launched, do nothing
    .\run.ps1 -LauncherOnly
    .\run.ps1 -CliOnly                     orchestrator (and its sidebar alias) on PATH, nothing else installed
    .\run.ps1 -DashboardOnly               SideBar's dashboard beside the running Orchestrator, on its daemon and UiHost
    .\run.ps1 -NodeBundle linux-x64        the headless node tarball in artifacts\node-bundle, nothing installed
#>
param(
    [switch]$Redeploy,
    [switch]$RunDebug,
    [switch]$RunRelease,
    [switch]$DryRun,
    [switch]$Force,
    [switch]$IgnoreBusyClis,
    [switch]$WaitForIdle,
    [int]$WaitTimeoutMinutes = 0,
    [int]$BusyPollSeconds = 30,
    [switch]$FromHere,
    [ValidatePattern('^[0-9A-Fa-f]{7,40}$')][string]$Commit,
    [string]$Staged,
    [switch]$LauncherOnly,
    [switch]$CliOnly,
    [switch]$DashboardOnly,
    [switch]$UiOnly,
    [ValidateRange(0, 20)][int]$KeepPreviousBuilds = 2,
    [ValidateRange(0, 1440)][int]$ChatHostDrainMinutes = 10,
    [switch]$ForceChatHost,
    [ValidateRange(0, 300)][int]$AppStopGraceSeconds = 5,
    [ValidateRange(1, 600)][int]$AppStopTimeoutSeconds = 20,
    [ValidateRange(0, 20)][int]$CopyRetries = 3,
    [switch]$Republish,
    [switch]$Launch,
    [switch]$Uninstall,
    [ValidateSet('linux-x64')][string]$NodeBundle,
    [Parameter(ValueFromRemainingArguments = $true)][string[]]$AppArgs = @()
)

$ErrorActionPreference = 'Stop'
if ($NodeBundle) { & (Join-Path $PSScriptRoot 'scripts\build-node-bundle.ps1') -Runtime $NodeBundle; exit 0 }
# The machine's own OS, CPU and exe suffix (M.ORCH-T3973); Windows PowerShell 5.1 has no $IsWindows.
$onWindows = [Environment]::OSVersion.Platform -eq 'Win32NT'
$osName = if ($onWindows) { 'win' } elseif ((Test-Path -LiteralPath '/System/Library') -and -not (Test-Path -LiteralPath '/proc/version')) { 'osx' } else { 'linux' }
# ORCH_FAKE_OS=linux|osx|win (M.ORCH-T4749): a dry run on any machine takes the named OS's branches. Only for -DryRun: the paths stay the real machine's.
if ($DryRun -and $env:ORCH_FAKE_OS -in 'win', 'osx', 'linux') { $osName = $env:ORCH_FAKE_OS; $onWindows = $osName -eq 'win'; Write-Host "ORCH_FAKE_OS: pretending to be $osName." -ForegroundColor DarkYellow }
$sep = [IO.Path]::DirectorySeparatorChar
$cpuName = switch ([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()) { 'Arm64' { 'arm64' } default { 'x64' } }
$rid = "$osName-$cpuName"
$exeSuffix = if ($onWindows) { '.exe' } else { '' }
$localData = if ($onWindows) { $env:LOCALAPPDATA } elseif ($osName -eq 'osx') { Join-Path $HOME 'Library/Application Support' } elseif ($env:XDG_DATA_HOME) { $env:XDG_DATA_HOME } else { Join-Path $HOME '.local/share' }
# UiHost's and ChatHost's discovery folder, SideBarNames.LocalShortData: the engine's, the Orchestrator's, always (M.ORCH-T4966).
function Get-DiscoveryDir {
    if ($onWindows -or $osName -eq 'osx') { Join-Path $localData 'MindAttic\Orchestrator' } else { Join-Path $localData 'mindattic/orchestrator' }
}
$Redeploy = [switch]($Redeploy -or $Republish)
$RunRelease = [switch]($RunRelease -or $Launch)
if ($Commit -and $FromHere) { throw '-Commit and -FromHere name different things to build; give one.' }
if ($Staged -and $FromHere) { throw '-Staged installs a build already made and -FromHere builds this folder; give one.' }

function Find-DeployLib {
    if ($env:MINDATTIC_DEPLOY_LIB -and (Test-Path -LiteralPath $env:MINDATTIC_DEPLOY_LIB)) { return $env:MINDATTIC_DEPLOY_LIB }
    $roots = @()
    $d = $PSScriptRoot
    while ($d) { $roots += $d; $d = Split-Path -Parent $d }
    $roots += 'D:\Projects\MindAttic'
    foreach ($r in $roots) {
        foreach ($rel in 'MindAttic.Agency\shared\deploy-lib.ps1', 'mindattic-agent-standard\shared\deploy-lib.ps1') {
            $p = Join-Path $r $rel
            if (Test-Path -LiteralPath $p) { return $p }
        }
    }
    throw 'deploy-lib.ps1 not found: clone MindAttic.Agency beside this repo, or set MINDATTIC_DEPLOY_LIB to its path.'
}

. (Find-DeployLib)
. (Join-Path $PSScriptRoot 'interactive-session.ps1')

# The main checkout, from git's common dir: run from a worktree, the launcher and the deploy folders still name the real repo.
function Get-MainCheckout {
    $common = $null
    try { $common = (& git -C $PSScriptRoot rev-parse --path-format=absolute --git-common-dir 2>$null) } catch { $common = $null }
    if ($common -and $LASTEXITCODE -eq 0) { return (Split-Path -Parent ($common.Trim() -replace '/', '\')) }
    return $PSScriptRoot
}

# Off Windows, with no Release folder chosen, the app goes where release.ps1's install.ps1 puts it (M.ORCH-T3987): on macOS
# /Applications when this user can write it, else ~/Applications; on Linux ~/.local/share/MindAttic. Windows: the Release folder.
function Get-AppsRoot {
    $release = Get-MindAtticRelease
    if ($onWindows -or $release -ne (Join-Path (Get-MindAtticTemp) 'Apps')) { return $release }
    if ($osName -ne 'osx') { return Join-Path $localData 'MindAttic' }
    $probe = Join-Path '/Applications' ".mindattic-write-$PID"
    try { [IO.File]::WriteAllText($probe, ''); Remove-Item -LiteralPath $probe -Force; return '/Applications' }
    catch { return Join-Path $HOME 'Applications' }
}

$mainCheckout = Get-MainCheckout
# The one install (M.ORCH-T2669): <Release folder>\MindAttic.Orchestrator, the engine under its own names (M.ORCH-T4972, epic
# M.ORCH-T4955). The Release build is staged in the Temp folder (deploy-lib's deploy folder for it), never under the Release
# folder, so there is no second copy of the app. SideBar is only the UI: its Electron app goes in <Release folder>\MindAttic.SideBar\
# Electron, where M.ORCH-T4950 puts it.
$appDir       = Join-Path (Get-AppsRoot) 'MindAttic.Orchestrator'
$sidebarDir      = Join-Path (Get-AppsRoot) 'MindAttic.SideBar'
$stageRoot    = Join-Path (Get-MindAtticTemp) 'MindAttic\Stage'
$oldAppDir    = 'C:\Apps\MindAttic.Orchestrator'
$cliOut       = Join-Path $appDir 'Cli'
$cliExe       = Join-Path $cliOut "orchestrator$exeSuffix"
$cliStage     = Join-Path $appDir 'Cli.staging'
$uiHostOut    = Join-Path $appDir 'UiHost'
$uiHostExe    = Join-Path $uiHostOut "MindAttic.Orchestrator.UiHost$exeSuffix"
$uiHostStage  = Join-Path $appDir 'UiHost.staging'
$electronOut  = Join-Path $sidebarDir 'Electron'
$electronExe  = "MindAttic.SideBar.Electron$exeSuffix"
$chatHostOut  = Join-Path $appDir 'ChatHost'
$chatHostExe  = "MindAttic.Orchestrator.ChatHost$exeSuffix"
$previousRoot = Join-Path $appDir 'Previous'
if (-not $PSBoundParameters.ContainsKey('KeepPreviousBuilds')) {
    $saved = try { Get-Content (Join-Path $localData 'MindAttic\Orchestrator\settings.json') -Raw -EA Stop | ConvertFrom-Json } catch { $null }
    if ($saved -and $saved.keepPreviousBuilds -is [ValueType] -and [int]$saved.keepPreviousBuilds -ge 0) { $KeepPreviousBuilds = [Math]::Min(20, [int]$saved.keepPreviousBuilds) }
}
$deployTree   = Join-Path (Split-Path -Parent (Split-Path -Parent $mainCheckout)) "MindAttic.worktrees\$(Split-Path -Leaf $mainCheckout)\deploy"
# What Redeploy builds: a clean worktree at origin/main (M.ORCH-T1067), or with -FromHere this folder as it is.
$repo         = if ($FromHere -or $Staged) { $PSScriptRoot } else { $deployTree }
$props        = Join-Path $repo 'Directory.Build.props'
$coreDir      = Join-Path $repo 'src\MindAttic.SideBar.Core'
$cliDir       = Join-Path $repo 'src\MindAttic.SideBar.Cli'
$termDir      = Join-Path $repo 'src\MindAttic.SideBar.Term'
$cliHostDir  = Join-Path $repo 'src\MindAttic.SideBar.CliHost'
$daemonDir    = Join-Path $repo 'src\MindAttic.SideBar.Daemon'
$gatewayDir   = Join-Path $repo 'src\MindAttic.SideBar.Gateway'
$platformDir  = Join-Path $repo 'src\MindAttic.SideBar.Platform'
$uiHostDir    = Join-Path $repo 'src\MindAttic.SideBar.UiHost'
$sourceExts   = @('.cs', '.csproj', '.xaml', '.json', '.props', '.targets', '.resx', '.manifest', '.ico', '.png')
$failed       = $false
$treeReady    = $false
$deployLock   = $null

# ── The shortcuts' launcher (MAT-T67, MAT-T298) ─────────────────────────────
# The app points its desktop and Start menu shortcuts at <install>\run.bat when it's there
# (Installer.ShortcutTarget): deploy-lib's standard run.bat, carrying the main checkout's run.ps1 by full path, so a
# double-click opens this menu. Rewritten only when it differs (cmd reads a running batch file by offset).
function Write-Launcher {
    $launcher = Write-RunBat -Repo $mainCheckout -Path (Join-Path $appDir 'run.bat') -RunScript (Join-Path $mainCheckout 'run.ps1') -Title 'MindAttic Orchestrator'
    # The launcher was deploy.bat until MAT-T68: remove it, and move any shortcut still pointing at it onto run.bat (in a
    # normal window: the menu needs answering). The app's own shortcut repair (Installer.EnsureShortcuts) does the same.
    $stale = Join-Path $appDir 'deploy.bat'
    if (Test-Path -LiteralPath $stale) {
        Remove-Item -LiteralPath $stale -Force -ErrorAction SilentlyContinue
        Write-Host "Removed the old $stale" -ForegroundColor DarkGray
    }
    if (-not $onWindows) { return }
    try {
        $shell = New-Object -ComObject WScript.Shell
        foreach ($lnk in @((Join-Path ([Environment]::GetFolderPath('Programs')) 'MindAttic\MindAttic Orchestrator.lnk'),
                           (Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'MindAttic Orchestrator.lnk'))) {
            if (-not (Test-Path -LiteralPath $lnk)) { continue }
            $link = $shell.CreateShortcut($lnk)
            if ($link.TargetPath -ieq $stale) {
                $link.TargetPath = $launcher
                $link.WindowStyle = 1
                $link.Save()
                Write-Host "Pointed $lnk at $launcher" -ForegroundColor DarkGray
            }
        }
    } catch { }
}

if (-not ($CliOnly -or $DashboardOnly)) { Write-Launcher }
if ($LauncherOnly) { exit 0 }

# One deploy at a time (M.ORCH-T5579): every deploy builds in the same worktree and stage folder, and starts by unlinking the
# worktree's node_modules junctions, so a second one broke the first ("Cannot find module '@mindattic/electron-bridge/contract'").
# The lock is an open file, not a mutex: it works between an elevated and a normal window, and Windows drops it when this
# process ends, however it ends.
function Enter-DeployLock {
    if ($script:deployLock) { return }
    $file = "$deployTree.lock"
    New-Item -ItemType Directory -Force (Split-Path -Parent $file) | Out-Null
    $until = (Get-Date).AddMinutes(30)
    $told = $false
    while ($true) {
        try { $script:deployLock = [IO.File]::Open($file, 'OpenOrCreate', 'ReadWrite', 'Read'); break }
        catch [IO.IOException] {
            $holder = try {
                $reader = New-Object IO.StreamReader ([IO.File]::Open($file, 'Open', 'Read', 'ReadWrite'))
                try { $reader.ReadToEnd().Trim() } finally { $reader.Dispose() }
            } catch { '' }
            if ((Get-Date) -gt $until) { throw "Another deploy ($holder) still holds $file after 30 minutes; nothing was changed." }
            if (-not $told) { Write-Host "Another deploy is running ($holder). Waiting for it to finish..." -ForegroundColor Yellow; $told = $true }
            Start-Sleep -Seconds 2
        }
    }
    $said = [Text.Encoding]::UTF8.GetBytes("pid $PID, since $(Get-Date -Format 'HH:mm:ss')")
    $script:deployLock.SetLength(0)
    $script:deployLock.Write($said, 0, $said.Length)
    $script:deployLock.Flush()
}

function Exit-DeployLock {
    if ($script:deployLock) { $script:deployLock.Dispose(); $script:deployLock = $null }
}

# Moves the deploy worktree to origin/main (M.ORCH-T1067), once per run: the checkout this script runs from may be stale,
# diverged or full of someone's uncommitted work. -Force also cleans bin/obj there.
function Initialize-BuildTree {
    if ($script:treeReady) { return }
    Enter-DeployLock
    if (-not $FromHere) {
        & git -C $mainCheckout fetch --quiet origin main
        if ($LASTEXITCODE -ne 0) { throw 'git fetch origin main failed.' }
        $ref = 'origin/main'
        if ($Commit) {
            $ref = (& git -C $mainCheckout rev-parse --verify -q "$Commit^{commit}" 2>$null)
            if (-not $ref) { throw "-Commit $Commit isn't a commit this checkout has after fetching origin." }
            & git -C $mainCheckout merge-base --is-ancestor $ref origin/main
            if ($LASTEXITCODE -ne 0) { throw "-Commit $Commit isn't on origin/main." }
        }
        if (-not (Test-Path (Join-Path $deployTree '.git'))) {
            & git -C $mainCheckout worktree prune
            & git -C $mainCheckout worktree add --detach --force $deployTree $ref | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Couldn't make the deploy worktree at $deployTree." }
        } else {
            & git -C $deployTree reset --quiet --hard $ref
            if ($LASTEXITCODE -ne 0) { throw "Couldn't move the deploy worktree to $ref." }
            # M.ORCH-T5264: npm links a file: package (MindAttic.Components' Bridge and Build) into node_modules as a junction, and
            # git clean, removing a folder that went untracked (a renamed project), followed those junctions and deleted the
            # linked repo's own files. Unlink every junction under the tree's node_modules first (the link only; npm ci makes
            # them again), so clean never reaches past this worktree.
            Get-ChildItem -LiteralPath $deployTree -Directory -Recurse -Force -Filter node_modules -ErrorAction SilentlyContinue |
                Where-Object { -not ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -and $_.FullName -notmatch '\\node_modules\\.+\\node_modules' } |
                ForEach-Object {
                    Get-ChildItem -LiteralPath $_.FullName -Directory -Force -Recurse -Depth 1 -Attributes ReparsePoint -ErrorAction SilentlyContinue |
                        ForEach-Object { $link = $_.FullName; try { [IO.Directory]::Delete($link, $false) } catch { Write-Host "  (could not unlink $link)" -ForegroundColor DarkYellow } }
                }
            & git -C $deployTree clean -fdq   # keeps ignored bin/obj, so unchanged parts aren't rebuilt
        }
        Write-Host "Deploying $(if ($Commit) { $Commit } else { 'origin/main' }): $(& git -C $deployTree log -1 --format='%h %s')"
    }
    if ($Force) {
        foreach ($d in @($coreDir, $cliDir, $daemonDir)) {
            foreach ($sub in 'bin', 'obj') {
                $path = Join-Path $d $sub
                if (Test-Path $path) {
                    try { Remove-Item -Recurse -Force $path -ErrorAction Stop }
                    catch { Write-Host "  (could not fully remove $path : $($_.Exception.Message))" -ForegroundColor DarkYellow }
                }
            }
        }
    }
    $script:treeReady = $true
}

# Checks -Staged's build against the manifest beside it before anything is installed (M.ORCH-T3799): the deploy channel verified
# each file as it arrived (M.ORCH-T3703), and the folder may have changed since.
function Test-StagedBuild {
    if (-not (Test-Path -LiteralPath $Staged -PathType Container)) { throw "-Staged $Staged isn't a folder." }
    $root = (Get-Item -LiteralPath $Staged).FullName.TrimEnd([char]92)
    $manifestFile = "$root.manifest.json"
    $manifest = try { Get-Content -LiteralPath $manifestFile -Raw -ErrorAction Stop | ConvertFrom-Json } catch { $null }
    if (-not $manifest -or -not $manifest.files) { throw "-Staged $root has no manifest ($manifestFile); nothing was installed." }
    # The repo's app name, MindAttic.Orchestrator, or an earlier one an older peer's manifest still carries (M.ORCH-T5276).
    if (@('MindAttic.Orchestrator', 'MindAttic.SideBar', 'MindAttic.Helm') -notcontains $manifest.app) { throw "$manifestFile is a build of '$($manifest.app)', not MindAttic.Orchestrator; nothing was installed." }
    $built = "$($manifest.commit)"
    if ($built -notmatch '^[0-9A-Fa-f]{7,40}$') { throw "$manifestFile names no commit; nothing was installed." }
    if ($Commit -and -not ($built.StartsWith($Commit, [StringComparison]::OrdinalIgnoreCase) -or $Commit.StartsWith($built, [StringComparison]::OrdinalIgnoreCase))) {
        throw "$manifestFile is a build of $built, not -Commit $Commit; nothing was installed."
    }
    $named = @{}
    foreach ($file in $manifest.files) {
        $relative = "$($file.path)" -replace '/', '\'
        if (-not $relative -or [IO.Path]::IsPathRooted($relative) -or ($relative -split '\\') -contains '..') { throw "$manifestFile names '$($file.path)', which isn't a path under the build; nothing was installed." }
        $path = Join-Path $root $relative
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "The staged build has no $relative, which its manifest names; nothing was installed." }
        if ((Get-Item -LiteralPath $path).Length -ne [long]$file.size -or (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne "$($file.sha256)") {
            throw "The staged build's $relative isn't the file its manifest names (size or SHA-256); nothing was installed."
        }
        $named[$relative] = $true
    }
    foreach ($found in Get-ChildItem -LiteralPath $root -Recurse -File -Force) {
        $relative = $found.FullName.Substring($root.Length + 1)
        if (-not $named.ContainsKey($relative)) { throw "The staged build holds $relative, which its manifest doesn't name; nothing was installed." }
    }
    # The daemon installs itself (M.ORCH-T4904); the WPF dashboard is paused and no longer shipped.
    if (-not $named.ContainsKey('MindAttic.Orchestrator.Daemon.exe')) { throw "The staged build has no MindAttic.Orchestrator.Daemon.exe; nothing was installed." }
    Write-Host "Installing the staged build of $built (v$($manifest.version), $($named.Count) files checked against $manifestFile)" -ForegroundColor Cyan
}

function Test-Stale([string]$output, [string[]]$dirs) {
    if ($Force -or -not (Test-Path $output)) { return $true }
    $time = (Get-Item $output).LastWriteTimeUtc
    if ((Test-Path $props) -and (Get-Item $props).LastWriteTimeUtc -gt $time) { return $true }
    foreach ($dir in $dirs) {
        $newer = Get-ChildItem -Path $dir -Recurse -File -ErrorAction SilentlyContinue |
            Where-Object {
                $_.FullName -notmatch '\\(bin|obj)\\' -and
                ($sourceExts -contains $_.Extension.ToLowerInvariant()) -and
                $_.LastWriteTimeUtc -gt $time
            } | Select-Object -First 1
        if ($newer) { return $true }
    }
    return $false
}

# Matches the process name exactly (never a wildcard), so MindAttic.Orchestrator.TermHost is never caught: running CLIs keep their
# host across a redeploy (M.ORCH-T932). Callers pass only the dashboard and CLI names; never a CliHost.
function Stop-From([string]$name, [string]$dir) {
    foreach ($p in @(Get-Process -Name $name -ErrorAction SilentlyContinue |
            Where-Object { $_.Path -and $_.Path.StartsWith($dir, [System.StringComparison]::OrdinalIgnoreCase) })) {
        try { Stop-Process -Id $p.Id -Force -ErrorAction Stop; [void]$p.WaitForExit(3000) } catch { }
    }
}

# Runs an installer and waits for it alone, returning its exit code. Not Start-Process -Wait: in Windows PowerShell
# 5.1 that waits for the installer's whole process tree, and --install starts the daemon (which never exits), so
# the deploy sat at 'Installing...' long after the install had finished (M.ORCH-T525).
function Invoke-Installer([string]$path, [string[]]$arguments) {
    $p = Start-Process -FilePath $path -ArgumentList $arguments -PassThru
    $null = $p.Handle   # held from the start, or ExitCode reads empty once the process has gone
    $p.WaitForExit()
    return $p.ExitCode
}

# What the install step does with the artifact: 'install'; 'newer' when the installed exe was built after it (another
# checkout installed a newer build: --install refuses the downgrade, so running it failed every deploy, M.ORCH-T554);
# 'current' when the installed copy is this build; 'none' when there's no artifact. -Force installs it anyway.
function Get-InstallStep([string]$artifactPath, [string]$installedPath, [bool]$builtNow, [bool]$forced) {
    if (-not (Test-Path $artifactPath)) { return 'none' }
    if (-not $installedPath) { return 'install' }
    if ($forced) { return 'install' }
    if ((Get-Item $installedPath).LastWriteTimeUtc -gt (Get-Item $artifactPath).LastWriteTimeUtc) { return 'newer' }
    # Also when the installed copy isn't this build: an install that failed last time is retried, not called up to date.
    if ($builtNow -or (Get-FileHash $artifactPath).Hash -ne (Get-FileHash $installedPath).Hash) { return 'install' }
    return 'current'
}

# Copies a published folder over an installed one without failing on files a running process holds (M.ORCH-T765: publishing
# straight into Cli\ failed with MSB3027 whenever a hook, /allocate or `orchestrator review` call had orchestrator.exe loaded).
# A loaded exe or DLL can't be overwritten but can be renamed, so a locked file is renamed aside (<name>.old-<id>) and the new
# one copied in; the aside copies are deleted here on a later deploy, once the processes holding them have exited.
function Remove-AsideFiles([string]$dir) {
    if (-not (Test-Path -LiteralPath $dir)) { return }
    foreach ($f in @(Get-ChildItem -LiteralPath $dir -Recurse -File -Filter '*.old-*' -ErrorAction SilentlyContinue)) {
        if ($f.Name -match '\.old-[0-9a-f]{8}$') { try { Remove-Item -LiteralPath $f.FullName -Force -ErrorAction Stop } catch { } }
    }
}

# A process can start on the exe just copied in (the gateway restarts its 'ui follow' child on the new build) and hold it
# while the timestamp is set; the touch is retried briefly, and a file still held only keeps its old time (MAT-T575).
function Set-FileTouched([string]$path) {
    for ($i = 1; $i -le 6; $i++) {
        try { (Get-Item -LiteralPath $path).LastWriteTimeUtc = [DateTime]::UtcNow; return }
        catch {
            if ($i -eq 6) { Write-Host "Could not set the time of $path ($($_.Exception.Message)); it keeps its old time." -ForegroundColor Yellow; return }
            Start-Sleep -Milliseconds (200 * $i)
        }
    }
}

function Copy-Published([string]$from, [string]$to) {
    Remove-AsideFiles $to
    New-Item -ItemType Directory -Force $to | Out-Null
    $root = (Get-Item -LiteralPath $from).FullName.TrimEnd([char]92, [char]47)
    $pairs = @(Get-ChildItem -LiteralPath $root -Recurse -File | ForEach-Object {
        [pscustomobject]@{ Source = $_.FullName; Target = (Join-Path $to $_.FullName.Substring($root.Length + 1)) }
    })
    # Pass 1: move every installed file a running process holds out of the way, before anything new lands. If one can't be
    # moved the moves are undone and this throws, so Cli\ stays the old, whole install.
    $moved = New-Object System.Collections.ArrayList
    try {
        foreach ($p in $pairs) {
            if (-not (Test-Path -LiteralPath $p.Target)) { continue }
            $locked = $false
            try { $fs = [System.IO.File]::Open($p.Target, 'Open', 'Write', 'None'); $fs.Dispose() } catch { $locked = $true }
            if (-not $locked) { continue }
            $aside = $p.Target + '.old-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
            Rename-Item -LiteralPath $p.Target -NewName (Split-Path $aside -Leaf) -ErrorAction Stop
            [void]$moved.Add(@($p.Target, $aside))
        }
    } catch {
        foreach ($m in $moved) { try { Move-Item -LiteralPath $m[1] -Destination $m[0] -ErrorAction Stop } catch { } }
        throw
    }
    # Pass 2: copy everything in. A hook or a new 'orchestrator attach' can load a file pass 1 found free before it is copied
    # over (M.ORCH-T5409), so a file that won't take the copy is renamed aside then and copied again, a few times. A file
    # that still fails to copy after being moved aside is put back; its name is never left empty.
    foreach ($p in $pairs) {
        New-Item -ItemType Directory -Force (Split-Path $p.Target) | Out-Null
        for ($try = 1; ; $try++) {
            try { Copy-Item -LiteralPath $p.Source -Destination $p.Target -Force -ErrorAction Stop; break }
            catch {
                if ($try -lt 4) {
                    try {
                        if (Test-Path -LiteralPath $p.Target) {
                            $aside = $p.Target + '.old-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
                            Rename-Item -LiteralPath $p.Target -NewName (Split-Path $aside -Leaf) -ErrorAction Stop
                            [void]$moved.Add(@($p.Target, $aside))
                        }
                    } catch { Start-Sleep -Milliseconds (250 * $try) }
                    continue
                }
                foreach ($m in $moved) { if ($m[0] -eq $p.Target -and -not (Test-Path -LiteralPath $m[0])) { try { Move-Item -LiteralPath $m[1] -Destination $m[0] -ErrorAction Stop } catch { } } }
                throw
            }
        }
    }
    # Pass 3: the folder ends up the new build alone (M.ORCH-T2744): a file the new build no longer has is deleted, or renamed
    # aside when a running process holds it (deleted with the other aside copies on a later deploy), and emptied folders go.
    $keep = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($p in $pairs) { [void]$keep.Add($p.Target) }
    foreach ($f in @(Get-ChildItem -LiteralPath $to -Recurse -File -ErrorAction SilentlyContinue)) {
        if ($keep.Contains($f.FullName) -or $f.Name -match '\.old-[0-9a-f]{8}$') { continue }
        try { Remove-Item -LiteralPath $f.FullName -Force -ErrorAction Stop }
        catch { try { Rename-Item -LiteralPath $f.FullName -NewName ($f.Name + '.old-' + [guid]::NewGuid().ToString('N').Substring(0, 8)) -ErrorAction Stop } catch { } }
    }
    foreach ($d in @(Get-ChildItem -LiteralPath $to -Recurse -Directory -ErrorAction SilentlyContinue | Sort-Object { $_.FullName.Length } -Descending)) {
        if (-not (Get-ChildItem -LiteralPath $d.FullName -Force -ErrorAction SilentlyContinue)) { Remove-Item -LiteralPath $d.FullName -Force -ErrorAction SilentlyContinue }
    }
}

# The newest installed exe of a side-by-side part, under <install>\<Name>\<version>\ (CliHost M.ORCH-T932,
# Gateway M.ORCH-T967), or $null. Folders are named <major.minor.patch>-<yyyyMMddHHmmss>, so the newest sorts last by version,
# then stamp (CliHostInstalls.Newest and GatewayInstalls.Newest do the same).
function Get-NewestInstalled([string]$Name, [string]$ExeName, [string]$InstallDir = $appDir) {
    $root = Join-Path $InstallDir $Name
    if (-not (Test-Path -LiteralPath $root)) { return $null }
    Get-ChildItem -LiteralPath $root -Directory -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match '^\d+\.\d+\.\d+(-\d{14})?$' -and (Test-Path -LiteralPath (Join-Path $_.FullName $ExeName)) } |
        # A folder with no build stamp (1.0.0, which the pattern and CliHostInstalls.Parse accept) sorts first among its version:
        # indexing the missing stamp threw under strict mode and aborted the whole deploy (M.ORCH-T1008).
        Sort-Object @{ Expression = { [version](($_.Name -split '-')[0]) } }, @{ Expression = { $parts = @($_.Name -split '-', 2); if ($parts.Count -gt 1) { $parts[1] } else { '' } } } |
        Select-Object -Last 1 | ForEach-Object { Join-Path $_.FullName $ExeName }
}

function Find-Installed {
    # The older names after: MindAttic.Orchestrator.Desktop (before M.ORCH-T3635), then the pre-M.ORCH-T844 one; an install still
    # holding only one of those is upgraded by the --install below.
    # The daemon first (M.ORCH-T4905): it installs itself; an install still holding only the dashboard is upgraded by its --install.
    @((Join-Path $appDir 'MindAttic.Orchestrator.Daemon.exe'),
      (Join-Path $env:LOCALAPPDATA 'Programs\MindAttic.Orchestrator\MindAttic.Orchestrator.Daemon.exe'),
      (Join-Path $appDir 'MindAttic.Orchestrator.Wpf.exe'),
      (Join-Path $env:LOCALAPPDATA 'Programs\MindAttic.Orchestrator\MindAttic.Orchestrator.Wpf.exe'),
      (Join-Path $appDir 'MindAttic.Orchestrator.Desktop.exe'),
      (Join-Path $env:LOCALAPPDATA 'Programs\MindAttic.Orchestrator\MindAttic.Orchestrator.Desktop.exe'),
      (Join-Path $appDir 'MindAttic.Orchestrator.exe'),
      (Join-Path $env:LOCALAPPDATA 'Programs\MindAttic.Orchestrator\MindAttic.Orchestrator.exe')) |
        Where-Object { Test-Path $_ } | Select-Object -First 1
}

# Whether the install may go ahead (M.ORCH-T873): it restarts the dashboard, and every unhosted CLI its Terminals panels run
# loses its state (M.ORCH-T928: a CLI inside a CliHost survives the redeploy, is listed as hosted and never blocks it). `orchestrator busy` (the CLI just published, or the installed one) lists every Claude CLI still working on any login and
# exits 1 if any is, 0 when all are idle; the CLI running this deploy is left out (its process tree). Any other outcome (no CLI,
# one too old to have `busy`, a crash) is unknown, and unknown is never taken for idle. -WaitForIdle polls instead of refusing.
function Test-ClisIdle([string]$BusyExe = $cliExe) {
    if ($IgnoreBusyClis) {
        Write-Host 'Not checking for working Claude CLIs (-IgnoreBusyClis): any unhosted CLI still working loses its state (hosted ones are unaffected).' -ForegroundColor DarkYellow
        return $true
    }
    if (-not (Test-Path $BusyExe)) {
        Write-Host "Can't tell whether any Claude CLI is still working: $BusyExe isn't there. -IgnoreBusyClis installs anyway." -ForegroundColor Red
        return $false
    }
    $busyArgs = @('busy')
    if ($WaitForIdle) {
        $busyArgs += @('--wait', '--poll', [string][Math]::Max(5, $BusyPollSeconds))
        if ($WaitTimeoutMinutes -gt 0) { $busyArgs += @('--timeout', [string]$WaitTimeoutMinutes) }
        Write-Host 'Waiting until every other unhosted Claude CLI is idle (-WaitForIdle)...' -ForegroundColor Cyan
    } else {
        Write-Host 'Checking that no other unhosted Claude CLI is still working (CLIs hosted in a CliHost survive the deploy)...' -ForegroundColor Cyan
    }
    $code = $null
    # The CLI writes UTF-8 (its table has box-drawing characters). Piped, PowerShell 5.1 decodes a native exe's stdout with
    # [Console]::OutputEncoding, the OEM code page by default, which turned the table into mojibake (M.ORCH-T1418).
    $savedEncoding = [Console]::OutputEncoding
    try {
        [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
        & $BusyExe @busyArgs | Out-Host; $code = $LASTEXITCODE
    }
    catch { Write-Host "orchestrator busy failed: $($_.Exception.Message)" -ForegroundColor Red }
    finally { try { [Console]::OutputEncoding = $savedEncoding } catch { } }
    if ($code -eq 0) { return $true }
    if ($code -eq 1) {
        Write-Host 'Deploy refused: the unhosted CLIs above are still working (or their state can''t be read), and installing restarts the dashboard, so each of them would lose its state. CLIs hosted in a CliHost are unaffected and don''t count. Nothing was stopped. Run it again once they are done, with -WaitForIdle to wait for them, or with -IgnoreBusyClis to install anyway.' -ForegroundColor Red
    } else {
        Write-Host "Deploy refused: couldn't tell whether any Claude CLI is still working (orchestrator busy exited $code). Nothing was stopped; -IgnoreBusyClis installs anyway." -ForegroundColor Red
    }
    return $false
}

# Starts something that outlives this script (the dashboard). A hosted CLI runs inside a kill-on-close job (M.ORCH-T1674),
# and Start-Process can't ask to leave it, so a dashboard a deploy started from a CLI ended with that CLI's host. The
# deployed CLI's `spawn` starts it outside the job instead (M.ORCH-T1691). A CLI from before that verb (a first deploy),
# or none, answers non-zero without starting anything, and Start-Process does it as before. From session 0 (over SSH) it starts in
# the signed-in user's desktop session instead, where it is seen (M.ORCH-T2817).
function Start-Outliving([string]$path, [string]$workingDirectory = '') {
    if (Test-SessionZero) { $null = Start-Interactive $path; return }
    if (Test-Path $cliExe) {
        try {
            if ($workingDirectory) { & $cliExe spawn --cwd $workingDirectory -- $path *> $null }
            else { & $cliExe spawn -- $path *> $null }
            if ($LASTEXITCODE -eq 0) { return }
        } catch { }
    }
    if ($workingDirectory) { Start-Process -FilePath $path -WorkingDirectory $workingDirectory | Out-Null; return }
    Start-Process -FilePath $path
}

function Exit-Refused {
    if ($RunRelease -and (Find-Installed)) { Start-Outliving (Find-Installed) }
    exit 1
}

function Get-TreeHash([string]$dir) {
    $base = (Get-Item -LiteralPath $dir).FullName.TrimEnd([char]92) + ''
    (Get-ChildItem -LiteralPath $dir -Recurse -File | Sort-Object FullName | ForEach-Object {
        $_.FullName.Substring($base.Length) + ':' + (Get-FileHash -LiteralPath $_.FullName).Hash
    }) -join '|'
}

# ── Side-by-side parts: CliHost (M.ORCH-T932), Gateway (M.ORCH-T967), TermViewer (M.ORCH-T960) ──
# Each build goes into its own <part>\<version>\ folder and is never copied over another: running CLIs keep the host binary they
# started on, new sessions start on the newest. Nothing here stops a CliHost, and nothing deletes an old folder: the installer and
# the daemon do that once no process runs from it. A build whose code matches the newest installed one adds no folder.
# The Gateway may be stopped and restarted by its daemon supervisor (that only drops remote viewers). The TermViewer exe
# (M.ORCH-T960, the standalone viewer the daemon opens for each hosted CLI while the dashboard is down) is never stopped here: an
# open viewer keeps its folder, and the daemon starts the newest.
# M.ORCH-T4835: each Gateway version is a new exe path, so Windows Firewall asks again on the desktop; on a node nobody is at
# (or one that's locked) the prompt goes unanswered and leaves an inbound Block rule for that exe, which beats the port allow
# rule, and the gateway goes dark to its peers. With administrator rights (an SSH deploy has them) the new exe is allowed before
# it starts, on Private and Domain networks, and Block rules for Gateway exes under this install folder are dropped. The
# port rules (setup-node.ps1) still decide what reaches it.
function Grant-GatewayFirewall([string]$Root, [string]$Exe) {
    if (-not $onWindows) { return }
    $admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    if (-not $admin) { Write-Host "  Not elevated: Windows Firewall may ask about the new Gateway on this machine's desktop; allow it there." -ForegroundColor DarkYellow; return }
    try {
        $under = [IO.Path]::GetFullPath($Root).TrimEnd('\') + '\'
        foreach ($f in @(Get-NetFirewallApplicationFilter -ErrorAction SilentlyContinue | Where-Object {
                $_.Program -and $_.Program.StartsWith($under, [StringComparison]::OrdinalIgnoreCase) -and $_.Program -like '*\MindAttic.Orchestrator.Gateway.exe' })) {
            $rule = $f | Get-NetFirewallRule
            if ($rule.Direction -eq 'Inbound' -and $rule.Action -eq 'Block') {
                Remove-NetFirewallRule -Name $rule.Name
                Write-Host "  Firewall: removed a Block rule for $($f.Program)." -ForegroundColor Cyan
            }
        }
        New-NetFirewallRule -DisplayName "MindAttic.Orchestrator.Gateway ($(Split-Path (Split-Path $Exe) -Leaf))" -Direction Inbound -Action Allow `
            -Program $Exe -Profile Private, Domain | Out-Null
        Write-Host "  Firewall: inbound allowed for the new Gateway on Private and Domain networks." -ForegroundColor Cyan
    } catch { Write-Host "  Firewall: couldn't allow the new Gateway: $($_.Exception.Message)" -ForegroundColor DarkYellow }
}

# $Project names the project file when it isn't MindAttic.SideBar.<Name>.csproj: TermHost installs under its old name but
# builds from MindAttic.SideBar.CliHost.csproj since the CliHost rename (M.ORCH-T5271, M.ORCH-T5293).
function Publish-SideBySide([string]$Name, [string]$ProjectDir, [string]$ExeName, [string[]]$StaleDirs, [string]$Project = "MindAttic.SideBar.$Name.csproj") {
    $root = Join-Path $appDir $Name
    $newest = Get-NewestInstalled $Name $ExeName
    $from = if ($Staged) { Join-Path $Staged $Name } else { $null }
    # A mesh deploy ships the sender's install folder, so its part sits in its newest version folder (M.ORCH-T4568).
    if ($from -and -not (Test-Path -LiteralPath (Join-Path $from $ExeName))) {
        $shipped = Get-NewestInstalled $Name $ExeName -InstallDir $Staged
        $from = if ($shipped) { Split-Path $shipped } else { $null }
    }
    if ($Staged) { if (-not $from) { return } }
    elseif (-not ($Force -or (-not $newest) -or (Test-Stale $newest $StaleDirs))) { return }
    $stage = Join-Path $appDir "$Name.staging"
    if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
    Write-Host "Publishing $Name -> $root" -ForegroundColor Cyan
    if ($from) { Copy-Item -LiteralPath $from -Destination $stage -Recurse; $global:LASTEXITCODE = 0 }
    else { dotnet publish (Join-Path $ProjectDir $Project) --configuration Release --output $stage | Out-Host }
    $stageExe = Join-Path $stage $ExeName
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $stageExe)) { Write-Host "Publishing $Name FAILED." -ForegroundColor Red; $script:failed = $true }
    else {
        # Every published file, not just the exe's dll: a change only in a library it uses must install too.
        $same = $false
        if ($newest -and -not $Force) { $same = (Get-TreeHash (Split-Path $newest)) -eq (Get-TreeHash $stage) }
        if ($same) {
            # Touched, so the next deploy doesn't republish the same code just because the source files are newer.
            Set-FileTouched $newest
            Write-Host "$Name is unchanged; the newest installed version stays." -ForegroundColor DarkGray
        } else {
            $ver = [version](Get-Item $stageExe).VersionInfo.FileVersion
            $folder = '{0}.{1}.{2}-{3}' -f $ver.Major, $ver.Minor, [Math]::Max(0, $ver.Build), [DateTime]::UtcNow.ToString('yyyyMMddHHmmss')
            $target = Join-Path $root $folder
            try {
                New-Item -ItemType Directory -Force $root | Out-Null
                if (Test-Path -LiteralPath $target) { throw "$target already exists; a version folder is never overwritten." }
                # Moved into place whole, so a start never sees a half-copied version.
                Move-Item -LiteralPath $stage -Destination $target -ErrorAction Stop
                Write-Host "Installed $Name $folder" -ForegroundColor Green
                if ($ExeName -eq 'MindAttic.Orchestrator.Gateway.exe') { Grant-GatewayFirewall $root (Join-Path $target $ExeName) }
            } catch { Write-Host "Installing $Name failed: $($_.Exception.Message)" -ForegroundColor Red; $script:failed = $true }
        }
    }
    Remove-Item -Recurse -Force $stage -ErrorAction SilentlyContinue
}

function Install-StagedCli {
    if (-not $script:cliStaged) { return }
    $swapFailed = $false
    try { Copy-Published $cliStage $cliOut }
    catch {
        # The gateway's 'orchestrator ui follow' child can hold a file that can't even be moved aside (M.ORCH-T5116, 2026-12-14:
        # Microsoft.Data.SqlClient.dll). It is only a feed the gateway starts again on the new build, so end it and try once more.
        Write-Host "Swapping in the CLI failed: $($_.Exception.Message); ending the gateway's ui follow and trying again." -ForegroundColor Yellow
        $cliExe = Join-Path $cliOut 'orchestrator.exe'
        Get-CimInstance Win32_Process -Filter "Name='orchestrator.exe'" -ErrorAction SilentlyContinue |
            Where-Object { $_.CommandLine -match '\bui\s+follow\b' -and $_.ExecutablePath -and $_.ExecutablePath -ieq $cliExe } |
            ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
        Start-Sleep -Milliseconds 500
        try { Copy-Published $cliStage $cliOut } catch { Write-Host "Swapping in the CLI failed again: $($_.Exception.Message)" -ForegroundColor Red; $swapFailed = $true }
    }
    Remove-Item -Recurse -Force $cliStage -ErrorAction SilentlyContinue
    $script:cliStaged = $false
    if ($swapFailed) { Write-Host 'Publishing the CLI FAILED.' -ForegroundColor Red; $script:failed = $true }
    else {
        # The apphost keeps its old time when only Core's method bodies changed (the CLI isn't recompiled), so Core would
        # read newer than it on every later deploy, which would republish it and stop running CLIs each time.
        Set-FileTouched $cliExe
        Write-Host "Deployed $cliExe" -ForegroundColor Green
    }
}

# ── -CliOnly: the CLI alone (M.ORCH-T4949, M.ORCH-T4972) ─────────────────────
# Only the CLI is published into <install>\Cli: orchestrator.exe, the engine's command, with its sidebar.exe alias beside it (the
# Cli project's CopySideBarCliAlias), and that folder goes on the user PATH when it isn't there. Nothing is stopped, retired,
# migrated or registered: no launcher, shortcuts, firewall rule, logon start, daemon, UiHost or version sidecar.
function Install-CliOnly {
    Initialize-BuildTree
    if (Test-Path $cliStage) { Remove-Item -Recurse -Force $cliStage }
    Write-Host "Publishing the CLI -> $cliStage" -ForegroundColor Cyan
    $workspace = Split-Path -Parent $mainCheckout
    dotnet publish (Join-Path $cliDir 'MindAttic.SideBar.Cli.csproj') --configuration Release --framework $(if ($onWindows) { 'net10.0-windows' } else { 'net10.0' }) --output $cliStage "-p:MindAtticRoot=$workspace" | Out-Host
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path (Join-Path $cliStage "orchestrator$exeSuffix"))) {
        Remove-Item -Recurse -Force $cliStage -ErrorAction SilentlyContinue
        Write-Host 'Publishing the CLI FAILED.' -ForegroundColor Red
        return $false
    }
    if (-not (Test-Path (Join-Path $cliStage "sidebar$exeSuffix"))) { Write-Host "The published CLI has no sidebar$exeSuffix alias beside orchestrator$exeSuffix." -ForegroundColor DarkYellow }
    $script:cliStaged = $true
    Install-StagedCli
    if ($script:failed) { return $false }
    if ($onWindows) { Add-CliToUserPath }
    return $true
}

# Adds Cli\ (the Orchestrator's own Cli folder) to the end of the user PATH when it isn't there, keeping the raw REG_EXPAND_SZ value
# (M.ORCH-T2297), and tells running programs the environment changed, as MachineSetup.WriteUserPath does.
function Add-CliToUserPath {
    $key = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey('Environment')
    try {
        $raw = [string]$key.GetValue('Path', '', [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        $parts = New-Object System.Collections.Generic.List[string]
        foreach ($p in ($raw -split ';')) { if ($p) { $parts.Add($p) } }
        $want = $cliOut.TrimEnd('\')
        if ($parts | Where-Object { $_.TrimEnd('\') -ieq $want }) { Write-Host "User PATH already has $cliOut" -ForegroundColor DarkGray; return }
        $parts.Add($want)
        $key.SetValue('Path', ($parts -join ';'), [Microsoft.Win32.RegistryValueKind]::ExpandString)
    } finally { $key.Dispose() }
    if (-not ('MindAttic.EnvironmentBroadcast' -as [type])) {
        Add-Type -Namespace MindAttic -Name EnvironmentBroadcast -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
public static extern System.IntPtr SendMessageTimeout(System.IntPtr window, uint message, System.IntPtr wParam, string lParam, uint flags, uint timeoutMs, out System.IntPtr result);
'@
    }
    $result = [IntPtr]::Zero
    [void][MindAttic.EnvironmentBroadcast]::SendMessageTimeout([IntPtr]0xffff, 0x001A, [IntPtr]::Zero, 'Environment', 0x0002, 5000, [ref]$result)
    Write-Host "User PATH: added $cliOut (new terminals pick it up)." -ForegroundColor Green
}

if ($CliOnly) { if (Install-CliOnly) { exit 0 } else { exit 1 } }

# UiHost goes into <install>\UiHost\, where every frontend looks beside its own folder (BackendOptions.InstallFolder, the kit's
# installFolder). A running UiHost holds its files, so Copy-Published renames them aside, and Restart-UiHost then moves it onto
# the new build at once (M.ORCH-T4711), before anything later in the deploy can exit.
function Install-StagedUiHost {
    if (-not $script:uiHostStaged) { return }
    $installed = $false
    try {
        Copy-Published $uiHostStage $uiHostOut
        Set-FileTouched $uiHostExe
        Write-Host "Deployed $uiHostExe" -ForegroundColor Green
        $installed = $true
    } catch { Write-Host "Installing UiHost FAILED: $($_.Exception.Message)" -ForegroundColor Red; $script:failed = $true }
    Remove-Item -Recurse -Force $uiHostStage -ErrorAction SilentlyContinue
    $script:uiHostStaged = $false
    if ($installed) { Restart-UiHost }
}

# A UiHost running from <install>\UiHost (its exe renamed aside or not) would serve the old build until it exited (M.ORCH-T4708), so
# it is asked to stop with host.shutdown (the kit's PROTOCOL.md sections 3 and 8: session.hello with the token from uihost.token
# beside its discovery file), forced after 10 seconds, and the installed exe started hidden; it makes its own token and writes a
# new uihost.json, and the frontends reconnect to it. From session 0 nothing is started: the next frontend starts it. Only that
# folder's UiHost is touched, never a CliHost. The token is never logged.
# M.ORCH-T4819: full paths, since a frontend may start it as <install>\Tauri\..\UiHost\..., which a plain StartsWith misses.
function Restart-UiHost {
    $running = @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.Name -like 'MindAttic.Orchestrator.UiHost*' } |
        Where-Object { $_.Path -and [IO.Path]::GetFullPath($_.Path).StartsWith($uiHostOut + $sep, [System.StringComparison]::OrdinalIgnoreCase) })
    $discoveryDir = Get-DiscoveryDir
    $discovery = Join-Path $discoveryDir 'uihost.json'
    if ($running.Count) {
        Write-Host "Restarting UiHost on the new build: stopping $(($running | ForEach-Object { $_.Id }) -join ', ')..." -ForegroundColor Cyan
        $ws = $null
        try {
            $info = Get-Content -LiteralPath $discovery -Raw -ErrorAction Stop | ConvertFrom-Json
            if (-not ($running | Where-Object { $_.Id -eq $info.pid })) { throw "uihost.json names pid $($info.pid), not one of them" }
            $token = [System.IO.File]::ReadAllText((Join-Path $discoveryDir 'uihost.token'))
            $cts = New-Object System.Threading.CancellationTokenSource 5000
            $ws = New-Object System.Net.WebSockets.ClientWebSocket
            $ws.ConnectAsync([Uri]"ws://127.0.0.1:$($info.port)$($info.path)", $cts.Token).GetAwaiter().GetResult()
            $send = {
                param($frame)
                $bytes = [System.Text.Encoding]::UTF8.GetBytes(($frame | ConvertTo-Json -Compress -Depth 4))
                $ws.SendAsync((New-Object 'System.ArraySegment[byte]' -ArgumentList @(, $bytes)), 'Text', $true, $cts.Token).GetAwaiter().GetResult()
            }
            $receive = {
                $buffer = New-Object byte[] 65536
                $text = New-Object System.Text.StringBuilder
                do {
                    $r = $ws.ReceiveAsync((New-Object 'System.ArraySegment[byte]' -ArgumentList @(, $buffer)), $cts.Token).GetAwaiter().GetResult()
                    [void]$text.Append([System.Text.Encoding]::UTF8.GetString($buffer, 0, $r.Count))
                } until ($r.EndOfMessage -or $r.MessageType -eq 'Close')
                $text.ToString()
            }
            & $send ([ordered]@{ jsonrpc = '2.0'; id = 1; method = 'session.hello'; params = [ordered]@{
                        token = $token; protocolVersion = 1; client = 'run.ps1'; clientVersion = '1.0.0'; capabilities = @('shutdown') } })
            if ((& $receive) -notmatch '"result"') { throw 'session.hello was refused' }
            & $send ([ordered]@{ jsonrpc = '2.0'; id = 2; method = 'host.shutdown'; params = @{ reason = 'redeploy' } })
            [void](& $receive)
            Write-Host "Asked UiHost $($info.pid) to shut down." -ForegroundColor DarkGray
        } catch { Write-Host "UiHost's host.shutdown failed ($($_.Exception.Message)); it is stopped instead." -ForegroundColor Yellow }
        finally { if ($ws) { $ws.Dispose() } }
        foreach ($p in $running) {
            if (-not $p.WaitForExit(10000)) {
                Write-Host "UiHost $($p.Id) still running after 10 s; stopping it." -ForegroundColor Yellow
                try { Stop-Process -Id $p.Id -Force -ErrorAction Stop; [void]$p.WaitForExit(3000) } catch { }
            }
        }
        Write-Host 'The old UiHost has exited.' -ForegroundColor DarkGray
    }
    if (Test-SessionZero) { Write-Host 'Session 0: UiHost is left for the next frontend to start.' -ForegroundColor DarkGray; return }
    Remove-Item Env:MINDATTIC_UIHOST_TOKEN, Env:MINDATTIC_UIHOST_PORT -ErrorAction SilentlyContinue
    # Started outside this script's job like the dashboard (Start-Outliving): the CLI's `spawn --no-window` prints its pid. Only a
    # CLI without that verb, or none, falls back to Start-Process.
    $p = $null
    $spawned = $false
    if (Test-Path $cliExe) {
        try {
            # In its own install folder (M.ORCH-T5276), never this repo's: a UiHost started here held the checkout, so the repo's
            # folder couldn't be renamed while it ran.
            $said = (& $cliExe spawn --no-window --cwd (Split-Path $uiHostExe) -- $uiHostExe 2> $null) -join "`n"
            if ($LASTEXITCODE -eq 0) {
                $spawned = $true
                if ($said -match '\(pid (\d+)\)') { $p = Get-Process -Id ([int]$Matches[1]) -ErrorAction SilentlyContinue }
            }
        } catch { }
    }
    if ($spawned -and -not $p) { Write-Host "UiHost started but exited at once; a frontend starts one when it opens." -ForegroundColor Yellow; return }
    if (-not $spawned) {
        try { $p = Start-Process -FilePath $uiHostExe -WorkingDirectory (Split-Path $uiHostExe) -WindowStyle Hidden -PassThru -ErrorAction Stop }
        catch { Write-Host "Starting UiHost FAILED: $($_.Exception.Message); a frontend starts it when it opens." -ForegroundColor Red; return }
    }
    Write-Host "Started $uiHostExe (pid $($p.Id)); waiting for it to answer..." -ForegroundColor DarkGray
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    while ([DateTime]::UtcNow -lt $deadline -and -not $p.HasExited) {
        $info = try { Get-Content -LiteralPath $discovery -Raw -ErrorAction Stop | ConvertFrom-Json } catch { $null }
        if ($info -and $info.pid -eq $p.Id) {
            $tcp = New-Object System.Net.Sockets.TcpClient
            try { $tcp.Connect('127.0.0.1', [int]$info.port); Write-Host "UiHost $($p.Id) is up on port $($info.port)." -ForegroundColor Green; return }
            catch { } finally { $tcp.Dispose() }
        }
        Start-Sleep -Milliseconds 250
    }
    Write-Host "UiHost $($p.Id) did not come up within 20 s$(if ($p.HasExited) { ' (it exited)' }); a frontend starts one when it opens." -ForegroundColor Yellow
}

# What a packaged app's stop matches: its exe's name in its install folder. The Electron app also matches its Orchestrator-named
# build (MindAttic.Orchestrator.Electron) and <install>\Electron, where it ran before M.ORCH-T4950: a running copy under either name
# holds files the copy replaces (M.ORCH-T5208).
function Get-PackagedProcessScope([string]$Exe, [string]$To) {
    $names = @([IO.Path]::GetFileNameWithoutExtension($Exe))
    $dirs = @($To)
    if ($Exe -eq $electronExe) { $names += 'MindAttic.Orchestrator.Electron'; $dirs += Join-Path $appDir 'Electron' }
    return @{ Names = $names; Dirs = $dirs }
}

# Every process, main and child, with one of these exact image names whose exe is inside one of these folders. Exact names and
# install paths only, so CliHost, claude.exe and the CLIs UiHost hosts are never matched (M.ORCH-T932).
function Get-PackagedProcesses([string[]]$Names, [string[]]$Dirs) {
    $roots = @($Dirs | ForEach-Object { $_.TrimEnd([char]92, [char]47) + $sep })
    @(Get-Process -Name $Names -ErrorAction SilentlyContinue | Where-Object {
            $path = $_.Path
            $path -and @($roots | Where-Object { $path.StartsWith($_, [System.StringComparison]::OrdinalIgnoreCase) }).Count -gt 0 })
}

# Stops them: each window is asked to close and given -AppStopGraceSeconds, then whatever is left (Electron's children go one by
# one) is force-stopped until none is, for up to -AppStopTimeoutSeconds. False when some are still running then.
function Stop-PackagedProcesses([string]$Label, [string[]]$Names, [string[]]$Dirs) {
    $left = @(Get-PackagedProcesses $Names $Dirs)
    if (-not $left.Count) { return $true }
    Write-Host "Stopping the running $Label ($(($left | ForEach-Object { $_.Id }) -join ', ')) to replace it..." -ForegroundColor DarkGray
    $asked = 0
    foreach ($p in $left) { if ($p.MainWindowHandle -ne [IntPtr]::Zero) { try { if ($p.CloseMainWindow()) { $asked++ } } catch { } } }
    if ($asked) {
        $until = (Get-Date).AddSeconds($AppStopGraceSeconds)
        do { Start-Sleep -Milliseconds 250; $left = @(Get-PackagedProcesses $Names $Dirs) } while ($left.Count -and (Get-Date) -lt $until)
    }
    if ($left.Count) {
        if ($asked) { Write-Host "$($left.Count) of its processes still running after $AppStopGraceSeconds s; stopping them." -ForegroundColor DarkGray }
        $until = (Get-Date).AddSeconds($AppStopTimeoutSeconds)
        do {
            foreach ($p in $left) { try { Stop-Process -Id $p.Id -Force -ErrorAction Stop } catch { } }
            Start-Sleep -Milliseconds 300
            $left = @(Get-PackagedProcesses $Names $Dirs)
        } while ($left.Count -and (Get-Date) -lt $until)
    }
    if ($left.Count) {
        Write-Host "$Label processes $(($left | ForEach-Object { $_.Id }) -join ', ') still running after $AppStopTimeoutSeconds s." -ForegroundColor Yellow
        return $false
    }
    return $true
}

# A file another process holds open: ERROR_SHARING_VIOLATION (32), ERROR_LOCK_VIOLATION (33), or one still mapped into a
# process that is exiting or being scanned, ERROR_USER_MAPPED_FILE (1224) (M.ORCH-T5222).
function Test-SharingViolation([Exception]$e) {
    for (; $e; $e = $e.InnerException) {
        if ($e -is [IO.IOException] -and ($e.HResult -band 0xFFFF) -in 32, 33, 1224) { return $true }
    }
    return $false
}

# The Electron app and ChatHost (M.ORCH-T3713): the kit's flat Release folder into <install>\Electron\, so it finds the installed
# UiHost in ..\UiHost (the kit's installFolder), and ChatHost's one exe (its dist folder also holds the bundle) into <install>\ChatHost\.
# One identical to the installed copy is left as it is. A running app (not ChatHost, which Electron starts) is stopped before its files
# are replaced and started again afterwards: renaming aside (Copy-Published) can't move a file that is mapped into a running process, so
# an open Electron or MAUI app failed to install with 'in use' / 'user-mapped section open' (M.ORCH-T4666). A copy that still finds a
# file in use is retried -CopyRetries times, stopping the app again before each (M.ORCH-T5208).
function Install-Packaged([string]$Name, [string]$From, [string]$To, [string]$Exe, [switch]$ExeOnly) {
    if (-not (Test-Path -LiteralPath (Join-Path $From $Exe))) {
        Write-Host "$Name isn't packaged ($From has no $Exe); the installed one is left as it is." -ForegroundColor DarkGray
        return
    }
    $stage = "$To.staging"
    $script:packagedDeployed = $false
    try {
        if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
        if ($ExeOnly) {
            New-Item -ItemType Directory -Force $stage | Out-Null
            Copy-Item -LiteralPath (Join-Path $From $Exe) -Destination $stage -ErrorAction Stop
            $From = $stage
        }
        Remove-AsideFiles $To
        $installed = Join-Path $To $Exe
        if ((Test-Path -LiteralPath $installed) -and (Get-TreeHash $From) -eq (Get-TreeHash $To)) {
            Write-Host "$Name is unchanged." -ForegroundColor DarkGray
        } else {
            $scope = Get-PackagedProcessScope $Exe $To
            $names = $scope.Names
            $dirs = $scope.Dirs
            $wasRunning = -not $ExeOnly -and @(Get-PackagedProcesses $names $dirs).Count -gt 0
            if ($wasRunning) { [void](Stop-PackagedProcesses $Name $names $dirs) }
            try {
                for ($attempt = 1; ; $attempt++) {
                    try { Copy-Published $From $To; break }
                    catch {
                        if (-not (Test-SharingViolation $_.Exception) -or $attempt -gt $CopyRetries) { throw }
                        Write-Host "A file in $To is still in use ($($_.Exception.Message)); retrying ($attempt of $CopyRetries)..." -ForegroundColor Yellow
                        if (-not $ExeOnly) { [void](Stop-PackagedProcesses $Name $names $dirs) }
                        Start-Sleep -Seconds $attempt
                    }
                }
                $script:packagedDeployed = $true
            }
            finally { if ($wasRunning -and (Test-Path -LiteralPath $installed)) { Start-Outliving $installed $To } }
            # ChatHost's exe is a copy of node.exe and carries its version, not vN.
            $version = if ($ExeOnly) { '' } else { " (v$((Get-Item -LiteralPath $installed).VersionInfo.FileMajorPart))" }
            Write-Host "Deployed $installed$version" -ForegroundColor Green
        }
    } catch { Write-Host "Installing $Name FAILED: $($_.Exception.Message)" -ForegroundColor Red; $script:failed = $true }
    Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
}

# A redeploy never kills a busy ChatHost (M.ORCH-T3714). Its exe was renamed aside, so the ChatHost running from <install>\ChatHost
# serves the old build until it exits: it is asked chathost.drain (session.hello with the token from chathost.token beside
# chathost.json), which answers drained and stops once no turn is running and no message is held, or answers what is still busy
# after -ChatHostDrainMinutes. Drained, the new exe is started hidden and restores the open chats, each resuming its Claude
# session by id. Still busy, or not answering (as a ChatHost from before chathost.drain), it is left running and says so; the new
# build starts when it next exits, since UiHost starts a missing ChatHost. -ForceChatHost stops it then with host.shutdown,
# forced after 10 seconds. Only that folder's ChatHost is touched. The token is never logged.
function Restart-ChatHost {
    $running = @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.Name -like 'MindAttic.Orchestrator.ChatHost*' } |
        Where-Object { $_.Path -and [IO.Path]::GetFullPath($_.Path).StartsWith($chatHostOut + $sep, [System.StringComparison]::OrdinalIgnoreCase) })
    if (-not $running.Count) { return }
    $discoveryDir = Get-DiscoveryDir
    $timeoutMs = [int64]$ChatHostDrainMinutes * 60000
    Write-Host "Waiting up to $ChatHostDrainMinutes min for ChatHost $(($running | ForEach-Object { $_.Id }) -join ', ') to finish its turns..." -ForegroundColor Cyan
    $drained = $false
    $shutDown = $false
    $busy = $null
    $ws = $null
    try {
        $info = Get-Content -LiteralPath (Join-Path $discoveryDir 'chathost.json') -Raw -ErrorAction Stop | ConvertFrom-Json
        if (-not ($running | Where-Object { $_.Id -eq $info.pid })) { throw "chathost.json names pid $($info.pid), not one of them" }
        $token = [System.IO.File]::ReadAllText((Join-Path $discoveryDir 'chathost.token'))
        $cts = New-Object System.Threading.CancellationTokenSource ([TimeSpan]::FromMilliseconds($timeoutMs + 30000))
        $ws = New-Object System.Net.WebSockets.ClientWebSocket
        $ws.ConnectAsync([Uri]"ws://127.0.0.1:$($info.port)$($info.path)", $cts.Token).GetAwaiter().GetResult()
        $send = {
            param($frame)
            $bytes = [System.Text.Encoding]::UTF8.GetBytes(($frame | ConvertTo-Json -Compress -Depth 4))
            $ws.SendAsync((New-Object 'System.ArraySegment[byte]' -ArgumentList @(, $bytes)), 'Text', $true, $cts.Token).GetAwaiter().GetResult()
        }
        # The answer to request $id; any notification before it is skipped.
        $answer = {
            param($id)
            while ($true) {
                $buffer = New-Object byte[] 65536
                $text = New-Object System.Text.StringBuilder
                do {
                    $r = $ws.ReceiveAsync((New-Object 'System.ArraySegment[byte]' -ArgumentList @(, $buffer)), $cts.Token).GetAwaiter().GetResult()
                    [void]$text.Append([System.Text.Encoding]::UTF8.GetString($buffer, 0, $r.Count))
                } until ($r.EndOfMessage -or $r.MessageType -eq 'Close')
                if ($r.MessageType -eq 'Close') { throw "it closed the connection ($([int]$ws.CloseStatus) '$($ws.CloseStatusDescription)')" }  # M.ORCH-T4816: the code says why
                $frame = $text.ToString() | ConvertFrom-Json
                if ($frame.id -eq $id) {
                    if ($frame.error) { throw $frame.error.message }
                    return $frame.result
                }
            }
        }
        $capabilities = @(if ($ForceChatHost) { 'shutdown' })  # M.ORCH-T4816: @() around the if, since an if yielding @() is $null in PowerShell 5.1 and the kit closes a hello whose capabilities isn't an array (4400)
        & $send ([ordered]@{ jsonrpc = '2.0'; id = 1; method = 'session.hello'; params = [ordered]@{
                    token = $token; protocolVersion = 1; client = 'run.ps1'; clientVersion = '1.0.0'; capabilities = $capabilities } })
        [void](& $answer 1)
        & $send ([ordered]@{ jsonrpc = '2.0'; id = 2; method = 'chathost.drain'; params = @{ timeoutMs = $timeoutMs } })
        $result = & $answer 2
        if ($result.drained) { $drained = $true }
        else { $busy = "$($result.turnsRunning) turn(s) still running, $($result.heldMessages) message(s) held" }
    } catch { $busy = "chathost.drain failed: $($_.Exception.Message)" }
    if (-not $drained -and $ForceChatHost) {
        Write-Host "ChatHost did not drain ($busy); -ForceChatHost stops it." -ForegroundColor Yellow
        try {
            & $send ([ordered]@{ jsonrpc = '2.0'; id = 3; method = 'host.shutdown'; params = @{ reason = 'redeploy (forced)' } })
            [void](& $answer 3)
        } catch { Write-Host "ChatHost's host.shutdown failed ($($_.Exception.Message)); it is stopped instead." -ForegroundColor Yellow }
        $shutDown = $true
    }
    if ($ws) { $ws.Dispose() }
    if (-not $drained -and -not $shutDown) {
        Write-Host "ChatHost was NOT replaced: $busy. It keeps running on the old build, and the new one starts when it exits; run with -ForceChatHost to stop it anyway." -ForegroundColor Yellow
        return
    }
    foreach ($p in $running) {
        if (-not $p.WaitForExit(10000)) {
            Write-Host "ChatHost $($p.Id) still running after 10 s; stopping it." -ForegroundColor Yellow
            try { Stop-Process -Id $p.Id -Force -ErrorAction Stop; [void]$p.WaitForExit(3000) } catch { }
        }
    }
    Write-Host "The old ChatHost has exited$(if ($drained) { ' with no turn running' })." -ForegroundColor DarkGray
    if (Test-SessionZero) { Write-Host 'Session 0: ChatHost is left for UiHost to start.' -ForegroundColor DarkGray; return }
    $chatHostPath = Join-Path $chatHostOut $chatHostExe
    $said = $null
    if (Test-Path $cliExe) {
        try { $said = (& $cliExe spawn --no-window -- $chatHostPath 2> $null) -join "`n"; if ($LASTEXITCODE -ne 0) { $said = $null } } catch { $said = $null }
    }
    if ($null -eq $said) {
        try { $said = "(pid $((Start-Process -FilePath $chatHostPath -WorkingDirectory $chatHostOut -WindowStyle Hidden -PassThru -ErrorAction Stop).Id))" }
        catch { Write-Host "Starting ChatHost FAILED: $($_.Exception.Message); UiHost starts it again." -ForegroundColor Red; return }
    }
    Write-Host "Started $chatHostPath $(if ($said -match '\(pid \d+\)') { $Matches[0] }); it restores the open chats, each resuming its session." -ForegroundColor Green
}

# ── -DashboardOnly: SideBar's dashboard beside the running Orchestrator (M.ORCH-T4950) ──
# Only the Electron app is checked, packaged and installed into <Release folder>\MindAttic.SideBar\Electron. It reuses the
# Orchestrator's running UiHost and ChatHost from the discovery files they share, or starts the ones installed in <install>, so
# none is installed here. Nothing else is stopped, retired, migrated, registered or started; its one shortcut is in the Start menu.
function Install-DashboardOnly {
    if (-not $onWindows) { Write-Host '-DashboardOnly is for Windows, where the Orchestrator runs.' -ForegroundColor Red; return $false }
    if (-not (Test-Path -LiteralPath $uiHostExe)) {
        Write-Host 'The Orchestrator''s UiHost isn''t installed, so there is nothing for the dashboard to run beside.' -ForegroundColor Red; return $false
    }
    Initialize-BuildTree
    & (Join-Path $PSScriptRoot 'tools\check-electron.ps1') -Repo $script:repo -Workspace (Split-Path -Parent $mainCheckout) -Package
    if ($LASTEXITCODE -ne 0) { Write-Host 'The Electron stack check failed.' -ForegroundColor Red; return $false }
    Install-Packaged 'SideBar Electron' (Join-Path $script:repo 'artifacts\Release\MindAttic.SideBar.Electron') $electronOut $electronExe
    if ($script:failed) { return $false }
    $exe = Join-Path $electronOut $electronExe
    $lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'MindAttic\MindAttic SideBar (side by side).lnk'
    try {
        New-Item -ItemType Directory -Force (Split-Path -Parent $lnk) | Out-Null
        $link = (New-Object -ComObject WScript.Shell).CreateShortcut($lnk)
        $link.TargetPath = $exe
        $link.WorkingDirectory = $electronOut
        $link.IconLocation = "$exe,0"
        $link.Description = "MindAttic SideBar v$((Get-Item -LiteralPath $exe).VersionInfo.FileMajorPart), beside the Orchestrator"
        $link.Save()
        Write-Host "Shortcut: $lnk" -ForegroundColor Green
    } catch { Write-Host "Couldn't write the shortcut $lnk : $($_.Exception.Message)" -ForegroundColor Yellow }
    return $true
}

if ($DashboardOnly) { if (Install-DashboardOnly) { exit 0 } else { exit 1 } }

# ── Moving off the old install, C:\Apps\MindAttic.Orchestrator (M.ORCH-T2669) ─
# Stops the dashboard, daemon and gateway that run from the old folder, so the daemon (single-instance) and the gateway start
# again from the new install. Never a CliHost or TermViewer: running CLIs and open viewers keep their old folder. Returns
# whether a dashboard was stopped, so it can be started again from the new install.
function Stop-OldInstall {
    if (-not (Test-Path -LiteralPath $oldAppDir) -or (Test-SamePath $oldAppDir $appDir)) { return $false }
    # The old folder's dashboard runs as MindAttic.Orchestrator.Wpf, MindAttic.Orchestrator.Desktop or, started from an older
    # shortcut, MindAttic.Orchestrator.
    $dashboard = @(Get-Process -Name 'MindAttic.Orchestrator.Wpf', 'MindAttic.Orchestrator.Desktop', 'MindAttic.Orchestrator' -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and $_.Path.StartsWith("$oldAppDir\", [StringComparison]::OrdinalIgnoreCase) }).Count -gt 0
    foreach ($name in 'MindAttic.Orchestrator.Wpf', 'MindAttic.Orchestrator.Desktop', 'MindAttic.Orchestrator', 'MindAttic.Orchestrator.Daemon', 'MindAttic.Orchestrator.Gateway') {
        Stop-From $name "$oldAppDir\"
    }
    Write-Host "Stopped the dashboard, daemon and gateway running from the old $oldAppDir (CliHosts there keep running)." -ForegroundColor Cyan
    return $dashboard
}

function Test-SamePath([string]$a, [string]$b) {
    [string]::Equals([IO.Path]::GetFullPath($a).TrimEnd('\'), [IO.Path]::GetFullPath($b).TrimEnd('\'), [StringComparison]::OrdinalIgnoreCase)
}

# Points what still runs from the old folder at the new install: the user PATH's Cli entry, every scheduled task and the
# Start menu and desktop shortcuts. The old folder itself is left for the owner to delete once the new install is verified.
function Move-OldInstallPointers {
    if (-not (Test-Path -LiteralPath $oldAppDir) -or (Test-SamePath $oldAppDir $appDir)) { return }
    $repoint = { param([string]$p) if ($p -and $p.StartsWith("$oldAppDir\", [StringComparison]::OrdinalIgnoreCase)) { $appDir + $p.Substring($oldAppDir.Length) } elseif ($p -and (Test-SamePath $p $oldAppDir)) { $appDir } else { $p } }
    $newCli = Join-Path $appDir 'Cli'
    $parts = @(([Environment]::GetEnvironmentVariable('Path', 'User') -split ';') | Where-Object { $_ })
    $moved = @($parts | ForEach-Object { & $repoint $_.TrimEnd('\') })
    if (-not ($moved | Where-Object { Test-SamePath $_ $newCli })) { $moved += $newCli }
    $moved = @($moved | Select-Object -Unique)
    if (($moved -join ';') -ne ($parts -join ';')) {
        [Environment]::SetEnvironmentVariable('Path', ($moved -join ';'), 'User')
        Write-Host "User PATH: the orchestrator CLI is now $newCli" -ForegroundColor Green
    }
    foreach ($task in @(Get-ScheduledTask -ErrorAction SilentlyContinue)) {
        $actions = @($task.Actions)
        if (-not ($actions | Where-Object { "$($_.Execute)".Trim('"').StartsWith("$oldAppDir\", [StringComparison]::OrdinalIgnoreCase) })) { continue }
        $new = foreach ($a in $actions) {
            $exe = "$($a.Execute)".Trim('"')
            $spec = @{ Execute = (& $repoint $exe) }
            if ($a.Arguments) { $spec.Argument = $a.Arguments }
            if ($a.WorkingDirectory) { $spec.WorkingDirectory = (& $repoint $a.WorkingDirectory) }
            New-ScheduledTaskAction @spec
        }
        try {
            Set-ScheduledTask -TaskPath $task.TaskPath -TaskName $task.TaskName -Action $new -ErrorAction Stop | Out-Null
            Write-Host "Scheduled task $($task.TaskPath)$($task.TaskName) now runs $($new[0].Execute)" -ForegroundColor Green
        } catch { Write-Host "Couldn't repoint the scheduled task $($task.TaskPath)$($task.TaskName): $($_.Exception.Message)" -ForegroundColor Yellow }
    }
    try {
        $shell = New-Object -ComObject WScript.Shell
        foreach ($lnk in @(Get-ChildItem -LiteralPath ([Environment]::GetFolderPath('Programs')), ([Environment]::GetFolderPath('DesktopDirectory')),
                ([Environment]::GetFolderPath('Startup')) -Filter *.lnk -Recurse -ErrorAction SilentlyContinue)) {
            $link = $shell.CreateShortcut($lnk.FullName)
            $target = & $repoint $link.TargetPath
            if ($target -eq $link.TargetPath) { continue }
            $link.TargetPath = $target
            $link.WorkingDirectory = & $repoint $link.WorkingDirectory
            $icon = $link.IconLocation -split ',', 2
            if ($icon.Count -eq 2) { $link.IconLocation = (& $repoint $icon[0]) + ',' + $icon[1] }
            $link.Save()
            Write-Host "Shortcut $($lnk.FullName) now opens $target" -ForegroundColor Green
        }
    } catch { Write-Host "Couldn't repoint the shortcuts: $($_.Exception.Message)" -ForegroundColor Yellow }
    Write-Host "The old $oldAppDir is left as it is (CliHosts started from it keep running); delete it once the new install is verified." -ForegroundColor DarkYellow
}

# One desktop shortcut 'MindAttic.SideBar v{N}' opening SideBar's installed dashboard (M.ORCH-T2744), N the installed exe's version,
# the same vN version.ps1 prints and the window title shows. Every older 'MindAttic.SideBar v*' shortcut, on this user's
# desktop or the Public one, goes first, so the desktop tells at a glance which version is installed; never the Orchestrator's own
# 'MindAttic.Orchestrator v*', which nothing here retires (M.ORCH-T4972).
# The Electron app and the WPF shell get theirs the same way (M.ORCH-T4564): -Label ' (Electron)' makes
# 'MindAttic.SideBar (Electron) v{N}', replacing only older shortcuts with that label, plus a Start menu shortcut
# 'MindAttic SideBar (Electron)' in Programs\MindAttic beside the dashboard's (Installer.ShortcutPaths).
function Write-VersionShortcut([string]$exe, [string]$Label = '') {
    if (-not $onWindows) { return }
    if (-not $exe -or -not (Test-Path -LiteralPath $exe)) { return }
    $n = (Get-Item -LiteralPath $exe).VersionInfo.FileMajorPart
    if ($n -le 0) { return }
    $desktop = [Environment]::GetFolderPath('DesktopDirectory')
    foreach ($dir in @($desktop, [Environment]::GetFolderPath('CommonDesktopDirectory')) | Where-Object { $_ -and (Test-Path -LiteralPath $_) }) {
        foreach ($old in @(Get-ChildItem -LiteralPath $dir -Filter "MindAttic.SideBar$Label v*.lnk" -File -ErrorAction SilentlyContinue)) {
            try { Remove-Item -LiteralPath $old.FullName -Force -ErrorAction Stop }
            catch { Write-Host "Couldn't remove $($old.FullName): $($_.Exception.Message)" -ForegroundColor Yellow }
        }
    }
    $paths = @(Join-Path $desktop "MindAttic.SideBar$Label v$n.lnk")
    if ($Label) { $paths += Join-Path ([Environment]::GetFolderPath('Programs')) "MindAttic\MindAttic SideBar$Label.lnk" }
    foreach ($path in $paths) {
        try {
            New-Item -ItemType Directory -Force (Split-Path -Parent $path) | Out-Null
            $link = (New-Object -ComObject WScript.Shell).CreateShortcut($path)
            $link.TargetPath = $exe
            $link.WorkingDirectory = Split-Path -Parent $exe
            $link.IconLocation = "$exe,0"
            $link.Description = "MindAttic.SideBar$Label v$n"
            $link.Save()
            Write-Host "Shortcut: $path" -ForegroundColor Green
        } catch { Write-Host "Couldn't write the shortcut $path : $($_.Exception.Message)" -ForegroundColor Yellow }
    }
}

# ── macOS and Linux: the menu entry and the start at login (M.ORCH-T3987) ────
# macOS: the Electron .app stays in <install>/Electron under /Applications or ~/Applications, where Launchpad and Spotlight find
# it; a LaunchAgent with RunAtLoad opens it at login. launchd reads ~/Library/LaunchAgents at login, so a deploy doesn't load
# it and opens nothing. Linux: a .desktop entry in ~/.local/share/applications (orchestrator:// as its MimeType) and one in
# ~/.config/autostart.
$launchAgentLabel = 'com.mindattic.orchestrator.electron'
$launchAgentPlist = Join-Path $HOME "Library/LaunchAgents/$launchAgentLabel.plist"
$desktopEntry     = Join-Path $localData 'applications/mindattic-orchestrator.desktop'
$autostartEntry   = Join-Path $(if ($env:XDG_CONFIG_HOME) { $env:XDG_CONFIG_HOME } else { Join-Path $HOME '.config' }) 'autostart/mindattic-orchestrator.desktop'

# What starts the installed Electron app: `open -a` on its .app bundle on macOS, else its exe; empty when it isn't installed.
function Get-ElectronLaunch {
    if ($osName -eq 'osx') {
        $bundle = Get-ChildItem -LiteralPath $electronOut -Directory -Filter '*.app' -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($bundle) { return @('/usr/bin/open', '-a', $bundle.FullName) }
    }
    $exe = Join-Path $electronOut $electronExe
    if (Test-Path -LiteralPath $exe) { return @($exe) }
    return @()
}

function Write-UnixFile([string]$Path, [string[]]$Lines) {
    New-Item -ItemType Directory -Force (Split-Path -Parent $Path) | Out-Null
    [IO.File]::WriteAllText($Path, (($Lines -join "`n") + "`n"))
}

function Install-UnixDesktop {
    $launch = @(Get-ElectronLaunch)
    if (-not $launch.Count) { Write-Host "The Electron app isn't in $electronOut; no menu entry or login start." -ForegroundColor DarkGray; return }
    try {
        if ($osName -eq 'osx') {
            Write-UnixFile $launchAgentPlist (@(
                '<?xml version="1.0" encoding="UTF-8"?>'
                '<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">'
                '<plist version="1.0">'
                '<dict>'
                '  <key>Label</key>'
                "  <string>$launchAgentLabel</string>"
                '  <key>ProgramArguments</key>'
                '  <array>') + @($launch | ForEach-Object { "    <string>$([Security.SecurityElement]::Escape($_))</string>" }) + @(
                '  </array>'
                '  <key>RunAtLoad</key>'
                '  <true/>'
                '</dict>'
                '</plist>'))
            Write-Host "Login start: $launchAgentPlist opens $($launch[-1]) at login." -ForegroundColor Green
            return
        }
        $exec = '"' + ($launch[0] -replace '([\\"`$])', '\$1') + '"'
        $icon = Join-Path $appDir 'electron.png'
        $repoIcon = Join-Path $script:repo 'assets/icons/electron.png'
        if (Test-Path -LiteralPath $repoIcon) { Copy-Item -LiteralPath $repoIcon -Destination $icon -Force }
        $common = @('[Desktop Entry]', 'Type=Application', 'Name=MindAttic Orchestrator', 'Comment=The MindAttic Orchestrator dashboard', 'Terminal=false', 'Categories=Development;')
        if (Test-Path -LiteralPath $icon) { $common += "Icon=$icon" }
        Write-UnixFile $desktopEntry ($common + @("Exec=$exec %u", 'MimeType=x-scheme-handler/orchestrator;'))
        Write-UnixFile $autostartEntry ($common + @("Exec=$exec", 'X-GNOME-Autostart-enabled=true'))
        $applications = Split-Path -Parent $desktopEntry
        if (Get-Command update-desktop-database -ErrorAction SilentlyContinue) { & update-desktop-database $applications 2>$null }
        if (Get-Command xdg-mime -ErrorAction SilentlyContinue) { & xdg-mime default (Split-Path -Leaf $desktopEntry) x-scheme-handler/orchestrator 2>$null }
        Write-Host "Menu entry: $desktopEntry (opens orchestrator:// links); login start: $autostartEntry" -ForegroundColor Green
    } catch { Write-Host "Couldn't write the menu entry or login start: $($_.Exception.Message)" -ForegroundColor Yellow }
}

# -Uninstall (macOS and Linux): stops what runs from the install, then removes it, its login start and its menu entry.
function Remove-UnixInstall {
    if ($onWindows) { Write-Host '-Uninstall is for macOS and Linux; nothing was removed.' -ForegroundColor DarkGray; return }
    # The Daemon's and any other host's own login start, as MacLaunchd and LinuxSystemd name them (M.ORCH-T4760):
    # ~/Library/LaunchAgents/com.mindattic.orchestrator.*.plist, or mindattic.orchestrator.*.service/.timer in the systemd user folder.
    $hostStarts = @(if ($osName -eq 'osx') {
            Get-ChildItem -LiteralPath (Join-Path $HOME 'Library/LaunchAgents') -Filter 'com.mindattic.orchestrator.*.plist' -File -ErrorAction SilentlyContinue |
                Where-Object { $_.FullName -ne $launchAgentPlist } | ForEach-Object { $_.FullName }
        } else {
            $unitDir = Join-Path $(if ($env:XDG_CONFIG_HOME) { $env:XDG_CONFIG_HOME } else { Join-Path $HOME '.config' }) 'systemd/user'
            Get-ChildItem -LiteralPath $unitDir -File -ErrorAction SilentlyContinue |
                Where-Object { $_.Name -like 'mindattic.orchestrator.*.service' -or $_.Name -like 'mindattic.orchestrator.*.timer' } | ForEach-Object { $_.FullName }
        })
    $paths = @($appDir, $sidebarDir) + $(if ($osName -eq 'osx') { @($launchAgentPlist) } else { @($desktopEntry, $autostartEntry) }) + $hostStarts
    if ($DryRun) { foreach ($p in $paths) { Write-Host "  would remove $p" -ForegroundColor Yellow }; return }
    if ($osName -eq 'osx' -and (Test-Path -LiteralPath $launchAgentPlist)) { & launchctl bootout "gui/$(& id -u)/$launchAgentLabel" 2>$null }
    foreach ($s in $hostStarts) {
        $name = Split-Path -Leaf $s
        if ($osName -eq 'osx') { & launchctl bootout "gui/$(& id -u)/$([IO.Path]::GetFileNameWithoutExtension($name))" 2>$null }
        elseif (Get-Command systemctl -ErrorAction SilentlyContinue) { & systemctl --user disable --now $name 2>$null }
    }
    $inside = @($appDir, $sidebarDir | ForEach-Object { $_.TrimEnd($sep) + $sep })
    foreach ($p in @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $path = $_.Path; $path -and @($inside | Where-Object { $path.StartsWith($_, [System.StringComparison]::Ordinal) }).Count })) {
        try { Stop-Process -Id $p.Id -Force -ErrorAction Stop; [void]$p.WaitForExit(3000) } catch { }
    }
    foreach ($p in $paths) {
        if (-not (Test-Path -LiteralPath $p)) { continue }
        try { Remove-Item -LiteralPath $p -Recurse -Force -ErrorAction Stop; Write-Host "Removed $p" -ForegroundColor Green }
        catch { Write-Host "Couldn't remove $p : $($_.Exception.Message)" -ForegroundColor Yellow }
    }
    if ($osName -ne 'osx' -and (Get-Command update-desktop-database -ErrorAction SilentlyContinue)) { & update-desktop-database (Split-Path -Parent $desktopEntry) 2>$null }
    if ($osName -ne 'osx' -and $hostStarts.Count -and (Get-Command systemctl -ErrorAction SilentlyContinue)) { & systemctl --user daemon-reload 2>$null }
}

# ── Previous builds, a silent safety net (M.ORCH-T2757) ─────────────────────
# Before a deploy replaces the dashboard, daemon or CLI, the installed build is copied whole into
# <install>\Previous\<yyyyMMddHHmmss>-v<N>-<commit>\ (the install folder's own files, its .publish.json among them, and Cli\),
# with previous.json naming its version, commit and when it was published and kept. CliHost, Gateway and TermViewer already
# keep each build in its own version folder and aren't copied. A successful deploy then removes all but the newest
# -KeepPreviousBuilds (the Vault setting keepPreviousBuilds). There's no UI for them.
#
# To bring one back by hand: close the dashboard and wait until no CLI is working, then
#   robocopy "<install>\Previous\<kept>\Cli" "<install>\Cli" /MIR
#   & "<install>\Previous\<kept>\MindAttic.Orchestrator.Daemon.exe" --install --force   (MindAttic.Orchestrator.Wpf.exe --install in a build kept before M.ORCH-T4905)
# which installs that daemon as the deploy does, and restarts it from there. Shared
# databases are never rolled back; their schema changes are expand-then-contract, so an older build still runs against them.
function Save-PreviousBuild([string]$Root = $previousRoot, [string]$From = $appDir) {
    $desktop = Join-Path $From 'MindAttic.Orchestrator.Daemon.exe'
    if (-not (Test-Path -LiteralPath $desktop)) { $desktop = Join-Path $From 'MindAttic.Orchestrator.Wpf.exe' }
    $cli = Join-Path $From 'Cli\orchestrator.exe'
    $stamps = @(@($desktop, $cli) | Where-Object { Test-Path -LiteralPath $_ } | ForEach-Object { (Get-Item -LiteralPath $_).LastWriteTimeUtc.Ticks })
    if (-not $stamps.Count) { return }
    $installedStamp = $stamps -join '/'
    $newest = Get-PreviousBuilds $Root | Select-Object -Last 1
    if ($newest) {
        $info = try { Get-Content (Join-Path $newest.FullName 'previous.json') -Raw -EA Stop | ConvertFrom-Json } catch { $null }
        if ($info -and $info.installedStamp -eq $installedStamp) { return }
    }
    $sidecar = try { Get-Content (Join-Path $From '.publish.json') -Raw -EA Stop | ConvertFrom-Json } catch { $null }
    $version = if (Test-Path -LiteralPath $desktop) { (Get-Item -LiteralPath $desktop).VersionInfo.FileMajorPart } else { 0 }
    $commit = if ($sidecar -and $sidecar.commit) { [string]$sidecar.commit } else { '' }
    $label = '{0}-v{1}-{2}' -f [DateTime]::UtcNow.ToString('yyyyMMddHHmmss'), $version, $(if ($commit) { $commit.Substring(0, [Math]::Min(7, $commit.Length)) } else { 'unknown' })
    $partial = Join-Path $Root ".$label.partial"
    $target = Join-Path $Root $label
    try {
        New-Item -ItemType Directory -Force $partial | Out-Null
        foreach ($f in @(Get-ChildItem -LiteralPath $From -File -Force | Where-Object { $_.Name -notmatch '\.old-[0-9a-f]{8}$' })) {
            Copy-Item -LiteralPath $f.FullName -Destination $partial -Force -ErrorAction Stop
        }
        $cliDirInstalled = Join-Path $From 'Cli'
        if (Test-Path -LiteralPath $cliDirInstalled) {
            $base = (Get-Item -LiteralPath $cliDirInstalled).FullName.TrimEnd('\')
            foreach ($f in @(Get-ChildItem -LiteralPath $base -Recurse -File -Force | Where-Object { $_.Name -notmatch '\.old-[0-9a-f]{8}$' })) {
                $to = Join-Path (Join-Path $partial 'Cli') $f.FullName.Substring($base.Length + 1)
                New-Item -ItemType Directory -Force (Split-Path $to) | Out-Null
                Copy-Item -LiteralPath $f.FullName -Destination $to -Force -ErrorAction Stop
            }
        }
        [ordered]@{ version = $version; commit = $commit; dirty = $(if ($sidecar) { [bool]$sidecar.dirty } else { $null })
            publishedAt = $(if ($sidecar) { $sidecar.publishedAt } else { $null }); keptAt = (Get-Date).ToString('s')
            installedStamp = $installedStamp } | ConvertTo-Json | Set-Content (Join-Path $partial 'previous.json') -Encoding UTF8
        # Renamed into place whole, so a kept folder is never half a build.
        Move-Item -LiteralPath $partial -Destination $target -ErrorAction Stop
        Write-Host "Kept the previous build in $target" -ForegroundColor DarkGray
    } catch {
        Write-Host "Couldn't keep the previous build ($($_.Exception.Message)); deploying anyway." -ForegroundColor Yellow
        Remove-Item -LiteralPath $partial -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# The kept builds, oldest first (their names start with the time they were kept).
function Get-PreviousBuilds([string]$Root = $previousRoot) {
    if (-not (Test-Path -LiteralPath $Root)) { return @() }
    @(Get-ChildItem -LiteralPath $Root -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -match '^\d{14}-v\d+-' } | Sort-Object Name)
}

# Removes all but the newest $Keep kept builds, and any copy a failed run left half made.
function Remove-OldPreviousBuilds([int]$Keep = $KeepPreviousBuilds, [string]$Root = $previousRoot) {
    $kept = @(Get-PreviousBuilds $Root)
    $old = @(if ($kept.Count -gt $Keep) { $kept[0..($kept.Count - $Keep - 1)] })
    if (Test-Path -LiteralPath $Root) { $old += @(Get-ChildItem -LiteralPath $Root -Directory -Force -Filter '.*.partial' -ErrorAction SilentlyContinue) }
    foreach ($d in $old) {
        try { Remove-Item -LiteralPath $d.FullName -Recurse -Force -ErrorAction Stop; Write-Host "Removed the kept build $($d.Name)" -ForegroundColor DarkGray }
        catch { Write-Host "Couldn't remove the kept build $($d.FullName): $($_.Exception.Message)" -ForegroundColor Yellow }
    }
}

# ── PreBuild, before each config's build ────────────────────────────────────
# The build tree first. Then: Publish-AppConfig stops whatever runs from the deploy folder before swapping the new build in, so a
# dashboard run from there (Run Debug, or a Release copy that didn't hand over) passes the busy gate first, like an install.
# -UiOnly's Release deploy carries the installed daemon exe, so --install's daemon copy changes nothing.
function Invoke-PreBuild([string]$Config, [string]$Out) {
    if ($Staged) { Test-StagedBuild } else { Initialize-BuildTree }
    if (-not $Staged) {
        # Only the daemon starts a CLI (M.ORCH-T5047): nothing else in the tree may start a CliHost or a claude process.
        & (Join-Path $PSScriptRoot 'tools\check-cli-starters.ps1') -Repo $script:repo
        if ($LASTEXITCODE -ne 0) { throw 'Something other than the daemon starts a CLI (tools\check-cli-starters.ps1).' }
        # No SQLite in the engine (M.ORCH-T5107): only db back/migrate/status, the retire moves and the no-SQL-Server fallback open a file.
        & (Join-Path $PSScriptRoot 'tools\check-no-sqlite.ps1') -Repo $script:repo
        if ($LASTEXITCODE -ne 0) { throw 'Engine source opens a SQLite file outside the allow-list (tools\check-no-sqlite.ps1).' }
        # The Electron app and ChatHost: npm ci --offline, typecheck, lint and package with the kit's scripts (M.ORCH-T3712)
        if ($Config -eq 'Release' -and -not $UiOnly) {
            & (Join-Path $PSScriptRoot 'tools\check-electron.ps1') -Repo $script:repo -Workspace (Split-Path -Parent $mainCheckout) -Package
            if ($LASTEXITCODE -ne 0) { throw 'The Electron stack check failed.' }
        }
    }
    $target = $Out -replace '\.staging$', ''
    $running = @(Get-Process -ErrorAction SilentlyContinue |
        Where-Object { try { $_.Path -and $_.Path.StartsWith($target + $sep, [StringComparison]::OrdinalIgnoreCase) } catch { $false } })
    if ($running.Count -and -not (Test-ClisIdle)) { Exit-Refused }
    $installedDaemon = Join-Path $appDir 'MindAttic.Orchestrator.Daemon.exe'
    if ($UiOnly -and $Config -eq 'Release' -and (Test-Path $installedDaemon)) { Copy-Item -LiteralPath $installedDaemon -Destination $Out -Force }
}

# The sidecar's repo is the app's name, not the build tree's folder (the deploy worktree's is 'deploy'), and its version is the vN of
# the commit built, counted in that tree by its own version.ps1: mesh_builds reports it rather than whatever exe the install folder
# holds, so a handshake names the release's version (M.ORCH-T3035).
function Set-SidecarIdentity([string]$Path, [string]$Tree) {
    $sidecar = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    $sidecar.repo = 'MindAttic.Orchestrator'
    $version = try { "$(& (Join-Path $Tree 'version.ps1'))".Trim() } catch { '' }
    $sidecar | Add-Member -NotePropertyName version -NotePropertyValue $(if ($version -match '^v\d+$') { $version } else { $null }) -Force
    $sidecar | ConvertTo-Json | Set-Content -LiteralPath $Path -Encoding UTF8
}

# ── PostBuild: the Release build is the drag-and-drop exe; install it ───────
function Invoke-PostBuild([string]$Config, [string]$Out) {
    # The sidecar names the commit actually built (the deploy worktree's), not the checkout's. $script:repo, since a bare $repo
    # resolves to deploy-lib's Invoke-AppRunStep -Repo (the main checkout, dirty with agents' edits) up the call stack (M.ORCH-T2920).
    Write-PublishSidecar -Repo $script:repo -Target $Out -Mode $(if ($Config -eq 'Release') { 'release' } else { 'dev' }) -Config $Config -Kind 'dotnet'
    Set-SidecarIdentity (Join-Path $Out '.publish.json') $script:repo
    # A staged build's own sidecar names the commit and version it was built from, on the node that built it.
    if ($Staged -and (Test-Path -LiteralPath (Join-Path $Staged '.publish.json'))) { Copy-Item -LiteralPath (Join-Path $Staged '.publish.json') -Destination $Out -Force }
    if ($Config -ne 'Release') { return }
    # The daemon is the artifact that installs (M.ORCH-T4905): --install on it does what the paused WPF dashboard's did.
    $artifact = Join-Path $Out 'MindAttic.Orchestrator.Daemon.exe'
    $daemonArtifact = $artifact

    # ── The CLI ─────────────────────────────────────────────────────────────
    # Published to a staging folder here and swapped in only after the busy gate below (M.ORCH-T1007): a refused deploy installs
    # nothing, so no new CLI runs against the old daemon and dashboard. The swap goes file by file: a running CLI call (hooks,
    # /allocate, review) holds its DLLs and must neither fail the deploy nor leave Cli\ half-installed (M.ORCH-T765).
    $script:cliStaged = $false
    if ($UiOnly) { Write-Host '-UiOnly: the CLI and the daemon exe are left as installed.' -ForegroundColor DarkGray }
    elseif ($Staged) {
        if (Test-Path -LiteralPath (Join-Path $Staged 'Cli\orchestrator.exe')) {
            if (Test-Path $cliStage) { Remove-Item -Recurse -Force $cliStage }
            Write-Host "Staging the delivered CLI -> $cliStage" -ForegroundColor Cyan
            Copy-Item -LiteralPath (Join-Path $Staged 'Cli') -Destination $cliStage -Recurse
            $script:cliStaged = $true
        } else { Write-Host '-Staged: the build carries no CLI; the installed one is left as it is.' -ForegroundColor DarkGray }
    }
    elseif (Test-Stale $cliExe @($cliDir, $coreDir, $termDir)) {
        if (Test-Path $cliStage) { Remove-Item -Recurse -Force $cliStage }
        Write-Host "Publishing the CLI -> $cliStage" -ForegroundColor Cyan
        # Sibling repos (MindAttic.Helpers) resolve against the workspace, not this deploy worktree (M.ORCH-T1313).
        $workspace = Split-Path -Parent $mainCheckout
        dotnet publish (Join-Path $cliDir 'MindAttic.SideBar.Cli.csproj') --configuration Release --framework $(if ($onWindows) { 'net10.0-windows' } else { 'net10.0' }) --output $cliStage "-p:MindAtticRoot=$workspace" | Out-Host
        if ($LASTEXITCODE -eq 0 -and (Test-Path (Join-Path $cliStage "orchestrator$exeSuffix"))) { $script:cliStaged = $true }
        else {
            Remove-Item -Recurse -Force $cliStage -ErrorAction SilentlyContinue
            Write-Host 'Publishing the CLI FAILED.' -ForegroundColor Red; $script:failed = $true
        }
    }

    # ── UiHost (M.ORCH-T3712) ───────────────────────────────────────────────
    # Self-contained (a web project: a folder, not one file), staged like the CLI and swapped in after the busy gate.
    $script:uiHostStaged = $false
    if (Test-Path $uiHostStage) { Remove-Item -Recurse -Force $uiHostStage }
    if ($UiOnly) { Write-Host '-UiOnly: UiHost is left as installed.' -ForegroundColor DarkGray }
    elseif ($Staged) {
        if (Test-Path -LiteralPath (Join-Path $Staged 'UiHost\MindAttic.Orchestrator.UiHost.exe')) {
            Write-Host "Staging the delivered UiHost -> $uiHostStage" -ForegroundColor Cyan
            Copy-Item -LiteralPath (Join-Path $Staged 'UiHost') -Destination $uiHostStage -Recurse
            $script:uiHostStaged = $true
        }
    }
    elseif (Test-Stale $uiHostExe @($uiHostDir, $coreDir, $termDir)) {
        Write-Host "Publishing UiHost (self-contained) -> $uiHostStage" -ForegroundColor Cyan
        dotnet publish (Join-Path $uiHostDir 'MindAttic.SideBar.UiHost.csproj') --configuration Release --runtime $rid --self-contained true `
            --output $uiHostStage "-p:MindAtticRoot=$(Split-Path -Parent $mainCheckout)" | Out-Host
        if ($LASTEXITCODE -eq 0 -and (Test-Path (Join-Path $uiHostStage "MindAttic.Orchestrator.UiHost$exeSuffix"))) { $script:uiHostStaged = $true }
        else {
            Remove-Item -Recurse -Force $uiHostStage -ErrorAction SilentlyContinue
            Write-Host 'Publishing UiHost FAILED.' -ForegroundColor Red; $script:failed = $true
        }
    }

    # ── The busy gate, before anything is installed (M.ORCH-T873, M.ORCH-T1007) ─
    # Installing restarts the dashboard: while another CLI is still working nothing at all is installed (not the CLI, the CliHost,
    # the Gateway or the TermViewer either), so a refused deploy leaves the old build whole. The staged CLI answers when there is one.
    $installed = Find-Installed
    # -Commit names the exact build this node must run (mesh deploy, M.ORCH-T2909): an install that is newer on disk doesn't keep it out.
    $step = Get-InstallStep $artifact $installed $true ([bool]$Force -or [bool]$Commit -or [bool]$Staged)
    # A daemon-only change (Program.cs, say) still installs: the dashboard exe is copied over unchanged and the daemon exe takes the new
    # build (M.ORCH-T1944). As is an install that has no daemon exe yet, or one that isn't this build.
    if ($step -eq 'current' -and -not $UiOnly -and (Test-Path $daemonArtifact)) {
        $installedDaemon = Join-Path (Split-Path $installed) 'MindAttic.Orchestrator.Daemon.exe'
        if (-not (Test-Path $installedDaemon) -or
            (Get-FileHash $daemonArtifact).Hash -ne (Get-FileHash $installedDaemon).Hash) { $step = 'install' }
    }
    if ($step -eq 'install') {
        $busyExe = if ($script:cliStaged) { Join-Path $cliStage "orchestrator$exeSuffix" } else { $cliExe }
        if (-not (Test-ClisIdle $busyExe)) {
            Remove-Item -Recurse -Force $cliStage, $uiHostStage -ErrorAction SilentlyContinue
            Exit-Refused
        }
    }
    $replacing = $step -eq 'install' -or $script:cliStaged
    if ($replacing) { Save-PreviousBuild }
    Install-StagedCli
    Install-StagedUiHost
    if (-not $UiOnly) {
        # check-electron.ps1 -Package's output in the build tree (M.ORCH-T3712), or a staged build's Electron\ and ChatHost\. SideBar's
        # Electron app goes in <Release folder>\MindAttic.SideBar\Electron (M.ORCH-T4950), ChatHost in the Orchestrator's install.
        $electronBuilt = if ($Staged) { Join-Path $Staged 'Electron' } else { Join-Path $script:repo 'artifacts\Release\MindAttic.SideBar.Electron' }
        $chatHostBuilt = if ($Staged) { Join-Path $Staged 'ChatHost' } else { Join-Path $script:repo 'src\MindAttic.SideBar.ChatHost\dist' }
        Install-Packaged 'SideBar Electron' $electronBuilt $electronOut $electronExe
        Install-Packaged 'ChatHost' $chatHostBuilt $chatHostOut $chatHostExe -ExeOnly
        if ($script:packagedDeployed) { Restart-ChatHost }
        if (-not $onWindows) { Install-UnixDesktop }
    }

    if ($UiOnly) { Write-Host '-UiOnly: CliHost and Gateway are left as installed.' -ForegroundColor DarkGray }
    else {
        # Each part's list holds every project it references, directly or through another (M.ORCH-T4834): the Gateway takes Core,
        # and Core and Term take Platform, so a change there that only those dirs held never republished it.
        Publish-SideBySide 'TermHost' $cliHostDir 'MindAttic.Orchestrator.TermHost.exe' @($cliHostDir, $termDir, $platformDir) 'MindAttic.SideBar.CliHost.csproj' # legacy runtime name, kept so live CLIs and v163 peers keep working
        Publish-SideBySide 'Gateway' $gatewayDir 'MindAttic.Orchestrator.Gateway.exe' @($gatewayDir, $termDir, $coreDir, $platformDir)
    }

    # ── Install, as a double-click would ────────────────────────────────────
    if ($step -eq 'newer') {
        Write-Host ("The installed {0} ({1:yyyy-MM-dd HH:mm}) is newer than this build ({2:yyyy-MM-dd HH:mm}), so it's left as it is; -Force installs this build over it." -f
            $installed, (Get-Item $installed).LastWriteTime, (Get-Item $artifact).LastWriteTime) -ForegroundColor DarkGray
    } elseif ($step -eq 'install') {
        # Every other CLI was known to be done before anything was installed (the gate above, M.ORCH-T1007); the installer checks
        # again just before it stops anything.

        # ── Earlier layouts ─────────────────────────────────────────────────
        # Dashboard\ came from the two-folder layout; that daemon ran Cli\orchestrator.exe.
        Stop-From 'MindAttic.Orchestrator' (Join-Path $appDir 'Dashboard')
        $oldDashboard = Join-Path $appDir 'Dashboard'
        if (Test-Path $oldDashboard) { Remove-Item -Recurse -Force $oldDashboard; Write-Host "Removed the old $oldDashboard" -ForegroundColor DarkGray }

        Write-Host 'Installing (stops a running copy and its daemon; the daemon restarts from the new build)...' -ForegroundColor Cyan
        # An old-layout daemon still running from the CLI folder; only it: a CLI call in flight (an /allocate CLI's
        # `orchestrator next --claim`) is left to finish, as a deploy that doesn't republish the CLI must.
        if ($onWindows) { Get-CimInstance Win32_Process -Filter "Name='orchestrator.exe'" -ErrorAction SilentlyContinue |
            Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith($cliOut, [System.StringComparison]::OrdinalIgnoreCase) -and $_.CommandLine -match '\sdaemon\b' } |
            ForEach-Object { try { Stop-Process -Id $_.ProcessId -Force -ErrorAction Stop } catch { } } }
        if (-not $onWindows) { Write-Host 'Not Windows: the installer (--install), the old-install move and its pointers are skipped.' -ForegroundColor DarkGray }
        else {
        $installArgs = @('--install')
        if ($Force) { $installArgs += '--force' }
        if ($IgnoreBusyClis) { $installArgs += '--ignore-busy' }
        # Without Run Release the installer starts a dashboard it stopped again (M.ORCH-T1030); with it, the menu's Run Release
        # opens it (the Release exe hands over to the installed copy, which is this build).
        # From session 0 the installer would start it there, unseen; Repair-InteractiveApps starts it in the user's session.
        $oldDashboardStopped = Stop-OldInstall
        # The installer checks again, just before it stops anything, and exits 3 when a CLI started working since (M.ORCH-T873).
        while ($true) {
            $exitCode = Invoke-Installer $artifact $installArgs
            if ($exitCode -ne 3) { break }
            Write-Host 'The installer refused: a Claude CLI started working since the check. Nothing was stopped.' -ForegroundColor DarkYellow
            if (-not $WaitForIdle -or -not (Test-ClisIdle)) {
                if (-not $WaitForIdle) { $null = Test-ClisIdle }   # lists who, for the refusal
                Exit-Refused
            }
        }
        $installed = Find-Installed
        if ($exitCode -eq 0 -and $installed) {
            Write-Host "Installed $installed" -ForegroundColor Green
            Move-OldInstallPointers
            # The WPF dashboard is paused (M.ORCH-T4905): nothing restarts it; Electron is installed and restarted above.
        }
        else { Write-Host 'Install FAILED; see its log, %APPDATA%\MindAttic\Logging\MindAttic.Orchestrator\MindAttic.Log.db (MindAttic.Log.Reader opens it).' -ForegroundColor Red; $script:failed = $true }
        }
    } elseif (-not $script:failed) {
        Write-Host 'MindAttic.Orchestrator is up to date.' -ForegroundColor DarkGray
    }

    # ── MindAttic Vault settings (LAMP, M.ORCH-T1308) ─────────────────────
    # Imports today's settings from the orchestrator's database into %LOCALAPPDATA%\MindAttic\Orchestrator\settings.json (once)
    # and writes settings.manifest.json beside it, so MindAttic.Vault.Desktop shows the Orchestrator tab. The installed CLI
    # does it (the daemon also does on its start); a CLI from before LAMP doesn't know the switch, which only says so.
    if (-not $script:failed -and (Test-Path $cliExe)) {
        Write-Host 'Writing the MindAttic Vault settings manifest...' -ForegroundColor Cyan
        & $cliExe --write-settings-manifest
        if ($LASTEXITCODE -ne 0) {
            Write-Host "  (--write-settings-manifest exited $LASTEXITCODE; the daemon imports the settings on its next start)" -ForegroundColor DarkYellow
        }
    }

    if (-not $script:failed -and (Test-SessionZero) -and (Find-Installed)) { Repair-InteractiveApps (Split-Path -Parent (Find-Installed)) }

    if (-not $script:failed) {
        # 'MindAttic.SideBar v{N}' opens SideBar's Electron, the one frontend (M.ORCH-T4906); the old per-frontend shortcuts go.
        Write-VersionShortcut (Join-Path $electronOut $electronExe)
        Remove-PausedShortcuts
        # The install folder names the build it now holds, so the next deploy's kept copy is labelled with its commit and the daemon
        # reports it to mesh_builds. Also when nothing was replaced but the installed exe is this build (M.ORCH-T2909): the same
        # binaries from another commit would otherwise leave the folder naming the commit it was first installed from.
        $holdsThisBuild = $replacing -or ((Find-Installed) -and (Test-Path $artifact) -and
            (Get-FileHash $artifact).Hash -eq (Get-FileHash (Find-Installed)).Hash)
        if ($holdsThisBuild) { Copy-Item -LiteralPath (Join-Path $Out '.publish.json') -Destination $appDir -Force -ErrorAction SilentlyContinue }
        Remove-OldPreviousBuilds
    }

    if ($script:failed) {
        # A refused or failed install leaves the installed copy as it was; Run Release still opens it, as the old -Launch did.
        if ($RunRelease -and (Find-Installed)) { Start-Outliving (Find-Installed) }
        throw 'Deploy FAILED.'
    }
}

# The desktop and Start menu shortcuts of the frontends that are paused or now the main one (M.ORCH-T4906): '(Electron)', '(WPF)',
# '(MAUI)' and '(Tauri)'; 'MindAttic.Orchestrator v{N}' itself opens Electron.
function Remove-PausedShortcuts {
    if (-not $onWindows) { return }
    $dirs = @([Environment]::GetFolderPath('DesktopDirectory'), [Environment]::GetFolderPath('CommonDesktopDirectory')) | Where-Object { $_ -and (Test-Path -LiteralPath $_) }
    $start = Join-Path ([Environment]::GetFolderPath('Programs')) 'MindAttic'
    foreach ($label in ' (Electron)', ' (WPF)', ' (MAUI)', ' (Tauri)') {
        $old = @(foreach ($dir in $dirs) { Get-ChildItem -LiteralPath $dir -Filter "MindAttic.Orchestrator$label v*.lnk" -File -ErrorAction SilentlyContinue })
        $old += @(Get-Item -LiteralPath (Join-Path $start "MindAttic Orchestrator$label.lnk") -ErrorAction SilentlyContinue)
        foreach ($f in $old) { try { Remove-Item -LiteralPath $f.FullName -Force -ErrorAction Stop } catch { } }
    }
}

# Debug: the dashboard and daemon framework-dependent. Release: each a self-contained single file, the daemon beside the dashboard
# where --install looks for it (Installer.InstallDaemonCopy, M.ORCH-T1944). -UiOnly builds the dashboard alone.
# The daemon, which installs itself, is the build (M.ORCH-T4905); Electron is the one frontend (M.ORCH-T4931).
$projects = @(Join-Path $daemonDir 'MindAttic.SideBar.Daemon.csproj')
# -Staged: nothing is built; the delivered dashboard and daemon exes are the Release build (its parts install from their folders).
$plan = if ($Staged) { @{ Kind = 'outscript'; Param = 'Out'; Script = { param($Out) Get-ChildItem -LiteralPath $script:Staged -File | Copy-Item -Destination $Out -Force } } }
        else { @{ Kind = 'dotnet'; Projects = $projects } }
$Override = @{
    # The daemon is the app's exe (M.ORCH-T4905); Run starts it with --open-ui, which opens the installed Electron app and exits.
    Exe       = if ($onWindows) { 'MindAttic.Orchestrator.Daemon.exe' } else { "MindAttic.Orchestrator.UiHost$exeSuffix" }
    ReleaseArgs = if ($onWindows) { @('--open-ui') } else { @() }
    InstallFolder = $appDir   # the menu names the real install, not the Temp stage it installs from (M.ORCH-T2706)
    Plan      = $plan
    PreBuild  = { param($Config, $Out) Invoke-PreBuild $Config $Out }
    # The menu's window can stay open after a deploy, so the lock goes as soon as the install is done.
    PostBuild = { param($Config, $Out) try { Invoke-PostBuild $Config $Out } finally { Exit-DeployLock } }
}

if ($Uninstall) { Remove-UnixInstall; return }

if ($DryRun -and $Redeploy -and -not $UiOnly) {
    if (-not $Staged) { Write-Host "  would check and package the Electron app and ChatHost (tools\check-electron.ps1 -Package) in $repo" -ForegroundColor Yellow }
    Write-Host "  would publish UiHost self-contained -> $uiHostOut" -ForegroundColor Yellow
    Write-Host "  would install the Electron app -> $(Join-Path $electronOut $electronExe) (it finds the Orchestrator's UiHost in $uiHostOut)" -ForegroundColor Yellow
    $scope = Get-PackagedProcessScope $electronExe $electronOut
    $running = @(Get-PackagedProcesses $scope.Names $scope.Dirs)
    $what = if ($running.Count) { "its $($running.Count) running process(es): $(($running | ForEach-Object { "$($_.Id) $($_.Path)" }) -join '; ')" }
            else { "any $($scope.Names -join ' or ') process under $($scope.Dirs -join ' or ') (none running now)" }
    Write-Host "  if it changed, would stop $what - close its windows, wait $AppStopGraceSeconds s, force-stop for up to $AppStopTimeoutSeconds s - then copy (retrying $CopyRetries times on a file in use) and start it again" -ForegroundColor Yellow
    Write-Host "  would install ChatHost -> $(Join-Path $chatHostOut $chatHostExe)" -ForegroundColor Yellow
    Write-Host "  would write the shortcut 'MindAttic.SideBar v{N}' on the desktop and in the Start menu's MindAttic folder, opening Electron" -ForegroundColor Yellow
    if ($osName -eq 'osx') { Write-Host "  would install into $appDir and write the login start $launchAgentPlist (RunAtLoad, opens the Electron app)" -ForegroundColor Yellow }
    elseif (-not $onWindows) { Write-Host "  would install into $appDir and write the menu entry $desktopEntry (orchestrator:// MimeType) and the login start $autostartEntry" -ForegroundColor Yellow }
}

# Before Invoke-AppRun, which empties the stage folder before PreBuild runs.
if ($Redeploy -and -not $DryRun) { Enter-DeployLock }
Invoke-AppRun -Repo $mainCheckout -RepoName 'MindAttic.SideBar' -AppsRoot $stageRoot -Redeploy:$Redeploy -RunDebug:$RunDebug `
    -RunRelease:$RunRelease -DryRun:$DryRun -AppArgs $AppArgs -Override $Override
