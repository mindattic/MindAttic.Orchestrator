# Mesh operations: operator runbook

This is the runbook for the person who owns the mesh. The user guide is [The Orchestrator mesh](MESH.md); the design
record is [Mesh architecture](MESH_ARCHITECTURE.md). This repo is public: this page names no address, password, key
or connection string. The shared databases are on the local SQL Server of the machine the owner chose (today the rig,
`localhost`), not on `mindattic-01` (M.ORCH-T5370; see "Where the shared databases live is a choice" in
[Mesh architecture](MESH_ARCHITECTURE.md)).

## The shared server

The shared databases used to live on `mindattic-01`, the Hetzner Cloud Linux box in Falkenstein that Gadfly runs on (the
owner chose to share it rather than rent a second one, 2026-12-02). They now live on the machine's own local SQL Server
(M.ORCH-T5370): the mesh `database.json` connects to `localhost`, and the owner step is `orchestrator mesh schema
--apply` on that machine. `mindattic-01` still hosts Gadfly and the other apps' databases. Where this page says
"on `mindattic-01`" for the mesh databases below, read the machine that serves them; the Linux-box details (tailnet-only
port 1433, the Hetzner firewall, `mesh-sql-tls`) apply only if the owner moves them back there. A down SQL Server fails
loudly: nothing falls back to a local store.

- It runs SQL Server with two databases for the mesh: `MindAttic.Tickets` (every ticket) and `MindAttic.Mesh` (claims,
  members, published burn, logins).
- SQL Server answers on the tailnet only, on port 1433. The Hetzner cloud firewall has no public rule for it, and
  connections use TLS. There is no route to it from the public internet.
- The Orchestrator's own store on each PC stays local SQLite. Only the ticket tables and the mesh tables are shared.
- The server is the one thing the mesh cannot do without. While it is down, no PC can claim a ticket. See "Outage
  behaviour".

## Per-machine SQL logins

Each PC connects as its own login, `mesh_<machine>`, where `<machine>` is the PC's computer name in lower case with every
character other than a to z and 0 to 9 turned into an underscore.

- `setup-node.ps1` makes the login through `tailscale ssh` to the server. Tailscale's browser check is the owner's
  approval. The login gets data rights only (M.ORCH-T2604): `db_datareader`, `db_datawriter` and `EXECUTE` in
  `MindAttic.Mesh` (and no writes to `mesh_schema`), the same in `MindAttic.Tickets` plus `VIEW DEFINITION` and `VIEW
  CHANGE TRACKING` on `dbo`. Never `db_owner`: no node can change the schema or drop the row-ownership triggers.
- The schema is the owner's step, for both shared databases. After the apps are installed, setup runs
  `orchestrator mesh schema --check` and `tickets db schema --check` with this PC's own login (exit 0 current, 2 when the
  step is due, 3 when the database doesn't answer). For each database whose schema is behind this build, or whose login
  is still `db_owner` (made before M.ORCH-T2604), setup takes `orchestrator mesh schema --print` or
  `tickets db schema --print` (M.TIX-T739: the whole Tickets schema, its guard triggers, system-versioned tables and
  change tracking included, as idempotent T-SQL), and sends it with the login's rights to the server through
  `tailscale ssh` (the same browser check, temp file and `sqlcmd -i` as the login itself), where they run as the
  server's administrator; that also drops `db_owner` from the login. Run setup-node.ps1 again on each PC to take its old
  login down, and after an Orchestrator or Tickets update whose schema changed: until then that PC's mesh features, and
  every tickets command (the schema check runs when the database opens), stop with a message naming setup-node.ps1
  rather than trying DDL.
- Schema versions (`dbo.mesh_schema`): 1 is the claims, members, burn, logins and organization tables with their
  row-ownership triggers; 2 (M.ORCH-T2615) adds `mesh_members.display_name` and `mesh_machine_stats` (each PC's drives
  and RAM for its pane's Resources section, its own row only); 3 (M.ORCH-T2624) adds `mesh_pins` (kind `repo` or `ticket`, target,
  machine, login, `set_by`, `set_at` on the database's clock); 5 (M.ORCH-T2716) adds `mesh_agents` (each PC's live CLIs,
  its own rows only), `mesh_mail` (mail between PCs: the sender writes its row, only the recipient PC sets the delivered and
  read receipts) and `mesh_databases` (which PC hosts which named database, set only by that PC). Version 5 is an expand:
  apply it with setup-node.ps1 on one PC, or as the server's administrator run the T-SQL from
  `orchestrator mesh schema --print`; `orchestrator mesh schema --check` then exits 0. Until then a PC on this build logs
  "mesh: agent directory waits for schema v5" once and publishes nothing. 6 (M.ORCH-T2736) adds `mesh_builds` (each PC's
  commit, label, dirty flag and publish time per core app, its own rows only), also an expand applied the same way; below it
  no build is reported or read. `mesh_pins` has no row-ownership trigger on purpose: a pin
  says where work goes rather than what a PC reports about itself, so any PC may set or clear any pin, and a pin to a PC
  that is away stays clearable. A PC whose build is newer than the schema keeps running on any version from 1 up,
  without the newer features (no display name or Resources sharing below 2, no pins below 3), shows "run setup-node.ps1
  to update the shared schema", and checks again on every connection, so the owner step takes effect without a restart.
