<#
.SYNOPSIS
    One-click setup of a MindAttic Orchestrator mesh node: this computer, the next one, and every one after
    (docs/MESH_ARCHITECTURE.md b and g, M.ORCH-T2559). Double-click Setup-Node.cmd, or on a fresh PC run in PowerShell:

        irm https://raw.githubusercontent.com/mindattic/MindAttic.Orchestrator/main/setup-node.ps1 | iex

.DESCRIPTION
    Every step checks first and does only what is missing, so it is safe to run again, and safe on a machine that already
    runs everything (it skips what is there and never stops the daemon, the CLIs or the dashboard).

      1. Tailscale installed and signed in (stops with instructions if not).
      2. Administrator part (one UAC prompt): D: and R: (a spare disk, else a folder mapped at every boot), long paths, git,
         GitHub CLI, the .NET 10 SDK, Python 3, Node.js LTS (winget), and the gateway's port open on the Tailscale
         interface only.
      3. GitHub sign-in (a browser page), git settings, Claude Code.
      4. The workspace: the root repo (it carries mindattic-agent-standard), then every repo tagged wip, each through
         mindattic-agent-standard\clone-repo.ps1.
      5. C:\LocalNuGet filled by packing the library repos, when it has no packages.
      6. This machine's own SQL login on the shared server (mesh_<machine>), made through `tailscale ssh` (Tailscale's
         browser check is the owner's approval); its random password stays only on this machine, in the two database.json
         files under %APPDATA%\MindAttic. The Orchestrator's own store stays SQLite.
      7. MindAttic.Tickets, MindAttic.Orchestrator and MindAttic.Launcher deployed, each with its own run.ps1.
      8. The agent standard's hooks (install-hooks.ps1).
      9. The gateway on, bound to this machine's Tailscale address (and loopback), never every network.
     10. The dashboard started (it runs the daemon), the mesh joined when this build has `orchestrator mesh join`.
     11. The Claude logins: you sign each one in by hand on this machine. Credentials never leave it.

    The log is R:\MindAttic\Setup\setup-node.log. No secret is in this file: the repo is public.

.PARAMETER Workspace
    The workspace root. Leave it: D:\Projects\MindAttic is built into the apps.
.PARAMETER Server
    The shared SQL Server's Tailscale machine name.
.PARAMETER CoreOnly
    Clone only the core repos, not every repo tagged wip.
.PARAMETER Redeploy
    Run the three apps' run.ps1 even when they are installed already.
