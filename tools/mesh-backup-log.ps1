#Requires -Version 5.1
<#
.SYNOPSIS
    Backups of the mesh's shared databases when they live on this Windows node (M.ORCH-T2720): the Windows side of the Linux
    server's mesh-backup-log (log backups) and of the nightly full the rig pulls (mesh-backup-stream).

.DESCRIPTION
    The Scheduler runs it on every node (scope machine): Orchestrator.Mesh.BackupLog every 5 minutes, Orchestrator.Mesh.BackupFull
    nightly with -Full. Where %APPDATA%\MindAttic\Mesh\database.json doesn't point at this machine it exits 0 at once.

    On the host, as this Windows user (the local SQL Server's sysadmin, as setup-node -ServerKind Windows made it):
      - with -Full, first of all a COPY_ONLY full backup <db>-<yyyyMMdd-HHmmss local>.bak of MindAttic.Tickets and
        MindAttic.Mesh, written as .tmp and renamed only once RESTORE VERIFYONLY passes;
      - each database is put in the FULL recovery model when it isn't;
      - a log backup of each once -LogMinutes (the setting meshLogBackupMinutes, else 15) have passed since the last one, to
        log\<tickets|mesh>-<yyyyMMdd-HHmmss UTC>.trn; with no log chain yet, a base full backup (log\<db>-base-<stamp>.bak)
        starts one;
      - after each log backup, <db>-counts.txt: every table's row count, for the restore test on the receiving node;
      - files older than -KeepDays (the setting MeshBackupKeepDays, else 14) deleted, but never a database's newest full or
        the log backups taken since it.
    A step that fails (one database's full, its log backup) is logged and the others still run.
    The folder is -BackupDir, else the Vault setting MeshHostBackupFolder, else Backup\MindAttic\mesh-host under the Temp
    folder. Put it on another physical disk than the data files: a -Full run logs a warning when it is on the same one. SQL
    Server's service account is granted modify on it (this user made it, so owns it; no elevation).

    Each new file is then sent to every other mesh member, or to -PushTo, over its mesh link (orchestrator mesh send,
    M.ORCH-T5189), or, only while mesh.transport is tailscale, through Taildrop (tailscale file cp to mesh_members.gateway_url's
    tailnet address); a member that is offline gets it on a later run (pushed-<target>.txt remembers what each
    has). The receiving node's mesh-backup-pull.ps1 collects them with tailscale file get. While sending to a member fails,
    copy-failed-<target>.txt says since when and why; the daemon alerts the owner from it, and from a full or log backup
    that is missing or old (M.ORCH-T5019, Mesh\MeshBackupWatch.cs).

    Every wait is bounded, by these Vault settings unless given as parameters: MeshBackupConnectTimeoutSeconds (60) for one
    attempt to connect, tried MeshBackupConnectAttempts (4) times MeshBackupConnectRetrySeconds (30) apart;
    MeshBackupCommandTimeoutSeconds (1800) for one SQL command; MeshBackupPushTimeoutSeconds (900) for one run's sends to a
    member. Failures, and with -Full every result, go to mesh-backup.log in the folder.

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
    [int]$ConnectTimeoutSeconds = 60,
    [int]$ConnectAttempts = 4,
    [int]$ConnectRetrySeconds = 30,
    [int]$CommandTimeoutSeconds = 1800,
    [int]$PushTimeoutSeconds = 900
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'mesh-backup-common.ps1')

$config = Get-MeshDatabaseJson
if (-not (Test-MeshHostIsHere $config)) { exit 0 }

$saved = Get-MeshSavedSettings
# The saved setting $Name when it is a number of at least 1, else $Value (the parameter, which wins when it was given).
function Get-Number([string]$Parameter, [string]$Name, [int]$Value) {
    if ($script:PSBoundParameters.ContainsKey($Parameter) -or -not $saved) { return $Value }
    $set = $saved.$Name
    if ($set -is [ValueType] -and [int]$set -ge 1) { [int]$set } else { $Value }
}
$KeepDays = Get-Number 'KeepDays' 'meshBackupKeepDays' $KeepDays
$LogMinutes = Get-Number 'LogMinutes' 'meshLogBackupMinutes' $LogMinutes
$ConnectTimeoutSeconds = Get-Number 'ConnectTimeoutSeconds' 'meshBackupConnectTimeoutSeconds' $ConnectTimeoutSeconds
$ConnectAttempts = Get-Number 'ConnectAttempts' 'meshBackupConnectAttempts' $ConnectAttempts
$ConnectRetrySeconds = Get-Number 'ConnectRetrySeconds' 'meshBackupConnectRetrySeconds' $ConnectRetrySeconds
$CommandTimeoutSeconds = Get-Number 'CommandTimeoutSeconds' 'meshBackupCommandTimeoutSeconds' $CommandTimeoutSeconds
$PushTimeoutSeconds = Get-Number 'PushTimeoutSeconds' 'meshBackupPushTimeoutSeconds' $PushTimeoutSeconds
if (-not $BackupDir) { $BackupDir = Get-MeshHostBackupFolder }
$logDir = Join-Path $BackupDir 'log'
$log = Join-Path $BackupDir 'mesh-backup.log'
# A line another run is writing at the same moment is dropped rather than failing the step that logs it.
function Log($text) { $line = '{0:yyyy-MM-dd HH:mm:ss}  {1}' -f (Get-Date), $text; Add-Content -Path $log -Value $line -EA SilentlyContinue; Write-Host $line }

if (-not (Test-Path $logDir)) {
    New-Item -ItemType Directory -Force $logDir | Out-Null
    $account = (Get-CimInstance Win32_Service -Filter "Name='MSSQLSERVER'").StartName
    icacls $BackupDir /grant "${account}:(OI)(CI)M" | Out-Null
    if ($LASTEXITCODE -ne 0) { Log "FAIL could not let $account write to $BackupDir (icacls exit $LASTEXITCODE)"; exit 1 }
}

# An open connection to $Database on the local SQL Server, which on a loaded machine may not answer the first time.
function Open-Sql([string]$Database) {
    for ($attempt = 1; ; $attempt++) {
        $c = New-Object System.Data.SqlClient.SqlConnection "Server=localhost;Database=$Database;Integrated Security=True;Pooling=False;Connect Timeout=$ConnectTimeoutSeconds"
        try { $c.Open(); return $c }
        catch {
            $c.Dispose()
            if ($attempt -ge $ConnectAttempts) { throw }
            Log "WARN local SQL Server did not answer (attempt $attempt of $ConnectAttempts), trying again in $ConnectRetrySeconds s"
            Start-Sleep -Seconds $ConnectRetrySeconds
        }
    }
}
$sql = $null
function Invoke-Sql([string]$Text, [switch]$Rows) {
    # A connection a failed step broke is opened again for the next one.
    if ($script:sql.State -ne 'Open') { $script:sql = Open-Sql 'master' }
    $m = $script:sql.CreateCommand(); $m.CommandTimeout = $CommandTimeoutSeconds; $m.CommandText = $Text
    if ($Rows) { $t = New-Object System.Data.DataTable; $t.Load($m.ExecuteReader()); return , $t }
    [void]$m.ExecuteNonQuery()
}
function Get-SqlErrorNumbers($ErrorRecord) {
    $e = $ErrorRecord.Exception
    while ($e -and $e -isnot [System.Data.SqlClient.SqlException]) { $e = $e.InnerException }
    if ($e) { @($e.Errors | ForEach-Object Number) } else { @() }
}
function Get-Reason($ErrorRecord) { $ErrorRecord.Exception.Message -replace '\s+', ' ' }
$countSql = "SELECT s.name + '.' + t.name AS tbl, SUM(p.rows) AS n FROM [{0}].sys.tables t
    JOIN [{0}].sys.schemas s ON s.schema_id = t.schema_id
    JOIN [{0}].sys.partitions p ON p.object_id = t.object_id AND p.index_id IN (0, 1)
    WHERE t.is_ms_shipped = 0 GROUP BY s.name, t.name ORDER BY 1"

$failed = 0
$databases = @(@('tickets', 'MindAttic.Tickets'), @('mesh', 'MindAttic.Mesh'))
try { $sql = Open-Sql 'master' } catch { Log "FAIL local SQL Server: $(Get-Reason $_)"; exit 1 }

# The full backups first, so nothing that fails or hangs in a later step keeps them from being taken.
if ($Full) {
    foreach ($pair in $databases) {
        $short, $db = $pair
        $file = Join-Path $BackupDir ('{0}-{1:yyyyMMdd-HHmmss}.bak' -f $short, (Get-Date))
        $verified = $false
        try {
            Invoke-Sql "BACKUP DATABASE [$db] TO DISK = N'$file.tmp' WITH INIT, CHECKSUM, COPY_ONLY"
            Invoke-Sql "RESTORE VERIFYONLY FROM DISK = N'$file.tmp' WITH CHECKSUM"
            $verified = $true
            Move-Item "$file.tmp" $file
            Log ("OK   {0}: {1:N1} MB, verified" -f $short, ((Get-Item $file).Length / 1MB))
        }
        catch {
            $failed++
            # A verified backup that couldn't be renamed is kept under its .tmp name.
            if (-not $verified) { Remove-Item "$file.tmp" -EA SilentlyContinue }
            Log "FAIL $db full backup: $(Get-Reason $_)"
        }
    }

    # After the backups: asking Windows about the disks has no time limit of its own.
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

foreach ($pair in $databases) {
    $short, $db = $pair
    $tmp = $null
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
            # The log chain has moved past these records: a file that can't be renamed stays as .tmp.
            $written = $tmp
            $tmp = $null
            Move-Item $written (Join-Path $logDir "$short-$stamp.trn")
            $counts = foreach ($r in (Invoke-Sql ($countSql -f $db) -Rows).Rows) { "$($r.tbl)|$($r.n)" }
            [IO.File]::WriteAllLines((Join-Path $BackupDir "$short-counts.txt"), [string[]]$counts)
        }
    }
    catch {
        $failed++
        if ($tmp) { Remove-Item $tmp -EA SilentlyContinue }
        Log "FAIL $db log backup: $(Get-Reason $_)"
    }
}
if ($sql) { $sql.Close() }