- `tickets repos rename`, `tickets repos recode`, `tickets ticket reassign` and `tickets ticket correct` lift the Tickets guard
  triggers or foreign-key checks, which is DDL. On the shared database a node login refuses them with the same message
  naming setup-node.ps1; run them as a login that owns the database (the server's administrator).
- The rig's login keeps `dbcreator` (given by hand, never by setup) for the throwaway `MindAttic.Mesh.Test.<guid>` and
  `MindAttic.Tickets.Test-*` databases its tests make: the maker owns each, so tests keep full rights there.
- The password is random and is made on the PC. It is stored only in
  `%APPDATA%\MindAttic\Mesh\database.json` and `%APPDATA%\MindAttic\MindAttic.Tickets\database.json` on that PC, in
  plain text. Nothing encrypts these files: the Windows user account's profile is what protects them, and the login
  they hold reaches only the two shared databases, and only over the tailnet. `MINDATTIC_MESH_SQLSERVER` overrides the
  mesh connection.
- The password goes to the server on `tailscale ssh`'s standard input and into an owner-only temp file there that
  `sqlcmd -i` reads and that is then deleted, so it is on no command line on either machine and never in the setup log.
- The connection strings pin the server's own certificate (M.ORCH-T2635): `Encrypt=Mandatory`, `Trust Server
  Certificate=False`, `Server Certificate=%APPDATA%\MindAttic\Mesh\server-cert.pem`. SqlClient accepts only that exact
  certificate, whatever name or address the PC connects by. See "The server's certificate".
- Setup never overwrites a `database.json` that already holds a connection. If both hold one it changes nothing. If only
  one does, it writes the missing one, reusing the password the other holds. If the Tickets file points at a different
  SQL Server, setup stops rather than repoint this PC's tickets: move them first (`tickets db server migrate`, never
  with `--replace` against the shared database), or delete that file if they are in the shared database already.
- An existing login's password is reset only when no file on the PC holds it: it is stored nowhere else, so a new one
  is the only way back in. Setup says so when it does.
- One login per PC means one can be dropped without touching the others. `orchestrator mesh remove <machine>` drops it.

## The server's certificate

SQL Server on a Linux host (`mindattic-01` when the databases are there) presents a self-signed certificate of its own, made once by
[`tools/server/mesh-sql-tls`](../tools/server/mesh-sql-tls) (installed as `/usr/local/sbin/mesh-sql-tls`, root, 0700).
The key and certificate are in `/var/opt/mssql/tls` (`mssql.key` 0600, `mssql.pem`), owned by `mssql`, so the
drop-in's `chown` before every start keeps them readable. The certificate names the server's short tailnet name, its
MagicDNS name and its tailnet IPv4, and is good for 3650 days unless the script is given another number. Without a
certificate configured, SQL Server makes a new one at every start, which no PC could pin.

Each PC pins it: `setup-node.ps1` (step "Shared server certificate") copies `mssql.pem` over `tailscale ssh` and runs
`orchestrator mesh tls --cert <file> --apply`. That connects with the PC's own login accepting only that certificate,
and only on a match copies it to `%APPDATA%\MindAttic\Mesh\server-cert.pem` and pins it in both `database.json` files
(the Tickets one only when it names the same server). Until the server presents the certificate, nothing changes and
the connections stay encrypted but unverified, so setup is safe to run in any order.

To turn it on, or to replace the certificate:

1. On the server, as root: `mesh-sql-tls`. It makes the pair once (an existing pair is kept; delete both files first to
   replace it) and sets `network.tlscert` and `network.tlskey` with `mssql-conf`. It never restarts SQL Server.
2. Restart SQL Server at a quiet moment: `systemctl restart mssql-server`. Until then it presents its old certificate.
   PCs not yet pinned keep working across the restart; after a *replacement* every pinned PC fails until step 3.
3. On each PC run `setup-node.ps1` again. A PC already pinned to the certificate the server presents is left alone.

A PC whose pinned certificate the server no longer presents says so: "The shared server's TLS certificate isn't the one
this machine pinned". If you replaced it, run setup there again; if you didn't, something between the PC and the server
is not the server.

## Backups

Both shared databases use the FULL recovery model (since 2026-12-03, M.ORCH-T2634). The server backs each one's
transaction log up every 15 minutes, and the PC that holds the backups (the rig) pulls those log backups every 15 minutes
and a fresh full backup of each database every night.

**Recovery point (RPO).** If the server's disk survives, nothing older than one log interval (15 minutes) is lost: restore
the full and the server's own log backups. If the server is lost with its disk, the rig has everything up to its last
log pull, so at most about 30 minutes (one log interval plus one pull interval) is lost. Before 2026-12-03 the RPO was up
to 24 hours.

| Item | Value |
| --- | --- |
| Log backups (server) | `mesh-backup-log.timer` checks every minute; `/usr/local/sbin/mesh-backup-log` backs a database's log up once the interval has passed |
| Log interval | `meshLogBackupMinutes` in the rig's Orchestrator `settings.json` (default 15), pushed to the server's `/etc/mindattic/mesh-backup.conf` by every pull |
| Log files (server) | `/var/opt/mssql/backup/log/<tickets\|mesh>-<yyyyMMdd-HHmmss>.trn` (UTC stamps), kept `MeshBackupKeepDays` |
| Scheduler jobs (rig) | `Orchestrator.Mesh.Backup` 03:15 daily; `Orchestrator.Mesh.LogPull` every 15 minutes; `Orchestrator.Mesh.RestoreTest` 04:00 daily |
| Scripts (rig) | `tools\mesh-backup-pull.ps1` (`-LogsOnly` for the frequent pull), `tools\mesh-restore-test.ps1` |
| Destination | `R:\Backup\MindAttic\mesh` (full backups), its `log` subfolder (log backups) |
| Files | `tickets-<yyyyMMdd-HHmmss>.bak` and `mesh-<yyyyMMdd-HHmmss>.bak` (rig local time); `log\<db>-<stamp>.trn` (UTC) |
| Log | `mesh-backup.log` in the destination folder |
| Retention | `MeshBackupKeepDays` (Vault setting, default 14 days), on the rig and on the server |

The jobs are defined in MindAttic.Scheduler's `jobs.json`, not in this repo. The scripts are what they run.

### When the shared databases are on a Windows node

With the databases on a Windows mesh node (`setup-node.ps1 -ServerKind Windows`, M.ORCH-T2719) there is no Linux timer,
no `/var/opt/mssql` and no backup key's forced command. The host takes its own backups and sends them over the tailnet
(M.ORCH-T2720):

| Item | Value |
| --- | --- |
| Which node | The one whose `%APPDATA%\MindAttic\Mesh\database.json` names itself (`Server` is its computer name, or `ServerAddress` is its own tailnet address: the same test `setup-node.ps1 -ServerKind Windows` makes). Every other node's run exits at once. |
| Scheduler jobs (every node, scope `machine`) | `Orchestrator.Mesh.BackupLog` every 5 minutes (log backups, the Windows side of `mesh-backup-log.timer`); `Orchestrator.Mesh.BackupFull` 02:45 daily (`-Full`) |
| Script | `tools\mesh-backup-log.ps1` (helpers in `tools\mesh-backup-common.ps1`), run as the Windows user who is the local SQL Server's sysadmin; Windows authentication, no password |
| Recovery model | Set to FULL by the script when it isn't; with no log chain yet a base full (`log\<db>-base-<stamp>.bak`) starts one, as on Linux |
| Log interval | `meshLogBackupMinutes` in that node's Orchestrator `settings.json` (default 15); the job checks every 5 minutes, so a backup is taken 15 to 20 minutes after the last |
| Folder | `-BackupDir`, else the Vault setting `MeshHostBackupFolder`, else `%MINDATTIC_TEMP%Backup\MindAttic\mesh-host`. Put it on another physical disk than SQL Server's data files; the nightly run logs `WARN ... same physical disk` while it isn't. SQL Server's service account is granted modify on the folder when the script makes it. |
| Files | `<db>-<yyyyMMdd-HHmmss>.bak` (COPY_ONLY full, local time, `RESTORE VERIFYONLY` checked); `log\<db>-<stamp>.trn` (UTC); `<db>-counts.txt` (every table's row count, rewritten after each log backup); `mesh-backup.log` |
| Timeouts | Vault settings, never unbounded (M.SCHD-T155): `MeshBackupConnectTimeoutSeconds` (60) per attempt to connect, `MeshBackupConnectAttempts` (4) of them `MeshBackupConnectRetrySeconds` (30) apart; `MeshBackupCommandTimeoutSeconds` (1800) per SQL command; `MeshBackupPushTimeoutSeconds` (900) per run's sends to one member |
| Order | With `-Full` both full backups come first. Each database's full and log backup is its own step: one that fails is logged and the others still run |
| Retention | `MeshBackupKeepDays` on the host, and on each receiving node by its own pull. On the host a database's newest full and the log backups since it are kept however old |
| Alerts | On the host the daemon looks every `MeshBackupCheckMinutes` (15) and tells the owner, by push and Psst text, of a full backup missing or older than `MeshBackupFullAlertHours` (30), a log backup missing or older than `MeshBackupLogAlertMinutes` (60), and copies to a member failing for `MeshBackupCopyAlertHours` (6) (`copy-failed-<member>.txt` in the folder). A problem still there is said again after `MeshBackupAlertRepeatHours` (24) |

**The pull goes over the mesh link (M.ORCH-T5189).** With `mesh.transport` `mindattic` or `both`, after each run the host
sends every backup file a member doesn't have yet, plus the counts files, with `orchestrator mesh send <machine> <file>` to
every other mesh member, or to `-PushTo <machine>` when given; the receiving side collects them with `orchestrator mesh
collect <folder>`. One send to a member runs at a time, a transfer cut off resumes on the next run, and a member the roster
doesn't name gets nothing (the nightly run logs a `WARN`). What a member already got by Taildrop isn't sent again. Both ends
have to be off `tailscale`, and collect any files still waiting in Taildrop before switching. Files under the same names
arrive and are filed as below.

**Taildrop, only while `mesh.transport` is `tailscale`.** After each run the host sends every backup file a member doesn't
have yet, plus the counts files, with `tailscale file cp` to every other mesh member (the tailnet address of its
`mesh_members.gateway_url`), or to `-PushTo <node>` when given. A member that is offline gets the backlog on a later run; `pushed-<node>.txt` in the folder
records what each one has. Taildrop needs no share, no elevation and no new port, and it is already how a Windows host
hands out its SQL certificate; both ends must be devices of the same tailnet user. On the receiving side
`mesh-backup-pull.ps1` (`Orchestrator.Mesh.Backup` and `.LogPull`, unchanged jobs) sees from `database.json` that the
databases aren't on the Linux server (`-SourceKind Auto`; `Linux` or `Windows` forces it), runs `tailscale file get`, and
files the `.bak` in `R:\Backup\MindAttic\mesh`, the `.trn` in its `log` folder and the counts files beside them; any
other file that arrived (a host's `.pem`) goes to `%APPDATA%\MindAttic\Mesh\taildrop` for setup-node. Each received
`.bak` is checked with `RESTORE VERIFYONLY`.

**Restore test.** `Orchestrator.Mesh.RestoreTest` runs as before: scratch databases `MindAttic.RestoreTest.Tickets` /
`.Mesh`, the newest full plus the logs after it, `DBCC CHECKDB`, and row counts compared within the same slack, against
the host's `<db>-counts.txt` instead of the forced command's `counts`. The mesh lease may give a firing to the host
itself; it then restores from its own backup folder and logs `RESTORE note: run on the host itself`.

**RPO.** The same as the Linux case: one log interval if the host's disk survives, about one log interval plus one push
if it doesn't (the push follows each log backup, so the 15-minute `LogPull` adds nothing for a Windows source).

**Log growth.** In FULL recovery the log is reused only after a log backup. While the timer runs, the log stays at about
what 15 minutes of writes need. If log backups stop, the log grows until the server's disk is full (about 27 GB free on
2026-12-03) and the database stops taking writes. The restore test fails, and alerts, when the newest pulled log backup
is more than two hours old, which is the warning; `journalctl -t mesh-backup-log` on the server shows why.

The Orchestrator's own stores (`MindAttic.Orchestrator` and `MindAttic.Orchestrator.<machine>`) have no log backups, so
the Orchestrator puts them in the SIMPLE recovery model when it opens them (M.ORCH-T5525: a restored store kept FULL and
its log grew to 1.6 TB). Only the two shared databases are FULL.

If the log chain breaks (a database is switched to SIMPLE and back, or a log backup file is lost on the server),
`mesh-backup-log` takes a base full backup (`<db>-base-<stamp>.bak` in the same folder) and starts a new chain. A gap in
the pulled chain shows as `RESTORE FAIL ... log chain broken` until the next nightly full.

### How the pull works

The server runs a second `sshd` that listens only on its tailnet address, on port 2222, with key authentication only.
The backup key's authorised entry carries a forced command. It understands only these requests; the key can do nothing
else:

| Request | Does |
| --- | --- |
| `tickets` or `mesh` | Backs that database up (`COPY_ONLY`, so the log chain is untouched) and streams the `.bak` to standard output. |
| `logs <db> [stamp]` | Streams a tar of that database's log backups stamped after `stamp` (`yyyyMMdd-HHmmss`, UTC). |
| `counts <db>` | Prints `schema.table\|rows` for every table, for the restore test. |
| `config <minutes> <days>` | Sets the log interval (1 to 1440) and the days log backups are kept (1 to 365). |

Because no Tailscale SSH browser check is involved, the Scheduler can run the pulls unattended.

The forced command is `/usr/local/sbin/mesh-backup-stream` on the server (root, mode 0700); the repo keeps a copy with
no secrets at `tools\server\mesh-backup-stream`. It reads the `sa` password from `/etc/gadfly/env` with `grep` (that
file cannot be sourced) and hands it to `sqlcmd` in the `SQLCMDPASSWORD` environment variable, not with `-P`, so the
password never appears in `ps`. To change it, edit the repo copy and install it on the server as root with the same
owner and mode. The log backup script and its systemd units are kept the same way: `tools\server\mesh-backup-log`
(`/usr/local/sbin`, root, 0700), `mesh-backup-log.service` and `mesh-backup-log.timer` (`/etc/systemd/system`; after
changing them run `systemctl daemon-reload`). They only connect with `sqlcmd`; SQL Server writes the files as `mssql`.

On the pulling PC:

- The private key is `%USERPROFILE%\.ssh\mesh-backup`. Without it the script logs `FAIL no backup key` and exits 1.
- The script writes each stream to a file with `cmd` redirection, so the bytes stay binary.
- A file under 1 MB or a non-zero exit counts as a failure; the partial file is deleted.
- When a local SQL Server (`MSSQLSERVER`) is installed, each file is checked with `RESTORE VERIFYONLY ... WITH
  CHECKSUM`. Without one the log says "not verified".
- Every run first sends `config` with the log interval and retention, then pulls each database's log backups stamped
  after the newest one already in `log\` and unpacks them with Windows' `tar`.
- After the pulls, `.bak` and `.trn` files older than the retention are deleted and logged as `pruned`.
- The exit code is the number of failures, so the Scheduler shows a failed night. With `-LogsOnly` only failures are
  logged, so the 15-minute pull does not fill the log.

Run it by hand:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\mesh-backup-pull.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tools\mesh-backup-pull.ps1 -LogsOnly
```

Parameters, all optional: `-Server` (default `mindattic-01`), `-Port` (2222), `-Key`, `-Dest`, `-KeepDays` (default
from the Vault setting `MeshBackupKeepDays`, else 14), `-LogMinutes` (default from `meshLogBackupMinutes` in
`settings.json`, else 15), `-LogsOnly`.

### Nightly restore test

`tools\mesh-restore-test.ps1` (job `Orchestrator.Mesh.RestoreTest`, 04:00) proves the backups restore. For each database:

1. Pulls the newest log backups (`mesh-backup-pull.ps1 -LogsOnly`; `-NoPull` skips it).
2. Restores the newest pulled full into `MindAttic.RestoreTest.Tickets` or `MindAttic.RestoreTest.Mesh` on the rig's
   local SQL Server, with `NORECOVERY` and `CHECKSUM`, then applies every pulled log backup after it in order (a log
   that ends before the full is skipped; a gap fails), then recovers. The script refuses to restore or drop any other
   name, so the rig's read-only `MindAttic.Tickets` rollback copy is never touched.
3. Runs `DBCC CHECKDB` (VERIFYONLY only checks the file, not the data's structure).
4. Compares every table's row count with the live server (`counts` request). The copy is as of its newest log backup,
   so up to `-RowSlack` rows (25) or `-RowSlackPercent` (2) per table count as a match; a missing table never does.
5. Drops the scratch database and writes `RESTORE OK` or `RESTORE FAIL` with the reason to `mesh-backup.log`.

It also fails when the newest pulled log backup is older than `-LogStaleMinutes` (120). On any failure it sends a text
and mail through Psst (`psst --silent test "Mesh restore test FAILED: ..."`, the same owner Psst alerts reach); if
`psst` is not on the PATH it logs `RESTORE alert not sent`. The exit code is the number of failures. `-NoAlert` skips
Psst for a run by hand:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\mesh-restore-test.ps1 -NoAlert
```

The repo's own `tickets db sync` dump (`data/Tickets.sql` in the Tickets repo, committed to git) is a further copy of
the tickets.

## Restore

The nightly restore test (above) restores both databases every night; `RESTORE OK` lines in `mesh-backup.log` show the
newest that worked. SQL Server backups restore across Windows and Linux, so the target can be either.

1. Pick the newest full in `R:\Backup\MindAttic\mesh` that a `RESTORE OK` line names, and the `.trn` files in `log\`
   after it. If the server's disk survived, its own `/var/opt/mssql/backup/log` may hold newer log backups: copy them
   off first (they are what makes the 15-minute RPO).
2. On the target SQL Server restore each database's full `WITH NORECOVERY`, then each log after it in stamp order
   `WITH NORECOVERY` (one that "is too early to apply" is skipped), then recover. To replace an existing database add
   `REPLACE` to the full. If the target's file paths differ from the source's, add `MOVE` clauses for the data and log
   files (`RESTORE FILELISTONLY` lists the logical names).

   ```sql
   RESTORE DATABASE [MindAttic.Tickets] FROM DISK = N'<path-to>\tickets-<stamp>.bak' WITH NORECOVERY, REPLACE, STATS = 10;
   RESTORE LOG [MindAttic.Tickets] FROM DISK = N'<path-to>\log\tickets-<utc-stamp>.trn' WITH NORECOVERY;  -- each, in order
   RESTORE DATABASE [MindAttic.Tickets] WITH RECOVERY;
   -- the same for [MindAttic.Mesh] with mesh-<stamp>.bak and log\mesh-*.trn
   ```

   **Both databases to one point.** The two are backed up separately, so restore them to the same moment: give the
   last `RESTORE LOG` of each the same `STOPAT = '<yyyy-mm-ddThh:mm:ss>'` (server time, UTC), a time both databases'
   log backups cover. A claim written to Mesh and its ticket change written to Tickets a moment apart can still fall on
   either side of that time; marked transactions (`STOPATMARK`) would make the point exact and are not built yet
   (M.ORCH-T2642). After a restore, let each PC renew its claims (see "Outage behaviour") before trusting claim state.

3. Recreate the per-machine logins if the server is new. A restored database keeps its users, but a login that is
   missing from the new server leaves each user orphaned. Re-run `setup-node.ps1` on each PC that lacks a
   `database.json`: it makes a missing login with the password the PC already holds and writes only the missing file.
   A PC whose files are complete is left alone, so on a new server make its login by hand with the password from its
   `database.json`, or move its two files aside and run setup (that resets the login's password).
4. If the new server has a different tailnet name, pass it to setup (`-Server <name>`) on every PC.
5. Bump the restore epoch once, from any PC: `orchestrator mesh restore-epoch --bump` (M.ORCH-T2631). A restore
   rewinds the claim generations, so a holder granted one in the lost window could otherwise match again. Every
   generation carries its epoch in its high 32 bits. After the bump a claim made before it renews, releases and closes
   nothing: each PC's daemon claims again, on its next pass, the work still running there, and that claim gets the new
   epoch's generation. The bump also sets `recovered_at`, so a claim nobody takes back waits the grace before it
   requeues. `orchestrator mesh restore-epoch` without `--bump` shows the epoch and when it was last bumped.
6. When the server is back, each PC renews its own claims and records the recovery. See "Outage behaviour".

Automatic failover of the database is not built. With one server the recovery is a restore.

## Outage behaviour

When a PC cannot reach the shared server (waits `MeshConnectTimeoutSeconds`, 5 s by default):

- New claims are refused on every PC. Nothing is queued as if it had happened.
- Running CLIs keep going. `git` commits and pushes still work.
- Each PC paces alone: the login's allowance divided by the PCs last seen running it, with new work stopping
  `MeshOfflinePaceMarginPercent` points below each cutoff.
- The daemon logs the outage once. The dashboard's menu bar shows "Shared database unreachable since HH:MM - no new
  tickets".
- After `MeshServerDownAlertMinutes` (10 by default) the daemon raises an urgent "Shared database down" alert and texts
  `PsstAlertTo` through Psst, once per outage. When the server answers again it alerts and texts that it is back.
- On recovery each PC renews its own claims first and then sets `recovered_at`. A lapsed claim is not requeued until
  `ClaimOrphanGraceMinutes` after `recovered_at`.

Not built yet: the Tickets CLI serving reads from its local `data/Tickets.db` copy while the server is down.

### Stalled leases

A claim's lease follows the CLI working it, not just the daemon (M.ORCH-T2633), so a hung CLI under a live daemon can't
hold a ticket forever. The daemon renews a claim only while its CLI shows progress within `MeshLeaseProgressMinutes`
(45 by default): a write to a transcript working the ticket (output, tool calls and hook events all land there), an event
from one of its subagents, a background agent's log, or a commit naming the ticket. A Launcher tab that is merely open is
not progress. No claim is renewed past `MeshMaxLeaseHours` (12 by default) after its work started, progress or not.

A claim that stops renewing is reported stalled: a warning in the daemon log and a "Mesh lease stalled" alert, once per
stall. The lease then lapses and the ticket goes back out after `ClaimOrphanGraceMinutes`; if another PC takes it, the
stalled CLI is told its ticket moved. If the CLI shows progress again before then, renewal simply resumes.

The defaults are generous on purpose. A CLI can think quietly, or wait on a long build, for many minutes with nothing
written; 45 minutes of total silence is well past that. Twelve hours is longer than any one ticket should take. Set
either to 0 to turn that check off.

### Claim retries

When a claim's answer is lost after the request went out (a timeout), the claim is sent again up to
`MeshClaimRetries` times (default 2) under the same client request ID (`mesh_claims.request_id`, M.ORCH-T2637). The
database takes a retry carrying the ID it already holds as the same holder's claim, so a claim that did land keeps its
generation.

### Pins: hard, soft and time-limited

`orchestrator pin <repo|ticket> --machine NAME --login EMAIL` makes a hard pin: no other machine or login is granted its
work (M.ORCH-T2641, Kubernetes' required node affinity). `--soft` makes it preferred: no claim is refused, and /allocate
on another machine leaves the work alone only while the pinned machine and login are there. `--for 2h` (or `30m`,
`1d`) makes it expire, by the database's clock; an expired pin is ignored. A hard pin whose machine has not sent a
heartbeat within `MeshPeerStaleSeconds`, or whose login is signed in on none of its live machines, is **blocked**: its
work waits. `orchestrator pins` shows each pin's state, and a CLI tab's Pin to... menu says "Pinned, blocked". Clear or
re-pin it to move the work. `mesh_pins` has no row-ownership trigger, on purpose: a pin says where work goes, so any
machine may set or clear any pin, and a pin to a machine that is away stays clearable from the others. Pins on a
version 3 schema are all hard and never expire.

## SQL Server down on the shared server

### The 2026-12-03 incident

At 06:16 UTC on 2026-12-03 unattended-upgrades updated packages and needrestart restarted `mssql-server`. SQL Server
crash-looped with "Unable to set persistent hive root" (errno 13) and systemd gave up after three tries. The cause was
`/var/opt/mssql/.system/system/lsa.hiv` and `security.hiv`, owned by root. At 00:17 UTC an agent had run
`/opt/mssql/bin/sqlservr --version` as root over SSH to compare versions. Any run of `sqlservr` boots its platform layer,
which rewrites the instance's `.system` hives as the user running it, even for `--version`. The running instance kept
working until the next restart. The fix was `chown -R mssql:mssql /var/opt/mssql` and a start.

Nothing in the repos runs `sqlservr` as root. `setup-node.ps1` (`Invoke-ServerSql`) and the backup forced command
(`mesh-backup-stream`) only connect with `sqlcmd` over TCP, and SQL Server itself writes the files as `mssql`.

### The rule

Never run `/opt/mssql/bin/sqlservr` as root. For its version use `dpkg -s mssql-server | grep Version` or
`SELECT @@VERSION`. If you must run it, run `sudo -u mssql /opt/mssql/bin/sqlservr ...`. `mssql-conf` switches to `mssql`
itself and is safe as root.

### The drop-in

[`tools/server/mssql-server.service.d/mindattic.conf`](../tools/server/mssql-server.service.d/mindattic.conf) is
installed on the server as `/etc/systemd/system/mssql-server.service.d/mindattic.conf`:

- `ExecStartPre=+/bin/chown -R mssql:mssql /var/opt/mssql` runs as root before every start, so a restart always finds
  the instance's files owned by `mssql`, even after a mistake like the one above.
- `Restart=on-failure`, `RestartSec=10`, `StartLimitIntervalSec=600`, `StartLimitBurst=10`: up to ten tries in ten
  minutes, 10 s apart, instead of the package's three in two minutes.

Unattended upgrades and needrestart are left as they are. A restart is safe with the drop-in in place.

To install or update it:

```bash
mkdir -p /etc/systemd/system/mssql-server.service.d
cp mindattic.conf /etc/systemd/system/mssql-server.service.d/
systemctl daemon-reload
systemctl show mssql-server -p DropInPaths -p ExecStartPre -p StartLimitBurst
```

### How to recover

1. `systemctl status mssql-server` and `journalctl -u mssql-server -n 50`. Look for errno 13 or "hive".
2. `find /var/opt/mssql -not -user mssql` lists files owned by anyone else. Back them up, then
   `chown -R mssql:mssql /var/opt/mssql`.
3. `systemctl reset-failed mssql-server && systemctl start mssql-server`.
4. Check both databases are online: `SELECT name, state_desc FROM sys.databases` must show `MindAttic.Tickets` and
   `MindAttic.Mesh` as `ONLINE`. From a PC, `tickets ticket list` must answer.
5. Crash dumps land in `/var/opt/mssql/log/core.sqlservr.*`. Delete them once the cause is known; they are large.

## Revoke a lost laptop

Do this as soon as a PC is lost or stolen.

1. On any other PC of the mesh run `orchestrator mesh remove <machine>`. It deletes the PC's member row, makes every
   reachable peer revoke its peer key and drop its remote, and drops its `mesh_<machine>` SQL login. The laptop's token
   stops working on its next request to any peer that revoked it, and any open stream is checked against the key.
2. If the command says a step failed, run it again. If it could not drop the login it prints the T-SQL; run that on
   the server. The statement kills the login's open sessions, drops its users in both databases and drops the login.
3. A peer that was off when you ran the command still holds the laptop's key. Run the command again when it is back
  .
4. In the Tailscale admin console remove or expire the laptop's device. This is the step that closes its route to
   the server.
5. Claude logins on the laptop are not in the mesh. Sign out of or revoke them on the Claude side if needed.

## Add a PC to the mesh

The one way in (M.ORCH-T2732), as done on omni on 2026-12-04. "Here" is a PC already in the mesh.

Which name? `<name>` is the PC's Tailscale machine name, which defaults to its Windows computer name in lowercase
(OMNI -> omni); it isn't case-sensitive. Find it with `tailscale status` on any mesh PC (second column), the Tailscale
tray icon on that PC ("This device"), or https://login.tailscale.com/admin/machines. Or just run
`orchestrator node invite` with no name and pick from the list: it numbers the tailnet's Windows PCs that aren't in
mesh_members yet, online or offline (with input redirected it prints the list and the command instead). `orchestrator
node install` with no name does the same for the PCs outside mesh_members that already take the install key over SSH.

1. On the new PC: install Tailscale and sign in with the owner's account.
2. Here: `orchestrator node invite <name>`. It sends two files, `Add-This-PC-As-Mesh-Node.cmd` and
   `Add-This-PC-As-Mesh-Node.ps1`, with `tailscale file cp`. On the new PC, open Downloads (accept the files from the
   Tailscale tray icon if asked), double-click `Add-This-PC-As-Mesh-Node.cmd`, and click Yes on the admin prompt. It
   installs the OpenSSH Server, which took about 3.5 minutes on omni. `invite` waits for the new PC's port 22
   (`MeshInviteWaitSeconds`, 600 by default), checks it, and prints the next command.
3. Here: `orchestrator node install <name> --workspace C:\MindAttic\Projects\ --temp C:\MindAttic\ --release C:\MindAttic\Apps\`.
   `--github-owner` and `--topic` default to this PC's own `setup.json` (mindattic and wip unless changed).
4. GitHub sign-in: the install prints `! One-time code (XXXX-XXXX)`. Open https://github.com/login/device in any
   browser, enter that code, and approve it for the mindattic account. The install continues on its own.
5. If a Tailscale SSH approval link (`https://login.tailscale.com/a/...`) appears while it makes the node's SQL login on
   mindattic-01, open it and approve.
6. At the end, sign the Claude logins in on the new PC (until M.ORCH-T2725 copies them over).

The `.ps1` is `enable-mesh-install.ps1` with this PC's public install key filled in; the `.cmd` only asks for admin
rights and runs it. `enable-mesh-install.cmd -FromNode <node>` by hand is no longer the documented path.

## A headless node

A rented Linux box runs the headless node shape (docs/plans/MESH-ELECTRON-LINK.md decision 5): the daemon, CliHost and
the gateway only, with no UiHost, Electron, Scheduler jobs or SQL.

### The node bundle

`.\run.ps1 -NodeBundle linux-x64` on SnowCrash (or `.\scripts\build-node-bundle.ps1 -Runtime linux-x64`) builds it from
an export of origin/main into `artifacts\node-bundle\` (M.ORCH-T5481). It deploys nothing. Out come
`mindattic-node-linux-x64-v<N>.tar.gz` and the same `manifest.json` beside it as `<name>.manifest.json`. The tarball
holds one folder, `MindAttic.Orchestrator/`, laid out as an install:

| Path | What |
|---|---|
| `MindAttic.Orchestrator.Daemon` | the daemon, self-contained single file |
| `Cli/orchestrator` | the CLI (its net10.0 build), self-contained |
| `TermHost/<version>-<stamp>/` | CliHost, self-contained |
| `Gateway/<version>-<stamp>/` | the gateway, self-contained |
| `ChatHost/node`, `ChatHost/chathost.cjs` | the official Node build for linux-x64 (the same version as SnowCrash's Node, checked against nodejs.org's SHASUMS256.txt and cached in `artifacts\node-cache`) and ChatHost's esbuild bundle, run as `node chathost.cjs` |
| `manifest.json` | the commit, the version, each part's version, and every file's size and SHA-256 |

Every .NET part builds for linux-x64 as it is: the four projects target `net10.0`, and their Windows-only pieces
(ConPTY, the WPF framework reference, which only the CLI's `net10.0-windows` build takes) are not used on Linux. Not in
the bundle: the Claude Code executable ChatHost starts (`claudeExe` in a launch; the Agent SDK's
`@anthropic-ai/claude-agent-sdk-linux-x64` package, or a `claude` install on the box) and the tickets tool.

To check a copy arrived whole, compare each file with the manifest:

```sh
tar -xzf mindattic-node-linux-x64-v<N>.tar.gz
cd MindAttic.Orchestrator && jq -r '.files[] | "\(.sha256)  \(.path)"' manifest.json | sha256sum -c --quiet
```

## The mesh install key

`orchestrator node install` (M.ORCH-T2628) signs in to a new machine over SSH with one key pair, the mesh install key.

- Made once by `orchestrator node install-key` on the first machine: ed25519, its private half DPAPI-sealed to that Windows
  user in `%APPDATA%\MindAttic\Mesh\install-key.dpapi`, the public half beside it (`install-key.pub`) and served by that
  machine's gateway at `/mesh/install-key`. Nothing secret is in the repo; copy the sealed file only by re-making the key.
- A machine trusts it after `Add-This-PC-As-Mesh-Node.cmd` from `orchestrator node invite` (one UAC prompt there): the public half goes into
  `C:\ProgramData\ssh\administrators_authorized_keys` (Administrators and SYSTEM only). sshd listens only on the machine's
  Tailscale IPv4 (a scheduled task at every start and sign-in moves it when that address changes), accepts keys only
  (`PasswordAuthentication no`), and its firewall rule allows TCP 22 only from 100.64.0.0/10 on the Tailscale interface;
  Windows' own allow-all OpenSSH rule is turned off. Log: `C:\MindAttic-Setup\enable-mesh-install.log`.

Security: the install key is an administrator key. Whoever holds its private half has full control of every machine that
trusts it, the same trust as a mesh peer key, reached only from inside the tailnet. Keep remote install on only while
you need it.

Revoking:

- One machine: `orchestrator node install <pc> --disable` from a node, or `C:\ProgramData\MindAttic\enable-mesh-install.ps1 -Disable` at the PC.
  It removes the key line, stops and disables sshd, and removes the firewall rule and the re-check task.
- The key itself (lost or leaked machine holding it): run `-Disable` on every machine that trusts it, delete
  `install-key.dpapi` and `install-key.pub` on the machine that holds them, make a new one with
  `orchestrator node install-key`, and run `orchestrator node invite` again for each PC where remote install is still wanted.
- Remove the lost machine from the tailnet in the Tailscale admin console too: without the tailnet nothing reaches port 22.

## Version skew and updating a node

Each PC reports a build and a mesh protocol (`TermGateway.MeshProtocol`, currently 1) on its member row. The mesh's
protocol is the newest one spoken by a PC seen within `MeshPeerStaleSeconds`. A PC behind it:

- is refused claims ("LAPTOP needs update"), is left out of pacing sums, and is not admitted by `/mesh/join`;
- can still be watched and typed into.

To update a node, pull the repos on it and run setup again with `-Redeploy`:

```powershell
.\Setup-Node.cmd -Redeploy
```

`-Redeploy` runs `run.ps1` of MindAttic.Vault, MindAttic.Tickets, MindAttic.Orchestrator and MindAttic.Launcher again.
Without it, setup skips apps that are installed (Vault is deployed on its own when only it is missing).

To bring every other online node to the build deployed here, run `orchestrator mesh deploy --app <core repo>[,<core repo>...]`
(M.ORCH-T2739). Each app's commit is this node's `<Release folder>\<repo>\.publish.json` commit, or `--commit <sha>` for one
app; a dirty build or a commit not on origin/main is refused. It runs `orchestrator node update` for `MeshDeployParallel`
nodes at a time and prints one line per node: ok with the new commit, or failed with the step and that node's log under
`<Temp folder>\MindAttic\MeshDeploy`. Offline nodes are listed and catch up when they return; this node's deploy is never
touched, and a deploy started by a mesh update (`MINDATTIC_MESH_SYNC=1`) never fans out again. The Orchestrator's
`run.ps1 -Redeploy -Commit <sha>` builds exactly that commit of origin/main, so `node update` puts every node on the same one.

`--transport auto|mesh|ssh` picks how the build gets to each node (M.ORCH-T3798). `ssh` is `node update` as above: the node
builds the commit itself. `mesh` ships the build deployed here, the files of `<Release folder>\<repo>`, over the node's mesh
link: the CLI asks this machine's Gateway (`POST /mesh/deploy`, answered only on loopback and only for the owner key's
token), which finds the node's NodeId in the roster and sends the build's manifest and files on the link's deploy channel;
the node checks them and installs them without building. A node with no link, or one that refuses the channel, fails under
`mesh`. `auto`, the default, ships over the link when there is one and runs `node update` for a node without. Only the
clean build deployed here can be shipped, so a `--commit` other than the deployed one goes over SSH under `auto` and is
refused under `mesh`. Each node's line says which path it took: `ok over the mesh link` or `ok over SSH`.

## Rolling upgrade

Two numbers move independently. The **mesh protocol** (`TermGateway.MeshProtocol`, on each member row) is what PCs say to
each other: claims, pacing and `/mesh/join`. The **schema version** (`MeshSchema.Version`, recorded in `mesh_schema`) is
the shape of the shared tables. A build knows the schema version it needs; a node finding the database behind it is told
the owner step and never runs DDL itself. Features tied to a newer schema (pins need 3, machine stats 2) switch off on an
older database rather than fail.

Never have more than one version in flight: every PC is on build N or N+1, never further apart (the rule of F1's online
schema change, Rae et al., VLDB 2013). Roll out in this order:

1. **Expand (owner step).** Apply the new schema on the server as its administrator: run setup on one PC, which applies
   `orchestrator mesh schema --print` through Tailscale SSH, or apply that T-SQL yourself. An expand only adds: new
   tables, nullable or defaulted columns, new indexes. Old builds keep working against it.
2. **Update nodes one at a time.** On each PC, pull and run `.\Setup-Node.cmd -Redeploy`, or from a node that has the
   mesh install key, `orchestrator node install <pc> --redeploy`. Wait for that PC to come back (its row's `last_seen`
   moves and the Team Wall shows it) before the next. A PC still on the old protocol is marked "needs update" and refused
   claims while the newer ones run, so one at a time never double-claims.
3. **Contract later.** Only once every member row shows the new build, drop what the old build used (columns, tables,
   compatibility code), as a schema version of its own, in a later release.

**Trigger changes are breaking.** The ownership triggers (`mesh_members_owner` and the others in `MeshOwners`) judge
every write from every build at once, so a changed trigger is not N-1 safe: an old build's write can fail under the new
rule. Update every node first (step 2, with the new build tolerating both the old and the new trigger), and change the
trigger last, as its own owner step. A protocol bump is breaking the same way: PCs on the old protocol stop claiming and
pairing until they are updated, so bump it only with a change two protocols cannot share, and update every node right
after.

## Clocks

Every mesh time is judged on one clock, the shared database's (`SYSUTCDATETIME()`): claim leases and their expiry,
orphan grace, the join nonce's window (checked and spent in the same SQL), member staleness and published-burn staleness.
No PC's own clock decides anything, so a PC's wrong clock cannot steal or keep a claim.

- The server runs chrony (it replaced systemd-timesyncd on 2026-12-03), with Ubuntu's pools and Hetzner's own NTP servers
  (`tools/server/chrony/hetzner.sources` in `/etc/chrony/sources.d`). Ubuntu's `chrony.conf` keeps `makestep 1 3`: the clock
  may step only in the first three updates after boot and is slewed from then on, so the database clock never jumps while
  SQL Server runs.
- `tools/server/mesh-clock-check` (in `/usr/local/sbin`, run every 5 minutes by `mesh-clock-check.timer`) logs chrony's
  offset to `/var/log/mesh-clock.log` and warns in the journal when the offset is over its limit, chrony is not
  synchronised, or chrony stepped the clock: `journalctl -t mesh-clock -p warning`. The limit is the service's argument;
  keep it equal to `MeshClockOffsetAlertSeconds`.
- On each PC, `MeshClock` reads the database clock every `MeshDashboardReadSeconds` and warns when this PC is more than
  `MeshClockOffsetAlertSeconds` off it (once, until it comes back) or the gap jumps by more than that between two reads (a
  step on either side). Fix a PC's time with `w32tm /resync`.

## Starting a CLI on another PC

`orchestrator mesh start <pc> <repo> --login <who> [--prompt <text> | --prompt-file <path>]` starts a CLI in a repo on
another PC of the mesh (M.ORCH-T2715). It calls that PC's gateway (`POST /sessions`) with this PC's peer key, over the
pinned certificate the mirrored tabs use. `<who>` is an email, or a member's name, alias or initials; that login must
already be signed in on the other PC. The other PC runs its own `orchestrator start --peer` checks (repo pins, memory and
disk guards, the CLIs-per-login limit). The prompt, when given, is the CLI's opening prompt.

On success it prints `Session <id>, agent <agt-...>, host pid <n>.` so `orchestrator tell` can reach that CLI later.
Exit 1 when the start is refused or the PC can't be reached, 2 for bad arguments.

| Error | Meaning |
| --- | --- |
| No mesh machine named X is known here | No gateway remote by that name: run `orchestrator mesh join`. |
| X is a gateway remote here but not a paired mesh peer | The remote has no peer key: `orchestrator mesh join --again`. |
| X didn't accept this machine's peer key | Not paired with it, or its key was revoked: `orchestrator mesh join --again`. |
| The host can't be reached / didn't answer in time | That PC is off, or its gateway or Tailscale is down: `orchestrator mesh doctor`. |
| The host refused it: ... | The gateway's own refusal, such as a token without the start right (interact or peer), or a prompt over its limit. |
| X's Orchestrator is older than this one | Update that PC. An older gateway that starts the CLI but drops the prompt is reported in yellow. |

The prompt is limited to `MaxStartPromptChars` characters (8000 by default) on both PCs; a longer one is refused (413)
before anything starts. The gateway's log and audit record a prompt only as its length and the start of its SHA-256,
never its text. A CLI under a member's own Windows account (hub phase 2b) does not take a prompt yet; that start is
refused as not supported.

## Typing into a mirrored CLI from either PC

With `MeshMirrorPeerTabs` on, every running CLI on another mesh PC is a tab here (M.ORCH-T2694), and every one of those
tabs takes typing (M.ORCH-T2793). A mesh peer's key mints a peer-scoped token whose subject is the gateway's owner, so
the gateway lists each shared CLI to a peer with `"access":"interact"`; no `orchestrator gateway grant` is needed. One
CLI has one keyboard (M.ORCH-T2558): the first key typed in a tab that doesn't hold it sends TakeSize ahead of the keys,
so the keyboard and the terminal size move to that PC at once, with no menu step and no wait for the holder's
`InputHandoffSeconds`. The PC without the keyboard letterboxes to the holder's size and shows "Keyboard taken by <PC>".
Closing a mirrored tab only drops its stream; the CLI runs on on its own PC, and the tab comes back when the CLI is next
seen with a new id. Only Stop (in the mesh sidebar) ends it.

### Acceptance: two-PC typing test

Run this after any change to the gateway, CliHost, the relay or the mirrored tabs. You need two mesh PCs, A and B, both
on the same build, both paired (`orchestrator mesh doctor` clean on each), with `MeshMirrorPeerTabs` on.

| # | Do | Expect |
| --- | --- | --- |
| 1 | On A, start a CLI (any repo). | Within one mesh read, B shows it as a tab without bringing it to the front. Its tooltip in B's sidebar says "Open and type into", not "Watch". |
| 2 | On B, select that tab and type `hello` without clicking a menu. | Every letter appears on B and on A at once. A's tab shows "Keyboard taken by B"; A letterboxes if its window is larger. |
| 3 | On A, at once (inside `InputHandoffSeconds`), type ` world`. | Nothing is dropped: the first key moves the keyboard back to A, B's tab shows "Keyboard taken by A", and both show `hello world`. |
| 4 | Resize B's window while B holds the keyboard. | The CLI redraws to B's size; A letterboxes. Type one key on A: the CLI redraws to A's size and B letterboxes. |
| 5 | Press Enter on B. | The prompt runs once; the output streams to both PCs. |
| 6 | Watch B's tab while the prompt runs, then once it ends; then have the CLI ask something (a permission prompt). | B's tab shows the same badge as A's own tab, within one mesh read (M.ORCH-T2816): busy (with its subagent count) while it works, the idle badge at its prompt, asking while it waits on the person. Never a permanent zzz. With A's dashboard closed, B falls back to the title's glyph (spinner busy, ✳ or ⏸ idle) or shows no badge. |
| 7 | On B, open the tab's menu (right-click or its ⋯). | Rename and Change Color name only B's tab. Copy PID, Pop out and Move to are greyed, each tooltip saying the CLI runs on A; Undock and the broadcast items aren't there. Dragging the tab onto another login in B's sidebar says to move it from A. |
| 8 | Close the tab on B. | The CLI keeps running on A (its tab on A is untouched). B does not open it again until it has a new id. |
| 9 | Repeat 1 to 8 with the CLI started on B and typed into from A. | Same results, PCs swapped. |
| 10 | Only on a scratch mesh: run `orchestrator mesh remove B` on A, then type into A's CLI from B's tab. | Nothing reaches A; B's stream is refused once A has revoked B's key. Pair again with `orchestrator mesh join --again`. |

A tab that shows "watch only" in step 1 means the peer key is missing or revoked (`orchestrator mesh join --again`), or
the CLI's gateway is older than M.ORCH-T2556. Keys that only land after a second press mean that PC runs a build older
than M.ORCH-T2793.

### Automated check: `orchestrator mesh mirror-check`

`orchestrator mesh mirror-check <node>` (M.ORCH-T3105) runs the heart of the test above without a person at either
keyboard. On this machine's peer key it asks the node's gateway for a probe session (`POST /mesh/mirror-probe`: an unlisted
echo shell in a scratch folder, never in `GET /sessions`), attaches two viewers to it from here, A and B, and then:

| Step | Passes when |
| --- | --- |
| start probe | the node's gateway answers with a session id |
| attach A, attach B | each viewer gets its Replay and Live |
| type | a fresh nonce and Enter go through A |
| live output | B's live output shows the nonce |
| replay | a third, fresh attach's Replay holds it |
| typing | B gets a Typing frame naming this machine as the keyboard's holder |
| echo | A's own output echoes the nonce within `MirrorEchoMaxMs` (default 2000) |
| end probe | the probe session is ended (always, once it started) |

Each step gets `MirrorCheckTimeoutSeconds` (default 30). It prints one line per step and a last line naming the first
failure; `--json` prints the result (steps, nonce, echo time). Exit 0 when every step passed, 2 naming the first failing
step, 1 when the node isn't a paired peer. With no node named it checks the one paired peer.

`--both` (M.ORCH-T3106) proves the other direction too: after its own check this machine asks the node's gateway for
`POST /mesh/mirror-check` (a peer's key only; anything else is 403), and the node runs the same check back against this
machine's gateway, answering its result. Each step's line then names its side, `SnowCrash->Omni` or `Omni->SnowCrash`,
and exit 2 names the failing side and step. A side that couldn't run at all (an older node, unreachable) shows as one
failed `run` step saying why.

A `start probe` that fails with "older than this one" means the node's gateway predates M.ORCH-T2832; a 403 means the
peer key isn't accepted as the owner's (`orchestrator mesh join --again`).

## Cross-machine mail

`orchestrator tell <who> "<text>"` (M.ORCH-T2717) reaches a CLI on another PC of the mesh as it reaches one here.
`<who>` is looked up on this PC first; when no CLI here is it, the shared agent directory (`mesh_agents`, which each
daemon refreshes every `MeshAgentPublishSeconds`) is asked. Name a CLI on a given PC as `pc:folder`, `pc:agt-...`,
`pc:login` or `pc:pid`; an agent id alone goes to the PC that runs it. When a name matches more than one agent across
the mesh, nothing is sent and the candidates are listed as `pc:agt-... (folder, login)` to pick from.

The message goes into `mesh_mail`, from this PC and signed by the real sender, as local mail is (its agent id, else its
login; there is no `--from`). The output says which PC and CLI it went to. On the other PC the daemon, every
`MeshMailRelaySeconds`, copies each message for that PC into its local mailbox under an id made from the `mesh_mail` id,
then marks the row delivered only if no one has yet. A copy already in the mailbox is never made again, so a daemon that
dies between the copy and the mark delivers the message once. The CLI takes it at its next prompt, like local mail, and
the next relay pass sets the row's `read_at`. A message addressed to a session or folder with no CLI there yet waits,
said once in the log. The CLI sees the sender as `pc:agent` under a heading that says the mail is from another machine
and not from its user; `orchestrator tell pc:agent "..."` replies. Daemon logs record a message's id, PC, recipient
and length, never its body.

`--wait <seconds>` stays up to that long and says when the message was delivered and when its CLI read it, looking every
`MeshMailWaitPollSeconds` (it works for local mail too). Not a mesh member, or a shared database older than schema
version 5: `tell` behaves as before, and a `pc:name` target is refused with the reason.

## Mesh doctor

`orchestrator mesh doctor` checks this PC's mesh links and prints one row per check: ok, warn or fail, what it found and
what to do. `--json` prints the same as JSON. Exit 0 when all are ok, 1 when any warns, 2 when any fails. Run it first
when anything about the mesh looks wrong, and after a VPN or network change.

| Check | Ok | Warn | Fail |
| --- | --- | --- | --- |
| `tailscale` | tailscaled is Running and this PC has a tailnet IPv4 | | CLI missing, tailscaled not running, or no address |
| `members` | (shown only when not ok) | no other PC in `mesh_members` | `mesh_members` can't be read |
| `ping <pc>` | `tailscale ping -c 1` answered directly (ms shown) | answered through a DERP relay: works but slower | no pong |
| `health <pc>` | the PC's gateway `/health` answered over its pinned certificate | no gateway or no pin recorded | no answer, or the certificate is not the pinned one |
| `rendezvous` (with `MeshRendezvous` set) | registered; shows the round trip, this PC's public address and the roster version | only the relay works: the echo gave no public address, or every open link is relayed | not registered, or the gateway reports no registration |
| `db mesh`, `db tickets` | the connection opened within `MeshDoctorSlowConnectMilliseconds` | slower than that, or no Tickets `database.json` | it didn't open (`MeshConnectTimeoutSeconds` bounds the wait) |
| `same instance` | Mesh and Tickets name the same SQL instance (compared as Tickets' fence compares them) | | they differ: fenced close is off |
| `hub` (on a spoke, instead of the `db` and `same instance` checks) | the hub answered; names the path (the mesh link's, or the fallback URL), the round trip and `MeshStoreAccess` | slower than `MeshDoctorSlowConnectMilliseconds` | hub unreachable, naming the path tried; the hub refused; or `MeshHubMachine` names no hub |
| `hub schema` (on a spoke) | the hub's schema is this build's or newer | behind: this build runs without the newer features | older than this build requires |
| `dns <pc>` | the OS resolver agrees with `tailscale ip -4 <pc>` | it disagrees or can't resolve the name: a VPN's DNS overrides MagicDNS | |
| `firewall` (Windows) | `MindAttic-SQL-Tailnet` admits 1433 on the `Tailscale` adapter only, or no local SQL on 1433 | local SQL on 1433 with no rule, or the rule disabled | the rule scoped to another adapter, the adapter missing, or another enabled inbound allow rule with an explicit TCP port covering 1433 on any interface |
| `exposure` | lists every socket the Orchestrator's processes and SQL Server listen on beyond loopback, the mesh's UDP ports with their firewall scope ([mesh-transport.md](electron/mesh-transport.md) 11.1) | under `mesh.transport` = `mindattic`, the `MindAttic-SQL-Tailnet` rule is still there; under any, another Orchestrator process listens on TCP, a transport rule admits Public networks, or the firewall can't be read | under `mindattic`, the gateway or SQL Server listens on TCP beyond loopback |
| `clock` | within `MeshClockOffsetAlertSeconds` of the database clock | further off | |

A spoke (`MeshStoreAccess` = `hub`, and not the hub itself) opens no SQL: its members and clock are read through the hub
too, and `clock` is left out while the hub is down. `mesh repoint`, `mesh seal-password` and `mesh tls` say they don't apply
there, change nothing and exit 0. The line under the `mesh doctor` and `mesh versions` tables names this PC's store access
and the hub.

The firewall check reads the active policy (`Get-NetFirewallRule -PolicyStore ActiveStore`) and counts only rules that
name port 1433 (alone, in a list or a range); program rules with any port are not counted.

The daemon also runs the doctor on its own every `MeshDoctorIntervalMinutes` (10 by default; 0 turns it off) on a PC that
is in a mesh, in the background so the firewall check's few seconds never hold anything up. It keeps the last result in
`mesh-doctor.json` beside `settings.json` and logs each check when it starts to warn or fail, and once when all clear.
Every check that warns or fails shows in the dashboard's status bar warnings, its detail and fix in the tooltip, until a
later run finds it ok; a result older than two intervals (the daemon stopped) is not shown.

## Always-on VPNs (ProtonVPN) and carrier-grade NAT

A PC can keep an always-on VPN (ProtonVPN or any other WireGuard VPN) and stay in the mesh. Each case below is one row of
`orchestrator mesh doctor`; run it after turning a VPN on or changing networks.

- **They coexist.** Tailscale installs a route for each peer's tailnet address (a /32 per peer) on its own `Tailscale`
  adapter. Those routes are more specific than the VPN's default route, so mesh traffic goes to Tailscale and everything
  else to the VPN. Checked by `tailscale` and `ping <pc>`.
- **Direct or relayed.** Tailscale first tries a direct UDP path between the two PCs. A VPN or firewall that blocks it
  leaves Tailscale on a DERP relay: slower, not broken. All mesh traffic (SQL, the gateways) is TCP and works either way.
  `ping <pc>` warns on a relayed path; allow Tailscale through the VPN or split-tunnel it to get the direct path back.
- **Resolver drift.** A VPN's DNS leak protection can take over name lookups, so a peer's name no longer resolves through
  MagicDNS, or resolves elsewhere. `dns <pc>` compares the OS resolver with Tailscale's answer and warns when they differ.
  Write peers' tailnet addresses (100.x) into connection strings and config rather than names, or let MagicDNS through
  the VPN.
- **Carrier-grade NAT.** Some ISPs (mobile, fixed wireless, some fibre) give the PC an address from 100.64.0.0/10, the
  same range the tailnet uses. A firewall rule scoped by address alone can then admit the ISP's network as if it were the
  tailnet, so the SQL rule names the `Tailscale` adapter instead (`enable-sql-tailnet.ps1`, MAT-T563). `firewall` fails
  when the rule names another adapter, the adapter is missing, or a broad inbound 1433 rule is enabled.

### SnowCrash and Omni on the HOA LAN (checked 2026-12-20, M.ORCH-T5476)

Read-only checks from SnowCrash at about 05:00 UTC, with Omni awake on the HOA LAN. The HOA LAN hands out addresses from
100.64.0.0/10, the tailnet's range: SnowCrash is 100.72.14.170/22 on `Ethernet`, Omni is 100.72.13.174. An address in
that range says nothing about which network it is on.

| Check | Result | Evidence |
| --- | --- | --- |
| LAN traffic to Omni bypasses ProtonVPN | yes | `Find-NetRoute 100.72.13.174` picks `Ethernet`, on-link route 100.72.12.0/22; ProtonVPN's 0.0.0.0/0 is less specific. No ProtonVPN change needed. |
| HOA client isolation between the two | none | Ping 1 ms; TCP 445 on 100.72.13.174 connects from SnowCrash. |
| Omni's mesh ports on its LAN address | closed | TCP 7443 and 22 time out on 100.72.13.174 (old pre-split build; sshd listens on the Tailscale address only, by design). |
| SnowCrash's gateway on its LAN address | TCP no, UDP yes | TCP 7443 listens on 127.0.0.1 and 100.64.100.7 (Tailscale) only; UDP 7445 (QUIC) and 7447 (LAN announce) listen on all addresses. Firewall: `Ethernet` is Private, and UDP 7445/7447/7448 rules allow Domain and Private. |
| LAN announce seen both ways | not seen | Omni's old build doesn't announce. SnowCrash's `LanDiscovery` joins 239.255.77.77 and sends without naming an interface, so Windows uses the lowest-metric multicast route: `Radmin VPN` (interface metric 1) ahead of `Ethernet` (25). SnowCrash's announces most likely leave on Radmin VPN, not the LAN. Fixed by M.ORCH-T5501 (join and send per interface, below). |
| QUIC on the LAN address | not tested | Nothing on Omni answers UDP 7445 until it runs the split builds. |
| Tailscale on SnowCrash | offline | `tailscale status` can't reach the coordination server, and `mesh doctor` has no pong from omni over the tailnet (M.ORCH-T5198). Omni shows as active on relay `ord`. |
| Membership | omni stale | `mesh_members`: snowcrash last_seen 2026-12-20 04:59 UTC, omni 2026-12-19 06:27 UTC. `/mesh/paths` is empty. |

So the LAN itself is open between the two PCs and ProtonVPN leaves it alone. What is missing is on the nodes: Omni needs the
split builds (M.ORCH-T5158). The announce-both-ways and QUIC-on-LAN checks are repeated once Omni runs the split builds.

**The announce names each interface (M.ORCH-T5501).** `LanDiscovery` now joins 239.255.77.77 (and ff02::7747) on every up,
multicast-capable, non-loopback interface with an address of the family, and sends each announcement once per interface with
`IP_MULTICAST_IF` set to it, so a low-metric VPN adapter such as Radmin VPN no longer takes the only copy. VPN and tunnel
adapters get a copy too; the receiver keeps the first copy per NodeId and time and drops the rest as "not newer than the
last", never by address range (the HOA LAN and the tailnet share 100.64.0.0/10). The interfaces are listed again at every
announcement (`MeshLanAnnounceSeconds`) and at once on an address change.

**Why the LAN path needs UDP 7445, not TCP 7443 (M.ORCH-T5501).** An announcement carries the QUIC link port (7445), so a
LAN hint is dialled over QUIC, and the QUIC listener is on every address (`[::]:7445`, dual-mode). The link's channels carry
what the mesh sends node to node (rpc, term streams, the hub store). TCP 7443 is used on the LAN only by the fallback when
QUIC fails: `/mesh/link` on the gateway at the member's machine name. The gateway's `Bind` setting stays the owner's choice
(loopback plus the overlay address on SnowCrash), because widening it opens the gateway's owner-token routes on the LAN,
not only the certificate-checked `/mesh/link`. A LAN whose firewall drops UDP 7445 needs `Bind` to include the LAN address
(or `*`) for the fallback to reach it; the HOA LAN allows UDP 7445/7447 (Private profile), so QUIC is enough there.

### Omni's builds and how to update them (checked 2026-12-20, M.ORCH-T5158)

`orchestrator mesh versions`: Omni runs Orchestrator v163 (commit 6b20497, built dirty), Vault 370ce9c, Tickets 1672dcf,
Launcher 5e6e6e9 and Scheduler a05a8d3; SnowCrash runs Orchestrator v185 (6ef25ba). Omni's 6b20497 is on this repo's
main, so its checkout fast-forwards to the split builds. Every automated path to Omni (`node install`, `node update`,
`node exec`, `mesh deploy`) runs over SSH or the mesh link on the tailnet, and neither reaches Omni while SnowCrash is off
Tailscale. Either:

- bring SnowCrash back on Tailscale (M.ORCH-T5198), then from SnowCrash run
  `orchestrator node install omni --check` and `orchestrator mesh deploy --app MindAttic.Orchestrator --transport ssh`; or
- at Omni, in its MindAttic.Orchestrator checkout (the one at 6b20497), run `git pull --ff-only` and then
  `.\Setup-Node.cmd -Redeploy`.

## Sharing a node's own database

A database can stay on the PC that owns it and still be used from the other PCs; it doesn't matter to an app whether a
database lives on the shared server or on a node. The example: the rig keeps Prose in its own SQL Server, and omni's apps
use it (M.ORCH-T2718).

1. **On the rig, host it.** `orchestrator mesh db host Prose --database Prose` (add `--instance <name>` for a named
   instance). It checks Prose exists on the rig's SQL Server (Windows authentication), records `Prose` in `mesh_databases`
   as hosted by the rig, and shows the `firewall` row of `mesh doctor`: the rig's SQL Server has to admit 1433 on the
   `Tailscale` adapter (`enable-sql-tailnet.ps1`). Only the host machine can set or change its rows.
2. **On the rig, grant omni.** `orchestrator mesh db grant Prose omni`. omni has to be online and paired
   (`mesh join`); if it isn't, nothing is made and nothing is queued: grant again when it is. The rig then makes, or
   resets, the SQL login `meshdb_omni_prose` with a random password of `MeshDbCredentialChars` letters and digits that is
   never printed or logged, adds it to Prose as a user in `db_datareader` and `db_datawriter` only (never `db_owner`), and
   sends `{name, host address, database, login, password}` to omni's gateway on the rig's peer key over pinned TLS. The
   host address is the rig's tailnet IPv4 at that moment, never a name. If omni doesn't keep it, the rig drops the login
   again.
3. **On omni, it is kept.** omni's gateway hands it to `orchestrator mesh db receive`, which keeps it only when
   `mesh_databases` names the sender as Prose's host and the login is the one made for omni. It writes the `Prose` entry
   in the Vault Databases bucket (`%APPDATA%\MindAttic\Databases\providers.json`: host, database, user,
   `trustServerCertificate`) with **no password**; the password is DPAPI-sealed for omni's Windows user in
   `%APPDATA%\MindAttic\Mesh\db-prose.json`, which the entry names as `passwordFile`. Vault's own entries hold passwords in
   plain text, so the sealed file is the safer of the two; Vault's Databases reader (M.VALT-T271) ignores the extra field.
4. **What omni's apps see.** `ConnectionStrings:Prose` from Vault, pointing at the rig's tailnet address with login
   `meshdb_omni_prose`, read and write on Prose's tables and nothing else. Until apps fill the password from the sealed
   file, read it with `MeshSqlLogin.Read`. `orchestrator mesh db connect-string Prose` on omni prints the connection
   string with the password shown as `***` (or `(missing)` when the sealed file doesn't unseal there), for checking.

`orchestrator mesh db list` shows every database in `mesh_databases` and, for those this PC hosts, which peers it has
granted (its `meshdb_<peer>_<name>` logins). `orchestrator mesh db revoke Prose omni` on the rig drops omni's user and
login; omni's sealed password then opens nothing. Grant again to reset a password. While the shared database's schema is
older than version 5, `host`, `grant`, `revoke`, `list` and the receiving side stop and say so.

## App logins on the shared SQL Server

Each app gets one SQL login on the shared server, `app_<app>`, made with `orchestrator db provision <app> --database <db>...
[--entry <Name>=<db>...] [--create-databases <prefix>]` (M.ORCH-T3225). On a mesh node every other node needs the same
credential, so provision hands it to all of them (M.ORCH-T3226):

1. **Every paired peer must answer first.** Provision asks each paired mesh peer's gateway for a listing; when any one
   doesn't answer, nothing is made and nothing is queued, and it names the peers that didn't. Provision again once every
   peer is online.
2. **The login is made here** as before: a new password made on this machine and sent to the server only as a parameter,
   sealed in `%APPDATA%\MindAttic\Mesh\db-app-<app>.json`, one Vault Databases entry per ConnectionStrings name.
3. **Each entry is recorded in `mesh_databases`** with the server's host name and kind `remote`. The owner trigger lets only
   a machine write its own rows, so this row has to be written by the shared database's admin (its owner or a
   sysadmin); for any other login the record is refused and the provision undone.
4. **Each peer is handed every entry** over its gateway, on this machine's peer key and pinned TLS. A peer's
   `orchestrator mesh db receive` keeps a credential for a `remote` row from any paired node, but only when the login is an
   app's `app_<app>` and the database is the row's; it seals the password in the same `db-app-<app>.json` file and writes
   the entry with no password, as for a shared node database.
5. **If any peer doesn't keep it**, or the record is refused, the login is dropped on the shared server and this machine's
   entries and sealed file are removed. Peers that already kept it hold a password that opens nothing; provision again to
   reset it everywhere.

Neither the password nor a connection string with it is printed, logged or put on a command line at any step.

## A node's store on the shared SQL Server

Each mesh node's own Orchestrator store (claims, pacing, settings, assignments) can live on the shared server as its own
database `MindAttic.Orchestrator.<machine>`, opened with the node's existing sealed mesh login, instead of a local SQL
Server (M.ORCH-T3215, M.ORCH-T3223). Run every step below on the node itself.

**Prerequisites.** `orchestrator mesh seal-password` has sealed this node's mesh login (`sql-login.json`), and
`mindattic_provisioner` is bootstrapped on the shared server (`orchestrator db admin bootstrap`, once per mesh). `database.json`
keeps the connection string for `MindAttic.Orchestrator.<machine>` without a password; `OrchestratorCosts.ServerConnection`
in MindAttic.Tickets fills it back in from the same sealed login (`MeshSqlLogin.Fill`, M.TIX-T816), so
`EstimateSeed` can still open it read-only.

**1. Make the node's database.** `orchestrator db host-store [--machine <name>]` makes `MindAttic.Orchestrator.<machine>`
on the shared server as `mindattic_provisioner` (collation `Latin1_General_100_BIN2`, files under `OrchestratorRemoteDataPath`)
and makes the node's `mesh_<machine>` login `db_owner` of it, only. Idempotent: safe to run again.

**2. Back up the node's current store.** If this node currently keeps its data in a local SQL Server database
(`orchestrator db` prints `SQL Server: ... localhost/MindAttic.Orchestrator`), take a `COPY_ONLY` backup of it first, so
nothing is lost if a later step goes wrong:

    BACKUP DATABASE [MindAttic.Orchestrator] TO DISK = N'R:\Backups\Databases\MindAttic.Orchestrator_Local_<date>.bak'
        WITH COPY_ONLY, CHECKSUM, INIT;

(the convention other local-only databases use when they move off a machine, e.g. `<db>_Local_<date>.bak`). The local
database itself is left exactly as it was; this is a safety net, not the move.

**3. Stop what writes to it.** Stop the daemon (`Stop-Process -Name MindAttic.Orchestrator.Daemon`) and, if one is
running, the dashboard (`MindAttic.Orchestrator.Wpf`), so nothing writes to the node's store while it moves. A hosted
CLI's CliHost is unaffected and keeps running.

**4. Bring the data back into the file, if it isn't there.** `orchestrator db migrate --mesh` always reads from
`data/orchestrator.db` (`OrchestratorDb.LivePath`), never from whatever this node currently has configured. A node already
on a local SQL Server keeps that file cleared of everything but its mirrored tables (`settings`, `assignments`, `state`),
so migrating straight from there would push a near-empty file over the shared server and, with `--replace`, lose the node's
real history. Run `orchestrator db back` first: it copies the local SQL Server's data into `data/orchestrator.db` and
turns off local SQL Server use for this machine. A node starting from SQLite alone already has its data in the file, so
this step is a no-op (`db back` says so and does nothing).

**5. Move it to the shared server.** `orchestrator db migrate --mesh --replace` targets `MindAttic.Orchestrator.<machine>`
with the node's mesh login, checks every table's row count copied matches what was read, then switches this machine to
it; `database.json` keeps the connection string without the password. `--replace` is needed because `host-store` already
made the database (step 1), even though it holds no data yet.

**6. Check it.** `orchestrator db` (no arguments) prints where the data is and a row count per table; compare it against
what `db back` printed in step 4 (or the backup's row counts) to confirm nothing was lost in the move.

**7. Restart what was stopped**, then do one of each to check the node actually works against the shared server: `orchestrator
status` (reads assignments and live sessions), `orchestrator settings --max-delay <n>` (a round-trip write), and
`orchestrator budget` (the pace gate's own read). The first query against the new connection is slower than usual (a cold
TLS handshake over the tailnet); that alone isn't a problem.

**Rollback.** The local SQL Server database from step 2 is untouched (step 4 only stops this machine pointing at it, it
never drops it): `orchestrator db migrate --server localhost --database MindAttic.Orchestrator --replace` pushes the
current file back onto it and repoints this machine there, or restore the `.bak` from step 2 if the local database itself
was altered since.

**On the node in one command.** `orchestrator db cutover --yes` (M.ORCH-T3299) does steps 2-7 for this machine in order and
stops at the first failure: it checks `MindAttic.Orchestrator.<machine>` opens with the sealed mesh login (refusing, and
naming `db host-store --machine <name>`, when step 1 hasn't been done), records every table's row count, backs up the local
SQL Server store (`COPY_ONLY` to `R:\Backups\Databases\MindAttic.Orchestrator_Local_<machine>_<yyyyMMdd>.bak`) or copies
`data/orchestrator.db` there, stops the daemon and the dashboard (never a CliHost, TermViewer or the gateway), runs `db back`
then `db migrate --mesh --replace`, compares every table's count with the recorded one and rolls back as above on any
difference (naming the tables), starts the daemon again (and the dashboard, when it was running and there is a desktop to
start it on), then reads back `status`, `budget` and `database.json` (the mesh server, `MindAttic.Orchestrator.<machine>`,
no password). It prints a report of each step, the counts before and after and the backup's path, never a password. Without
`--yes` it refuses. Exit 0 done, 1 failed or rolled back.

**From another node: `orchestrator mesh store-cutover <machine>`.** Nobody has to be at the node, and no Claude login is
needed there: this asks that peer's gateway (`POST /mesh/store-cutover`, on this machine's mesh peer key, or the owner's
interact token) to run `orchestrator db cutover --yes` there, and prints the report it sends back; its exit code is the
peer's (2 when the peer couldn't be asked). It waits `MeshStoreCutoverTimeoutSeconds` (900 by default; the Settings modal or
`orchestrator settings`), which the peer's gateway also allows the cutover, and the cutover runs to the end even if the
caller goes away. Any other token is refused and audited. `orchestrator mesh store-status <machine>` runs bare
`orchestrator db` there (`GET /mesh/store-status`, read-only), to see where its data is before and after.

## Moving the shared databases

`MindAttic.Tickets` and `MindAttic.Mesh` can live on the Linux server box or in the default SQL Server instance of a
Windows mesh node (M.ORCH-T2719, docs/MESH_ARCHITECTURE.md a, "Where the shared databases live is a choice"). They always
move together: the fenced close needs both on one instance. `tools/mesh-move.ps1` does the move in either direction;
`setup-node.ps1 -ServerKind Linux|Windows` (default `Linux`, exactly as before) sets nodes up against either kind.

**A Windows host.** On the node that will hold the databases, `setup-node.ps1 -ServerKind Windows -Server <this node>`:

- prepares its SQL Server through one administrator command, which it prints when not elevated (`setup-node.ps1
  -ServerKind Windows -Server <node> -SqlHostAdmin`): `MindAttic.Agency\shared\mesh\enable-sql-tailnet.ps1` (TCP 1433, the
  firewall rule on the Tailscale adapter only, mixed authentication) and a certificate for the node's tailnet name, a
  self-signed RSA one valid ten years in `LocalMachine\My`, its key readable by the SQL Server service account, set as the
  instance's certificate (`ForceEncryption` stays off unless `-ForceEncryption`). Not `tailscale cert`: its Let's Encrypt
  certificate is replaced every 90 days, which would break every node's pin each time; the Linux server's is long-lived
  for the same reason. SQL Server loads it at its next restart, so restart it at a quiet moment;
- exports the certificate's public half to `%APPDATA%\MindAttic\Mesh\mindattic-sql-<node>.pem` and prints its SHA-256 and
  the Taildrop command that sends it to a node (`tailscale file cp <file> <node>:`);
- runs the schema and login T-SQL locally as this Windows user (the SQL Server's sysadmin), only when this node's own
  connections point at itself, so it never applies a schema meant for another server.

**Other nodes against a Windows host.** `setup-node.ps1 -ServerKind Windows -Server <host>` joins as before, except that
there is no SSH into a Windows host: it prints one command for the host's owner, `.\setup-node.ps1 -ServerKind Windows
-Server <host> -AddLogin mesh_<machine>=0x0200...`, carrying only SQL Server's salted hash of the password (`CREATE LOGIN
... WITH PASSWORD = <hash> HASHED`); the password itself stays sealed on the node in `sql-login.json`. It pins the host's
certificate from `-ServerCertFile <file>` or, without it, from the file the host sent through Taildrop (`tailscale file
get`), checked with `orchestrator mesh tls --cert <file> --apply` exactly as the Linux server's is.

**The move.** Run `tools\mesh-move.ps1` on the Windows side (it reaches a Windows SQL Server as this Windows user, a
Linux one through `tailscale ssh root@<box>`). Always dry run first:

    powershell -NoProfile -ExecutionPolicy Bypass -File tools\mesh-move.ps1 -From <current host> -To <node> -ToKind Windows -WhatIf

`-WhatIf` runs the read-only preflight and prints every other step. Then the same without `-WhatIf`. In order: preflight
(both answer; the target's major version is at least the source's; an Express target has room under its 10 GB a database;
the target takes SQL logins; neither database is on the target), both source databases set `READ_ONLY` (no write is lost,
the source stays whole as the rollback), exact row counts per table, `COPY_ONLY` backups with checksums copied over the
tailnet, restore under the real names, `READ_WRITE`, the `mesh_*` logins made with their password hashes and SIDs (users
still orphaned are remapped with `ALTER USER ... WITH LOGIN`), row counts compared (any difference stops before any node
is repointed), this machine repointed, the restore epoch bumped on the target with `orchestrator mesh restore-epoch --bump`
(M.ORCH-T2631; it also sets `recovered_at`, M.ORCH-T2720) and the schema owner step applied there when due. A target that already has either database stops the move: the rig's default instance holds a
frozen `READ_ONLY` legacy `MindAttic.Tickets`. `-ReplaceExisting` renames such a database aside to
`<name>.before-move-<stamp>`; it is never dropped.

**Every other node** then runs `orchestrator mesh repoint <new server>` (rewrites only the address in both `database.json`
files, as `tcp:<tailnet IP>,1433`; the password stays sealed; the old certificate pin is cleared, or replaced with
`--cert <file>`) and `setup-node.ps1 -ServerKind <kind> -Server <new server>` to pin the new certificate. Until a node does,
its writes fail against the old server's `READ_ONLY` copy, so nothing is lost.

**Moving them down to the rig**, the owner's case: on the rig, (1) `setup-node.ps1 -ServerKind Windows -Server <rig>` and
its administrator command, then restart SQL Server; (2) `tools\mesh-move.ps1 -From <current host> -To <rig> -ToKind Windows
-ReplaceExisting -WhatIf`, read it, then without `-WhatIf` (`-ReplaceExisting` because the legacy copy is there; it is kept
as `MindAttic.Tickets.before-move-<stamp>`); (3) `tailscale file cp` the printed certificate to each node; (4) on each
node, `orchestrator mesh repoint <rig>` and `setup-node.ps1 -ServerKind Windows -Server <rig>`. Caveats: the backup and
restore-test tooling still assumes the Linux box (plan Wave 4), and a host node must never sleep.

**Moving them back to the Linux box** is the mirror image: `tools\mesh-move.ps1 -From <rig> -FromKind Windows -To <linux host>`
on the rig, then each node repoints with `-ServerKind Linux`.

**Rollback.** The source keeps both databases `READ_ONLY`, exactly as moved. Set them `READ_WRITE` there, run `orchestrator
mesh repoint <old server>` (and setup-node for its certificate) on every node already repointed, and bump the restore epoch
(`orchestrator mesh restore-epoch --bump`): claims made on the target are gone. A database renamed aside by
`-ReplaceExisting` is renamed back with `ALTER DATABASE ... MODIFY NAME`. The script prints these with the real names.

## Vault settings

Every number is a Vault setting (Scheduler group, except where noted). Change one in the Vault app or the dashboard's
settings.

| Setting (Vault property) | Default | Meaning |
| --- | --- | --- |
| Mesh claim lease, minutes (`ClaimLeaseMinutes`) | 10 | How long a claim lasts. The claiming PC's daemon renews it every third of this. Range 1 to 1440. |
| Mesh orphan grace, minutes (`ClaimOrphanGraceMinutes`) | 30 | Minutes past a lapsed lease, or past recovery from an outage, before the ticket can be claimed again. Range 0 to 10080. |
| Mesh connect timeout, seconds (`MeshConnectTimeoutSeconds`) | 5 | How long any mesh connection waits to reach the shared server before calling it unreachable. Range 1 to 120. |
| Mesh server down alert, minutes (`MeshServerDownAlertMinutes`) | 10 | How long the shared server must stay unreachable before the daemon raises an urgent alert and texts `PsstAlertTo`, once per outage. Range 1 to 1440. |
| Mesh lease progress window, minutes (`MeshLeaseProgressMinutes`) | 45 | How long a claim's CLI may show no progress before its lease stops renewing and it is reported stalled. 0 renews regardless. Range 0 to 1440. |
| Mesh max lease age, hours (`MeshMaxLeaseHours`) | 12 | Hours after a ticket's work started that its lease is no longer renewed, progress or not. 0 sets no cap. Range 0 to 168. |
| Mesh serve wait, seconds (`MeshServeWaitSeconds`) | 60 | How long `orchestrator mesh serve` waits for the daemon to start the gateway. Range 5 to 600. |
| Mesh invite wait, seconds (`MeshInviteWaitSeconds`) | 600 | How long `orchestrator node invite` waits for the new PC's sshd after sending the files. Range 10 to 3600. |
| Mesh deploy parallel, nodes (`MeshDeployParallel`) | 4 | How many nodes `orchestrator mesh deploy` updates at once. Range 1 to 32. |
| Mesh deploy timeout, minutes (`MeshDeployTimeoutMinutes`) | 30 | How long `orchestrator mesh deploy` gives one node's update before reporting it failed. Range 5 to 240. |
| Mesh database credential, characters (`MeshDbCredentialChars`) | 40 | Length of the random password `orchestrator mesh db grant` makes for a peer's login. Range 32 to 128. |
| Mesh join nonce, minutes (`MeshJoinNonceMinutes`) | 10 | How long the join nonce a PC writes on its member row stays good. Range 1 to 1440. |
| Mesh peer key grace, minutes (`MeshPeerKeyGraceMinutes`) | 15 | How long a peer's previous key keeps working after the gateway admits it again; the key is marked superseded in `peers.json`, and a token minted with it tells the client to re-read its sealed key. 0 replaces the key at once. Range 0 to 1440. |
| Mesh clock offset alert, seconds (`MeshClockOffsetAlertSeconds`) | 5 | How far this PC's clock may be off the shared database's, or the gap may jump between two reads, before it warns. See "Clocks". Range 1 to 3600. |
| Mesh doctor slow connect, ms (`MeshDoctorSlowConnectMilliseconds`) | 1500 | How long opening the mesh or Tickets database may take before `orchestrator mesh doctor` warns it is slow. See "Mesh doctor". Range 50 to 60000. |
| Mesh doctor interval, minutes (`MeshDoctorIntervalMinutes`) | 10 | How often the daemon runs the mesh doctor itself and lists its warnings in the dashboard. 0 turns it off. See "Mesh doctor". Range 0 to 1440. |
| Mesh join timeout, seconds (`MeshJoinTimeoutSeconds`) | 30 | How long a joining PC waits for each peer to admit it. Range 5 to 300. |
| Mesh claim retries (`MeshClaimRetries`) | 2 | Times a claim whose answer was lost is sent again under its request ID. Range 0 to 10. |
| Mesh peer stale, seconds (`MeshPeerStaleSeconds`) | 600 | Silence after which a PC counts as lost, and after which its protocol stops counting. Range 60 to 86400. |
| Mesh pair check, seconds (`MeshPairCheckSeconds`) | 300 | How often the daemon looks for a new member to pair with. Range 30 to 86400. |
| Mesh pair yield, seconds (`MeshPairYieldSeconds`) | 900 | Of two unpaired PCs the lower name pairs; the other waits this long for it, then pairs itself. Range 60 to 86400. |
| Mesh re-pair, minutes (`MeshRepairMinutes`) | 30 | When a peer refuses this PC's peer key, the daemon pairs with it again on its own, at most once this often per peer. Range 1 to 1440. |
| Mesh pace stale, seconds (`MeshPaceStaleSeconds`) | 120 | A PC's published burn older than this stops counting toward cluster pace; a PC whose own read is older paces alone. Range 10 to 3600. |
| Mesh offline pace margin, % (`MeshOfflinePaceMarginPercent`) | 3 | Points below each cutoff at which a PC that cannot read the cluster stops new work. Range 0 to 50. |
| Mesh backups kept, days (`MeshBackupKeepDays`) | 14 | Days of pulled `.bak` and `.trn` files `tools\mesh-backup-pull.ps1` keeps, and of log backups the server keeps. Range 1 to 365. |
| Mesh backup ssh timeout, seconds (`MeshBackupSshTimeoutSeconds`) | 1800 | Seconds each ssh call of `tools\mesh-backup-pull.ps1` may take; one still running after that is killed and the pull fails. Range 30 to 86400. The pull reads it from `settings.json`; `-SshTimeoutSeconds` overrides it. |
| Mesh host backup folder (`MeshHostBackupFolder`) | empty | When the shared databases are on this Windows node, where `tools\mesh-backup-log.ps1` writes their backups; best on another physical disk than the data files. Empty: `%MINDATTIC_TEMP%Backup\MindAttic\mesh-host`. |
| Mesh node colours (`MeshNodeColours`) | empty | Each node's presence colour, the swatch on its sidebar pane on every dashboard, as `machine=#RRGGBB` entries split by `;` (M.ORCH-T2957). A node not named takes a default worked out from its name alone (`MeshNodeColours.Assign`), the same on every node and distinct from the other nodes' while the mesh has 12 or fewer. Per machine until settings ride the shared store (M.ORCH-T2949). |
| Log backup interval, minutes (`meshLogBackupMinutes` in `settings.json`) | 15 | How often the server backs each database's log up; pushed to the server by every pull. Range 1 to 1440. Not on the Vault page yet (M.ORCH-T2642): set it in the rig's `settings.json`. |
| Mesh dashboard read, seconds (`MeshDashboardReadSeconds`) | 30 | How often the dashboard reads the shared server for the logins grid and the outage banner. Range 5 to 3600. |
| Peer tab connect timeout, seconds (`PeerTermConnectTimeoutSeconds`) | 5 | How long one try at opening another PC's CLI as a tab in the Electron dashboard may take, through that PC's gateway (the direct link, then Tailscale, both within it): the first connect and each try after its stream dropped. Range 1 to 120. |
| Peer tab reattach, seconds (`PeerTermReattachSeconds`) | 5 | How long an Electron peer tab whose stream dropped waits before trying again when no mesh read came sooner (a mesh read always brings a try). The pane says "Reconnecting to <PC>" meanwhile, holds typed keys up to `MirrorPendingInputMaxBytes` and says so when they pass it. 0 tries only after each mesh read. Range 0 to 3600. |
| Peer window longest reattach wait (seconds) (`PeerAttachReattachMaxSeconds`) | 60 | Another machine's CLI in its own window waits longer between each try once its link is lost, starting at the peer tab reattach seconds and doubling up to this. Range 1 to 3600 (M.ORCH-T5572). |
| Peer window gives up after (minutes) (`PeerAttachGiveUpMinutes`) | 1440 | How long another machine's CLI in its own window waits for a lost link before it stops trying and says so. The CLI itself runs on. A machine removed from the mesh ends the wait at once. Range 1 to 43200 (M.ORCH-T5572). |
| Peer window ended-CLI checks (`PeerAttachGoneTries`) | 5 | When another machine's CLI's stream ends, how often its window asks that machine whether the CLI was stopped before it takes it for a lost link. Range 1 to 60 (M.ORCH-T5572). |
| Peer window ended-CLI check wait (milliseconds) (`PeerAttachGoneWaitMilliseconds`) | 1000 | Milliseconds between those checks. Range 50 to 10000 (M.ORCH-T5572). |
| Peer CLI peek and reply tries (`PeerCliTries`) | 4 | How often a hover preview, answer or quick reply to a peer's CLI is sent while its link's one rpc channel is taken; a refused try never reached the peer (M.ORCH-T5480) |
| Peer CLI retry wait, milliseconds (`PeerCliRetryMilliseconds`) | 150 | The wait before the second of those tries; each later one waits that much longer (M.ORCH-T5480) |
| Mesh agent directory publish, seconds (`MeshAgentPublishSeconds`) | 30 | How often the daemon writes this PC's running CLIs to `mesh_agents` and removes those that ended (schema 5). Range 5 to 3600. |
| Mesh build report, seconds (`MeshBuildReportSeconds`) | 60 | How often the daemon reads each core app's `.publish.json` in this PC's Release folder and writes any changed commit to `mesh_builds` (schema 6), which `orchestrator mesh versions` shows. Range 5 to 3600. |
| Mesh mail relay, seconds (`MeshMailRelaySeconds`) | 15 | How often the daemon copies `mesh_mail` sent to this PC into its local mailbox and sends read receipts back (schema 5). Range 5 to 3600. |
| Mail wait poll, seconds (`MeshMailWaitPollSeconds`) | 2 | How often `orchestrator tell --wait` looks at whether its message was delivered and read. Range 1 to 60. |
| Mesh poke timeout, seconds (`MeshPokeTimeoutSeconds`) | 3 | How long a PC waits on each peer's gateway when it pokes it to read the mesh now (M.ORCH-T2693). Range 1 to 60. |
| Mesh poke gather, ms (`MeshPokeDebounceMs`) | 1000 | How long a PC gathers changes before one poke goes to every peer. Range 500 to 60000, so a peer never asks the gateway before it has reread a sharing change. |
| Mesh UI poke gather, ms (`MeshUiPokeCoalesceMs`) | 50 | How long a PC gathers shared-UI writes before one `ui` poke, naming the newest revision, goes to every peer at once (M.ORCH-T3021). Not behind the 1000 ms gather above. A lost poke only waits for the peer's next timed catch-up. Range 0 to 1000. |
| Mirror peers' CLIs as tabs (`MeshMirrorPeerTabs`) | on | Every CLI another PC shares opens as a tab of this dashboard by itself, and closes when it ends there (M.ORCH-T2694). |
| Remote start prompt limit, characters (`Gateway.MaxStartPromptChars`, Gateway group) | 8000 | The longest opening prompt `orchestrator mesh start` sends, and this PC's gateway takes. See "Starting a CLI on another PC". Range 1 to 16000. |
| Keyboard handoff, seconds (`InputHandoffSeconds`, Gateway group) | 2 | How long a keyboard holder must be idle before another viewer's keys take it. Applies to CLIs started after the change. Range 0 to 3600. |

The mesh's connection itself is not a Vault setting. It is in `%APPDATA%\MindAttic\Mesh\database.json` on each PC
(`SqlServer`, `Machine`, `Server`, `ServerAddress`), written by setup in plain text (see "Per-machine SQL logins"). With
no such file the PC is a mesh of one.
`MINDATTIC_MESH_CHECK_SECS` (default 15) bounds how long the commit gate waits for `orchestrator may-close` before it
allows the close with a warning in `mesh-close.log`.

## Troubleshooting

| Symptom | Check |
| --- | --- |
| Setup stops at Tailscale | Install Tailscale and sign it in on the owner's account, then run setup again. |
| "The shared server isn't on this tailnet" (only when it is a remote machine such as `mindattic-01`) | The PC is on another tailnet, or the server is offline in the Tailscale admin console. `tailscale ip -4 <server>` must answer. |
| "Couldn't make the SQL login" | `tailscale ssh root@<server>` must work (remote Linux server only) from the PC and the browser check must be approved. Run setup again. |
| `mesh serve` exits 2: gateway isn't serving | The dashboard or daemon is not running. Start it and run the command again. |
| `mesh serve` or `mesh join` exits 1 | No mesh config on this PC, or Tailscale is down, or the gateway is not on the Tailscale address. Run `orchestrator mesh serve` first. |
| `mesh join` exits 3 or "shared database didn't answer" | The server or the link is down, or this PC's login is wrong. Check "Outage behaviour". |
| `mesh join` exits 2: a peer refused | The peer checks that you are on its own Tailscale user, that your join nonce is fresh (`MeshJoinNonceMinutes`) and that the protocols match. Run `orchestrator mesh join --again`. |
| A PC is greyed out | No heartbeat for `MeshPeerStaleSeconds`. Is it asleep, offline or off? The daemon logs "unreachable since" and its return. |
| "needs update" on a PC | Protocol skew. Re-run setup there with `-Redeploy`. |
| "a clock stepped" or "clock is ... off the shared database's" | Run `w32tm /resync` on the PC; on the server read `journalctl -t mesh-clock` and `chronyc tracking`. Timing stays correct (it is on the database clock), but find out why. |
| A ticket stays claimed by a PC that is gone | It requeues `ClaimOrphanGraceMinutes` after its lease lapsed (and after any recovery). To free it now, remove the PC with `orchestrator mesh remove`. |
| Commit gate says another PC holds the ticket | Another PC or CLI claimed it. Work another ticket, or wait for its lease to lapse. |
| Backup log shows `FAIL no backup key` | The key `%USERPROFILE%\.ssh\mesh-backup` is missing on the pulling PC. |
| Backup log shows `FAIL` with a size | The forced command or the server's sshd on port 2222 did not answer. Check the server is up and the backup `sshd` is running. |
| Backup log shows `VERIFY FAILED` | The file is damaged. Do not use it; the next night's pull replaces it. Keep an older verified file. |
| Backup log shows `RESTORE FAIL ... newest log backup is N min old` | Server log backups stopped (`systemctl status mesh-backup-log.timer`, `journalctl -t mesh-backup-log`) or the rig's `Orchestrator.Mesh.LogPull` job is not running. Fix it soon: in FULL recovery the server's log grows until log backups resume. |
| Backup log shows `RESTORE FAIL ... log chain broken` | A log backup is missing between the full and a later one. The next nightly full starts a clean set; check nothing deleted files in `/var/opt/mssql/backup/log`. |
| Backup log shows `RESTORE FAIL ... row counts differ` | The restored copy and the live server differ by more than the slack. Rerun by hand right after a `-LogsOnly` pull; if it persists, compare the named tables. |
| Setup log | `R:\MindAttic\Setup\setup-node.log` (first run: `C:\MindAttic-Setup\setup-node.log` until D: and R: exist). |
