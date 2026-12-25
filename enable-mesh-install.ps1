<#
.SYNOPSIS
    Lets the other mesh machines install and update this PC (M.ORCH-T2628). Run once; it asks for the one UAC prompt itself.
    The usual way in is `orchestrator node invite <this machine's tailnet name>` on a mesh node, which Taildrops
    Allow-<that node>-Now.cmd here to double-click (M.ORCH-T2732); after it, `orchestrator node install <this machine's
    tailnet name>` on that node does the rest of the setup over SSH.

.DESCRIPTION
    - Windows' OpenSSH Server, installed and started, listening only on this machine's Tailscale IPv4 address (read from
      `tailscale ip -4` now, and again at every start and sign-in by a scheduled task that updates it when it changes).
    - Key sign-in only (PasswordAuthentication no). The one key let in is the mesh install key's public half, in
      C:\ProgramData\ssh\administrators_authorized_keys, readable by Administrators and SYSTEM only. Whoever holds its
      private half is an administrator here: it stays DPAPI-sealed on the machine that made it.
    - Inbound TCP 22 allowed only from 100.64.0.0/10 on the Tailscale interface; Windows' own allow-all OpenSSH rule is
      turned off.
    The public key comes from -PublicKey, or from a mesh node's gateway (-FromNode <its tailnet name>, /mesh/install-key).
    -Disable undoes all of it: the key removed, sshd stopped and disabled, the firewall rule and the task removed.
    No secret and no address is in this file: the repo is public.

.PARAMETER FromNode
    A mesh node's tailnet name; its gateway serves the mesh install public key.
.PARAMETER PublicKey
    The mesh install public key itself (one ssh-ed25519 line), instead of -FromNode.
.PARAMETER Disable
    Turn remote install off on this PC.
.PARAMETER WaitSeconds
    How long the start/sign-in re-check waits for Tailscale to have an address (default 120).
.PARAMETER UpdateListenAddress
    Internal: the scheduled re-check.