# Old backups go, but a database's newest full and the log backups since it stay however old they are: when the fulls stop,
# they are still the way back.
try {
    $cutoff = (Get-Date).AddDays(-$KeepDays)
    $pruned = 0
    foreach ($pair in $databases) {
        $short = $pair[0]
        $newest = Get-ChildItem $BackupDir -File | Where-Object { $_.Name -match "^$short-\d{8}-\d{6}\.bak$" } | Sort-Object Name | Select-Object -Last 1
        if (-not $newest) { continue }
        $since = [datetime]::ParseExact($newest.BaseName.Substring($short.Length + 1), 'yyyyMMdd-HHmmss', $null).AddMinutes(-5)
        $logCutoff = if ($since -lt $cutoff) { $since } else { $cutoff }
        $old = @(Get-ChildItem $BackupDir -File | Where-Object { $_.Name -match "^$short-\d{8}-\d{6}\.bak$" -and $_.Name -ne $newest.Name -and $_.LastWriteTime -lt $cutoff }) +
            @(Get-ChildItem $logDir -File | Where-Object { $_.Name -match "^$short-(base-)?\d{8}-\d{6}\.(bak|trn)$" -and $_.LastWriteTime -lt $logCutoff })
        $old | Remove-Item
        $pruned += $old.Count
    }
    if ($pruned) { Log "pruned $pruned backups" }
}
catch { $failed++; Log "FAIL pruning old backups: $(Get-Reason $_)" }