#>
[CmdletBinding()]
param(
    [string]$Workspace = 'D:\Projects\MindAttic',
    [string]$Server = 'mindattic-01',
    [switch]$CoreOnly,
    [switch]$Redeploy,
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
$Feed = 'C:\LocalNuGet'
$GatewayPort = 7443
$CoreRepos = @('MindAttic.Vault', 'MindAttic.Tickets', 'MindAttic.Launcher', 'MindAttic.Orchestrator')
$OrchestratorCli = 'C:\Apps\MindAttic.Orchestrator\Cli\orchestrator.exe'
$OrchestratorExe = 'C:\Apps\MindAttic.Orchestrator\MindAttic.Orchestrator.Desktop.exe'
$Tailscale = Join-Path $env:ProgramFiles 'Tailscale\tailscale.exe'
$Machine = ($env:COMPUTERNAME.ToLowerInvariant() -replace '[^a-z0-9]', '_')
$Summary = New-Object System.Collections.Generic.List[string]
function Done([string]$text) { $Summary.Add($text); Say $text 'Green' }

# ---------------------------------------------------------------------------------------------------------------------
# Administrator part (elevated child)
# ---------------------------------------------------------------------------------------------------------------------

function Invoke-AdminPhase {
    Step 'Administrator part'
    Ensure-DDrive
    Ensure-RDrive
    Set-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\FileSystem' -Name LongPathsEnabled -Value 1 -Type DWord
    Ensure-Winget
    Install-Package 'Git.Git' 'git'
    Install-Package 'GitHub.cli' 'GitHub CLI'
    Install-Package 'Microsoft.DotNet.SDK.10' '.NET 10 SDK'
    Install-Package 'OpenJS.NodeJS.LTS' 'Node.js LTS'
    Install-Package 'Python.Python.3.13' 'Python 3' '/quiet InstallAllUsers=1 PrependPath=1 Include_launcher=1'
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
    try { return (& $Tailscale status --json 2>$null | Out-String | ConvertFrom-Json) } catch { return $null }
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
    foreach ($c in 'git', 'gh', 'dotnet', 'node', 'python') { if (-not (Has $c)) { return $true } }
    if (-not (Test-Path $Feed)) { return $true }
    if (-not (Get-NetFirewallRule -DisplayName 'MindAttic Orchestrator gateway (Tailscale)' -ErrorAction SilentlyContinue)) { return $true }
    return $false
}

function Invoke-AdminPart {
    $self = $PSCommandPath
    $adminArgs = "-NoProfile -ExecutionPolicy Bypass -File `"$self`" -AdminPhase -ForUser `"$env:USERDOMAIN\$env:USERNAME`""
    if (Test-Admin) { Invoke-AdminPhase; return }
    if (-not (Test-AdminWork)) { Step 'Administrator part'; Done 'Administrator part: nothing to do (drives, long paths, tools and firewall rule are in place).'; return }
    Say 'Asking for administrator rights once (a UAC prompt).' 'Yellow'
    $p = Start-Process powershell.exe -Verb RunAs -ArgumentList $adminArgs -Wait -PassThru
    if ($p.ExitCode -ne 0) { Fail "The administrator part failed (exit $($p.ExitCode)); see $Log." }
    Update-PathFromRegistry
}

function Move-LogToR {
    $target = 'R:\MindAttic\Setup'
    $null = New-Item -ItemType Directory -Force -Path $target
    $newLog = Join-Path $target 'setup-node.log'
    if (Test-Path $Log) { Get-Content $Log | Add-Content -Path $newLog -Encoding UTF8; Remove-Item $Log -Force }
    $script:Log = $newLog
}

function Ensure-GitHub {
    Step 'git and GitHub'
    & git config --global core.longpaths true
    & gh auth status 2>$null | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Say 'Sign in to GitHub (a browser page opens; use the account that can push to the mindattic repos).' 'Yellow'
        Invoke-Native 'gh auth login' { gh auth login --hostname github.com --git-protocol https --web }
    }
    & gh auth setup-git | Out-Null
    $login = (& gh api user --jq .login) 2>$null
    if (-not (& git config --global user.name)) { & git config --global user.name $login }
    if (-not (& git config --global user.email)) {
        $email = (& gh api user --jq .email) 2>$null
        if ($email) { & git config --global user.email $email }
    }
    Done "GitHub: $login"
}

function Ensure-NodeWorkspace {
    Step "Workspace $Workspace"
    if (-not (Test-Path (Join-Path $Workspace '.git'))) {
        if ((Test-Path $Workspace) -and (Get-ChildItem $Workspace -Force | Select-Object -First 1)) {
            Fail "$Workspace exists, isn't empty and isn't the workspace repo. Move it aside and run this again."
        }
        $null = New-Item -ItemType Directory -Force -Path (Split-Path $Workspace -Parent)
        Say '  cloning the workspace root (with mindattic-agent-standard)'
        Invoke-Native 'git clone (workspace root)' { git clone -q 'https://github.com/mindattic/codex-standard.git' $Workspace }
    }
    $clone = Join-Path $Workspace 'mindattic-agent-standard\clone-repo.ps1'
    $names = if ($CoreOnly) { $CoreRepos } else {
        @($CoreRepos) + @(& gh repo list mindattic --topic wip --limit 1000 --json name --jq '.[].name' 2>$null) | Select-Object -Unique
    }
    $cloned = 0
    foreach ($name in $names) {
        if (-not $name -or (Test-Path (Join-Path $Workspace "$name\.git"))) { continue }
        Say "  cloning $name"
        & powershell -NoProfile -ExecutionPolicy Bypass -File $clone -Repo $name -WorkspaceRoot $Workspace -NoRestartLauncher *>> $Log
        if ($LASTEXITCODE -ne 0) { Say "  $name didn't clone (see $Log); run this again to retry." 'Yellow' } else { $cloned++ }
    }
    Done "Workspace: $cloned repo(s) cloned, $(@($names).Count) wanted."
}

