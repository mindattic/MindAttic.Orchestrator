<#
.SYNOPSIS
    One-click setup of a MindAttic Orchestrator mesh node: this computer, the next one, and every one after
    (docs/MESH_ARCHITECTURE.md b and g, M.ORCH-T2559). Double-click Setup-Node.cmd, or on a fresh PC run in PowerShell:

        irm https://raw.githubusercontent.com/mindattic/MindAttic.Orchestrator/main/setup-node.ps1 | iex

.DESCRIPTION
    Every step checks first and does only what is missing, so it is safe to run again, and safe on a machine that already
    runs everything (it skips what is there and never stops the daemon, the CLIs or the dashboard).

      1. Tailscale installed and signed in (stops with instructions if not).
      1a. Two questions, before the UAC prompt: the workspace folder (every repo is a folder inside it; default
         D:\Projects\MindAttic\ when that's there, else \Projects\MindAttic\ on the drive with the most free space) and
         the Temp and Cache folder (default R:\ when there is one, else MindAttic-Temp\ on the workspace's drive). Type a
         full path; a folder that isn't there is created. The answers are kept in
         %LOCALAPPDATA%\MindAttic\Setup\setup.json as Workspace and TempFolder (drives.json's older drive answers are
         carried over) and set as the user environment variables MINDATTIC_WORKSPACE and MINDATTIC_TEMP, each ending in \.
         A third, the Release folder, is where every app's one deployed Release build goes (<Release folder>\<repo>,
         MAT-T550; default <Temp and Cache folder>\Apps): kept as ReleaseFolder and set as MINDATTIC_RELEASE. It is asked
         alongside the other two when they are asked.
         A rerun doesn't ask; a machine that already has D:\Projects\MindAttic and R: isn't asked either.
      1b. Two more: the GitHub account the workspace comes from and the topic that marks its repos (mindattic and wip
         by default). Kept in %LOCALAPPDATA%\MindAttic\Setup\setup.json as {GitHubOwner, Topic, Workspace}, which the
         Launcher reads to clone a repo when a CLI is first opened for it; a machine that already has the workspace
         takes the defaults without asking.
      2. Administrator part (one UAC prompt): D: and R: for the repos that still expect them, only when the machine has
         none (a blank disk with -FormatBlankDisk; else a hidden <workspace drive>:\MindAttic-D mapped as D: at every
         boot, its Projects\MindAttic a junction to the workspace, and R: mapped to the Temp and Cache folder), long paths, git,
         GitHub CLI, the .NET 10 SDK, Python 3, Node.js LTS (winget), and the gateway's port open on the Tailscale
         interface only.
      3. GitHub sign-in (a browser page), git settings, Claude Code.
      4. The workspace: the root repo (it carries mindattic-agent-standard), then the core repos (Vault, Tickets,
         Launcher, Orchestrator, Scheduler), each through mindattic-agent-standard\clone-repo.ps1. Every other repo tagged with the
         topic is cloned when first needed, or all of them now with -AllRepos.
      5. C:\LocalNuGet filled from the shared server's copy, or by cloning and packing the library repos, when it has no
         packages.
      6. This machine's own SQL login on the shared server (mesh_<machine>), made through `tailscale ssh` (Tailscale's
         browser check is the owner's approval); its random password stays only on this machine, sealed with DPAPI for the
         Windows user in %APPDATA%\MindAttic\Mesh\sql-login.json; the two database.json files hold the connections without
         it (`orchestrator mesh seal-password` moves it out of files written before). The login
         reaches only the two shared databases, over the tailnet, with data rights only (never db_owner). An existing
         database.json is never overwritten: one that points at another server stops setup. The Orchestrator's own store
         stays SQLite.
      7. MindAttic.Vault, MindAttic.Tickets, MindAttic.Orchestrator, MindAttic.Launcher and MindAttic.Scheduler deployed,
         each with its own run.ps1, and the Scheduler's install.ps1 registering its jobs (every node runs them; each job's
         scope says where it does work, M.SCHD-T150); then the
         owner step: the shared mesh schema and its row-ownership triggers applied as the server's administrator through
         `tailscale ssh` when this build needs it, and a login made before M.ORCH-T2604 taken down from db_owner.
      8. The agent standard's hooks (install-hooks.ps1).
      9. The gateway on, bound to this machine's Tailscale address (and loopback), never every network.
     10. The dashboard started (it runs the daemon), the mesh joined when this build has `orchestrator mesh join`.
     11. The Claude logins: you sign each one in by hand on this machine. Credentials never leave it.

    The log is <Temp and Cache folder>\MindAttic\Setup\setup-node.log (R:\MindAttic\Setup on the rig; C:\MindAttic-Setup until
    the folders are chosen). No secret is in this file: the repo is public.

.PARAMETER Workspace
    The workspace folder (every repo is a folder inside it), a full path, without asking.
.PARAMETER TempFolder
    The Temp and Cache folder, a full path, without asking.
.PARAMETER ReleaseFolder
    The Release folder, where every app's deployed Release build goes, a full path, without asking (default
    <TempFolder>\Apps).
.PARAMETER Server
    The shared SQL Server's Tailscale machine name.
.PARAMETER GitHubOwner
    The GitHub account the workspace and its repos come from, without asking (default mindattic).
.PARAMETER Topic
    The GitHub topic that marks the repos to work on, without asking (default wip).
.PARAMETER AllRepos
    Clone every repo tagged with the topic now, not only the core repos.
.PARAMETER CoreOnly
    Clone only the core repos. This is the default now; kept so older command lines still run.
.PARAMETER Redeploy
    Run the four apps' run.ps1 even when they are installed already.
.PARAMETER FormatBlankDisk
    Format a spare disk with no partitions as D: (and a second as R:). Without it D: and R: are folders mapped at every
    boot: a disk holding a filesystem Windows can't read also shows as blank, and formatting it would destroy it.
.PARAMETER InstallDrive
    Older form of -Workspace: D: means D:\Projects\MindAttic\, another drive <drive>:\MindAttic-D\Projects\MindAttic\.
.PARAMETER TempDrive
    Older form of -TempFolder: R: means R:\, another drive <drive>:\MindAttic-R\.
.PARAMETER ChooseFolders
    Ask the three folder questions again, though they were answered before (-ChooseDrives works too).
