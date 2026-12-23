<#
.SYNOPSIS
    Moves the mesh's shared databases, MindAttic.Tickets and MindAttic.Mesh together, from one SQL Server to another: the
    Linux server box or a Windows mesh node, either direction (M.ORCH-T2719, docs/MESH_OPERATIONS.md "Moving the shared
    databases"). Both move at once because the claims' fencing needs them on one instance.

.DESCRIPTION
    Run it on a machine of the mesh. A Windows side must be this machine (its default SQL Server instance, reached as this
    Windows user, who must be its sysadmin); a Linux side is reached as its administrator through `tailscale ssh root@<name>`
    (Tailscale's browser check is the owner's yes), as setup-node.ps1 does. Passwords are never asked for, stored or shown.

      1. Preflight: both servers answer; the target's SQL Server major version is at least the source's; an Express target
         (10 GB a database) has room; a Windows target takes SQL logins; neither database is on the target already. One
         there stops the move unless -ReplaceExisting, which renames it aside (<name>.before-move-<stamp>), never drops it:
         the rig's default instance holds a frozen READ_ONLY legacy MindAttic.Tickets that must survive.
      2. Freeze: both source databases set READ_ONLY (connections rolled back), so no write is lost and the source stays
         whole as the rollback.
      3. Row counts of every table at the source; the mesh SQL logins (mesh_*) read with their password hashes and SIDs.
      4. COPY_ONLY backups with checksums (the nightly backup chain is untouched), copied over the tailnet through this
         machine (Tailscale SSH for a Linux side; the backup key's forced command can't run the move's admin statements).
      5. Restore under the real names on the target, files named <db>_<stamp>, then READ_WRITE; the logins made there
         with the same password hashes and SIDs, and any user still orphaned remapped (ALTER USER ... WITH LOGIN).
      6. Row counts compared table by table: any difference stops the move before anything is repointed.
      7. This machine repointed (orchestrator mesh repoint, both database.json files; the password stays sealed).
      8. The restore epoch bumped on the target with orchestrator mesh restore-epoch --bump (M.ORCH-T2631, M.ORCH-T2720),
         which also stamps the mesh's recovered_at, so a claim generation from before the move can't match.
      9. The schema owner step applied on the target when the build says it is due, and the one command every other node
         runs printed. Rollback notes last.

    -WhatIf runs the read-only preflight and prints every other step, changing nothing.

.EXAMPLE
    # On the rig: move them down from the Linux box to the rig's own SQL Server, dry run first.
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\mesh-move.ps1 -From mindattic-01 -To <rig> -ToKind Windows -WhatIf
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$From,
    [Parameter(Mandatory)][string]$To,
    [ValidateSet('Linux', 'Windows')][string]$FromKind = 'Linux',
    [ValidateSet('Linux', 'Windows')][string]$ToKind = 'Linux',
    [switch]$ReplaceExisting,
    [switch]$WhatIf,
    # Where a Windows side's backups go (a real local folder SQL Server's service can reach, not a mapped drive).
    [string]$WorkFolder = (Join-Path $env:ProgramData 'MindAttic\mesh-move')
)
$ErrorActionPreference = 'Stop'
$Databases = @('MindAttic.Tickets', 'MindAttic.Mesh')
$Tailscale = Join-Path $env:ProgramFiles 'Tailscale\tailscale.exe'
$Stamp = (Get-Date).ToUniversalTime().ToString('yyyyMMdd-HHmmss')
$LinuxBackup = '/var/opt/mssql/backup'
$ExpressMb = 10240

function Say([string]$text, [string]$color = 'Gray') { Write-Host $text -ForegroundColor $color }
function Step([string]$text) { Say ''; Say "== $text" 'Cyan' }
function Fail([string]$text) { Say "STOPPED: $text" 'Red'; throw $text }
function Plan([string]$text) { Say "  WHATIF: $text" 'Yellow' }

$here = (& $Tailscale ip -4 | Select-Object -First 1)
function Test-Here([string]$name) {
    if ($name -ieq $env:COMPUTERNAME) { return $true }
    $a = & $Tailscale ip -4 $name 2>$null | Select-Object -First 1
    [bool]($a -and $a -eq $here)
}
if ($From -ieq $To) { Fail '-From and -To are the same server.' }
if (-not $here) { Fail 'Tailscale isn''t up here.' }
foreach ($side in @(@($From, $FromKind), @($To, $ToKind))) {
    if ($side[1] -eq 'Windows' -and -not (Test-Here $side[0])) { Fail "$($side[0]) is a Windows side, so run this on $($side[0]) (its SQL Server is reached as this Windows user)." }
}
function KindOf([string]$name) { if ($name -eq $From) { $FromKind } else { $ToKind } }

# Runs $sql on $name's SQL Server as its administrator; returns the output lines (no headers, '|' between columns). Throws
# on failure. Output lines holding $secret are dropped. The T-SQL travels in an owner-only file, never on a command line.
function Invoke-Sql([string]$name, [string]$sql, [string]$secret) {
    $sql = "SET NOCOUNT ON;`n" + $sql
    $tmp = Join-Path $env:TEMP "mindattic-move-$([guid]::NewGuid().ToString('N')).tmp"
    [IO.File]::WriteAllText($tmp, '')
    try {
        $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
        icacls $tmp /inheritance:r /grant:r "*${sid}:F" | Out-Null
        if ((KindOf $name) -eq 'Windows') {
            [IO.File]::WriteAllText($tmp, $sql, (New-Object Text.UTF8Encoding $false))
            $out = cmd /c "sqlcmd -S localhost -E -C -b -h -1 -W -s `"|`" -i `"$tmp`" 2>&1"
        } else {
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
"`$SQLCMD" -S "`$(tailscale ip -4 | head -1),1433" -U "`$USR" -C -b -h -1 -W -s '|' -i "`$SQLF"
"@
            [IO.File]::WriteAllText($tmp, ($bash -replace "`r`n", "`n"), (New-Object Text.UTF8Encoding $false))
            $out = cmd /c "<`"$tmp`" `"$Tailscale`" ssh root@$name bash -s 2>&1"
        }
        $exit = $LASTEXITCODE
    } finally { Remove-Item $tmp -Force -ErrorAction SilentlyContinue }
    $lines = @($out | ForEach-Object { "$_".Trim() } | Where-Object { $_ -and $_ -notmatch '^Changed database context to ' -and (-not $secret -or $_ -notmatch [regex]::Escape($secret)) })
    if ($exit -ne 0) { Fail "SQL on $name failed (exit $exit): $($lines -join ' ')" }
    $lines
}

function Get-Counts([string]$name, [string]$db) {
    $rows = Invoke-Sql $name @"
USE [$db];
DECLARE @s nvarchar(max) = (SELECT STRING_AGG(CONVERT(nvarchar(max), N'SELECT N''' + s.name + N'.' + t.name + N''' + N''|'' + CONVERT(nvarchar(20), COUNT_BIG(*)) FROM ' + QUOTENAME(s.name) + N'.' + QUOTENAME(t.name)), N' UNION ALL ')
    FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id WHERE t.is_ms_shipped = 0);
IF @s IS NOT NULL EXEC (@s);
"@
    $map = @{}
    foreach ($r in $rows) { if ($r -match '^(.+)\|(\d+)$') { $map[$Matches[1]] = [long]$Matches[2] } }
    $map
}

$orchestrator = (Get-Command orchestrator -ErrorAction SilentlyContinue).Source
if (-not $orchestrator) {
    $paths = Join-Path $PSScriptRoot '..\..\MindAttic.Agency\shared\paths.ps1'
    if (-not (Test-Path $paths)) { $paths = Join-Path $PSScriptRoot '..\..\mindattic-agent-standard\shared\paths.ps1' }
    $release = if (Test-Path $paths) { . $paths; Get-MindAtticRelease } elseif ($env:MINDATTIC_RELEASE) { $env:MINDATTIC_RELEASE } else { 'R:\Apps' }
    $orchestrator = Join-Path $release 'MindAttic.Orchestrator\Cli\orchestrator.exe'
}
$tickets = Join-Path $env:USERPROFILE '.dotnet\tools\tickets.exe'

# ---------------------------------------------------------------------------------------------------------------------
Step "Preflight: $From ($FromKind) -> $To ($ToKind)"
$info = @{}
foreach ($name in $From, $To) {
    $r = (Invoke-Sql $name "SELECT CONCAT(CAST(SERVERPROPERTY('ProductMajorVersion') AS int), '|', CAST(SERVERPROPERTY('EngineEdition') AS int), '|', CAST(SERVERPROPERTY('IsIntegratedSecurityOnly') AS int), '|', CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS nvarchar(260)), '|', CAST(SERVERPROPERTY('InstanceDefaultLogPath') AS nvarchar(260)), '|', CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(32)));")[-1] -split '\|'
    $info[$name] = [pscustomobject]@{ Major = [int]$r[0]; Express = $r[1] -eq '4'; WindowsOnly = $r[2] -eq '1'; Data = $r[3]; Log = $r[4]; Version = $r[5] }
    Say "  $name answers: SQL Server $($r[5])$(if ($r[1] -eq '4') { ' Express' })"
}
if ($info[$To].Major -lt $info[$From].Major) { Fail "$To runs SQL Server $($info[$To].Major), older than $From's $($info[$From].Major): a backup can't be restored on an older version." }
if ($info[$To].WindowsOnly) { Fail "$To takes Windows logins only; the nodes sign in with SQL logins. Run setup-node.ps1 -ServerKind Windows -Server $To there first (its administrator step turns mixed mode on)." }
$names = ($Databases | ForEach-Object { "N'$_'" }) -join ', '
$sizes = @{}
foreach ($line in Invoke-Sql $From "SELECT d.name + '|' + CONVERT(varchar(20), SUM(CAST(f.size AS bigint)) * 8 / 1024) + '|' + CONVERT(varchar(1), d.is_read_only) FROM sys.databases d JOIN sys.master_files f ON f.database_id = d.database_id AND f.type = 0 WHERE d.name IN ($names) GROUP BY d.name, d.is_read_only;") {
    $p = $line -split '\|'; $sizes[$p[0]] = [long]$p[1]
    Say "  ${From}: $($p[0]) $($p[1]) MB of data$(if ($p[2] -eq '1') { ', READ_ONLY already' })"
}
foreach ($db in $Databases) { if (-not $sizes.ContainsKey($db)) { Fail "$From has no $db." } }
if ($info[$To].Express) {
    foreach ($db in $Databases) { if ($sizes[$db] -ge $ExpressMb) { Fail "$db holds $($sizes[$db]) MB; $To is SQL Server Express, which caps a database at 10 GB." } }
    foreach ($db in $Databases) { if ($sizes[$db] -ge $ExpressMb * 0.8) { Say "  $db is within 20% of Express's 10 GB cap on $To." 'Yellow' } }
}
$existing = @(Invoke-Sql $To "SELECT name + '|' + CONVERT(varchar(1), is_read_only) FROM sys.databases WHERE name IN ($names);")
if ($existing) {
    $list = ($existing | ForEach-Object { $p = $_ -split '\|'; "$($p[0])$(if ($p[1] -eq '1') { ' (READ_ONLY)' })" }) -join ', '
    if (-not $ReplaceExisting) {
        Fail "$To already has $list. That may be the rig's frozen legacy MindAttic.Tickets, which must not be touched: nothing was changed. Pass -ReplaceExisting to rename it aside (<name>.before-move-$Stamp, kept, never dropped)."
    }
    Say "  $To has $list; -ReplaceExisting renames it aside to <name>.before-move-$Stamp." 'Yellow'
}
$files = @{}
foreach ($db in $Databases) {
    $files[$db] = @(Invoke-Sql $From "USE [$db]; SELECT name + '|' + CONVERT(varchar(10), file_id) + '|' + CONVERT(varchar(1), type) FROM sys.database_files;" |
        ForEach-Object { $p = $_ -split '\|'; [pscustomobject]@{ Logical = $p[0]; Id = $p[1]; Log = $p[2] -eq '1' } })
}
Say '  Preflight passed.' 'Green'

$targetSep = if ($ToKind -eq 'Windows') { '\' } else { '/' }
function BackupPath([string]$name, [string]$db) {
    if ((KindOf $name) -eq 'Windows') { Join-Path $WorkFolder "$db-$Stamp.bak" } else { "$LinuxBackup/mesh-move-$db-$Stamp.bak" }
}

# ---------------------------------------------------------------------------------------------------------------------
Step "Freeze $From"
$freeze = ($Databases | ForEach-Object { "ALTER DATABASE [$_] SET READ_ONLY WITH ROLLBACK IMMEDIATE;" }) -join "`n"
if ($WhatIf) { Plan "on ${From}: $freeze" } else { Invoke-Sql $From $freeze | Out-Null; Say "  Both databases on $From are READ_ONLY; every node's writes stop here until it is repointed." 'Yellow' }

Step 'Source row counts and logins'
$sourceCounts = @{}
foreach ($db in $Databases) { $sourceCounts[$db] = Get-Counts $From $db; Say "  $db at ${From}: $($sourceCounts[$db].Count) tables, $(($sourceCounts[$db].Values | Measure-Object -Sum).Sum) rows" }
$logins = @(Invoke-Sql $From "SELECT name + '|' + CONVERT(varchar(514), CAST(LOGINPROPERTY(name, 'PasswordHash') AS varbinary(256)), 1) + '|' + CONVERT(varchar(100), sid, 1) FROM sys.sql_logins WHERE name LIKE N'mesh[_]%';" |
    Where-Object { $_ -match '^mesh_[A-Za-z0-9_]+\|0x[0-9A-Fa-f]+\|0x[0-9A-Fa-f]+$' })
Say "  $($logins.Count) mesh login(s) to carry over (password hashes, never shown)."

# ---------------------------------------------------------------------------------------------------------------------
Step "Back up on $From"
if ($FromKind -eq 'Windows' -or $ToKind -eq 'Windows') {
    if ($WhatIf) { Plan "make $WorkFolder, readable and writable by SQL Server's service account" }
    else {
        $null = New-Item -ItemType Directory -Force -Path $WorkFolder
        $account = (Get-CimInstance Win32_Service -Filter "Name='MSSQLSERVER'").StartName
        icacls $WorkFolder /grant "${account}:(OI)(CI)M" | Out-Null
    }
}
if ($FromKind -eq 'Linux' -and -not $WhatIf) { & $Tailscale ssh "root@$From" "mkdir -p $LinuxBackup && chown mssql:mssql $LinuxBackup" | Out-Null }
foreach ($db in $Databases) {
    $sql = "BACKUP DATABASE [$db] TO DISK = N'$(BackupPath $From $db)' WITH COPY_ONLY, CHECKSUM, INIT;"
    if ($WhatIf) { Plan "on ${From}: $sql" } else { Invoke-Sql $From $sql | Out-Null; Say "  $db backed up." }
}

Step "Copy the backups to $To"
foreach ($db in $Databases) {
    $src = BackupPath $From $db
    $dst = BackupPath $To $db
    $local = if ($FromKind -eq 'Windows') { $src } elseif ($ToKind -eq 'Windows') { $dst } else { Join-Path $env:TEMP "mesh-move-$db-$Stamp.bak" }
    if ($WhatIf) { Plan "copy $db's backup ${From}:$src -> ${To}:$dst over the tailnet"; continue }
    if ($FromKind -eq 'Linux') {
        cmd /c "`"$Tailscale`" ssh root@$From cat '$src' > `"$local`""
        if ($LASTEXITCODE -ne 0) { Fail "Couldn't copy $src from $From." }
    }
    if ($ToKind -eq 'Linux') {
        cmd /c "<`"$local`" `"$Tailscale`" ssh root@$To `"mkdir -p $LinuxBackup && cat > '$dst' && chown mssql:mssql '$dst'`""
        if ($LASTEXITCODE -ne 0) { Fail "Couldn't copy the backup to $To." }
        if ($FromKind -eq 'Linux') { Remove-Item $local -Force }
    }
    Say "  $db copied ($([math]::Round((Get-Item -LiteralPath $local -ErrorAction SilentlyContinue).Length / 1MB, 1)) MB)."
}

# ---------------------------------------------------------------------------------------------------------------------
Step "Restore on $To"
foreach ($entry in $existing) {
    $db = ($entry -split '\|')[0]
    $sql = "ALTER DATABASE [$db] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; ALTER DATABASE [$db] MODIFY NAME = [$db.before-move-$Stamp]; ALTER DATABASE [$db.before-move-$Stamp] SET MULTI_USER;"
    if ($WhatIf) { Plan "on ${To}: $sql" } else { Invoke-Sql $To $sql | Out-Null; Say "  $db renamed aside to $db.before-move-$Stamp (kept)." 'Yellow' }
}
foreach ($db in $Databases) {
    $moves = ($files[$db] | ForEach-Object {
        $dir = if ($_.Log) { $info[$To].Log } else { $info[$To].Data }
        $dir = $dir.TrimEnd('\', '/') + $targetSep
        "MOVE N'$($_.Logical)' TO N'$dir${db}_${Stamp}_$($_.Id).$(if ($_.Log) { 'ldf' } else { 'mdf' })'"
    }) -join ', '
    $sql = "RESTORE VERIFYONLY FROM DISK = N'$(BackupPath $To $db)' WITH CHECKSUM;`nRESTORE DATABASE [$db] FROM DISK = N'$(BackupPath $To $db)' WITH $moves, CHECKSUM, RECOVERY;`nALTER DATABASE [$db] SET READ_WRITE WITH ROLLBACK IMMEDIATE;"
    if ($WhatIf) { Plan "on ${To}: $sql" } else { Invoke-Sql $To $sql | Out-Null; Say "  $db restored." 'Green' }
}

$loginSql = (@($logins | ForEach-Object {
    $p = $_ -split '\|'
    "IF SUSER_ID(N'$($p[0])') IS NULL CREATE LOGIN [$($p[0])] WITH PASSWORD = $($p[1]) HASHED, SID = $($p[2]), CHECK_POLICY = OFF;"
}) + @($Databases | ForEach-Object {
    "USE [$_]; DECLARE @u sysname, @s nvarchar(600); DECLARE c CURSOR LOCAL FAST_FORWARD FOR SELECT dp.name FROM sys.database_principals dp JOIN sys.server_principals sp ON sp.name = dp.name AND sp.type = 'S' WHERE dp.type = 'S' AND dp.sid <> sp.sid; " +
    "OPEN c; FETCH c INTO @u; WHILE @@FETCH_STATUS = 0 BEGIN SET @s = N'ALTER USER ' + QUOTENAME(@u) + N' WITH LOGIN = ' + QUOTENAME(@u); EXEC (@s); FETCH c INTO @u; END; CLOSE c; DEALLOCATE c;"
})) -join "`n"
if ($WhatIf) { Plan "on ${To}: make the $($logins.Count) mesh login(s) with their password hashes and SIDs (not shown), then ALTER USER ... WITH LOGIN for any user still orphaned in both databases" }
else {
    Invoke-Sql $To $loginSql 'PASSWORD' | Out-Null
    $orphans = @(foreach ($db in $Databases) { Invoke-Sql $To "USE [$db]; SELECT N'${db}: ' + dp.name FROM sys.database_principals dp WHERE dp.type = 'S' AND dp.authentication_type = 1 AND NOT EXISTS (SELECT 1 FROM sys.server_principals sp WHERE sp.sid = dp.sid);" })
    Say "  Logins on ${To}: $($logins.Count) carried over$(if ($orphans) { "; users with no login: $($orphans -join ', ')" })." $(if ($orphans) { 'Yellow' } else { 'Green' })
}

# ---------------------------------------------------------------------------------------------------------------------
Step 'Compare row counts'
if ($WhatIf) { Plan "count every table of both databases on $To and stop before repointing if any differs from $From" }
else {
    $diff = @(foreach ($db in $Databases) {
        $t = Get-Counts $To $db
        foreach ($k in @($sourceCounts[$db].Keys) + @($t.Keys) | Sort-Object -Unique) {
            if ($sourceCounts[$db][$k] -ne $t[$k]) { "$db $k ${From}=$($sourceCounts[$db][$k]) ${To}=$($t[$k])" }
        }
    })
    if ($diff) {
        $diff | ForEach-Object { Say "  $_" 'Red' }
        Fail "Row counts differ; nothing was repointed. $From is still READ_ONLY: undo with ALTER DATABASE [..] SET READ_WRITE there, or look into the difference and run this again with -ReplaceExisting."
    }
    Say '  Every table matches.' 'Green'
}

# ---------------------------------------------------------------------------------------------------------------------
Step 'Repoint this machine'
$repointed = $false
$certArg = @()
if (-not $WhatIf) {
    $pem = Join-Path $env:TEMP "mesh-move-cert-$Stamp.pem"
    if ($ToKind -eq 'Linux') {
        $text = @(& $Tailscale ssh "root@$To" cat /var/opt/mssql/tls/mssql.pem 2>$null)
        if ($LASTEXITCODE -eq 0 -and ($text -match 'BEGIN CERTIFICATE')) { [IO.File]::WriteAllText($pem, (($text -join "`n") + "`n")); $certArg = @('--cert', $pem) }
    } else {
        $export = Join-Path $env:APPDATA "MindAttic\Mesh\mindattic-sql-$($env:COMPUTERNAME.ToLowerInvariant()).pem"
        if (Test-Path $export) { $certArg = @('--cert', $export) }
    }
}
if ($WhatIf) { Plan "orchestrator mesh repoint $To [--cert <$To's certificate>]" }
elseif (-not $orchestrator -or -not (Test-Path $orchestrator)) { Say '  No orchestrator CLI here; run orchestrator mesh repoint on this machine by hand.' 'Yellow' }
else {
    & $orchestrator mesh repoint $To @certArg
    $repointExit = $LASTEXITCODE
    if ($repointExit -notin 0, 2) { Say "  orchestrator mesh repoint exit $repointExit; run it again by hand." 'Yellow' }
    elseif ($repointExit -eq 2) { Say "  $To doesn't present its certificate yet (SQL Server loads it when it restarts); restart it, then run orchestrator mesh tls --cert <file> --apply." 'Yellow' }
    $repointed = $repointExit -eq 0
}

# Through the CLI, not raw SQL, so the mesh's recovered_at is stamped too (MeshClaims.BumpEpoch); it acts on the database this
# machine points at, so it follows the repoint.
Step 'Bump the restore epoch'
if ($WhatIf) { Plan "$orchestrator mesh restore-epoch --bump   (on $To, once this machine points at it)" }
elseif (-not $repointed) { Say "  Not bumped: this machine doesn't point at $To yet. Once it does, run: orchestrator mesh restore-epoch --bump" 'Yellow' }
else {
    & $orchestrator mesh restore-epoch --bump
    if ($LASTEXITCODE -ne 0) { Say "  orchestrator mesh restore-epoch --bump exit $LASTEXITCODE; run it again by hand." 'Yellow' }
}

Step 'Schema owner step on the target'
foreach ($c in @(@($orchestrator, @('mesh', 'schema'), 'MindAttic.Mesh'), @($tickets, @('db', 'schema'), 'MindAttic.Tickets'))) {
    $cli, $words, $db = $c
    if ($WhatIf) { Plan "$([IO.Path]::GetFileNameWithoutExtension($cli)) $($words -join ' ') --check, and when due its --print T-SQL applied on $To in $db"; continue }
    if (-not $cli -or -not (Test-Path $cli)) { Say "  $cli isn't installed here; setup-node.ps1's owner step applies $db's schema when due." 'Yellow'; continue }
    & $cli @words --check 2>&1 | Out-Null
    if ($LASTEXITCODE -ne 2) { Say "  ${db}: nothing due (check exit $LASTEXITCODE)."; continue }
    $schema = & $cli @words --print
    Invoke-Sql $To ("USE [$db];`nGO`n" + ($schema -join "`n") + "`nGO") | Out-Null
    Say "  ${db}: schema applied on $To." 'Green'
}

# ---------------------------------------------------------------------------------------------------------------------
Step 'Every other node'
Say "On each other mesh machine, run:" 'Yellow'
Say "  orchestrator mesh repoint $To" 'Yellow'
Say "  then setup-node.ps1 -ServerKind $ToKind -Server $To   (pins $To's certificate; it changes nothing else there)" 'Yellow'
if ($ToKind -eq 'Windows') {
    Say "Each needs $To's certificate first, sent from here once per node through Taildrop:" 'Yellow'
    Say "  tailscale file cp `"$env:APPDATA\MindAttic\Mesh\mindattic-sql-$($env:COMPUTERNAME.ToLowerInvariant()).pem`" <node>:" 'Yellow'
}
Say "Until a node runs it, its writes fail against $From's READ_ONLY copy; nothing is lost." 'Yellow'

Step 'Rollback'
Say "  $From still holds both databases exactly as they were moved, READ_ONLY. To go back:"
Say "    1. On ${From}: $(($Databases | ForEach-Object { "ALTER DATABASE [$_] SET READ_WRITE;" }) -join ' ')"
Say "    2. On every node already repointed: orchestrator mesh repoint $From, then setup-node.ps1 -ServerKind $FromKind -Server $From"
Say "    3. orchestrator mesh restore-epoch --bump (claims made on $To are gone)."
if ($existing) { Say "    4. On ${To}: drop the moved copies if wanted, then rename <name>.before-move-$Stamp back (ALTER DATABASE ... MODIFY NAME)." }
Say "  The backups stay at $(BackupPath $From 'MindAttic.Tickets') and beside it until removed by hand."
if ($WhatIf) { Say ''; Say 'Dry run: nothing was changed.' 'Green' } else { Say ''; Say "Moved MindAttic.Tickets and MindAttic.Mesh from $From to $To." 'Green' }
