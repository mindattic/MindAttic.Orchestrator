#Requires -Version 5.1
<#
.SYNOPSIS
    Nightly backup of the mesh's shared databases (M.ORCH-T2594): pulls a fresh native backup of MindAttic.Tickets and
    MindAttic.Mesh from the shared server over the tailnet and keeps the last -KeepDays days on this machine (by default
    the Vault setting MeshBackupKeepDays from the Orchestrator's settings.json, else 14).

.DESCRIPTION
    The shared server runs a key-only sshd on its tailnet address (port 2222) whose only command, forced for this
    machine's backup key, backs up one database and streams the .bak to stdout. No Tailscale SSH browser check is
    involved, so the Scheduler can run this unattended. Every pulled file is checked with RESTORE VERIFYONLY against the
    local SQL Server when one is installed.

    It also pulls the server's log backups (M.ORCH-T2634) into the log subfolder, every one stamped after the newest
    already here, and sets the server's log backup interval (-LogMinutes, by default the setting meshLogBackupMinutes,
    else 15) and how long the server keeps them (-KeepDays). -LogsOnly skips the full backups, for the frequent pull.

    The server is found by its tailnet name (MagicDNS); no address is written here (this repo is public).

    When the shared databases live on a Windows node instead (M.ORCH-T2720; -SourceKind Auto decides it from
    %APPDATA%\MindAttic\Mesh\database.json naming a server other than -Server), there is no forced command to call: the host's
    mesh-backup-log.ps1 backs up and sends every new full and log backup, and the row counts after each log backup, to every
    other mesh member over its mesh link (M.ORCH-T5189), or through Taildrop while mesh.transport is tailscale. This collects them
    with orchestrator mesh collect (or tailscale file get), files the .bak in -Dest and the .trn in
    its log subfolder, verifies each .bak and prunes as above. On the host itself it does nothing.

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\mesh-backup-pull.ps1
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\mesh-backup-pull.ps1 -LogsOnly
#>
param(
    [string]$Server = 'mindattic-01',
    [int]$Port = 2222,
    [string]$Key = (Join-Path $env:USERPROFILE '.ssh\mesh-backup'),
    [string]$Dest,
    [int]$KeepDays = 14,
    [int]$LogMinutes = 15,
    [int]$SshTimeoutSeconds = 1800,
    [int]$CollectTimeoutSeconds = 600,
    [switch]$LogsOnly,
    [ValidateSet('Auto', 'Linux', 'Windows')]
    [string]$SourceKind = 'Auto'
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'mesh-backup-common.ps1')
# Default: Backup\MindAttic\mesh under the Temp folder chosen at setup (R:\Backup\MindAttic\mesh on the rig), resolved by
# the workspace's shared\paths.ps1 when it is there.
if (-not $Dest) {
    $paths = Get-MeshPathsScript
    $temp = if (Test-Path $paths) { . $paths; Get-MindAtticTemp } elseif ($env:MINDATTIC_TEMP) { $env:MINDATTIC_TEMP } else { 'R:\' }
    $Dest = Join-Path $temp 'Backup\MindAttic\mesh'
}
# The Vault settings MeshBackupKeepDays and MeshLogBackupMinutes, as the Orchestrator writes them to its settings.json,
# unless given as parameters.
$settings = Join-Path $env:LOCALAPPDATA 'MindAttic\Orchestrator\settings.json'
try { $saved = Get-Content $settings -Raw -EA Stop | ConvertFrom-Json } catch { $saved = $null }
if ($saved -and -not $PSBoundParameters.ContainsKey('KeepDays') -and $saved.meshBackupKeepDays -is [ValueType] -and [int]$saved.meshBackupKeepDays -ge 1) {
    $KeepDays = [int]$saved.meshBackupKeepDays
}
if ($saved -and -not $PSBoundParameters.ContainsKey('LogMinutes') -and $saved.meshLogBackupMinutes -is [ValueType] -and [int]$saved.meshLogBackupMinutes -ge 1) {
    $LogMinutes = [int]$saved.meshLogBackupMinutes
}
if ($saved -and -not $PSBoundParameters.ContainsKey('SshTimeoutSeconds') -and $saved.meshBackupSshTimeoutSeconds -is [ValueType] -and [int]$saved.meshBackupSshTimeoutSeconds -ge 30) {
    $SshTimeoutSeconds = [int]$saved.meshBackupSshTimeoutSeconds
}
$logDir = Join-Path $Dest 'log'
New-Item -ItemType Directory -Force $logDir | Out-Null
$log = Join-Path $Dest 'mesh-backup.log'
function Log($text) { $line = '{0:yyyy-MM-dd HH:mm:ss}  {1}' -f (Get-Date), $text; Add-Content -Path $log -Value $line; Write-Host $line }
function Invoke-Forced([string]$Command, [string]$OutFile, [string]$ErrFile) {
    # cmd redirection keeps the stream binary-clean (PowerShell 5.1 would re-encode it). Every call is bounded (M.ORCH-T2678):
    # ssh itself gives up on a dead link (ConnectTimeout, ServerAlive*), and a call still running after -SshTimeoutSeconds
    # (the Vault setting MeshBackupSshTimeoutSeconds, else 1800) is killed with its children and fails the whole run, so a hung
    # ssh cannot hold the scheduled task.
    $line = "ssh -p $Port -i `"$Key`" -o BatchMode=yes -o ConnectTimeout=30 -o ServerAliveInterval=30 -o ServerAliveCountMax=4 -o StrictHostKeyChecking=accept-new root@$Server $Command > `"$OutFile`" 2> `"$ErrFile`""
    $p = Start-Process -FilePath "$env:SystemRoot\System32\cmd.exe" -ArgumentList "/c `"$line`"" -WindowStyle Hidden -PassThru
    if (-not $p.WaitForExit($SshTimeoutSeconds * 1000)) {
        & taskkill.exe /PID $p.Id /T /F 2>&1 | Out-Null
        Log "FAIL ssh '$($Command.Split(' ')[0])': no answer in $SshTimeoutSeconds s; killed, run failed"
        exit 1
    }
    $p.ExitCode
}
function Test-Backup([string]$file) {
    if (-not (Get-Service MSSQLSERVER -EA SilentlyContinue)) { return 'not verified (no local SQL Server)' }
    try {
        $c = New-Object System.Data.SqlClient.SqlConnection 'Server=localhost;Database=master;Integrated Security=True;Connect Timeout=15'
        $c.Open(); $m = $c.CreateCommand(); $m.CommandTimeout = 600
        $m.CommandText = "RESTORE VERIFYONLY FROM DISK = N'$file' WITH CHECKSUM"; [void]$m.ExecuteNonQuery(); $c.Close()
        'verified'
    }
    catch { $script:failed++; "VERIFY FAILED: $($_.Exception.Message)" }
}
function Remove-OldBackups {
    Get-ChildItem $Dest -Filter '*.bak' | Where-Object { $_.Name -match '^(tickets|mesh)-\d{8}-\d{6}\.bak$' -and $_.LastWriteTime -lt (Get-Date).AddDays(-$KeepDays) } |
        ForEach-Object { Remove-Item $_.FullName; Log "pruned $($_.Name)" }
    $old = @(Get-ChildItem $logDir -Filter '*.trn' | Where-Object { $_.Name -match '^(tickets|mesh)-\d{8}-\d{6}\.trn$' -and $_.LastWriteTime -lt (Get-Date).AddDays(-$KeepDays) })
    $old | Remove-Item
    if ($old.Count) { Log "pruned $($old.Count) log backups" }
}
$failed = 0

# A Windows host (M.ORCH-T2720): its mesh-backup-log.ps1 takes the backups and sends them here over the mesh link; this
# collects them from the mesh inbox (orchestrator mesh collect), or by Taildrop (tailscale file get) while mesh.transport is
# tailscale, and files them as the Linux pull does. Anything else that arrived (a host's SQL certificate) goes to
# %APPDATA%\MindAttic\Mesh\taildrop, where setup-node.ps1 looks for it.
if ($SourceKind -eq 'Windows' -or ($SourceKind -eq 'Auto' -and (Test-MeshWindowsSource $Server))) {
    if (Test-MeshHostIsHere) {
        if (-not $LogsOnly) { Log "this machine holds the shared databases; its own backups are in $(Get-MeshHostBackupFolder) and go to the other nodes from there" }
        exit 0
    }
    if ((Get-MeshTransport $saved) -ne 'tailscale') {
        $inbox = Join-Path $Dest 'inbox'
        New-Item -ItemType Directory -Force $inbox | Out-Null
        $r = Invoke-MeshOrchestrator "mesh collect `"$inbox`"" $CollectTimeoutSeconds
        # What was collected is still filed below.
        if ($r.Exit -ne 0) { $failed++; Log "FAIL orchestrator mesh collect: exit $($r.Exit): $($r.Output)" }
    }
    else {
        $inbox = Join-Path $Dest 'taildrop'
        New-Item -ItemType Directory -Force $inbox | Out-Null
        $p = Start-Process -FilePath $MeshTailscale -ArgumentList "file get --conflict=overwrite `"$inbox`"" -WindowStyle Hidden -PassThru
        if (-not $p.WaitForExit($CollectTimeoutSeconds * 1000)) { try { $p.Kill() } catch { }; Log "FAIL tailscale file get: no answer in $CollectTimeoutSeconds s"; exit 1 }
        if ($p.ExitCode -ne 0) { Log "FAIL tailscale file get: exit $($p.ExitCode)"; exit 1 }
    }
    $certInbox = Join-Path $env:APPDATA 'MindAttic\Mesh\taildrop'
    $logs = 0
    foreach ($f in @(Get-ChildItem $inbox -File)) {
        if ($f.Name -match '^(tickets|mesh)-\d{8}-\d{6}\.trn$') { Move-Item $f.FullName (Join-Path $logDir $f.Name) -Force; $logs++ }
        elseif ($f.Name -match '^(tickets|mesh)-counts\.txt$') { Move-Item $f.FullName (Join-Path $Dest $f.Name) -Force }
        elseif ($f.Name -match '^(tickets|mesh)-\d{8}-\d{6}\.bak$') {
            $file = Join-Path $Dest $f.Name
            Move-Item $f.FullName $file -Force
            Log ("OK   {0}: {1:N1} MB from the host, {2}" -f $f.Name, ((Get-Item $file).Length / 1MB), (Test-Backup $file))
        }
        else { New-Item -ItemType Directory -Force $certInbox | Out-Null; Move-Item $f.FullName (Join-Path $certInbox $f.Name) -Force }
    }
    if (-not $LogsOnly) {
        Log "OK   $logs log backups from the host"
        Remove-OldBackups
    }
    exit $failed
}

if (-not (Test-Path $Key)) { Log "FAIL no backup key at $Key (see docs/MESH_OPERATIONS.md)"; exit 1 }
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'

$err = Join-Path $Dest "config-$stamp.err"
if ((Invoke-Forced "config $LogMinutes $KeepDays" 'NUL' $err) -ne 0) {
    $failed++; Log ("FAIL config: {0}" -f ((Get-Content $err -EA SilentlyContinue) -join ' '))
}
elseif (Get-Content $err -EA SilentlyContinue) { Log ((Get-Content $err) -join ' ') }
Remove-Item $err -EA SilentlyContinue

# Log backups, stamped in UTC by the server: ask for every one after the newest already here.
$tar = Join-Path $env:SystemRoot 'System32\tar.exe'
foreach ($db in 'tickets', 'mesh') {
    $newest = Get-ChildItem $logDir -Filter "$db-*.trn" | Where-Object { $_.Name -match "^$db-(\d{8}-\d{6})\.trn$" } |
        Sort-Object Name | Select-Object -Last 1
    $since = if ($newest) { $newest.Name.Substring($db.Length + 1, 15) } else { '00000000-000000' }
    $pack = Join-Path $Dest "$db-logs-$stamp.tar"
    $err = Join-Path $Dest "$db-logs-$stamp.err"
    $code = Invoke-Forced "logs $db $since" $pack $err
    $count = 0
    if ($code -eq 0) {
        $names = @(& $tar -tf $pack 2>$null)
        if ($LASTEXITCODE -eq 0 -and $names.Count) { & $tar -xf $pack -C $logDir 2>$null; $code = $LASTEXITCODE; $count = $names.Count }
    }
    if ($code -ne 0) { $failed++; Log ("FAIL {0} logs: exit {1}: {2}" -f $db, $code, ((Get-Content $err -EA SilentlyContinue) -join ' ')) }
    elseif (-not $LogsOnly) { Log ("OK   {0} logs: {1} new" -f $db, $count) }
    Remove-Item $pack, $err -EA SilentlyContinue
}
if ($LogsOnly) { exit $failed }

foreach ($db in 'tickets', 'mesh') {
    $file = Join-Path $Dest "$db-$stamp.bak"
    $err = Join-Path $Dest "$db-$stamp.err"
    $code = Invoke-Forced $db $file $err
    $size = if (Test-Path $file) { (Get-Item $file).Length } else { 0 }
    if ($code -ne 0 -or $size -lt 1MB) {
        $failed++
        Log ("FAIL {0}: exit {1}, {2:N0} bytes: {3}" -f $db, $code, $size, ((Get-Content $err -EA SilentlyContinue) -join ' '))
        Remove-Item $file -EA SilentlyContinue
        continue
    }
    Remove-Item $err -EA SilentlyContinue
    Log ("OK   {0}: {1:N1} MB, {2}" -f $db, ($size / 1MB), (Test-Backup $file))
}

Remove-OldBackups
exit $failed