# ---------------------------------------------------------------------------------------------------------------------
# Sending to the receiving nodes: over the mesh link, or by Taildrop while mesh.transport is tailscale
# ---------------------------------------------------------------------------------------------------------------------
if ($NoPush) { exit $failed }
$overLink = (Get-MeshTransport $saved) -ne 'tailscale'
$taildropNames = @{}
$fromRoster = -not $PushTo
if ($fromRoster) {
    try {
        $sql = Open-Sql 'MindAttic.Mesh'
        if ($overLink) {
            $members = @((Invoke-Sql "SELECT machine AS m, gateway_url AS u FROM dbo.mesh_members WHERE machine <> N'$($config.Machine)'" -Rows).Rows)
            foreach ($m in $members) { if ("$($m.u)") { $taildropNames["$($m.m)"] = ([uri]"$($m.u)").Host } }
            $PushTo = @($members | ForEach-Object { "$($_.m)" } | Where-Object { $_ } | Sort-Object -Unique)
        }
        else {
            $here = @(& $MeshTailscale ip -4 2>$null) | Select-Object -First 1
            $PushTo = @((Invoke-Sql "SELECT gateway_url AS u FROM dbo.mesh_members WHERE gateway_url IS NOT NULL AND machine <> N'$($config.Machine)'" -Rows).Rows |
                ForEach-Object { ([uri]$_.u).Host } | Where-Object { $_ -and $_ -ne $here } | Sort-Object -Unique)
        }
        $sql.Close()
    }
    catch {
        $failed++; Log "FAIL reading mesh_members for the push: $(Get-Reason $_)"
        # Nobody gets a copy; the next good read clears this as a name that is not in the roster.
        $file = Join-Path $BackupDir 'copy-failed-every-member.txt'
        $since = if (Test-Path $file) { Get-Content $file -TotalCount 1 }
        if (-not $since) { $since = (Get-Date).ToUniversalTime().ToString('o') }
        [IO.File]::WriteAllLines($file, [string[]]@($since, "the member list can't be read: $(Get-Reason $_)"))
        exit $failed
    }
}