.PARAMETER NonInteractive
    Never ask: a question with no answer (an option, a saved answer or a machine that already has the workspace) stops
    setup with a message naming the option. `orchestrator node install` runs setup this way over SSH (M.ORCH-T2628); the
    GitHub sign-in prints its one-time code for the asking terminal, and the dashboard starts in the signed-in user's session.
.PARAMETER Logins
    The Claude logins this machine should have, named in the last step's reminder (they are signed in on this machine).
#>
[CmdletBinding()]
param(
    [string]$Workspace,
    [string]$TempFolder,
    [string]$ReleaseFolder,
    [string]$Server = 'mindattic-01',
    [string]$GitHubOwner,
    [string]$Topic,
    [switch]$AllRepos,
    [switch]$CoreOnly,
    [switch]$Redeploy,
    [switch]$FormatBlankDisk,
    [string]$InstallDrive,
    [string]$TempDrive,
    [Alias('ChooseDrives')]
    [switch]$ChooseFolders,
    [switch]$NonInteractive,
    [string[]]$Logins,
    # Internal: the elevated half this script starts for itself.
    [switch]$AdminPhase,
    [string]$ForUser
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$RawBase = 'https://raw.githubusercontent.com/mindattic/MindAttic.Orchestrator/main'
$LogDir = 'C:\MindAttic-Setup'
$null = New-Item -ItemType Directory -Force -Path $LogDir

# Run through `irm | iex` there is no file: save this script and its shared functions, then run the saved copy.
if (-not $PSCommandPath) {
    $dir = Join-Path $LogDir 'node'
    $null = New-Item -ItemType Directory -Force -Path $dir
    foreach ($f in 'setup-node.ps1', 'setup-common.ps1') { Invoke-WebRequest "$RawBase/$f" -OutFile (Join-Path $dir $f) -UseBasicParsing }
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $dir 'setup-node.ps1')
    return
}
$common = Join-Path $PSScriptRoot 'setup-common.ps1'
if (-not (Test-Path $common)) { Invoke-WebRequest "$RawBase/setup-common.ps1" -OutFile $common -UseBasicParsing }
. $common

$Log = Join-Path $LogDir 'setup-node.log'
$DFolder = 'C:\MindAttic-D'
$RFolder = 'C:\MindAttic-R'
# Checked here, not with [ValidatePattern] on the parameters: that attribute stays on the variable, and setup clears it
# when nothing was chosen, which the pattern would refuse (M.ORCH-T2608).
foreach ($d in @($InstallDrive, $TempDrive) | Where-Object { $_ }) { if ($d -notmatch '^[A-Za-z]:?$') { throw "'$d' isn't a drive letter (use e.g. -InstallDrive E)." } }
if ($InstallDrive) { $InstallDrive = $InstallDrive.Substring(0, 1).ToUpperInvariant() }
if ($TempDrive) { $TempDrive = $TempDrive.Substring(0, 1).ToUpperInvariant() }
if ($GitHubOwner -and -not (Test-GitHubOwner $GitHubOwner)) { throw "'$GitHubOwner' isn't a GitHub account name." }
if ($Topic) { $Topic = $Topic.ToLowerInvariant() }
if ($Topic -and -not (Test-GitHubTopic $Topic)) { throw "'$Topic' isn't a GitHub topic (lowercase letters, digits and hyphens)." }
Set-DriveFolders
$Feed = 'C:\LocalNuGet'
$GatewayPort = 7443
$CoreRepos = @('MindAttic.Vault', 'MindAttic.Tickets', 'MindAttic.Launcher', 'MindAttic.Orchestrator', 'MindAttic.Scheduler')
$TicketsCli = Join-Path $env:USERPROFILE '.dotnet\tools\tickets.exe'
$VaultExe = Join-Path $env:LOCALAPPDATA 'MindAttic\Vault.Desktop\MindAttic.Vault.Desktop.Wpf.exe'
$Tailscale = Join-Path $env:ProgramFiles 'Tailscale\tailscale.exe'
$Machine = ($env:COMPUTERNAME.ToLowerInvariant() -replace '[^a-z0-9]', '_')
$Summary = New-Object System.Collections.Generic.List[string]
function Done([string]$text) { $Summary.Add($text); Say $text 'Green' }

# ---------------------------------------------------------------------------------------------------------------------
# Administrator part (elevated child)
# ---------------------------------------------------------------------------------------------------------------------

function Invoke-AdminPhase {
    Step 'Administrator part'
    Ensure-DDrive -FormatBlankDisk:$FormatBlankDisk
    Ensure-RDrive -FormatBlankDisk:$FormatBlankDisk
    Set-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\FileSystem' -Name LongPathsEnabled -Value 1 -Type DWord
    Ensure-Winget
    Install-Package 'Git.Git' 'git' -tool 'git'
    Install-Package 'GitHub.cli' 'GitHub CLI' -tool 'gh'
    Install-Package 'Microsoft.DotNet.SDK.10' '.NET 10 SDK' -tool 'dotnet'
    Install-Package 'OpenJS.NodeJS.LTS' 'Node.js LTS' -tool 'node'
    Install-Package 'Python.Python.3.13' 'Python 3' '/quiet InstallAllUsers=1 PrependPath=1 Include_launcher=1' -tool 'python'
    $null = New-Item -ItemType Directory -Force -Path $Feed
    if ($ForUser) { & icacls $Feed /grant "${ForUser}:(OI)(CI)M" /T /C /Q | Out-Null }
    $rule = 'MindAttic Orchestrator gateway (Tailscale)'
    if (-not (Get-NetFirewallRule -DisplayName $rule -ErrorAction SilentlyContinue)) {
        New-NetFirewallRule -DisplayName $rule -Direction Inbound -Action Allow -Protocol TCP -LocalPort $GatewayPort -InterfaceAlias 'Tailscale' | Out-Null
        Say "Firewall: inbound TCP $GatewayPort allowed on the Tailscale interface only."
    }
}

if ($AdminPhase) {
    try { Invoke-AdminPhase; exit 0 } catch { Say $_.Exception.Message 'Red'; exit 1 }
}

# ---------------------------------------------------------------------------------------------------------------------
# Your part
# ---------------------------------------------------------------------------------------------------------------------

