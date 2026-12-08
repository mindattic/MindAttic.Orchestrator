# Streamlining the Orchestrator to its core: CLIs shown on two or more PCs (M.ORCH-T2915)

Status: research, measured 2026-12-04 21:50 to 22:20 local on the owner PC (host `SNOWCRASH`, 24 logical cores). Nothing here is
built. It serves epic M.ORCH-T2912 (mesh-wide push-sync) and complements `docs/research/MESH_UI_SYNC.md`.

**The ask** (the owner): at its core the app is "a group of CLIs being displayed on 2 or more computers simultaneously". Find what
can be removed, merged, cached or replaced by a push channel, in code and in running cost.

**The answer in one paragraph.** The display path is already lean and mostly push: the dashboard poll of 5 s turns itself off while
the daemon status stream is live (`MainWindow.xaml.cs:2096`), the Desktop process used 0.3% of one core over a 60 s sample, and the
terminal relay is frame-for-frame over a pipe or WebSocket with no polling (`TermBridge.cs:225-300`). The waste is not in the display;
it is in the **single daemon tick**, which also runs the pacing, allocation and ticket chores (the 62-79% of the code that is not the
core). Of the last 28.3 hours, **45.5% were spent inside daemon ticks that ran 60 s or longer** (444 of them, median 81 s), because slow
chores (a 39 s ticket-database sync, a 26 s who-works write, a 48 s scan that spawns about 200 `git` processes) run in line with the step
that feeds idle CLIs (`allocate`). Second is **disk and memory churn from re-publishing an 11 MB snapshot on every refresh** (about
2.2 GB an hour written). Third is a **settings read that has no cache** and is called from loops. The per-machine SQL polling of the mesh is
the natural target of the push channel of the epic.

## 1. What the core needs

The product the owner describes needs only this path, end to end:

| Stage | Where | Lines |
|---|---|---|
| Host a CLI on a PTY, keep its screen, serve it on a pipe | `TermHost` | 2,533 |
| The session registry, protocol, bus, ACL, tokens | `Term` | 4,117 |
| Show a session in a window (local pipe or remote WebSocket), the viewer app | `Term.Wpf`, `TermViewer` | 1,858 + 842 |
| Carry a session to another PC: auth, mask, pause, bridge | `Gateway` | 5,445 |
| Know the other PCs and their sessions: peers, keys, shared registry | `Core/Mesh` | 5,971 |
| Push tab, name, activity and state to every dashboard | `Core/Status` | 3,215 |
| Tabs, sidebar, the dashboard itself | `Wpf` | 20,375 |