function Get-SafeName($Name) { $Name -replace '[^A-Za-z0-9._-]', '_' }
function Get-SentFile($Name) { Join-Path $BackupDir "pushed-$(Get-SafeName $Name).txt" }
function Get-FailedFile($Name) { Join-Path $BackupDir "copy-failed-$(Get-SafeName $Name).txt" }
# Keeps since when sending to $Target has been failing (the first line) and why now (the second); no $Reason clears it.
function Set-CopyState([string]$Target, [string]$Reason) {
    $file = Get-FailedFile $Target
    try {
        if (-not $Reason) { Remove-Item $file -EA SilentlyContinue; return }
        $since = if (Test-Path $file) { Get-Content $file -TotalCount 1 }
        if (-not $since) { $since = (Get-Date).ToUniversalTime().ToString('o') }
        [IO.File]::WriteAllLines($file, [string[]]@($since, ($Reason -replace '\s+', ' ')))
    }
    catch { Log "WARN could not keep the copy state for ${Target}: $(Get-Reason $_)" }
}

# A member that left the roster isn't waited for.
if ($fromRoster) {
    $expected = @($PushTo | ForEach-Object { Split-Path (Get-FailedFile $_) -Leaf })
    Get-ChildItem $BackupDir -File -Filter 'copy-failed-*.txt' | Where-Object { $expected -notcontains $_.Name } | Remove-Item -EA SilentlyContinue
}
if (-not $PushTo) { if ($Full) { Log 'no other mesh member to send backups to (none in mesh_members, or none with a gateway_url while mesh.transport is tailscale); pass -PushTo' }; exit $failed }

$files = @(Get-ChildItem $BackupDir, $logDir -File | Where-Object { $_.Name -match '^(tickets|mesh)-\d{8}-\d{6}\.(bak|trn)$' } | Sort-Object Name)
$countFiles = @(Get-ChildItem $BackupDir -File -Filter '*-counts.txt')