function Get-TailscaleState {
    if (-not (Test-Path $Tailscale)) { return $null }
    try { return (Get-NativeOutput { & $Tailscale status --json } | Out-String | ConvertFrom-Json) } catch { return $null }
}

function Ensure-Tailscale {
    Step 'Tailscale'
    $state = Get-TailscaleState
    if (-not $state -or $state.BackendState -ne 'Running') {
        Say 'Tailscale must be installed and signed in on the owner''s account first:' 'Yellow'
        Say '  1. Install it: https://tailscale.com/download/windows (or: winget install Tailscale.Tailscale)' 'Yellow'
        Say '  2. Sign in from its tray icon with the same account as your other machines.' 'Yellow'
        Say '  3. Run this setup again.' 'Yellow'
        Fail 'Tailscale is not installed or not signed in.'
    }
    $script:TailscaleIp = @($state.Self.TailscaleIPs | Where-Object { $_ -match '^\d+\.\d+\.\d+\.\d+$' })[0]
    Done "Tailscale: $($state.Self.DNSName.TrimEnd('.')) at $script:TailscaleIp"
}

# Whether the administrator part has anything left to do. On a machine that already has everything (the rig, or any
# node on a second run) it doesn't, so no UAC prompt appears (M.ORCH-T2597).
function Test-AdminWork {
    if (-not (Test-Path 'D:\') -or -not (Test-Path 'R:\')) { return $true }
    if ((Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\FileSystem' -Name LongPathsEnabled -ErrorAction SilentlyContinue).LongPathsEnabled -ne 1) { return $true }
    foreach ($c in 'git', 'gh', 'dotnet', 'node', 'python') { if (-not (Test-Tool $c)) { return $true } }
    if (-not (Test-Path $Feed)) { return $true }
    if (-not (Get-NetFirewallRule -DisplayName 'MindAttic Orchestrator gateway (Tailscale)' -ErrorAction SilentlyContinue)) { return $true }
    return $false
}

function Invoke-AdminPart {
    $self = $PSCommandPath
    $adminArgs = "-NoProfile -ExecutionPolicy Bypass -File `"$self`" -AdminPhase -ForUser `"$env:USERDOMAIN\$env:USERNAME`"$(if ($FormatBlankDisk) { ' -FormatBlankDisk' }) -Workspace `"$($Workspace.TrimEnd('\'))`" -TempFolder `"$($TempFolder.TrimEnd('\'))`""
    if (Test-Admin) { Invoke-AdminPhase; return }
    if (-not (Test-AdminWork)) { Step 'Administrator part'; Done 'Administrator part: nothing to do (drives, long paths, tools and firewall rule are in place).'; return }
    Say 'Asking for administrator rights once (a UAC prompt).' 'Yellow'
    $p = Start-Process powershell.exe -Verb RunAs -ArgumentList $adminArgs -Wait -PassThru
    if ($p.ExitCode -ne 0) { Fail "The administrator part failed (exit $($p.ExitCode)); see $Log." }
    Update-PathFromRegistry
}

function Move-LogToTemp {
    $target = Join-Path $TempFolder 'MindAttic\Setup'
    $null = New-Item -ItemType Directory -Force -Path $target
    $newLog = Join-Path $target 'setup-node.log'
    if (Test-Path $Log) { Get-Content $Log | Add-Content -Path $newLog -Encoding UTF8; Remove-Item $Log -Force }
    $script:Log = $newLog
}

function Ensure-GitHub {
    Step 'git and GitHub'
    & git config --global core.longpaths true
    Get-NativeOutput { gh auth status } | Out-Null
    if ($LASTEXITCODE -ne 0) {
        if ($NonInteractive) {
            # No browser here: gh prints a one-time code, entered at https://github.com/login/device in any browser. The empty
            # line answers its "press Enter" prompt.
            Say 'Sign in to GitHub: open https://github.com/login/device in any browser and enter the one-time code below.' 'Yellow'
            Invoke-Native 'gh auth login' { cmd /c 'echo.| gh auth login --hostname github.com --git-protocol https --web 2>&1' }
        } else {
            Say 'Sign in to GitHub (a browser page opens; use the account that can push to the mindattic repos).' 'Yellow'
            Invoke-Native 'gh auth login' { gh auth login --hostname github.com --git-protocol https --web }
        }
    }
    & gh auth setup-git | Out-Null
    $login = Get-NativeOutput { gh api user --jq .login }
    if (-not (Get-NativeOutput { git config --global user.name })) { & git config --global user.name $login }
    if (-not (Get-NativeOutput { git config --global user.email })) {
        $email = Get-NativeOutput { gh api user --jq .email }
        if ($email) { & git config --global user.email $email }
    }
    Done "GitHub: $login"
}

# Clones each named repo of $GitHubOwner that isn't in the workspace yet, through clone-repo.ps1; returns how many it cloned.
function Install-WorkspaceRepos([string[]]$names) {
    $clone = Join-Path $Workspace 'mindattic-agent-standard\clone-repo.ps1'
    # The workspace root repo carries the roster topic too, but it is the workspace itself, not a repo inside it.
    $rootName = ("$(Get-NativeOutput { git -C $Workspace remote get-url origin })".Trim() -replace '\.git$', '' -split '[/\\]')[-1]
    $cloned = 0
    foreach ($name in $names) {
        if (-not $name -or $name -eq $rootName -or (Test-Path (Join-Path $Workspace $name))) { continue }
        Say "  cloning $name"
        Invoke-Logged { powershell -NoProfile -ExecutionPolicy Bypass -File $clone -Repo $name -Owner $GitHubOwner -WorkspaceRoot $Workspace -NoRestartLauncher }
        if ($LASTEXITCODE -ne 0) { Say "  $name didn't clone (see $Log); run this again to retry." 'Yellow' } else { $cloned++ }
    }
    $cloned
}

# The workspace root and the core repos; every repo tagged with the roster topic only with -AllRepos. The rest are cloned
# when first needed: the library repos when packages must be packed here, any other repo by the Launcher the first time a
# CLI is opened for it (it reads setup.json, M.LNCH-T235).
function Ensure-NodeWorkspace {
    Step "Workspace $Workspace"
    if (-not (Test-Path (Join-Path $Workspace '.git'))) {
        if ((Test-Path $Workspace) -and (Get-ChildItem $Workspace -Force | Select-Object -First 1)) {
            Fail "$Workspace exists, isn't empty and isn't the workspace repo. Move it aside and run this again."
        }
        $null = New-Item -ItemType Directory -Force -Path (Split-Path $Workspace -Parent)
        Say '  cloning the workspace root (with mindattic-agent-standard)'
        Invoke-Native 'git clone (workspace root)' { git clone -q "https://github.com/$GitHubOwner/codex-standard.git" $Workspace }
    }
    $names = if ($AllRepos) {
        @($CoreRepos) + @(Get-NativeOutput { gh repo list $GitHubOwner --topic $Topic --limit 1000 --json name --jq '.[].name' }) | Select-Object -Unique
    } else { $CoreRepos }
    $cloned = Install-WorkspaceRepos $names
    $rest = if ($AllRepos) { '' } else { "; the other '$Topic' repos are cloned when first needed (-AllRepos clones them all now)" }
    Done "Workspace: $cloned repo(s) cloned, $(@($names).Count) wanted$rest."
}

# The apps build against packages in C:\LocalNuGet. A machine that has none packs the library repos into it; a library whose
# own dependencies aren't packed yet fails and is retried on the next pass.
# The shared server keeps a copy of the package feed (M.ORCH-T2597): a node that has packages adds the ones the server
# lacks, and a fresh node copies the server's before falling back to packing. Both go through Tailscale SSH, which the
# login step needs anyway. tar runs under cmd so the stream stays binary (PowerShell 5.1 would re-encode a pipe).
$ServerFeed = '/var/opt/mindattic/nuget'
function Get-ServerFeedNames {
    $names = Get-NativeOutput -ShowStderr { & $Tailscale ssh "root@$Server" "mkdir -p $ServerFeed && cd $ServerFeed && find . -type f | sed 's#^\./##'" }
    if ($LASTEXITCODE -ne 0) { return $null }
    # The comma keeps an empty feed an empty array: PowerShell would unroll @() to $null, which means "unreachable".
    , [string[]]@($names | Where-Object { $_ })
}
function Publish-LocalPackages {
    $remoteNames = Get-ServerFeedNames
    if ($null -eq $remoteNames) { Say "  couldn't reach $Server to share the package feed; skipped." 'Yellow'; return }
    $local = @(Get-ChildItem $Feed -Recurse -File | ForEach-Object { $_.FullName.Substring($Feed.Length + 1).Replace('\', '/') })
    $missing = @($local | Where-Object { $remoteNames -notcontains $_ })
    if (-not $missing.Count) { Say "  the server's package feed is up to date ($($local.Count) files)."; return }
    $list = Join-Path $env:TEMP 'mindattic-feed-upload.txt'
    [IO.File]::WriteAllLines($list, $missing)
    cmd /c "tar -C `"$Feed`" -cf - -T `"$list`" | `"$Tailscale`" ssh root@$Server `"tar -C $ServerFeed -xf -`""
    if ($LASTEXITCODE -eq 0) { Say "  shared $($missing.Count) package file(s) with $Server." } else { Say "  sharing the package feed with $Server failed (exit $LASTEXITCODE)." 'Yellow' }
    Remove-Item $list -ErrorAction SilentlyContinue
}
function Get-ServerPackages {
    $remoteNames = Get-ServerFeedNames
    if (-not $remoteNames -or -not $remoteNames.Count) { return $false }
    $null = New-Item -ItemType Directory -Force -Path $Feed
    Say "  copying $($remoteNames.Count) package file(s) from $Server"
    cmd /c "`"$Tailscale`" ssh root@$Server `"tar -C $ServerFeed -cf - .`" | tar -C `"$Feed`" -xf -"
    return ($LASTEXITCODE -eq 0 -and (Get-ChildItem $Feed -Filter *.nupkg -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1))
}

function Ensure-LocalPackages {
    Step 'Local packages'
    if (Get-ChildItem $Feed -Filter *.nupkg -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1) { Say "$Feed has packages."; Publish-LocalPackages; return }
    if (Get-ServerPackages) { Done "Local packages: $(@(Get-ChildItem $Feed -Filter *.nupkg -Recurse).Count) copied from $Server."; return }
    $list = Join-Path $Workspace 'docs\workspace-repos.json'
    $libNames = @((Get-Content $list -Raw | ConvertFrom-Json).Repos | Where-Object { $_.Kind -eq 'library' } | ForEach-Object { $_.Name })
    Say '  no packages here or on the server: cloning the library repos to pack them'
    $null = Install-WorkspaceRepos $libNames
    $libs = @($libNames | ForEach-Object { Join-Path $Workspace $_ } |
        Where-Object { Get-ChildItem $_ -Filter *.sln* -ErrorAction SilentlyContinue | Select-Object -First 1 })
    for ($pass = 1; $pass -le 3 -and $libs.Count -gt 0; $pass++) {
        $left = @()
        foreach ($lib in $libs) {
            $sln = (Get-ChildItem $lib -Filter *.sln* | Select-Object -First 1).FullName
            Invoke-Logged { dotnet pack $sln -c Release -o $Feed }
            if ($LASTEXITCODE -ne 0) { $left += $lib }
        }
        $libs = $left
    }
    if ($libs.Count) { Say "Couldn't pack: $(($libs | Split-Path -Leaf) -join ', ') (see $Log). Copying C:\LocalNuGet from another node fixes it." 'Yellow' }
    Done "Local packages: $(@(Get-ChildItem $Feed -Filter *.nupkg -Recurse).Count) in $Feed."
}

function New-SqlPassword {
    $chars = [char[]]'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789'
    $bytes = New-Object byte[] 32
    [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    'Aa9' + (-join ($bytes | ForEach-Object { $chars[$_ % $chars.Length] }))
}

# A database.json is written with whatever it already holds kept; only the given keys change.
function Write-ConnectionFile([string]$path, $values) {
    $merged = [ordered]@{}
    $text = if (Test-Path $path) { Get-Content $path -Raw }
    if ($text) { (ConvertFrom-Json $text).PSObject.Properties | ForEach-Object { $merged[$_.Name] = $_.Value } }
    foreach ($k in $values.Keys) { $merged[$k] = $values[$k] }
    $null = New-Item -ItemType Directory -Force -Path (Split-Path $path -Parent)
    [IO.File]::WriteAllText($path, ($merged | ConvertTo-Json), (New-Object Text.UTF8Encoding $false))
}

# This machine's mesh SQL login with its password sealed (M.ORCH-T2711): %APPDATA%\MindAttic\Mesh\sql-login.json holds the
# login and the password's UTF-8 bytes sealed with DPAPI for this Windows user (no entropy), as hex. The database.json files
# keep their connection strings without the password; the apps read it from here (MeshSqlLogin in the Orchestrator and Tickets).
$SealedLoginFile = Join-Path $env:APPDATA 'MindAttic\Mesh\sql-login.json'
function Read-SealedLogin {
    if (-not (Test-Path $SealedLoginFile)) { return $null }
    try {
        Add-Type -AssemblyName System.Security
        $j = Get-Content $SealedLoginFile -Raw | ConvertFrom-Json
        $hex = [string]$j.Protected
        $bytes = New-Object byte[] ($hex.Length / 2)
        for ($i = 0; $i -lt $bytes.Length; $i++) { $bytes[$i] = [Convert]::ToByte($hex.Substring($i * 2, 2), 16) }
        $plain = [Security.Cryptography.ProtectedData]::Unprotect($bytes, $null, 'CurrentUser')
        [pscustomobject]@{ Login = [string]$j.Login; Password = [Text.Encoding]::UTF8.GetString($plain) }
    } catch { $null }
}
function Write-SealedLogin([string]$login, [string]$password) {
    Add-Type -AssemblyName System.Security
    $sealed = [Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::UTF8.GetBytes($password), $null, 'CurrentUser')
    $hex = -join ($sealed | ForEach-Object { $_.ToString('x2') })
    $null = New-Item -ItemType Directory -Force -Path (Split-Path $SealedLoginFile -Parent)
    [IO.File]::WriteAllText($SealedLoginFile, ([ordered]@{ Login = $login; Protected = $hex } | ConvertTo-Json), (New-Object Text.UTF8Encoding $false))
    $check = Read-SealedLogin
    if (-not $check -or $check.Login -ne $login -or $check.Password -cne $password) { Fail "$SealedLoginFile was written but doesn't unseal to the same password." }
}

# The SqlServer connection a database.json holds (host, user, password), or $null when it holds none. A connection without a
# password takes the sealed one when its user is the sealed login.
function Read-SqlConnection([string]$path) {
    $text = if (Test-Path $path) { Get-Content $path -Raw }
    $cs = if ($text) { (ConvertFrom-Json $text).SqlServer }
    if (-not $cs) { return $null }
    $b = New-Object System.Data.Common.DbConnectionStringBuilder
    $b.set_ConnectionString($cs)  # an assignment would add a key named ConnectionString: PowerShell treats the builder as a dictionary
    $get = { param([string[]]$keys) foreach ($k in $keys) { if ($b.ContainsKey($k)) { return [string]$b[$k] } } }
    $user = & $get 'User ID', 'UID', 'User'
    $password = & $get 'Password', 'PWD'
    if ($user -and -not $password -and ($sealed = Read-SealedLogin) -and $sealed.Login -eq $user) { $password = $sealed.Password }
    [pscustomobject]@{
        Host = (& $get 'Data Source', 'Server', 'Address', 'Addr') -replace '^tcp:', '' -replace ',\d+$', '' -replace '\\.*$', ''
        User = $user
        Password = $password
    }
}

# Runs $sql (sqlcmd script: GO separates batches) on the shared server as its administrator, through Tailscale SSH (its browser
# check is the owner saying yes); returns the exit code. bash reads the script from stdin; the T-SQL goes to an owner-only temp
# file on the server (sqlcmd -i, deleted on exit), so no secret in it is on a command line there either. Output lines holding
# $secret are not shown or logged. The admin password never leaves the server.
function Invoke-ServerSql([string]$sql, [string]$secret) {
    $bash = @"
set -e
umask 077
SQLF=`$(mktemp)
trap 'rm -f "`$SQLF"' EXIT
cat > "`$SQLF" <<'MINDATTIC_SQL'
$sql
MINDATTIC_SQL
CS=`$(grep -m1 '^ConnectionStrings__Gadfly=' /etc/gadfly/env)
USR=`$(printf '%s' "`$CS" | sed -E 's/.*(User ID|UID)=([^;]*).*/\2/I')
export SQLCMDPASSWORD=`$(printf '%s' "`$CS" | sed -E 's/.*Password=([^;]*).*/\1/I')
SQLCMD=`$(command -v sqlcmd || ls /opt/mssql-tools18/bin/sqlcmd /opt/mssql-tools/bin/sqlcmd 2>/dev/null | head -1)
"`$SQLCMD" -S "`$(tailscale ip -4 | head -1),1433" -U "`$USR" -C -b -i "`$SQLF"
"@
    # Sent on stdin from a file only this user can read, through cmd so the bytes go as written (PowerShell 5.1 would add a
    # byte-order mark to a pipe). cmd merges stderr into stdout, so tailscale's browser-check URL is shown and logged.
    $tmp = Join-Path $env:TEMP "mindattic-sql-$([guid]::NewGuid().ToString('N')).sh"
    [IO.File]::WriteAllText($tmp, '')
    try {
        $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
        Get-NativeOutput { icacls $tmp /inheritance:r /grant:r "*${sid}:F" } | Out-Null
        if ($LASTEXITCODE -ne 0) { Fail "Couldn't restrict $tmp to this user (icacls exit $LASTEXITCODE)." }
        [IO.File]::WriteAllText($tmp, ($bash -replace "`r`n", "`n"), (New-Object Text.UTF8Encoding $false))
        $ErrorActionPreference = 'Continue'
        cmd /c "<`"$tmp`" `"$Tailscale`" ssh root@$Server bash -s 2>&1" | ForEach-Object { if (-not $secret -or "$_" -notmatch [regex]::Escape($secret)) { Say "  $_" } }
        $exit = $LASTEXITCODE
        $ErrorActionPreference = 'Stop'
    } finally { Remove-Item $tmp -Force -ErrorAction SilentlyContinue }
    $exit
}

# A node login's rights (M.ORCH-T2604): data only, never db_owner, so no node can change the schema or drop the row-ownership
# triggers. In MindAttic.Mesh: read, write and EXECUTE, and no writes to mesh_schema (the version the owner step records). In
# MindAttic.Tickets the same plus VIEW DEFINITION (the tickets CLI's schema check sees every table, index and trigger) and VIEW
# CHANGE TRACKING (its incremental copy reads the change tables). db_owner is dropped from a login made before this.
function Get-NodeRightsSql([string]$login) {
    $user = "IF USER_ID(N'$login') IS NULL CREATE USER [$login] FOR LOGIN [$login]; ALTER ROLE db_datareader ADD MEMBER [$login]; " +
        "ALTER ROLE db_datawriter ADD MEMBER [$login]; GRANT EXECUTE TO [$login];"
    $drop = "IF IS_ROLEMEMBER(N'db_owner', N'$login') = 1 ALTER ROLE db_owner DROP MEMBER [$login];"
    "USE [MindAttic.Mesh];`n$user IF OBJECT_ID(N'dbo.mesh_schema') IS NOT NULL EXEC(N'DENY INSERT, UPDATE, DELETE ON dbo.mesh_schema TO [$login]'); $drop`nGO`n" +
    "USE [MindAttic.Tickets];`n$user GRANT VIEW DEFINITION TO [$login]; GRANT VIEW CHANGE TRACKING ON SCHEMA::dbo TO [$login]; $drop`nGO"
}

# This machine's own SQL login on the shared server, made with the server's admin connection through Tailscale SSH (its browser
# check is the owner saying yes). The admin password never leaves the server; this machine's password never leaves this machine
# and never appears on a command line or in the log. It is kept only in sql-login.json, sealed with DPAPI for this Windows user
# (M.ORCH-T2711); the two database.json files under this user's %APPDATA% hold the connections without it (one written before
# still holding it keeps working). The login reaches only the two shared databases, over the tailnet. They are written with Trust Server Certificate=True; Ensure-ServerCertificate then pins the
# server's own certificate in both once the server presents it (M.ORCH-T2635).
# A database.json that already holds a connection is never overwritten, and an existing login's password is reset only
# when no file on this machine holds it (it is stored nowhere else, so a new one is the only way in).
function Ensure-NodeLogin {
    Step "Shared database login on $Server"
    $meshFile = Join-Path $env:APPDATA 'MindAttic\Mesh\database.json'
    $ticketsFile = Join-Path $env:APPDATA 'MindAttic\MindAttic.Tickets\database.json'
    $mesh = Read-SqlConnection $meshFile
    $tickets = Read-SqlConnection $ticketsFile
    if ($mesh -and $tickets) {
        $held = @($mesh, $tickets) | Where-Object { $_.User -eq "mesh_$Machine" -and $_.Password } | Select-Object -First 1
        if ($held -and -not (Read-SealedLogin)) { Write-SealedLogin $held.User $held.Password; Say "Sealed $($held.User)'s password in $SealedLoginFile (``orchestrator mesh seal-password`` takes it out of the database.json files)." }
        Done 'Shared database: this machine has its connections already (left as they are).'
        return
    }

    $address = (Get-NativeOutput { & $Tailscale ip -4 $Server } | Select-Object -First 1)
    if (-not $address) { Fail "$Server isn't on this tailnet (tailscale ip -4 $Server found nothing)." }
    $isShared = { param($c) $c.Host -eq $address -or $c.Host -eq $Server -or $c.Host -like "$Server.*" }
    if ($tickets -and -not (& $isShared $tickets)) {
        Fail ("This machine's tickets are on another SQL Server ($($tickets.Host), set in $ticketsFile). Setup won't repoint " +
            "them at ${Server}: tickets only in that database would disappear from this machine. Move them first with " +
            "``tickets db server migrate`` (it copies a ticket database into a SQL Server; the shared one already holds " +
            "tickets, so never use --replace against it), or, if they are in the shared database already, delete $ticketsFile. " +
            'Then run this again.')
    }
    if ($mesh -and -not (& $isShared $mesh)) {
        Fail "$meshFile points at $($mesh.Host), not $Server. Setup won't overwrite it: pass -Server <name> if that is the shared server, or move the file aside, then run this again."
    }

    $login = "mesh_$Machine"
    $kept = @($mesh, $tickets) | Where-Object { $_ -and $_.User -eq $login -and $_.Password } | Select-Object -First 1
    if ($kept) {
        $password = $kept.Password
        $setLogin = "IF SUSER_ID(N'$login') IS NULL CREATE LOGIN [$login] WITH PASSWORD = N'$password';"
        Say "Using the password this machine already holds for $login (the login is made only if $Server lacks it)."
    } else {
        $password = New-SqlPassword
        $setLogin = "IF SUSER_ID(N'$login') IS NULL CREATE LOGIN [$login] WITH PASSWORD = N'$password'; ELSE ALTER LOGIN [$login] WITH PASSWORD = N'$password';"
        Say "No file on this machine holds $login's password, and it is stored nowhere else, so if $Server has that login already its password is reset to a new one." 'Yellow'
    }
    $sql = $setLogin + "`n" + (Get-NodeRightsSql $login)
    Say "Making SQL login $login on $Server through Tailscale SSH (approve the browser check if one opens)." 'Yellow'
    $exit = Invoke-ServerSql $sql $password
    if ($exit -ne 0) {
        Fail "Couldn't make the SQL login on $Server (exit $exit). Check that 'tailscale ssh root@$Server' works from here, then run this again."
    }
    Write-SealedLogin $login $password
    $cs = { param($db, $app) "Data Source=tcp:$address,1433;Initial Catalog=$db;User ID=$login;Connect Timeout=30;Encrypt=True;Trust Server Certificate=True;Application Name=$app" }
    $written = @()
    if (-not $mesh) {
        Write-ConnectionFile $meshFile ([ordered]@{ SqlServer = (& $cs 'MindAttic.Mesh' 'MindAttic.Orchestrator.Mesh'); Machine = $Machine; Server = $Server; ServerAddress = $address })
        $written += $meshFile
    }
    if (-not $tickets) {
        Write-ConnectionFile $ticketsFile ([ordered]@{ SqlServer = (& $cs 'MindAttic.Tickets' 'MindAttic.Tickets') })
        $written += $ticketsFile
    }
    Done "Shared database: login $login ready; its connection was written to $($written -join ' and ')."
}

function Ensure-NodeApps {
    Step 'Apps (each with its own run.ps1)'
    $vaultMissing = -not (Test-Path $VaultExe)
    $schedulerMissing = -not (Test-Path (Join-Path $script:ReleaseFolder 'MindAttic.Scheduler\mindattic-scheduler.exe'))
    if ((Test-Path $OrchestratorCli) -and -not $Redeploy -and -not $vaultMissing -and -not $schedulerMissing) { Done 'Apps: installed already (-Redeploy runs their run.ps1 again).'; return }
    $apps = if ($Redeploy -or -not (Test-Path $OrchestratorCli)) { @('MindAttic.Vault', 'MindAttic.Tickets', 'MindAttic.Orchestrator', 'MindAttic.Launcher', 'MindAttic.Scheduler') }
        else { @(@('MindAttic.Vault') | Where-Object { $vaultMissing }) + @(@('MindAttic.Scheduler') | Where-Object { $schedulerMissing }) }
    foreach ($repo in $apps) { Install-App $repo }
    Update-PathFromRegistry
    if (-not (Test-Path $OrchestratorCli)) { Fail "The Orchestrator CLI isn't at $OrchestratorCli after its run.ps1." }
    # M.ORCH-T2676 (M.SCHD-T150): every node runs the Scheduler's jobs; each job's scope in jobs.json decides whether it runs
    # here (machine), only on its pin (pinned) or on one node per firing (mesh, through the shared mesh database).
    if ($apps -contains 'MindAttic.Scheduler') { Install-App 'MindAttic.Scheduler' 'install.ps1' }
    Done "Apps: $($apps -join ', ') deployed$(if ($apps -contains 'MindAttic.Scheduler') { '; the Scheduler''s jobs registered' })."
}

# One shared database's part of the owner step: asks $cli's schema command (`<words> --check`, with this machine's own login)
# whether its schema is behind or the login is still db_owner, and if so returns its `--print` T-SQL to run in $database;
# $null when nothing is due or it couldn't be asked (said so).
function Get-DueSchemaSql([string]$cli, [string[]]$words, [string]$database) {
    $name = "$([IO.Path]::GetFileNameWithoutExtension($cli)) $($words -join ' ')"
    if (-not (Test-Path $cli)) { Say "$cli isn't installed; run this again with -Redeploy." 'Yellow'; return $null }
    Get-NativeOutput { & $cli @words --help } | Out-Null
    if ($LASTEXITCODE -ne 0) { Say "This build has no ``$name`` yet; run this again with -Redeploy to update it." 'Yellow'; return $null }
    $why = Get-NativeOutput { & $cli @words --check } -ShowStderr
    $check = $LASTEXITCODE
    if ($check -eq 0) { return $null }
    if ($check -ne 2) { Say "Couldn't check $database (``$name --check`` exit $check); run this again once it answers." 'Yellow'; return $null }
    Say "${database}: $($why -join ' ')" 'Yellow'
    $schema = Get-NativeOutput { & $cli @words --print }
    if ($LASTEXITCODE -ne 0 -or -not $schema) { Fail "$name --print failed (exit $LASTEXITCODE)." }
    "USE [$database];`nGO`n" + ($schema -join "`n") + "`nGO"
}

# The owner step (M.ORCH-T2604, M.TIX-T739): node logins hold data rights only, so the shared mesh and ticket databases' schemas
# (the mesh's row-ownership triggers, the tickets' guard triggers, versioning and change tracking) are made and upgraded here,
# as the server's administrator through Tailscale SSH, with the T-SQL each build prints (orchestrator mesh schema --print,
# tickets db schema --print); then this machine's login gets its data rights and loses db_owner if it had it. Each is asked
# first with this machine's own login (--check), so a node already current costs no SSH.
function Ensure-MeshSchema {
    Step 'Shared database schema and rights'
    $due = @(
        Get-DueSchemaSql $OrchestratorCli @('mesh', 'schema') 'MindAttic.Mesh'
        Get-DueSchemaSql $TicketsCli @('db', 'schema') 'MindAttic.Tickets'
    ) | Where-Object { $_ }
    if (-not $due) { Done 'Shared database: schemas current (or not checked, as said above); this machine''s login holds data rights only.'; return }
    Say "Applying the schema on $Server as its administrator." 'Yellow'
    $sql = ($due -join "`n") + "`n" + (Get-NodeRightsSql "mesh_$Machine")
    $exit = Invoke-ServerSql $sql $null
    if ($exit -ne 0) { Fail "Couldn't apply the schema on $Server (exit $exit). Check that 'tailscale ssh root@$Server' works from here, then run this again." }
    Done "Shared database: schema applied on $Server; mesh_$Machine holds data rights only."
}

# The shared server's certificate, pinned (M.ORCH-T2635): the server's own certificate (tools/server/mesh-sql-tls, in
# /var/opt/mssql/tls) is copied here through Tailscale SSH (public half only), and `orchestrator mesh tls --apply` connects
# with this machine's login accepting only that certificate; on a match it pins it in both database.json files (Trust
# Server Certificate=False, Server Certificate=<file>). Until the server presents it (it loads its certificate when SQL
# Server starts) nothing changes and the connections stay encrypted but unverified, so this is safe to run at any time.
function Ensure-ServerCertificate {
    Step "Shared server certificate"
    $meshFile = Join-Path $env:APPDATA 'MindAttic\Mesh\database.json'
    if (-not (Test-Path $meshFile)) { Done 'Server certificate: no mesh connection here to pin it in.'; return }
    if (-not (Test-Path $OrchestratorCli)) { Say "$OrchestratorCli isn't installed; run this again with -Redeploy." 'Yellow'; return }
    Get-NativeOutput { & $OrchestratorCli mesh tls --help } | Out-Null
    if ($LASTEXITCODE -ne 0) { Say 'This build has no `orchestrator mesh tls` yet; run this again with -Redeploy to pin the server''s certificate.' 'Yellow'; return }
    if ((Get-Content $meshFile -Raw) -match 'Server ?Certificate=') {
        Get-NativeOutput { & $OrchestratorCli mesh tls } | Out-Null
        if ($LASTEXITCODE -eq 0) { Done "Server certificate: pinned, and $Server presents it."; return }
        Say "$Server doesn't present the certificate this machine pinned; fetching its current one." 'Yellow'
    }
    $pem = @(Get-NativeOutput { & $Tailscale ssh "root@$Server" cat /var/opt/mssql/tls/mssql.pem } -ShowStderr)
    if ($LASTEXITCODE -ne 0 -or -not ($pem -match 'BEGIN CERTIFICATE')) {
        Say "$Server has no certificate of its own yet (tools/server/mesh-sql-tls makes one). The connections stay encrypted, certificate not verified." 'Yellow'
        return
    }
    $cert = Join-Path $env:TEMP "mindattic-server-cert-$([guid]::NewGuid().ToString('N')).pem"
    try {
        [IO.File]::WriteAllText($cert, (($pem -join "`n") + "`n"), (New-Object Text.UTF8Encoding $false))
        $out = Get-NativeOutput { & $OrchestratorCli mesh tls --cert $cert --apply } -ShowStderr
        $exit = $LASTEXITCODE
    } finally { Remove-Item $cert -Force -ErrorAction SilentlyContinue }
    switch ($exit) {
        0 { Done "Server certificate: $($out -join ' ')" }
        2 { Say "$Server has its certificate but SQL Server hasn't started with it yet (restart it at a quiet moment, then run this again). The connections stay as they are." 'Yellow' }
        default { Say "Couldn't check $Server's certificate (``orchestrator mesh tls`` exit $exit); run this again once it answers." 'Yellow' }
    }
}

function Ensure-Hooks {
    Step 'Agent standard hooks'
    $file = Join-Path $Workspace 'mindattic-agent-standard\install-hooks.ps1'
    Invoke-Logged { powershell -NoProfile -ExecutionPolicy Bypass -File $file -WorkspaceRoot $Workspace }
    if ($LASTEXITCODE -ne 0) { Say "install-hooks.ps1 failed (exit $LASTEXITCODE); see $Log." 'Yellow' } else { Done 'Hooks installed.' }
}

# The gateway on this machine's Tailscale address (the gateway adds loopback itself). One already serving a network (the
# rig's, or a host VM's) is left as it is.
function Ensure-Gateway {
    Step 'Gateway'
    $settings = Join-Path $env:LOCALAPPDATA 'MindAttic\Orchestrator\settings.json'
    $gw = try { (Get-Content $settings -Raw | ConvertFrom-Json).Gateway } catch { $null }
    if ($gw -and $gw.Enabled -and $gw.Bind -and $gw.Bind -ne '127.0.0.1') { Done "Gateway: already on at $($gw.Bind), left as it is."; return }
    Get-NativeOutput { & $OrchestratorCli mesh serve --help } | Out-Null
    if ($LASTEXITCODE -eq 0) { Invoke-Logged { & $OrchestratorCli mesh serve } } else { Invoke-Logged { & $OrchestratorCli gateway on --bind $script:TailscaleIp } }
    if ($LASTEXITCODE -ne 0) { Say "The gateway didn't start (exit $LASTEXITCODE); see $Log." 'Yellow' } else { Done "Gateway: on at https://${script:TailscaleIp}:$GatewayPort and loopback." }
}

function Ensure-Dashboard {
    Step 'Dashboard and daemon'
    if (Get-Process -Name 'MindAttic.Orchestrator.Desktop' -ErrorAction SilentlyContinue) { Done 'Dashboard: running.'; return }
    if ($NonInteractive) {
        # Over SSH a process started here has no desktop and ends with the session: start it in this user's signed-in session.
        $task = 'MindAttic Orchestrator dashboard (node install)'
        $principal = New-ScheduledTaskPrincipal -UserId "$env:USERDOMAIN\$env:USERNAME" -LogonType Interactive
        Register-ScheduledTask -TaskName $task -Action (New-ScheduledTaskAction -Execute $OrchestratorExe) -Principal $principal -Force | Out-Null
        Start-ScheduledTask -TaskName $task
        Unregister-ScheduledTask -TaskName $task -Confirm:$false
        Done "Dashboard: started in $env:USERNAME's signed-in session (if nobody is signed in there, it starts at the next sign-in from the Start menu)."
        return
    }
    Start-Process $OrchestratorExe
    Done 'Dashboard: started (it runs the daemon).'
}

function Ensure-Mesh {
    Step 'Mesh'
    Get-NativeOutput { & $OrchestratorCli mesh join --help } | Out-Null
    if ($LASTEXITCODE -ne 0) { Done 'Mesh: this build has no `orchestrator mesh join` yet; this machine is registered by its daemon and joins once it does (run this again after updating).'; return }
    Invoke-Logged { & $OrchestratorCli mesh join }
    if ($LASTEXITCODE -ne 0) { Say "mesh join failed (exit $LASTEXITCODE); see $Log. Run this again to retry." 'Yellow' } else { Done 'Mesh: joined; every peer''s Team Wall shows this machine.' }
}

Say "MindAttic mesh node setup on $env:COMPUTERNAME as $env:USERDOMAIN\$env:USERNAME" 'Cyan'
Ensure-Tailscale
Resolve-SetupFolders -ChooseFolders:$ChooseFolders
# The Orchestrator installs into the Release folder, like every app (M.ORCH-T2669).
$OrchestratorCli = Join-Path $ReleaseFolder 'MindAttic.Orchestrator\Cli\orchestrator.exe'
$OrchestratorExe = Join-Path $ReleaseFolder 'MindAttic.Orchestrator\MindAttic.Orchestrator.Desktop.exe'
Resolve-SetupSource
Invoke-AdminPart
Mount-MappedDrives
Move-LogToTemp
Ensure-GitHub
Ensure-Claude
Ensure-NodeWorkspace
Ensure-LocalPackages
Ensure-NodeLogin
Ensure-NodeApps
Ensure-MeshSchema
Ensure-ServerCertificate
Ensure-Hooks
Ensure-Dashboard
Ensure-Gateway
Ensure-Mesh

Step 'Done'
$Summary | ForEach-Object { Say "  $_" 'Green' }
Say ''
Say 'Last step, by hand: sign each Claude login in on this machine (credentials never leave it). In the dashboard use each' 'Yellow'
Say 'login''s Sign in tab, or run: orchestrator login <email>   (orchestrator login lists them).' 'Yellow'
foreach ($login in @($Logins | ForEach-Object { $_ -split '[,; ]' } | Where-Object { $_ })) { Say "  orchestrator login $login" 'Yellow' }
Say "Log: $Log"