That is about 44,400 of the 116,412 lines of `src` (38%), counting the whole Wpf dashboard; without it, about 24,000 (21%). The rest
(62-79%) is a second product that rides the daemon: pacing and budget (`Core/Budget` 7,530), allocation and gates (`Core/Scheduling`
7,816), billing (1,658), health and audit (1,515), the agent hook script (`Setup/AgentGate.cs`, 4,991 lines of Python carried in C#) and the
351-setting settings model (7,462). Those are where the time of the tick goes, so the streamlining is mostly "move the chores off the path
that the CLIs wait on", not "delete features".

## 2. What was measured

All read-only: `Get-Process`, `typeperf`, file timestamps, SQLite `mode=ro` reads of `data/orchestrator.db` and of the log database
(`%APPDATA%\MindAttic\Logging\MindAttic.Orchestrator\MindAttic.Log.db`), and code reading. No restart, no test run, no edit.

### Processes (running at the time)

| Process | CPU over 60 s (of one core) | Working set | Private | Handles | Threads |
|---|---|---|---|---|---|
| `MindAttic.Orchestrator.Daemon` | 14.2% (a second 30 s sample: 6.7%) | 504-650 MB (+130 MB inside one minute) | 396-412 MB | 1,066-1,225 | 32-34 |
| `MindAttic.Orchestrator.Desktop` (now `MindAttic.Orchestrator.Wpf.exe`, M.ORCH-T3638) | 0.3% | 551 MB | 464 MB | 1,235-1,247 | 24 |
| `MindAttic.Orchestrator.Gateway` | 0.0% | 96 MB | 47 MB | 849-869 | 39 |
| TermHost | not running at measurement time | n/a | n/a | n/a | n/a |

Whole-machine CPU over 55 s (`typeperf _Total`, 11 samples at 5 s): median 16.9%, p90 54.6%, max 70.1%; other processes (DisplayFusion,
four `claude`, `sqlservr`, Discord, `testhost`) dominate. The three Orchestrator processes together are about 0.6% of the machine.
**CPU is not the problem; memory (about 1.2 GB across the three), disk writes and tick latency are.** TermHost cost is from code only: no CLI
was hosted in a TermHost during the sample.

### The daemon tick (the biggest finding)

Live, six ticks read from the `daemon-tick` state row (polled each second for four minutes): 38.0, 20.5, 42.6, 58.7, 5.8 and 96.7 s
(median 40 s). The gap between the end of one tick and the start of the next was 10.2 s in all five gaps seen (the 15 s interval, brought
forward by a turn-end signal after the 10 s minimum gap, `Daemon.cs:1180`), so the daemon is inside a tick about 80% of the time.

From the log database, the warning "a tick took ..." (written only for ticks of 60 s or more), 2026-12-04 00:00Z to 2026-12-05 04:21Z
(28.3 h):

| Measure | Value |
|---|---|
| Slow ticks | 444 (15.7 per hour) |
| Duration of a slow tick | median 81 s, p75 101 s, p90 142 s, max 1,883 s |
| Time inside slow ticks | 46,405 s of 102,030 s = 45.5% of the window |

Where the time of a slow tick goes (laps over 1 s that the warning lists; "ticks" is how many slow ticks the lap appears in):

| Lap | Ticks | Sum (s) | Median | p75 | p90 | Max |
|---|---|---|---|---|---|---|
| main-line tests (git scan, `Daemon.cs:531`) | 444 | 21,536 | 48 s | 65 | 82 | 386 |
| tickets db sync (`Daemon.cs:495`) | 141 | 6,075 | 39 s | 47 | 66 | 149 |
| who works the tickets (`Daemon.cs:526`) | 183 | 4,089 | 26 s | 32 | 37 | 75 |
| feature gate | 334 | 3,779 | 4 s | 4 | 7 | 461 |
| keep-going, alerts and reminders | 372 | 3,126 | 9 s | 9 | 9 | 13 |
| refresh | 442 | 3,123 | 2 s | 12 | 13 | 109 |
| ended sessions temp folders (`Daemon.cs:1279`) | 100 | 2,898 | 7 s | 15 | 32 | 1,685 |

Selection bias to name: the log holds only ticks of 60 s or more, so this is the distribution of slow ticks; the live sample above is the
unbiased one but small (n=6). What would change the conclusion: if `allocate` were measured to hand work to an idle CLI within seconds
regardless (it sits at `Daemon.cs:521`, after the sync at line 495, so a sync tick delays it by the median of 39 s of the sync).

### Files rewritten while idle (90 s of `LastWriteTime` polling every 0.4 s)

| File | Size | Rewrites in 90 s | Implied write rate |
|---|---|---|---|
| `status-snapshot.json` | 11.2 MB | 5 (about every 18 s) | 0.6 MB/s = 2.2 GB an hour |
| `transcripts.cache.json` | 15.1 MB | 1 (`SaveEvery` is 1 min) | 0.17 MB/s = 0.6 GB an hour |
| `data/orchestrator.db` (tracked in git) | 6.2 MB | 19 (every 4.7 s) | small pages, but the tree is always dirty |
| `~/.claude/rl-status.json` | 1.4 KB | 4 | negligible |

One 90 s window; the hourly figures assume it is typical. The content of the snapshot file (compact re-dump): Snapshot 5.6 MB (of which per-ticket
`Costs` 2.4 MB, `Repos` 1.5 MB, `Names` 0.4 MB, `PartOf` 0.3 MB), `Events` 4.0 MB, `Subagents` 2.8 MB. Its `Rest` digest is computed by
serialising the same data a second time on every refresh (`SnapshotFigures.cs:96-104`).

### Other measurements

- `Process.GetProcesses()` plus handle and private-memory reads over 410 processes: 5-7 ms warm (the shape of `MachineHealth.Sample`). Cheap; leave it.
- WMI `SELECT ... FROM Win32_Process` (all 411 rows with command lines): 169-513 ms. Per-pid Launcher lookups are already cached by pid and start time (`HostSessionScanner.cs:91-115`).
- Log database: 121 MB since 2026-11-05; 9,260 rows in the 28.3 h window, 7,737 of them from the daemon.
- Git: 721 commits in 7 days, 389 (54%) are `Sync data/orchestrator.db` commits; 5,564 commits in all touch that file; `.git` is 125 MB.
- Dashboard faults in the window: 485 contained UI-thread exceptions, all `OutOfMemoryException` or `UCEERR_RENDERTHREADFAILURE` in WPF composition (`DUCE.Channel.SyncFlush`, `HwndTarget.OnResize`), in two bursts (20:xx and 23:xx UTC on 12-04); 605 UI stalls (median 208 ms, p90 574 ms, max 27.7 s).
- Timers, from code: the Desktop has no steady poll while the stream is live; Tray 20 s (`Tray.cs:46`), mesh grid read 30 s (`MainViewModel.Mesh.cs:54`), TeamWall 10 s only when open, RemoteViewer list poll 10 s per viewer (`RemoteViewer.cs:79`), status stream heartbeat 20 s (`StatusStream.cs:165`), Gateway audit per stream 10 s (`GatewayApp.cs:38`), daemon ticket feed 3 s (`Daemon.cs:90`), daemon wait loop 500 ms (`RefreshWaiter.cs:47`).

### Lines of code (`src`, `*.cs`, excluding obj and bin)

Cli 11,497; Core 69,707 (Sessions 14,027, Setup 8,541, Scheduling 7,816, Budget 7,530, Settings 7,462, Mesh 5,971, Activity 3,969, Status 3,215,
Tickets 1,670, Billing 1,658, Health 997, Reminders 832, Release 675, Audit 518, root files 4,826); Daemon 38; Gateway 5,445; Term 4,117;
Term.Wpf 1,858; TermHost 2,533; TermViewer 842; Wpf 20,375. Total 116,412; tests are another 60,299.

## 3. Ranked findings

Ranked by saving times confidence. "Measured" means a number above; "inferred" means from code, not run.

| # | Item | File:line | Cost now | Proposed change | Expected saving | Risk |
|---|---|---|---|---|---|---|
| 1 | Slow chores sit in line with `allocate` in the one daemon tick | `Daemon.cs:182-574`; sync 495, allocate 521, who-works 526, main tests 531 | Measured: 45.5% of 28.3 h inside ticks of 60 s or more; median slow tick 81 s; an idle CLI waits behind a 39 s sync | Run the ticket sync, who-works, main-line scan, temp pruning and the feature and milestone gates on their own tasks and cadences (precedent: `SyncOrchestratorDbInBackground`, `Daemon.cs:1528`); leave refresh, wake, rebalance and allocate in the tick | Tick period from about 80 s to about 15 s (hand-out to idle CLIs about 5x sooner); no CPU change | Medium: ordering and the `Run` lock (`Daemon.cs:1003`) |
| 2 | Main-line scan spawns `git` per repo per minute | `MainlineTests.cs:207-224`, `Dispatcher.cs:341-349` | Inferred: 106 repos x 2 spawns (`symbolic-ref`, `rev-parse`) = about 210 process spawns a minute, about 12,600 an hour; measured lap median 48 s | Read `refs/remotes/origin/*` and `packed-refs` in-process; cache the mainline name by `origin/HEAD` mtime | About 45 s of the median 81 s tick and about 12,000 spawns an hour | Low |
| 3 | Snapshot republished whole, serialised twice | `StatusAggregator.cs:230`, `SnapshotFile.cs:46-57`, `SnapshotFigures.cs:96-104`, `Daemon.cs:165` | Measured: 11.2 MB written about every 18 s (about 2.2 GB an hour); the digest re-serialises it; Daemon working set swings 504-650 MB in a minute (large-object churn, inferred) | Write the file only when the digest moved or 60 s passed (`MaxAge`); split the static parts (`Costs`, `Names`, `PartOf`, `Levels`) from the per-refresh figures; derive the digest from the ticket-cache and transcript versions | Writes from about 2.2 GB an hour to under 0.3 GB; one 11 MB serialisation fewer per refresh | Medium: readers rely on the 60 s liveness of the file |
| 4 | Settings load has no cache and is called from loops | `JsonStore.cs:131-155`, `Connect` 296, `ReadVault` 328, `Overlay` 369 | Inferred: every call opens a connection (SQL Server when the mesh is on), deserialises the row, reads and parses the Vault file, re-serialises 351 settings, merges and resolves; about 100 call sites; the daemon alone is at least 1,500 loads an hour (the 3 s feed loop is 1,200) | Cache by (row `written_at`, Vault file mtime and length); `StoreChanges.Note` already fires on every save | At least 1,500 loads an hour per machine to about zero; fewer SQL round trips | Low to medium: cross-process staleness, keyed by the change stamp of the store |
| 5 | Ticket feed polled every 3 s | `AppBusHub.cs:525-538`, `Daemon.cs:90`, `OrchestratorSettings.cs:599` | Inferred: a change-version query (SQL Server) plus a settings load, 1,200 an hour per machine | Local writers already publish bus events (`TicketWorking.Set` to `AppBusClient.PublishTicket`); poll at 15-30 s as a floor and wake on a bus event or mesh poke | About 1,000 queries an hour per machine; feeds the push channel of the epic | Low to medium |
| 6 | Mesh publishes are separate 30 s polls, one connection each | `MeshStats.cs:147`, `MeshAgents.cs:244`, `MeshResources.cs:156`, `MeshClock.cs:50`, `MeshLogins.cs:185`, `MainViewModel.Mesh.cs:54` | Inferred: about 5 connects and round trips per 30 s per machine (stats, agents, resources, clock, grid read; about 600 an hour) plus leases on their own timers, each waiting up to 5 s to connect; reads grow with machine count | One heartbeat batch per machine; push a data-less poke over the gateway (`MeshPoker` exists) and read on poke; the 30 s read stays as the floor | About 600 to about 120 round trips an hour per machine; this is the push-sync of the epic | Medium: schema and ordering (see `MESH_UI_SYNC.md`) |
| 7 | Volatile rows live in the tracked database | `OrchestratorDb.cs:719-732`, `Daemon.cs:185,1116` | Measured: `data/orchestrator.db` rewritten every 4.7 s; always dirty in `git status`; 389 of 721 commits in 7 days are sync commits; `.git` 125 MB | Move the volatile rows (`rl-status`, `daemon-tick`, `clis`, reaper-seen and the rest of that list) to an untracked machine-local file; write `daemon-tick` once per tick | Dirty tree gone; fewer binary commits and fewer writes per tick | Medium: hooks and Python read `rl-status` by path |
| 8 | Whole-machine liveness scan run by three jobs on one cadence | `SessionLiveness.cs:67-77,164`, `Daemon.cs:1279,1453`, `Daemon.LedgerSweep.cs:40`, `DiskGuard.cs:127` | Measured: WMI 169-513 ms plus `GetProcesses` per scan; the temp-folder lap is median 7 s, p90 32 s, max 1,685 s inside the tick | One shared `SessionLiveness` with a 30-60 s cache; run temp pruning and the ledger sweep as one background pass | Two or more scans per 10 min to one; 7-32 s off those ticks | Low |
| 9 | Dashboard render-thread faults and stalls | `TimelapseCapture.cs:55-98`; `DashboardTimings.cs:66` (renderer release) | Measured: 485 contained OOM or `UCEERR_RENDERTHREADFAILURE` exceptions in two bursts, 605 UI stalls (p90 574 ms); Desktop 551 MB. Cause not yet shown | A diagnosis task first: log commit charge and GPU memory at each burst; cap realised terminal renderers; render the timelapse frame off-screen or drop it | Fewer faults and stalls; size unknown | Low (diagnosis); medium (fix) |
| 10 | Four declarations per setting | `OrchestratorSettings.cs:801`, `OrchestratorVaultSettings.cs:1351,2148,2484` | 351 settings; 4,531 lines for the two models; 306 `X = X,` mapping lines | One attribute-driven model, or a source generator for the Vault copy and the mappings | About 2,000 lines; makes the `From(row).ToJson()` of finding 4 cheaper | Medium: the Vault manifest builder reads attributes |
| 11 | Log noise that hides real faults | `FeatureGate.cs:107`, `MilestoneAcceptance.cs:145` | Measured: 1,007 "milestone checks ... is pass" lines and 215 "feature gate: could not read the gated tickets: Login failed for user mesh_snowcrash" in 28.3 h; 7,737 daemon rows; log DB 121 MB | Say a result only when it changes; fold repeats into a count | About 1,200 rows per 28 h; the repeated login failure becomes visible (note below) | Low |
| 12 | Polls the stream already answers | `RemoteViewer.cs:79,202`, `GatewayApp.cs:38,1028` | Inferred: one `GET /sessions` every 10 s per open remote viewer (360 an hour) though the stream carries `Title` and `Exit` frames; one gateway audit per stream every 10 s | Take title and exit from the stream; replace the audit with a deadline timer at token expiry plus the existing `PolicyWake` | About 360 HTTP calls an hour per remote viewer | Low |
| 13 | Daemon wait loop wakes twice a second to stat four files | `RefreshWaiter.cs:47-72` | Inferred: 4 `File.Exists` plus 4 timestamp reads every 500 ms, about 58,000 syscalls an hour | `FileSystemWatcher` on the four paths (pattern already in `ActivityFeedPublisher.cs`, `TryWatch`) | Wakes from 7,200 an hour to the number of real events; tiny CPU | Low |

Notes on the table:

- **Finding 9's cause (M.ORCH-T2977).** All 475 OOM and 10 render-thread faults were thrown by `DUCE.Channel.SyncFlush` from `HwndTarget.UpdateWindowPos`, and both big bursts followed the machine's commit charge reaching 95-98% (sqlservr 3.5 GB, BattleTech 1.8-3.1 GB); the Desktop was not the large consumer. Once the render thread fails it does not recover: every window move threw again for about 3 minutes, each throw also wrote the session-restore file, and the process then died (20:33, 23:34, 02:32, 02:38) when `MaSpinner`'s own render thread could not build a `MediaContext`. Each burst is now one full line with commit charge, Desktop memory and GPU memory, a count at most every 30 s, and one session-restore write (`RenderFaults.cs`); restarting into session restore instead of lingering is M.ORCH-T3041.
- **Finding 11 is also a health signal.** The login failure for `mesh_snowcrash` was logged 220 times in the window (feature gate 215). The ticket database is on SQL Server for this machine, so a failing login plus 5 s connect timeouts is a plausible part of the 26 s who-works and 39 s sync laps. I did not prove that link; the check is the times of those two laps after the login is fixed.
- **The Desktop needs no change.** `RefreshInterval` already returns null while the stream is live and the window does not hold the lease; its measured CPU is 0.3%. Do not add work there.
- **A shorter tick helps the core indirectly.** The status figures are already pushed from a refresh beside the tick (`OffTickRefresh`, `Daemon.cs:971`), so display latency is fine today; what a long tick costs is how long a CLI sits idle before it is fed, which matters for "as many CLIs as tokens allow".

## 4. Delete outright

Each is dead weight now, or after one release of grace; check that a node has run once on the current build before removing its shim.

1. **The four one-time migrations that run in every snapshot build**: `Db.ImportJson` (`StatusAggregator.cs:340`), `QueueImport.Run` (`:346`), `TicketQueue.MoveIntoDatabase` (`:353`), `TicketQueue.MoveWorkIntoDatabase` (`:360`). They date from M.ORCH-T494, T384, T441 and T762 and cost a database read and a try/catch each refresh. Up to about 640 lines (`QueueImport.cs` 102, `TicketQueue.cs` 127, `OrchestratorHistory.ImportJson` and friends, `OrchestratorMigration.cs` 123); count again when removing, as parts may still be used elsewhere.
2. **The legacy `.json` import on every settings call**: `JsonStore.Import` and `Retire` (`JsonStore.cs:639-677`) stat the old file on each `Load`, `Has` and `Save`; the `settings.json.bak` and `.pre-release.bak` files show it has already been taken in.
3. **Retired state names carried in the volatile list**: `handoff` and `terminal-panes` (`OrchestratorDb.cs:723,726`), both marked retired in their own comments.
4. **The legacy ticket CLI fallback** `LegacyTicketsCli = "workflow"` (`Daemon.cs:1467,1510`), M.ORCH-T564.
5. **The `LEGACY-ROOT` timelapse folder fallback** (`TimelapseFrames.cs:19`, `TimelapseCapture.cs:72`).

Owner decision, not deleted by this review: the **timelapse feature** (`TimelapseCapture.cs` 174, `TimelapseFrames.cs` 98, `TimelapseGif.cs` 130, three settings). It renders the whole dashboard window to a bitmap every 15 minutes and is not part of the core; it is a candidate if the diagnosis of finding 9 points at render memory.

## 5. Tasks to file (each about 80k tokens or less)

One chore task per top item, parent `M.ORCH-T2915`, `--type chore --level task --approved`. Acceptance for each is the "expected saving" in the table, checked with the same measurement. Not filed by the review itself (it ran read-only); the commands are in the hand-off.

1. Run the ticket sync, who-works write and temp pruning off the daemon tick (finding 1).
2. Read main-line refs in-process instead of spawning `git` per repo per minute (finding 2).
3. Publish the status snapshot only when it changed, and stop serialising it twice (finding 3).
4. Cache `JsonStore` settings reads by the change stamp of the store (finding 4).
5. Poll the ticket feed on a floor of 15-30 s and wake on bus events (finding 5).
6. Move volatile state rows out of the tracked `orchestrator.db` (finding 7).
7. Share one cached `SessionLiveness` and one background pass for temp pruning and the ledger sweep (finding 8).
8. Diagnose the render-thread OOM bursts and UI stalls of the dashboard (finding 9).
9. Log milestone and feature-gate results only on change (finding 11).
10. Delete the one-time migrations and legacy shims (section 4, items 1-5).

Findings 6, 10, 12 and 13 stay as notes: 6 belongs to the plan of epic M.ORCH-T2912, 10 is a larger refactor that needs its own split into tasks, and 12 and 13 are small.

## 6. Recommendation

Do findings 1 and 2 first: they cut the tick from about 80 s to about 15 s and remove about 12,000 process spawns an hour with no change to what the dashboard shows. The trade-off is that moving chores onto their own tasks makes the order between them (sync, then allocate) a job for the code to keep, so each move needs a test for the interleaving.
