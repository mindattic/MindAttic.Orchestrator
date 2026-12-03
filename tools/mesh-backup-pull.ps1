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

    The server is found by its tailnet name (MagicDNS); no address is written here (this repo is public).

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\mesh-backup-pull.ps1
#>
param(
    [string]$Server = 'mindattic-01',
    [int]$Port = 2222,
    [string]$Key = (Join-Path $env:USERPROFILE '.ssh\mesh-backup'),
    [string]$Dest,
    [int]$KeepDays = 14
)
$ErrorActionPreference = 'Stop'
# Default: Backup\MindAttic\mesh under the Temp folder chosen at setup (R:\Backup\MindAttic\mesh on the rig), resolved by
# the workspace's shared\paths.ps1 when it is there.
if (-not $Dest) {
    $paths = Join-Path $PSScriptRoot '..\..\mindattic-agent-standard\shared\paths.ps1'
    $temp = if (Test-Path $paths) { . $paths; Get-MindAtticTemp } elseif ($env:MINDATTIC_TEMP) { $env:MINDATTIC_TEMP } else { 'R:\' }
    $Dest = Join-Path $temp 'Backup\MindAttic\mesh'
}
# The Vault setting MeshBackupKeepDays, as the Orchestrator writes it to its settings.json, unless -KeepDays was given.
if (-not $PSBoundParameters.ContainsKey('KeepDays')) {
    $settings = Join-Path $env:LOCALAPPDATA 'MindAttic\Orchestrator\settings.json'
    try {
        $days = (Get-Content $settings -Raw -EA Stop | ConvertFrom-Json).meshBackupKeepDays
        if ($days -is [ValueType] -and [int]$days -ge 1) { $KeepDays = [int]$days }
    }
    catch { }
}
New-Item -ItemType Directory -Force $Dest | Out-Null
$log = Join-Path $Dest 'mesh-backup.log'
function Log($text) { $line = '{0:yyyy-MM-dd HH:mm:ss}  {1}' -f (Get-Date), $text; Add-Content -Path $log -Value $line; Write-Host $line }

if (-not (Test-Path $Key)) { Log "FAIL no backup key at $Key (see docs/MESH_OPERATIONS.md)"; exit 1 }
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$failed = 0
foreach ($db in 'tickets', 'mesh') {
    $file = Join-Path $Dest "$db-$stamp.bak"
    $err = Join-Path $Dest "$db-$stamp.err"
    # cmd redirection keeps the stream binary-clean (PowerShell 5.1 would re-encode it).
    cmd /c "ssh -p $Port -i `"$Key`" -o BatchMode=yes -o ConnectTimeout=30 -o StrictHostKeyChecking=accept-new root@$Server $db > `"$file`" 2> `"$err`""
    $code = $LASTEXITCODE
    $size = if (Test-Path $file) { (Get-Item $file).Length } else { 0 }
    if ($code -ne 0 -or $size -lt 1MB) {
        $failed++
        Log ("FAIL {0}: exit {1}, {2:N0} bytes: {3}" -f $db, $code, $size, ((Get-Content $err -EA SilentlyContinue) -join ' '))
        Remove-Item $file -EA SilentlyContinue
        continue
    }
    Remove-Item $err -EA SilentlyContinue
    $verified = 'not verified (no local SQL Server)'
    if (Get-Service MSSQLSERVER -EA SilentlyContinue) {
        try {
            $c = New-Object System.Data.SqlClient.SqlConnection 'Server=localhost;Database=master;Integrated Security=True;Connect Timeout=15'
            $c.Open(); $m = $c.CreateCommand(); $m.CommandTimeout = 600
            $m.CommandText = "RESTORE VERIFYONLY FROM DISK = N'$file' WITH CHECKSUM"; [void]$m.ExecuteNonQuery(); $c.Close()
            $verified = 'verified'
        }
        catch { $failed++; $verified = "VERIFY FAILED: $($_.Exception.Message)" }
    }
    Log ("OK   {0}: {1:N1} MB, {2}" -f $db, ($size / 1MB), $verified)
}

Get-ChildItem $Dest -Filter '*.bak' | Where-Object { $_.Name -match '^(tickets|mesh)-\d{8}-\d{6}\.bak$' -and $_.LastWriteTime -lt (Get-Date).AddDays(-$KeepDays) } |
    ForEach-Object { Remove-Item $_.FullName; Log "pruned $($_.Name)" }
exit $failed
