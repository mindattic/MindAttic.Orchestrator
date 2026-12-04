#Requires -Version 5.1
<#
.SYNOPSIS
    Backups of the mesh's shared databases when they live on this Windows node (M.ORCH-T2720): the Windows side of the Linux
    server's mesh-backup-log (log backups) and of the nightly full the rig pulls (mesh-backup-stream).

.DESCRIPTION
    The Scheduler runs it on every node (scope machine): Orchestrator.Mesh.BackupLog every 5 minutes, Orchestrator.Mesh.BackupFull
    nightly with -Full. Where %APPDATA%\MindAttic\Mesh\database.json doesn't point at this machine it exits 0 at once.

    On the host, as this Windows user (the local SQL Server's sysadmin, as setup-node -ServerKind Windows made it):
      - each database is put in the FULL recovery model when it isn't;
      - a log backup of MindAttic.Tickets and MindAttic.Mesh once -LogMinutes (the setting meshLogBackupMinutes, else 15) have
        passed since the last one, to log\<tickets|mesh>-<yyyyMMdd-HHmmss UTC>.trn; with no log chain yet, a base full backup
        (log\<db>-base-<stamp>.bak) starts one;
      - after each log backup, <db>-counts.txt: every table's row count, for the restore test on the receiving node;
      - with -Full, a COPY_ONLY full backup <db>-<yyyyMMdd-HHmmss local>.bak, checked with RESTORE VERIFYONLY;
      - files older than -KeepDays (the setting MeshBackupKeepDays, else 14) deleted.
    The folder is -BackupDir, else the Vault setting MeshHostBackupFolder, else Backup\MindAttic\mesh-host under the Temp
    folder. Put it on another physical disk than the data files: a -Full run logs a warning when it is on the same one. SQL
    Server's service account is granted modify on it (this user made it, so owns it; no elevation).

    Each new file is then sent through Taildrop (tailscale file cp) to every other mesh member (mesh_members.gateway_url's
    tailnet address), or to -PushTo; a member that is offline gets it on a later run (pushed-<target>.txt remembers what each
    has). The receiving node's mesh-backup-pull.ps1 collects them with tailscale file get.

    Every SQL command has a bounded timeout (-CommandTimeoutSeconds) and every push a bounded wait (-PushTimeoutSeconds).
    Failures, and with -Full every result, go to mesh-backup.log in the folder.

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\mesh-backup-log.ps1
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\mesh-backup-log.ps1 -Full
#>
param(
    [switch]$Full,
    [string]$BackupDir,
    [int]$LogMinutes = 15,
    [int]$KeepDays = 14,
    [string[]]$PushTo,
    [switch]$NoPush,
    [int]$CommandTimeoutSeconds = 1800,
    [int]$PushTimeoutSeconds = 900
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'mesh-backup-common.ps1')

$config = Get-MeshDatabaseJson
if (-not (Test-MeshHostIsHere $config)) { exit 0 }

$saved = Get-MeshSavedSettings
if ($saved -and -not $PSBoundParameters.ContainsKey('KeepDays') -and $saved.meshBackupKeepDays -is [ValueType] -and [int]$saved.meshBackupKeepDays -ge 1) {
    $KeepDays = [int]$saved.meshBackupKeepDays
}
if ($saved -and -not $PSBoundParameters.ContainsKey('LogMinutes') -and $saved.meshLogBackupMinutes -is [ValueType] -and [int]$saved.meshLogBackupMinutes -ge 1) {
    $LogMinutes = [int]$saved.meshLogBackupMinutes
}
if (-not $BackupDir) { $BackupDir = Get-MeshHostBackupFolder }
$logDir = Join-Path $BackupDir 'log'
$log = Join-Path $BackupDir 'mesh-backup.log'
function Log($text) { $line = '{0:yyyy-MM-dd HH:mm:ss}  {1}' -f (Get-Date), $text; Add-Content -Path $log -Value $line; Write-Host $line }

if (-not (Test-Path $logDir)) {
    New-Item -ItemType Directory -Force $logDir | Out-Null
    $account = (Get-CimInstance Win32_Service -Filter "Name='MSSQLSERVER'").StartName
    icacls $BackupDir /grant "${account}:(OI)(CI)M" | Out-Null
    if ($LASTEXITCODE -ne 0) { Log "FAIL could not let $account write to $BackupDir (icacls exit $LASTEXITCODE)"; exit 1 }
}

$sql = New-Object System.Data.SqlClient.SqlConnection 'Server=localhost;Database=master;Integrated Security=True;Connect Timeout=15'
function Invoke-Sql([string]$Text, [switch]$Rows) {
    $m = $sql.CreateCommand(); $m.CommandTimeout = $CommandTimeoutSeconds; $m.CommandText = $Text
    if ($Rows) { $t = New-Object System.Data.DataTable; $t.Load($m.ExecuteReader()); return , $t }
    [void]$m.ExecuteNonQuery()
}
function Get-SqlErrorNumbers($ErrorRecord) {
    $e = $ErrorRecord.Exception
    while ($e -and $e -isnot [System.Data.SqlClient.SqlException]) { $e = $e.InnerException }
    if ($e) { @($e.Errors | ForEach-Object Number) } else { @() }
}
$countSql = "SELECT s.name + '.' + t.name AS tbl, SUM(p.rows) AS n FROM [{0}].sys.tables t
    JOIN [{0}].sys.schemas s ON s.schema_id = t.schema_id
    JOIN [{0}].sys.partitions p ON p.object_id = t.object_id AND p.index_id IN (0, 1)
    WHERE t.is_ms_shipped = 0 GROUP BY s.name, t.name ORDER BY 1"

$failed = 0
try { $sql.Open() } catch { Log "FAIL local SQL Server: $($_.Exception.Message)"; exit 1 }

if ($Full) {
    try {
        $dataDrive = (Invoke-Sql "SELECT TOP 1 LEFT(physical_name, 1) AS d FROM sys.master_files WHERE database_id = DB_ID(N'MindAttic.Tickets') AND type = 0" -Rows).Rows | Select-Object -First 1
        $backupDrive = (Resolve-Path $BackupDir).Path.Substring(0, 1)
        $diskOf = { param($letter) (Get-Partition -DriveLetter $letter -EA Stop | Get-Disk -EA Stop).Number }
        if ($dataDrive -and (& $diskOf $dataDrive.d) -eq (& $diskOf $backupDrive)) {
            Log "WARN $BackupDir is on the same physical disk as MindAttic.Tickets' data files; set MeshHostBackupFolder to another disk"
        }
    }
    catch { }
}

foreach ($pair in @(@('tickets', 'MindAttic.Tickets'), @('mesh', 'MindAttic.Mesh'))) {
    $short, $db = $pair
    try {
        $model = (Invoke-Sql "SELECT recovery_model_desc AS m FROM sys.databases WHERE name = N'$db'" -Rows).Rows | Select-Object -First 1
        if (-not $model) { throw 'no such database here' }
        if ($model.m -ne 'FULL') { Invoke-Sql "ALTER DATABASE [$db] SET RECOVERY FULL"; Log "$db set to the FULL recovery model (was $($model.m))" }

        $recent = Get-ChildItem $logDir -Filter "$short-*.trn" | Where-Object { $_.LastWriteTime -gt (Get-Date).AddMinutes(-$LogMinutes) } | Select-Object -First 1
        if (-not $recent) {
            $stamp = (Get-Date).ToUniversalTime().ToString('yyyyMMdd-HHmmss')
            $tmp = Join-Path $logDir "$short-$stamp.trn.tmp"
            try { Invoke-Sql "BACKUP LOG [$db] TO DISK = N'$tmp' WITH INIT, CHECKSUM" }
            catch {
                if ((Get-SqlErrorNumbers $_) -notcontains 4214) { throw }
                Log "$db has no log chain; taking a base full backup"
                Invoke-Sql "BACKUP DATABASE [$db] TO DISK = N'$(Join-Path $logDir "$short-base-$stamp.bak")' WITH INIT, CHECKSUM"
                Invoke-Sql "BACKUP LOG [$db] TO DISK = N'$tmp' WITH INIT, CHECKSUM"
            }
            Move-Item $tmp (Join-Path $logDir "$short-$stamp.trn")
            $counts = foreach ($r in (Invoke-Sql ($countSql -f $db) -Rows).Rows) { "$($r.tbl)|$($r.n)" }
            [IO.File]::WriteAllLines((Join-Path $BackupDir "$short-counts.txt"), [string[]]$counts)
        }

        if ($Full) {
            $file = Join-Path $BackupDir ('{0}-{1:yyyyMMdd-HHmmss}.bak' -f $short, (Get-Date))
            Invoke-Sql "BACKUP DATABASE [$db] TO DISK = N'$file' WITH INIT, CHECKSUM, COPY_ONLY"
            Invoke-Sql "RESTORE VERIFYONLY FROM DISK = N'$file' WITH CHECKSUM"
            Log ("OK   {0}: {1:N1} MB, verified" -f $short, ((Get-Item $file).Length / 1MB))
        }
    }
    catch {
        $failed++
        Remove-Item (Join-Path $logDir "$short-*.trn.tmp") -EA SilentlyContinue
        Log ("FAIL {0}: {1}" -f $db, ($_.Exception.Message -replace '\s+', ' '))
    }
}
$sql.Close()

$cutoff = (Get-Date).AddDays(-$KeepDays)
$old = @(Get-ChildItem $BackupDir, $logDir -File | Where-Object { $_.Name -match '^(tickets|mesh)-(base-)?\d{8}-\d{6}\.(bak|trn)$' -and $_.LastWriteTime -lt $cutoff })
$old | Remove-Item
if ($old.Count) { Log "pruned $($old.Count) backups" }

# ---------------------------------------------------------------------------------------------------------------------
# Taildrop to the receiving nodes
# ---------------------------------------------------------------------------------------------------------------------
if ($NoPush) { exit $failed }
if (-not $PushTo) {
    try {
        $sql = New-Object System.Data.SqlClient.SqlConnection 'Server=localhost;Database=MindAttic.Mesh;Integrated Security=True;Connect Timeout=15'
        $sql.Open()
        $here = @(& $MeshTailscale ip -4 2>$null) | Select-Object -First 1
        $PushTo = @((Invoke-Sql "SELECT gateway_url AS u FROM dbo.mesh_members WHERE gateway_url IS NOT NULL AND machine <> N'$($config.Machine)'" -Rows).Rows |
            ForEach-Object { ([uri]$_.u).Host } | Where-Object { $_ -and $_ -ne $here } | Sort-Object -Unique)
        $sql.Close()
    }
    catch { $failed++; Log "FAIL reading mesh_members for the push: $($_.Exception.Message)"; exit $failed }
}
if (-not $PushTo) { if ($Full) { Log 'no other mesh member to send backups to (no gateway_url in mesh_members); pass -PushTo' }; exit $failed }

$files = @(Get-ChildItem $BackupDir, $logDir -File | Where-Object { $_.Name -match '^(tickets|mesh)-\d{8}-\d{6}\.(bak|trn)$' } | Sort-Object Name)
$countFiles = @(Get-ChildItem $BackupDir -File -Filter '*-counts.txt')
foreach ($target in $PushTo) {
    $sentFile = Join-Path $BackupDir "pushed-$($target -replace '[^A-Za-z0-9._-]', '_').txt"
    $sent = @{}
    if (Test-Path $sentFile) { Get-Content $sentFile | ForEach-Object { $sent[$_] = $true } }
    $due = @($files | Where-Object { -not $sent.ContainsKey($_.Name) })
    if (-not $due) { continue }
    $quoted = (@($due) + $countFiles | ForEach-Object { "`"$($_.FullName)`"" }) -join ' '
    $p = Start-Process -FilePath $MeshTailscale -ArgumentList "file cp $quoted ${target}:" -WindowStyle Hidden -PassThru
    if (-not $p.WaitForExit($PushTimeoutSeconds * 1000)) {
        try { $p.Kill() } catch { }
        Log "FAIL push to ${target}: no answer in $PushTimeoutSeconds s; sent again next run"; $failed++; continue
    }
    if ($p.ExitCode -ne 0) { Log "FAIL push to ${target}: tailscale file cp exit $($p.ExitCode); sent again next run"; $failed++; continue }
    $keep = @($files | ForEach-Object Name)
    [IO.File]::WriteAllLines($sentFile, [string[]](@($sent.Keys | Where-Object { $keep -contains $_ }) + @($due | ForEach-Object Name)))
    if ($Full) { Log "sent $($due.Count) backup file(s) to $target" }
}
exit $failed
