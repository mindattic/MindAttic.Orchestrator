#Requires -Version 5.1
<#
.SYNOPSIS
    Nightly restore test of the mesh's shared databases (M.ORCH-T2634): restores the newest pulled full backup of
    MindAttic.Tickets and MindAttic.Mesh, and every pulled log backup after it, into a scratch database on this machine's
    SQL Server, runs DBCC CHECKDB, compares every table's row count with the shared server, drops the scratch database and
    writes one line per database to mesh-backup.log. A failure is also sent to the owner through Psst.

.DESCRIPTION
    The scratch databases are MindAttic.RestoreTest.Tickets and MindAttic.RestoreTest.Mesh; the script drops or restores
    no other name. The server's counts come from the backup key's forced command ("counts"). The restored copy is as of
    the newest pulled log backup, so a live table may have moved on since: a difference of up to -RowSlack rows or
    -RowSlackPercent percent still counts as a match. If the newest pulled log backup is older than -LogStaleMinutes the
    test fails, because the server's log backups or the frequent pull have stopped.

    First it pulls the newest log backups (mesh-backup-pull.ps1 -LogsOnly) unless -NoPull is given.

    With the shared databases on a Windows node (M.ORCH-T2720, -SourceKind as in mesh-backup-pull.ps1) the server's counts are
    the <db>-counts.txt the host wrote after its newest log backup and sent through Taildrop with it. If the mesh lease gives
    this firing to the host itself, it restores from the host's own backup folder and says so in the log.

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\mesh-restore-test.ps1
#>
param(
    [string]$Server = 'mindattic-01',
    [int]$Port = 2222,
    [string]$Key = (Join-Path $env:USERPROFILE '.ssh\mesh-backup'),
    [string]$Dest,
    [int]$RowSlack = 25,
    [double]$RowSlackPercent = 2,
    [int]$LogStaleMinutes = 120,
    [switch]$NoPull,
    [switch]$NoAlert,
    [ValidateSet('Auto', 'Linux', 'Windows')]
    [string]$SourceKind = 'Auto'
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'mesh-backup-common.ps1')
$windowsSource = $SourceKind -eq 'Windows' -or ($SourceKind -eq 'Auto' -and (Test-MeshWindowsSource $Server))
$onHost = $windowsSource -and (Test-MeshHostIsHere)
if ($onHost -and -not $Dest) { $Dest = Get-MeshHostBackupFolder; $NoPull = $true }
if (-not $Dest) {
    $paths = Join-Path $PSScriptRoot '..\..\mindattic-agent-standard\shared\paths.ps1'
    $temp = if (Test-Path $paths) { . $paths; Get-MindAtticTemp } elseif ($env:MINDATTIC_TEMP) { $env:MINDATTIC_TEMP } else { 'R:\' }
    $Dest = Join-Path $temp 'Backup\MindAttic\mesh'
}
$logDir = Join-Path $Dest 'log'
$log = Join-Path $Dest 'mesh-backup.log'
function Log($text) { $line = '{0:yyyy-MM-dd HH:mm:ss}  {1}' -f (Get-Date), $text; Add-Content -Path $log -Value $line; Write-Host $line }

if (-not $NoPull) {
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'mesh-backup-pull.ps1') -LogsOnly `
        -Server $Server -Port $Port -Key $Key -Dest $Dest -SourceKind $(if ($windowsSource) { 'Windows' } else { 'Linux' }) | Out-Null
}
if ($onHost) { Log 'RESTORE note: run on the host itself (the mesh lease gave it this firing), from its own backup folder' }

$sql = New-Object System.Data.SqlClient.SqlConnection 'Server=localhost;Database=master;Integrated Security=True;Connect Timeout=15'
function Invoke-Sql([string]$Text, [switch]$Rows) {
    $m = $sql.CreateCommand(); $m.CommandTimeout = 3600; $m.CommandText = $Text
    if ($Rows) { $t = New-Object System.Data.DataTable; $t.Load($m.ExecuteReader()); return , $t }
    [void]$m.ExecuteNonQuery()
}
function Get-SqlErrorNumbers($ErrorRecord) {
    $e = $ErrorRecord.Exception
    while ($e -and $e -isnot [System.Data.SqlClient.SqlException]) { $e = $e.InnerException }
    if ($e) { @($e.Errors | ForEach-Object Number) } else { @() }
}
function Remove-Scratch([string]$Name) {
    if ($Name -notlike 'MindAttic.RestoreTest.*') { throw "refusing to drop $Name" }
    Invoke-Sql "IF DB_ID(N'$Name') IS NOT NULL BEGIN
        IF DATABASEPROPERTYEX(N'$Name', 'Status') = 'ONLINE' ALTER DATABASE [$Name] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
        DROP DATABASE [$Name]; END"
}
$countSql = "SELECT s.name + '.' + t.name AS tbl, SUM(p.rows) AS n FROM [{0}].sys.tables t
    JOIN [{0}].sys.schemas s ON s.schema_id = t.schema_id
    JOIN [{0}].sys.partitions p ON p.object_id = t.object_id AND p.index_id IN (0, 1)
    WHERE t.is_ms_shipped = 0 GROUP BY s.name, t.name"

$failures = @()
try { $sql.Open() }
catch { $failures += "local SQL Server: $($_.Exception.Message)" }
if ($sql.State -eq 'Open') {
    $dataDir = (Invoke-Sql "SELECT CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS nvarchar(400)) AS d" -Rows).Rows[0].d
    $logPath = (Invoke-Sql "SELECT CAST(SERVERPROPERTY('InstanceDefaultLogPath') AS nvarchar(400)) AS d" -Rows).Rows[0].d
    foreach ($db in 'tickets', 'mesh') {
        $scratch = 'MindAttic.RestoreTest.' + (Get-Culture).TextInfo.ToTitleCase($db)
        try {
            $full = Get-ChildItem $Dest -Filter "$db-*.bak" | Where-Object { $_.Name -match "^$db-\d{8}-\d{6}\.bak$" } |
                Sort-Object Name | Select-Object -Last 1
            if (-not $full) { throw 'no pulled full backup' }
            $logs = @(Get-ChildItem $logDir -Filter "$db-*.trn" -EA SilentlyContinue |
                Where-Object { $_.Name -match "^$db-\d{8}-\d{6}\.trn$" } | Sort-Object Name)
            $newestUtc = if ($logs) { [datetime]::ParseExact($logs[-1].BaseName.Substring($db.Length + 1), 'yyyyMMdd-HHmmss', $null) }
            if (-not $newestUtc) { throw 'no pulled log backups' }
            $age = [int]((Get-Date).ToUniversalTime() - $newestUtc).TotalMinutes
            if ($age -gt $LogStaleMinutes) { throw "newest log backup is $age min old (limit $LogStaleMinutes): log backups or the log pull stopped" }

            # Logs from before the full was pulled cannot follow it; start a few minutes earlier to be safe.
            $fullUtc = [datetime]::ParseExact($full.BaseName.Substring($db.Length + 1), 'yyyyMMdd-HHmmss', $null).ToUniversalTime().AddMinutes(-5)
            $after = $fullUtc.ToString('yyyyMMdd-HHmmss')
            $logs = @($logs | Where-Object { $_.BaseName.Substring($db.Length + 1) -ge $after })

            Remove-Scratch $scratch
            $moves = foreach ($f in (Invoke-Sql "RESTORE FILELISTONLY FROM DISK = N'$($full.FullName)'" -Rows).Rows) {
                $dir, $ext = if ($f.Type -eq 'L') { $logPath, 'ldf' } else { $dataDir, 'mdf' }
                "MOVE N'$($f.LogicalName)' TO N'$(Join-Path $dir "$scratch`_$($f.LogicalName).$ext")'"
            }
            Invoke-Sql "RESTORE DATABASE [$scratch] FROM DISK = N'$($full.FullName)' WITH NORECOVERY, REPLACE, CHECKSUM, $($moves -join ', ')"
            $applied = 0; $last = $null
            foreach ($l in $logs) {
                try { Invoke-Sql "RESTORE LOG [$scratch] FROM DISK = N'$($l.FullName)' WITH NORECOVERY, CHECKSUM"; $applied++; $last = $l.BaseName }
                catch {
                    $n = Get-SqlErrorNumbers $_
                    if ($n -contains 4326) { continue }   # ends before the full: too early to apply
                    if ($n -contains 4305) { throw "log chain broken at $($l.Name): $($_.Exception.InnerException.Message)" }
                    throw
                }
            }
            Invoke-Sql "RESTORE DATABASE [$scratch] WITH RECOVERY"
            Invoke-Sql "DBCC CHECKDB([$scratch]) WITH NO_INFOMSGS, ALL_ERRORMSGS"

            $local = @{}
            foreach ($r in (Invoke-Sql ($countSql -f $scratch) -Rows).Rows) { $local[$r.tbl] = [long]$r.n }
            $remote = @{}
            if ($windowsSource) {
                # The Windows host writes the counts beside each log backup and sends them with it.
                $countsFile = Join-Path $Dest "$db-counts.txt"
                if (-not (Test-Path $countsFile)) { throw "no row counts from the host ($countsFile)" }
                $lines = Get-Content $countsFile
            }
            else {
                $lines = & ssh -p $Port -i $Key -o BatchMode=yes -o ConnectTimeout=30 -o StrictHostKeyChecking=accept-new "root@$Server" "counts $db" 2>$null
                if ($LASTEXITCODE -ne 0) { throw "server row counts: ssh exit $LASTEXITCODE" }
            }
            foreach ($line in $lines) { if ($line -match '^(.+)\|(\d+)$') { $remote[$Matches[1]] = [long]$Matches[2] } }
            if (-not $remote.Count) { throw 'server returned no row counts' }
            $bad = @(); $drift = 0
            foreach ($t in $remote.Keys) {
                if (-not $local.ContainsKey($t)) { $bad += "$t missing"; continue }
                $d = [math]::Abs($remote[$t] - $local[$t])
                if ($d -eq 0) { continue }
                if ($d -le $RowSlack -or $d -le $remote[$t] * $RowSlackPercent / 100) { $drift++ } else { $bad += "$t $($local[$t]) vs $($remote[$t])" }
            }
            foreach ($t in $local.Keys) { if (-not $remote.ContainsKey($t)) { $bad += "$t not on server" } }
            if ($bad) { throw "row counts differ: $($bad -join '; ')" }
            $to = if ($last) { " (to $($last.Substring($db.Length + 1)) UTC)" } else { '' }
            Log ("RESTORE OK   {0}: {1} + {2} logs{3}, CHECKDB clean, {4} tables match ({5} within slack)" -f
                $db, $full.Name, $applied, $to, $remote.Count, $drift)
        }
        catch {
            $msg = ($_.Exception.Message -replace '\s+', ' ')
            $failures += "${db}: $msg"
            Log "RESTORE FAIL $db`: $msg"
        }
        finally {
            try { Remove-Scratch $scratch } catch { Log "RESTORE FAIL $db`: could not drop $scratch`: $($_.Exception.Message)"; $failures += "drop $scratch" }
        }
    }
    $sql.Close()
}
else { Log "RESTORE FAIL $($failures -join '; ')" }

if ($failures -and -not $NoAlert) {
    $psst = Get-Command psst -EA SilentlyContinue
    if ($psst) {
        & $psst.Source --silent test "Mesh restore test FAILED: $($failures -join '; ') (see mesh-backup.log)" | Out-Null
        if ($LASTEXITCODE -ne 0) { Log "RESTORE alert: psst exit $LASTEXITCODE" }
    }
    else { Log 'RESTORE alert not sent: psst not found' }
}
exit $failures.Count
