# Databases on mindattic-01

Note (M.ORCH-T5370, M.ORCH-T5372): `MindAttic.Tickets`, `MindAttic.Mesh` and the nodes' `MindAttic.Orchestrator.<machine>`
stores are no longer on mindattic-01; they are on each machine's own local SQL Server (`localhost`), and their rows
below are the 2026-12-05 state. The other databases are still inventoried as found.

The inventory of every database on the SQL Server on mindattic-01, taken 2026-12-05 for the move off
SnowCrash (M.ORCH-T3203) and the story that points every app at it (M.ORCH-T3217). Nothing here holds a
password, connection string or token; secrets are named by variable or Vault entry only.

How an app finds its database (the resolution order, first hit wins):

1. **Vault `Databases` entry**: `%APPDATA%\MindAttic\Databases\providers.json`, one entry per name, read by
   `DatabaseRegistry` and projected into configuration as `ConnectionStrings:<Name>`.
2. **`appsettings*.json`**: `ConnectionStrings:<Name>` in the app's own file.
3. **Environment variable**: `ConnectionStrings__<Name>` (or the app's own, below).
4. **Code default**: a `(localdb)\MSSQLLocalDB` or `localhost` string compiled into the app. Every one of these
   is a defect under M.ORCH-T3217; its per-repo child ticket is listed in the last column.

Sizes are data plus log files in MB from `sys.master_files`. The volume is the `/mnt` mount of the data file; a
database with no mount of its own sits on `/mnt/misc`.

On this node (SnowCrash) the Vault `Databases` bucket has no `providers.json` yet, so no app resolves through
Vault here today; the user-level environment variables `ConnectionStrings__Gadfly`, `__IdeaCms`, `__IdiotProof`,
`__IdiotProofHistory`, `__IdiotProofResearch`, `__Prose`, `__ThinkTank` and `__TutorAuth` are set. On
mindattic-01 only `/etc/gadfly/env` carries one (`ConnectionStrings__Gadfly`).

## Referenced

| Database | Volume | MB | Recovery | Repo(s) | ConnectionStrings name | How it resolves today | M.ORCH-T3217 child |
|---|---|---|---|---|---|---|---|
| Gadfly | /mnt/gadfly | 144 | FULL | Gadfly (Server, Tour) | `Gadfly` | env `ConnectionStrings__Gadfly` (server: `/etc/gadfly/env`), else `GadflyDbContext` default `(localdb)\MSSQLLocalDB` | GAD-T1029 |
| GadflyTour, GadflyTourGrade, GadflyTourGradeB | /mnt/misc | 80 each | SIMPLE | Gadfly (Tour) | none (set on the spawned server's `ConnectionStrings__Gadfly`) | `TourOptions.TourDatabase` builds a `(localdb)\MSSQLLocalDB` string | GAD-T1029 |
| IdiotProof | /mnt/idiotproof | 464 | SIMPLE | IdiotProof | `IdiotProof` | env `ConnectionStrings__IdiotProof`; `CloudDatabases` and `HubEndpoints` carry `(localdb)` fallbacks | IP-T790 |
| IdiotProof_History | /mnt/idiotproof-history | 18704 | SIMPLE | IdiotProof | `IdiotProofHistory` | env `ConnectionStrings__IdiotProofHistory`, `HistoryDatabase` | IP-T790 |
| IdiotProof_Research_GAP, _GAP_A2, _T375, _T405, _T407 | /mnt/idiotproof-research | 7504, 16, 2704, 144, 208 | SIMPLE | IdiotProof | `IdiotProofResearch` | env `ConnectionStrings__IdiotProofResearch` (one name, database swapped per study; `ResearchHost`, `SqlConnect`) | IP-T791 |
| Prose | /mnt/prose | 20816 | FULL | Prose | `Prose` | env `ConnectionStrings__Prose`, `ProseSqlResilience`, `ProseDbContextFactory` | PRS-T1539 |
| MindAttic.Tickets | /mnt/orchestrator | 912 | FULL | MindAttic.Tickets, MindAttic.Orchestrator | none | env `MINDATTIC_TICKETS_SQLSERVER`, else `%APPDATA%\MindAttic\Tickets` config file (`SqlServer`), `off` means SQLite; `TicketsServer.DefaultConnection` is `localhost` with Integrated Security | covered by the mesh move (M.ORCH-T3203) |
| MindAttic.Mesh | /mnt/orchestrator | 80 | FULL | MindAttic.Orchestrator, MindAttic.Tickets | none | env `MINDATTIC_MESH_SQLSERVER`, else `%APPDATA%\MindAttic\Mesh\database.json` (`SqlServer`, `Machine`); login sealed in `sql-login.json` | covered by the mesh move (M.ORCH-T3203) |
| MindAttic.Mesh.Test.17ab4ac3, MindAttic.Mesh.Test.9bd4d4a6 | /var/opt/mssql | 16 each | FULL | MindAttic.Tickets tests | none | test fixtures that were not dropped | see Unreferenced |
| MindAttic.Scheduler | /mnt/misc | 16 | SIMPLE | MindAttic.Scheduler | none | `SchedulerDb` default `(localdb)\MSSQLLocalDB` | M.SCHD-T222 |
| ClaudeActivity | /mnt/misc | 272 | SIMPLE | MindAttic.Scheduler (backup job, export-only) | none | named in `jobs.json` and `DbSyncSettings`; the hub's Gateway writes spokes' prompt-log rows through the `ClaudeActivity` entry (M.ORCH-T5174) | M.SCHD-T223 |
| IdeaCms, IdeaCmsDev | /mnt/misc | 16 each | SIMPLE | IdeaCms | `IdeaCms` | env `ConnectionStrings__IdeaCms`; `CmsDbContextFactory` default `(localdb)` with `IdeaCmsDev`; `appsettings.Development.json` and tools `install-library.ps1`, `import-frontpage.ps1`, both `(localdb)` | IDEA-T223 |
| MindAtticIdeas | /mnt/misc | 80 | SIMPLE | IdeaCms (company site) | `IdeaCms` | `infra/provision.ps1`, `infra/migrate.ps1` | IDEA-T223 |
| MindAtticIdeasDemo, MindAtticIdeasDemoTemplate | /mnt/misc | 16 each | SIMPLE | IdeaCms (demo site, copied hourly) | `IdeaCms` | `infra/provision.ps1` | IDEA-T223 |
| Formicarium | /mnt/misc | 16 | SIMPLE | Formicarium | `Formicarium` | `FormicariumSettings`: `ConnectionStrings:Formicarium`, default `Server=localhost` | FOR-T113 |
| OpenCredentials | /mnt/misc | 16 | SIMPLE | OpenCredentials (v2) | `OpenCredentials` | `Settings.cs` and `OpenCredentialsSettings.cs`: `ConnectionStrings:OpenCredentials`, default database `OpenCredentials` | OC-T101 |
| TaxRateCollector | /mnt/misc | 144 | SIMPLE | TaxRateCollector (Blazor, Worker) | `DefaultConnection` | `appsettings.Development.json` `(localdb)`, env `ConnectionStrings__DefaultConnection`, `AppDbContextFactory` default | TRC-T218 |
| ThinkTank | /mnt/misc | 16 | SIMPLE | ThinkTank | `ThinkTank` | env `ConnectionStrings__ThinkTank`, `appsettings.Development.json` `(localdb)` | TT-T172 |
| TutorAuth | /mnt/misc | 16 | SIMPLE | Tutor | `TutorAuth` | env `ConnectionStrings__TutorAuth`; `appsettings.json` and `appsettings.Development.json` both `(localdb)`; `TutorAuthDbContext` default | TUT-T322 |

Also read by name but not a database on this server: `ConnectionStrings__Frontend` (`MindAttic.Deploy`
`projects.json`, an Azure SQL app that is disabled), `MindAttic.Log` (SQLite per app; its `MindAttic.Log` SQL
Server database is opt-in and does not exist here), and `MindAttic.Agency`'s prompt log, which still writes to
`(localdb)` (MAT-T570).

## App logins (M.ORCH-T3228)

Made 2026-12-06 with `orchestrator db provision` (M.ORCH-T3225/T3226) as `mindattic_provisioner`, on SnowCrash with
Omni online: each login is `db_owner` in only its own databases, its password was made in memory, sealed on SnowCrash
in `%APPDATA%\MindAttic\Mesh\db-app-<app>.json` and handed to Omni over the gateway; each entry is a Vault `Databases`
entry (host 100.78.183.37, port 1433) recorded in `mesh_databases` as kind `remote`. `orchestrator db logins` audits
them and opens every entry; all 24 opened from SnowCrash. Once a hub is named, a spoke keeps none of these:
"With a hub" below has the steps that take Omni's back (M.ORCH-T5176).
How each app below gets its data on Omni after that is the owner's decision.

| App | Login | Databases (db_owner) | Vault Databases entries (ConnectionStrings name -> database) |
|---|---|---|---|
| IdiotProof | `app_idiotproof` (CREATE ANY DATABASE for `IdiotProof_Research_*`) | IdiotProof, IdiotProof_History, IdiotProof_Research_GAP, _GAP_A2, _T375, _T405, _T407 | IdiotProof -> IdiotProof; IdiotProofHistory -> IdiotProof_History; IdiotProofResearch -> IdiotProof_Research_GAP |
| Prose | `app_prose` | Prose | Prose -> Prose |
| MindAttic.Scheduler | `app_scheduler` | MindAttic.Scheduler | MindAttic.Scheduler -> MindAttic.Scheduler |
| ClaudeActivity (Scheduler export) | `app_claudeactivity` | ClaudeActivity | ClaudeActivity -> ClaudeActivity |
| IdeaCms | `app_ideacms` | IdeaCms, IdeaCmsDev, MindAtticIdeas, MindAtticIdeasDemo, MindAtticIdeasDemoTemplate | one entry per database, named after it |
| ThinkTank | `app_thinktank` | ThinkTank | ThinkTank -> ThinkTank |
| Tutor | `app_tutor` | TutorAuth | TutorAuth -> TutorAuth |
| TaxRateCollector | `app_taxratecollector` | TaxRateCollector | TaxRateCollector -> TaxRateCollector (the app reads `DefaultConnection`; TRC-T218 maps it) |
| Formicarium | `app_formicarium` | Formicarium | Formicarium -> Formicarium |
| OpenCredentials | `app_opencredentials` | OpenCredentials | OpenCredentials -> OpenCredentials |
| Gadfly (dev and tour) | `app_gadfly` | Gadfly, GadflyTour, GadflyTourGrade, GadflyTourGradeB | one entry per database, named after it |

The Gadfly server on mindattic-01 still connects as before (`/etc/gadfly/env`). MindAttic.Orchestrator, MindAttic.Mesh
and MindAttic.Tickets keep each node's own `mesh_<machine>` login.

### With a hub (M.ORCH-T5176)

Once `MeshHubMachine` names a hub, provisioning no longer asks or hands anything to other nodes: only the hub
provisions, and it keeps the login to itself. On any other machine `db provision` is refused, and a spoke's
`mesh db receive` refuses an app login. On a spoke `orchestrator db logins` reads no server; it flags every Vault Databases entry that points
at another machine and exits 1.

To take back the logins handed out before the hub (Omni's, M.ORCH-T3228):

1. On the hub, run `orchestrator db logins --revoke-spoke omni`. It changes nothing: it prints the T-SQL that drops each app
   login and the `db provision` commands that make the hub's own again.
2. On Omni, with `MeshStoreAccess` set to `hub`, run the same command. It removes the app entries and their `db-app-*.json`
   files there. Apps on Omni that open those databases (Prose and the rest of the table above) stop working.
3. Stop the hub's apps, run the T-SQL as a sysadmin, then run the printed `db provision` commands. Both machines share one
   login per app, so the hub's apps have no database between the two.
4. Run `orchestrator db logins` on each machine.

## Unreferenced: delete candidates, owner to approve

No code, JSON, script or Python file under `D:\Projects\MindAttic` (bin, obj and node_modules excluded) names
these databases in a connection string, and no node's `ConnectionStrings__*` variable or Vault entry points at
them. Confirmed one by one on 2026-12-05. Nothing has been deleted.

| Database | Volume | MB | Why it is a candidate |
|---|---|---|---|
| MindAtticFrontend | /mnt/misc | 16 | Only `projects.json` names `ConnectionStrings__Frontend`, for a disabled Azure site; no code names this database |
| IdiotProofVerify | /mnt/misc | 16 | Named only in `docs/USER_STORIES.md` (a verification copy) |
| Gadfly_SnowCrashDev | /mnt/misc | 144 | Named only in docs; Gadfly's dev database is `Gadfly` |
| T137Proto | /mnt/misc | 16 | A ticket prototype, named only in `docs/USER_STORIES.md` |
| Prose_ProseSql | /mnt/misc | 2704 | Named only in `DbSyncSettings` (the retired local-SQL sync, M.SCHD-T223); Prose uses `Prose` |
| StreetSamurai | /mnt/misc | 976 | Named only in `DbSyncSettings` and docs; the StreetSamurai repo has no SQL connection |
| FractionsOfACent | /mnt/misc | 80 | The repo stores in SQLite; no SQL Server connection exists |
| GadflyA11y, GadflyCivilWar, GadflyT875 | /mnt/misc | 80 each | No file names them; per-ticket scratch databases |
| GadflyTests_20261122_083416_e00e277b74474f0884f0, GadflyTests_20261123_011350_c62848ff74324d8b8234 | /mnt/misc | 80, 144 | Test-run leftovers (the prefix is a pattern in Gadfly's tests; each run should drop its own) |
| MindAttic.Mesh.Test.17ab4ac3, MindAttic.Mesh.Test.9bd4d4a6 | /var/opt/mssql | 16 each | Test-run leftovers on the system volume |
| model_msdb, model_replicatedmaster | /var/opt/mssql | 16, 6 | System-template databases SQL Server created; leave unless the owner says otherwise |
| MindAttic.Orchestrator | none | | The stale restore named in the ticket is not on the server now (no database of that name); the Scheduler's `DbSyncSettings` still lists it |

## Hardcoded server addresses found

Every `(localdb)`, `.` or `localhost` default found in app code, appsettings or scripts belongs to a repo that
already has a child under M.ORCH-T3217 (the last column above), plus: `MindAttic.Agency`
`shared/hooks/log-user-input.ps1` (MAT-T570), `MindAttic.Scheduler` `Backup-LocalSql.ps1` (M.SCHD-T223),
`Prose` `scripts/gspl_db.ps1` (PRS-T1539), and this repo's `tools/mesh-backup-log.ps1` and
`tools/mesh-backup-pull.ps1` (`Server=localhost`, run on the server itself, so correct there). No new task was
needed in another repo.