# Sends $Target what it doesn't have yet, one file at a time over its mesh link, each recorded as it arrives; $PushTimeoutSeconds
# bounds the whole run, and a transfer cut off resumes on the next. Returns how many failures to count.
function Send-OverLink([string]$Target) {
    $sentFile = Get-SentFile $Target
    # The nightly full and a log run overlap: one sends to a target at a time, the other's files go on its next run.
    try { $lock = [IO.File]::Open("$sentFile.lock", 'OpenOrCreate', 'ReadWrite', 'None') } catch [IO.IOException] { return 0 }
    try {
        # What the member got by Taildrop, recorded under its tailnet address, isn't sent again.
        if (-not (Test-Path $sentFile) -and $taildropNames[$Target]) {
            $before = Get-SentFile $taildropNames[$Target]
            if (Test-Path $before) { Copy-Item $before $sentFile }
        }
        $sent = @{}
        if (Test-Path $sentFile) { Get-Content $sentFile | ForEach-Object { $sent[$_] = $true } }
        $due = @($files | Where-Object { -not $sent.ContainsKey($_.Name) })
        if (-not $due) { Set-CopyState $Target ''; return 0 }
        $until = (Get-Date).AddSeconds($PushTimeoutSeconds)
        $count = 0; $bad = 0; $why = ''
        foreach ($f in @($due) + $countFiles) {
            # A full backup still being written by the other run goes once it is whole.
            try { [IO.File]::Open($f.FullName, 'Open', 'Read', 'Read').Dispose() } catch { continue }
            $left = [int]($until - (Get-Date)).TotalSeconds
            if ($left -lt 1) { $why = "not finished in $PushTimeoutSeconds s"; Log "FAIL push to ${Target}: $why; the rest goes next run"; $bad++; break }
            $r = Invoke-MeshOrchestrator "mesh send `"$Target`" `"$($f.FullName)`"" $left
            if ($r.Exit -eq 0) {
                if (-not $sent.ContainsKey($f.Name) -and $f.Name -notlike '*-counts.txt') { $sent[$f.Name] = $true; $count++; [IO.File]::AppendAllText($sentFile, "$($f.Name)`r`n") }
                continue
            }
            # 2: a member the roster doesn't name takes no files (it isn't enrolled, or was removed); said once a night.
            if ($r.Exit -eq 2) { $why = "it takes no files: $($r.Output)"; if ($Full) { Log "WARN $Target gets no backups: $($r.Output)" }; break }
            $why = "$($f.Name): $($r.Output)"
            Log "FAIL push of $($f.Name) to ${Target}: $($r.Output); sent again next run"
            $bad++
            # 4: only this file wasn't kept. Anything else stops every other one too.
            if ($r.Exit -ne 4) { break }
        }
        $keep = @($files | ForEach-Object Name)
        if ($sent.Count) { [IO.File]::WriteAllLines($sentFile, [string[]]@($sent.Keys | Where-Object { $keep -contains $_ })) }
        if ($Full -and $count) { Log "sent $count backup file(s) to $Target" }
        Set-CopyState $Target $why
        return $bad
    }
    finally { $lock.Dispose() }
}

# Sends $Target what it doesn't have yet through Taildrop, all in one call. Returns how many failures to count.
function Send-Taildrop([string]$Target) {
    $sentFile = Get-SentFile $Target
    $sent = @{}
    if (Test-Path $sentFile) { Get-Content $sentFile | ForEach-Object { $sent[$_] = $true } }
    $due = @($files | Where-Object { -not $sent.ContainsKey($_.Name) })
    if (-not $due) { Set-CopyState $Target ''; return 0 }
    $quoted = (@($due) + $countFiles | ForEach-Object { "`"$($_.FullName)`"" }) -join ' '
    $p = Start-Process -FilePath $MeshTailscale -ArgumentList "file cp $quoted ${Target}:" -WindowStyle Hidden -PassThru
    $why = ''
    if (-not $p.WaitForExit($PushTimeoutSeconds * 1000)) {
        try { $p.Kill() } catch { }
        $why = "no answer in $PushTimeoutSeconds s"
    }
    elseif ($p.ExitCode -ne 0) { $why = "tailscale file cp exit $($p.ExitCode)" }
    Set-CopyState $Target $why
    if ($why) { Log "FAIL push to ${Target}: $why; sent again next run"; return 1 }
    $keep = @($files | ForEach-Object Name)
    [IO.File]::WriteAllLines($sentFile, [string[]](@($sent.Keys | Where-Object { $keep -contains $_ }) + @($due | ForEach-Object Name)))
    if ($Full) { Log "sent $($due.Count) backup file(s) to $Target" }
    return 0
}

foreach ($target in $PushTo) {
    # One member's failure never keeps the next one from getting its copy.
    try { $failed += if ($overLink) { Send-OverLink $target } else { Send-Taildrop $target } }
    catch { $failed++; Set-CopyState $target (Get-Reason $_); Log "FAIL push to ${target}: $(Get-Reason $_)" }
}
exit $failed