# The apps build against packages in C:\LocalNuGet. A machine that has none packs the library repos into it; a library whose
# own dependencies aren't packed yet fails and is retried on the next pass.
# The shared server keeps a copy of the package feed (M.ORCH-T2597): a node that has packages adds the ones the server
# lacks, and a fresh node copies the server's before falling back to packing. Both go through Tailscale SSH, which the
# login step needs anyway. tar runs under cmd so the stream stays binary (PowerShell 5.1 would re-encode a pipe).
$ServerFeed = '/var/opt/mindattic/nuget'
function Get-ServerFeedNames {
    $names = & $Tailscale ssh "root@$Server" "mkdir -p $ServerFeed && cd $ServerFeed && find . -type f | sed 's#^\./##'" 2>$null
    if ($LASTEXITCODE -ne 0) { return $null }
    @($names | Where-Object { $_ })
}
function Publish-LocalPackages {
    $server = Get-ServerFeedNames
    if ($null -eq $server) { Say "  couldn't reach $Server to share the package feed; skipped." 'Yellow'; return }
    $local = @(Get-ChildItem $Feed -Recurse -File | ForEach-Object { $_.FullName.Substring($Feed.Length + 1).Replace('\', '/') })
    $missing = @($local | Where-Object { $server -notcontains $_ })
    if (-not $missing.Count) { Say "  the server's package feed is up to date ($($local.Count) files)."; return }
    $list = Join-Path $env:TEMP 'mindattic-feed-upload.txt'
    [IO.File]::WriteAllLines($list, $missing)
    cmd /c "tar -C `"$Feed`" -cf - -T `"$list`" | `"$Tailscale`" ssh root@$Server `"tar -C $ServerFeed -xf -`""
    if ($LASTEXITCODE -eq 0) { Say "  shared $($missing.Count) package file(s) with $Server." } else { Say "  sharing the package feed with $Server failed (exit $LASTEXITCODE)." 'Yellow' }
    Remove-Item $list -ErrorAction SilentlyContinue
}
function Get-ServerPackages {
    $server = Get-ServerFeedNames
    if (-not $server -or -not $server.Count) { return $false }
    $null = New-Item -ItemType Directory -Force -Path $Feed
    Say "  copying $($server.Count) package file(s) from $Server"
    cmd /c "`"$Tailscale`" ssh root@$Server `"tar -C $ServerFeed -cf - .`" | tar -C `"$Feed`" -xf -"
    return ($LASTEXITCODE -eq 0 -and (Get-ChildItem $Feed -Filter *.nupkg -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1))
}

function Ensure-LocalPackages {
    Step 'Local packages'
    if (Get-ChildItem $Feed -Filter *.nupkg -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1) { Say "$Feed has packages."; Publish-LocalPackages; return }
    if (Get-ServerPackages) { Done "Local packages: $(@(Get-ChildItem $Feed -Filter *.nupkg -Recurse).Count) copied from $Server."; return }
    $list = Join-Path $Workspace 'docs\workspace-repos.json'
    $libs = @((Get-Content $list -Raw | ConvertFrom-Json).Repos | Where-Object { $_.Kind -eq 'library' } | ForEach-Object { Join-Path $Workspace $_.Name } |
        Where-Object { Get-ChildItem $_ -Filter *.sln* -ErrorAction SilentlyContinue | Select-Object -First 1 })
    for ($pass = 1; $pass -le 3 -and $libs.Count -gt 0; $pass++) {
        $left = @()
        foreach ($lib in $libs) {
            $sln = (Get-ChildItem $lib -Filter *.sln* | Select-Object -First 1).FullName
            & dotnet pack $sln -c Release -o $Feed *>> $Log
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

function Write-JsonFile([string]$path, $value) {
    $null = New-Item -ItemType Directory -Force -Path (Split-Path $path -Parent)
    [IO.File]::WriteAllText($path, ($value | ConvertTo-Json), (New-Object Text.UTF8Encoding $false))
}

# This machine's own SQL login on the shared server, made with the server's admin connection through Tailscale SSH (its browser
# check is the owner saying yes). The admin password never leaves the server; this machine's password never leaves this machine.
function Ensure-NodeLogin {
    Step "Shared database login on $Server"
    $meshFile = Join-Path $env:APPDATA 'MindAttic\Mesh\database.json'
    $ticketsFile = Join-Path $env:APPDATA 'MindAttic\MindAttic.Tickets\database.json'
    $have = { param($f) (Test-Path $f) -and ((Get-Content $f -Raw | ConvertFrom-Json).SqlServer) }
    if ((& $have $meshFile) -and (& $have $ticketsFile)) { Done 'Shared database: this machine has its login already.'; return }

    $address = (& $Tailscale ip -4 $Server 2>$null | Select-Object -First 1)
    if (-not $address) { Fail "$Server isn't on this tailnet (tailscale ip -4 $Server found nothing)." }
    $login = "mesh_$Machine"
    $password = New-SqlPassword
    $grant = { param($db) "USE [$db]; IF USER_ID(N'$login') IS NULL CREATE USER [$login] FOR LOGIN [$login]; ALTER ROLE db_owner ADD MEMBER [$login];" }
    $sql = "IF SUSER_ID(N'$login') IS NULL CREATE LOGIN [$login] WITH PASSWORD = N'$password'; ELSE ALTER LOGIN [$login] WITH PASSWORD = N'$password'; " +
        (& $grant 'MindAttic.Mesh') + ' ' + (& $grant 'MindAttic.Tickets')
    $bash = @"
set -e
CS=`$(grep -m1 '^ConnectionStrings__Gadfly=' /etc/gadfly/env)
USR=`$(printf '%s' "`$CS" | sed -E 's/.*(User ID|UID)=([^;]*).*/\2/I')
export SQLCMDPASSWORD=`$(printf '%s' "`$CS" | sed -E 's/.*Password=([^;]*).*/\1/I')
SQLCMD=`$(command -v sqlcmd || ls /opt/mssql-tools18/bin/sqlcmd /opt/mssql-tools/bin/sqlcmd 2>/dev/null | head -1)
"`$SQLCMD" -S "`$(tailscale ip -4 | head -1),1433" -U "`$USR" -C -b -Q "$sql"
"@
    # Sent as base64 in the command line: piping from PowerShell 5.1 into ssh adds a byte-order mark.
    $b64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes(($bash -replace "`r`n", "`n")))
    Say "Making SQL login $login on $Server through Tailscale SSH (approve the browser check if one opens)." 'Yellow'
    & $Tailscale ssh "root@$Server" "echo $b64 | base64 -d | bash" 2>&1 | ForEach-Object { if ("$_" -notmatch 'Password') { Say "  $_" } }
    if ($LASTEXITCODE -ne 0) {
        Fail "Couldn't make the SQL login on $Server (exit $LASTEXITCODE). Check that 'tailscale ssh root@$Server' works from here, then run this again."
    }
    $cs = { param($db, $app) "Data Source=tcp:$address,1433;Initial Catalog=$db;User ID=$login;Password=$password;Connect Timeout=30;Encrypt=True;Trust Server Certificate=True;Application Name=$app" }
    Write-JsonFile $meshFile ([ordered]@{ SqlServer = (& $cs 'MindAttic.Mesh' 'MindAttic.Orchestrator.Mesh'); Machine = $Machine; Server = $Server; ServerAddress = $address })
    Write-JsonFile $ticketsFile ([ordered]@{ SqlServer = (& $cs 'MindAttic.Tickets' 'MindAttic.Tickets') })
    Done "Shared database: login $login made; its connection is in $meshFile and $ticketsFile."
}

function Ensure-NodeApps {
    Step 'Apps (each with its own run.ps1)'
    if ((Test-Path $OrchestratorCli) -and -not $Redeploy) { Done 'Apps: installed already (-Redeploy runs their run.ps1 again).'; return }
    foreach ($repo in 'MindAttic.Tickets', 'MindAttic.Orchestrator', 'MindAttic.Launcher') { Install-App $repo }
    Update-PathFromRegistry
    if (-not (Test-Path $OrchestratorCli)) { Fail "The Orchestrator CLI isn't at $OrchestratorCli after its run.ps1." }
    Done 'Apps: MindAttic.Tickets, MindAttic.Orchestrator and MindAttic.Launcher deployed.'
}

function Ensure-Hooks {
    Step 'Agent standard hooks'
    $file = Join-Path $Workspace 'mindattic-agent-standard\install-hooks.ps1'
    & powershell -NoProfile -ExecutionPolicy Bypass -File $file -WorkspaceRoot $Workspace *>> $Log
    if ($LASTEXITCODE -ne 0) { Say "install-hooks.ps1 failed (exit $LASTEXITCODE); see $Log." 'Yellow' } else { Done 'Hooks installed.' }
}

# The gateway on this machine's Tailscale address (the gateway adds loopback itself). One already serving a network (the
# rig's, or a host VM's) is left as it is.
function Ensure-Gateway {
    Step 'Gateway'
    $settings = Join-Path $env:LOCALAPPDATA 'MindAttic\Orchestrator\settings.json'
    $gw = try { (Get-Content $settings -Raw | ConvertFrom-Json).Gateway } catch { $null }
    if ($gw -and $gw.Enabled -and $gw.Bind -and $gw.Bind -ne '127.0.0.1') { Done "Gateway: already on at $($gw.Bind), left as it is."; return }
    & $OrchestratorCli mesh serve --help *> $null
    if ($LASTEXITCODE -eq 0) { & $OrchestratorCli mesh serve *>> $Log } else { & $OrchestratorCli gateway on --bind $script:TailscaleIp *>> $Log }
    if ($LASTEXITCODE -ne 0) { Say "The gateway didn't start (exit $LASTEXITCODE); see $Log." 'Yellow' } else { Done "Gateway: on at https://${script:TailscaleIp}:$GatewayPort and loopback." }
}

function Ensure-Dashboard {
    Step 'Dashboard and daemon'
    if (Get-Process -Name 'MindAttic.Orchestrator.Desktop' -ErrorAction SilentlyContinue) { Done 'Dashboard: running.'; return }
    Start-Process $OrchestratorExe
    Done 'Dashboard: started (it runs the daemon).'
}

function Ensure-Mesh {
    Step 'Mesh'
    & $OrchestratorCli mesh join --help *> $null
    if ($LASTEXITCODE -ne 0) { Done 'Mesh: this build has no `orchestrator mesh join` yet; this machine is registered by its daemon and joins once it does (run this again after updating).'; return }
    & $OrchestratorCli mesh join *>> $Log
    if ($LASTEXITCODE -ne 0) { Say "mesh join failed (exit $LASTEXITCODE); see $Log. Run this again to retry." 'Yellow' } else { Done 'Mesh: joined; every peer''s Team Wall shows this machine.' }
}

Say "MindAttic mesh node setup on $env:COMPUTERNAME as $env:USERDOMAIN\$env:USERNAME" 'Cyan'
Ensure-Tailscale
Invoke-AdminPart
Mount-MappedDrives
Move-LogToR
Ensure-GitHub
Ensure-Claude
Ensure-NodeWorkspace
Ensure-LocalPackages
Ensure-NodeLogin
Ensure-NodeApps
Ensure-Hooks
Ensure-Dashboard
Ensure-Gateway
Ensure-Mesh

Step 'Done'
$Summary | ForEach-Object { Say "  $_" 'Green' }
Say ''
Say 'Last step, by hand: sign each Claude login in on this machine (credentials never leave it). In the dashboard use each' 'Yellow'
Say 'login''s Sign in tab, or run: orchestrator login <email>   (orchestrator login lists them).' 'Yellow'
Say "Log: $Log"