#>
[CmdletBinding()]
param(
    [string]$FromNode,
    [string]$PublicKey,
    [switch]$Disable,
    [int]$WaitSeconds = 120,
    [switch]$UpdateListenAddress
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$LogDir = 'C:\MindAttic-Setup'
$null = New-Item -ItemType Directory -Force -Path $LogDir
$Log = Join-Path $LogDir 'enable-mesh-install.log'
$Tailscale = Join-Path $env:ProgramFiles 'Tailscale\tailscale.exe'
$SshDir = Join-Path $env:ProgramData 'ssh'
$Config = Join-Path $SshDir 'sshd_config'
$Keys = Join-Path $SshDir 'administrators_authorized_keys'
$Rule = 'MindAttic mesh install SSH (Tailscale)'
$Task = 'MindAttic mesh install SSH address'
$Installed = Join-Path $env:ProgramData 'MindAttic\enable-mesh-install.ps1'
$KeyComment = 'mindattic-mesh-install'
$GatewayPort = 7443

function Say([string]$text, [string]$color = 'Gray') {
    $line = "[{0:HH:mm:ss}] {1}" -f (Get-Date), $text
    Write-Host $line -ForegroundColor $color
    Add-Content -Path $Log -Value $line -Encoding UTF8
}
function Fail([string]$text) { Say "FAILED: $text" 'Red'; throw $text }

function Test-Admin {
    (New-Object Security.Principal.WindowsPrincipal ([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Get-TailscaleIp {
    if (-not (Test-Path $Tailscale)) { return $null }
    $ErrorActionPreference = 'Continue'
    @(& $Tailscale ip -4 2>$null | Where-Object { $_ -match '^\d+\.\d+\.\d+\.\d+$' })[0]
}

# Only the Administrators group and SYSTEM, nothing inherited: sshd refuses the file otherwise, and anyone else able to write
# it could let themselves in as an administrator.
function Set-AdminOnlyAcl([string]$path) {
    & icacls $path /inheritance:r /grant '*S-1-5-32-544:F' /grant '*S-1-5-18:F' | Out-Null
    if ($LASTEXITCODE -ne 0) { Fail "Couldn't restrict $path to Administrators and SYSTEM (icacls exit $LASTEXITCODE)." }
}

# ListenAddress and PasswordAuthentication set at the top of sshd_config (before any Match block), every older line of
# either removed. Returns whether the file changed.
function Set-SshdConfig([string]$ip) {
    $lines = @(Get-Content $Config)
    $kept = @($lines | Where-Object { $_ -notmatch '^\s*#?\s*(ListenAddress|PasswordAuthentication|PubkeyAuthentication)\b' -and $_ -notmatch '^# MindAttic mesh install' })
    $new = @('# MindAttic mesh install (enable-mesh-install.ps1): Tailscale address only, keys only.', "ListenAddress $ip",
        'PasswordAuthentication no', 'PubkeyAuthentication yes') + $kept
    if (($new -join "`n") -eq ($lines -join "`n")) { return $false }
    [IO.File]::WriteAllLines($Config, [string[]]$new, (New-Object Text.UTF8Encoding $false))
    $true
}

function Get-MeshPublicKey {
    if ($PublicKey) { $key = $PublicKey.Trim() }
    elseif ($FromNode) {
        $ErrorActionPreference = 'Continue'
        $ip = @(& $Tailscale ip -4 $FromNode 2>$null)[0]
        $ErrorActionPreference = 'Stop'
        if (-not $ip) { Fail "$FromNode isn't on this tailnet (tailscale ip -4 $FromNode found nothing)." }
        # The gateway's certificate is its own self-signed one; the tailnet's WireGuard tunnel already proves which machine
        # answers, so the certificate isn't checked here. Only a public key travels. curl.exe (Windows 10/11) first: Windows
        # PowerShell 5.1's Invoke-WebRequest drops the connection to the gateway on send (M.ORCH-T2732).
        $url = "https://${ip}:$GatewayPort/mesh/install-key"
        $curl = Join-Path $env:SystemRoot 'System32\curl.exe'
        if (Test-Path $curl) {
            $ErrorActionPreference = 'Continue'
            $fetched = (& $curl -sk --fail --max-time 30 $url 2>$null) -join "`n"
            $curlExit = $LASTEXITCODE
            $ErrorActionPreference = 'Stop'
            if ($curlExit -eq 0 -and $fetched) { $key = $fetched.Trim() }
        }
        if (-not $key) {
            [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
            [Net.ServicePointManager]::ServerCertificateValidationCallback = { $true }
            try { $key = (Invoke-WebRequest $url -UseBasicParsing).Content.Trim() }
            catch { Fail "Couldn't fetch the install key from $FromNode's gateway ($($_.Exception.Message)). Is its gateway on, and has it run orchestrator node install-key?" }
            finally { [Net.ServicePointManager]::ServerCertificateValidationCallback = $null }
        }
    } else { Fail 'Give -FromNode <a mesh node''s tailnet name> or -PublicKey <the mesh install public key>.' }
    if ($key -notmatch '^ssh-ed25519 [A-Za-z0-9+/]+={0,2}( [\w.@-]+)?$') { Fail "That isn't an ssh-ed25519 public key: $key" }
    $key
}

function Install-Self {
    # The scheduled task runs this copy as SYSTEM, so only administrators may change it.
    $dir = Split-Path $Installed -Parent
    $null = New-Item -ItemType Directory -Force -Path $dir
    if ($PSCommandPath -ne $Installed) { Copy-Item $PSCommandPath $Installed -Force }
    Set-AdminOnlyAcl $Installed
    & icacls $Installed /grant '*S-1-5-32-545:RX' | Out-Null
    $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -ExecutionPolicy Bypass -File `"$Installed`" -UpdateListenAddress -WaitSeconds $WaitSeconds"
    $triggers = @((New-ScheduledTaskTrigger -AtStartup), (New-ScheduledTaskTrigger -AtLogOn))
    $principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
    Register-ScheduledTask -TaskName $Task -Action $action -Trigger $triggers -Principal $principal -Force | Out-Null
}

# The start/sign-in re-check: waits for Tailscale's address, moves sshd onto it when it changed, and starts sshd (it can't
# start at boot before Tailscale has the address it listens on).
function Update-Listen {
    $deadline = (Get-Date).AddSeconds($WaitSeconds)
    while (-not ($ip = Get-TailscaleIp) -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 5 }
    if (-not $ip) { Say "Tailscale has no address after ${WaitSeconds}s; sshd left as it is." 'Yellow'; return }
    $changed = Set-SshdConfig $ip
    if ($changed) { Say "sshd now listens on $ip."; Restart-Service sshd }
    elseif ((Get-Service sshd).Status -ne 'Running') { Start-Service sshd }
}

function Disable-MeshInstall {
    if (Test-Path $Keys) {
        $rest = @(Get-Content $Keys | Where-Object { $_ -and $_ -notmatch [regex]::Escape($KeyComment) })
        if ($rest.Count) { [IO.File]::WriteAllLines($Keys, [string[]]$rest); Set-AdminOnlyAcl $Keys } else { Remove-Item $Keys -Force }
        Say 'The mesh install key is removed.'
    }
    Get-NetFirewallRule -DisplayName $Rule -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    Unregister-ScheduledTask -TaskName $Task -Confirm:$false -ErrorAction SilentlyContinue
    if (Get-Service sshd -ErrorAction SilentlyContinue) { Set-Service sshd -StartupType Disabled; Stop-Service sshd -Force }
    Say 'Remote install is off: sshd stopped and disabled, its firewall rule and re-check task removed.' 'Green'
}

# A member's own machine in the mesh (docs/MESH_ARCHITECTURE.md section l, M.ORCH-T5007) takes no installs from another machine, so its
# install key is never authorized. Whose it is, is in the signed node certificate of whichever Windows user joined it; elevated,
# this may run as another one. One that can't be read counts as a member's.
function Get-NodeKeeper {
    $profiles = Split-Path $env:PUBLIC -Parent
    foreach ($file in @(Get-ChildItem -Path (Join-Path $profiles '*\AppData\Local\MindAttic\Orchestrator\mesh\node.cer') -Force -ErrorAction SilentlyContinue)) {
        try {
            $cert = New-Object Security.Cryptography.X509Certificates.X509Certificate2 (,[IO.File]::ReadAllBytes($file.FullName))
            $san = $cert.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.17' }
            if ($san -and [Text.Encoding]::ASCII.GetString($san.RawData) -match 'mindattic-mesh://[^/]+/keeper/([!->@-~]+)') { return [Uri]::UnescapeDataString($Matches[1]) }
        } catch { return "someone ($($file.FullName) can't be read)" }
    }
    $null
}

function Enable-MeshInstall {
    $keeper = Get-NodeKeeper
    if ($keeper) { Fail "This is $keeper's own machine in the mesh: only they install or update anything on it, so remote install stays off." }
    $ip = Get-TailscaleIp
    if (-not $ip) { Fail 'Tailscale must be installed and signed in first (https://tailscale.com/download/windows), then run this again.' }
    $key = Get-MeshPublicKey

    $cap = Get-WindowsCapability -Online | Where-Object { $_.Name -like 'OpenSSH.Server*' } | Select-Object -First 1
    if (-not $cap) { Fail 'This Windows has no OpenSSH Server capability.' }
    if ($cap.State -ne 'Installed') { Say 'Installing the OpenSSH Server (Windows capability)...'; Add-WindowsCapability -Online -Name $cap.Name | Out-Null }
    # Its first start writes sshd_config and the host keys.
    if (-not (Test-Path $Config)) { Start-Service sshd; Stop-Service sshd }

    $null = Set-SshdConfig $ip
    $existing = if (Test-Path $Keys) { @(Get-Content $Keys | Where-Object { $_ -and $_ -notmatch [regex]::Escape($KeyComment) }) } else { @() }
    [IO.File]::WriteAllLines($Keys, [string[]](@($existing) + $key))
    Set-AdminOnlyAcl $Keys

    Get-NetFirewallRule -Name 'OpenSSH-Server-In-TCP' -ErrorAction SilentlyContinue | Disable-NetFirewallRule
    Get-NetFirewallRule -DisplayName $Rule -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    New-NetFirewallRule -DisplayName $Rule -Direction Inbound -Action Allow -Protocol TCP -LocalPort 22 -RemoteAddress '100.64.0.0/10' -InterfaceAlias 'Tailscale' | Out-Null

    Set-Service sshd -StartupType Automatic
    Restart-Service sshd
    Install-Self
    Say "Remote install is on: sshd on ${ip}:22 (Tailscale only, key only), the mesh install key authorized." 'Green'
    Say "From any mesh node: orchestrator node install $env:COMPUTERNAME --check, then orchestrator node install $env:COMPUTERNAME [options]." 'Green'
    Say "To turn it off: enable-mesh-install.cmd -Disable (or orchestrator node install $env:COMPUTERNAME --disable)." 'Gray'
}

# Not elevated: the one UAC prompt, re-running this file with the same parameters, each one quoted so a value with spaces
# (-PublicKey 'ssh-ed25519 AAAA... comment') stays one argument.
if (-not (Test-Admin)) {
    if ($UpdateListenAddress) { Fail 'The re-check runs as SYSTEM.' }
    $argList = @('-NoProfile', '-NoExit', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"")
    foreach ($p in $PSBoundParameters.GetEnumerator()) {
        if ($p.Value -is [Management.Automation.SwitchParameter]) { if ($p.Value) { $argList += "-$($p.Key)" } }
        else { $argList += "-$($p.Key)"; $argList += "`"$($p.Value)`"" }
    }
    try { Start-Process powershell.exe -Verb RunAs -ArgumentList ($argList -join ' ') }
    catch { Fail "Administrator rights are needed; the prompt was declined ($($_.Exception.Message))." }
    exit 0
}
try {
    if ($UpdateListenAddress) { Update-Listen }
    elseif ($Disable) { Disable-MeshInstall }
    else { Enable-MeshInstall }
} catch { Say $_.Exception.Message 'Red'; exit 1 }
