---
layer: spec
status: living
---
# MindAttic.Orchestrator — Product specification

> The complete product, written down before it is built (owner, 2026-11-30, MAT-T360). Every epic, feature and
> story the finished Orchestrator will have is listed here, built or not. The ticket tree mirrors this file one to
> one: every ID below is a ticket. Nothing gets built unless it is here, and anything taken out of here is closed
> wont-do in the tree. [`RELEASE.md`](RELEASE.md) is the active milestone; §7 is the whole sequence.
> `MindAttic.SideBar.SIDEBAR` is a second checkout of this repo and has no spec of its own.

## 1. Product definition
**In the ecosystem** (`docs/ECOSYSTEM.md` at the workspace root): Platform: owns **agent execution** (dispatching, pacing and supervising every agent against the ticket queue).

A Windows daemon, WPF dashboard and CLI that keeps Claude agents working the workspace's tickets around the clock and
spends each 5-hour usage window to just under its limit, never over. It is for the owner and the org's members on the
owner's PC (and a remote host VM). Finished, it takes a goal, turns it into a job of units, hands each unit to the
expert agent and model with the best record for it on whichever login has room, lands the work on `main` across
repos with proof, and pauses, recovers and reports on its own, while the machine and every login stay inside their
limits.

**The core (owner, 2026-12-04: "the only thing that matters"):** a team's CLIs running on N PCs are ONE synchronized
app. Every dashboard on every mesh node shows the same UI state, pushed live between nodes within about a second; the
only thing local to each machine is which CLI it has selected or open. Each dashboard shows, in each other node's own
colour, which CLI that node is looking at (presence), and every deploy reaches every node. This is planned, not built:
epic [M.ORCH-T2912](#e22-mesh-wide-synchronized-ui--morch-t2912--planned-1100) below, designed in
[research/MESH_UI_SYNC.md](research/MESH_UI_SYNC.md) (M.ORCH-T2914).

## 2. Scope boundary
### 2.1 In the product
- Pacing and the hard stop for every login (5-hour target, weekly reserve, subagent allowance, pace ledger).
- OpenAI Codex as a peer of Claude: its own models, limits, tickets, review and questions both ways (E28).
- Logins, people and organizations: per-CLI logins, orgs, members, move, rebalance, lock.
- Ticket allocation: `/allocate`, the workspace queue, dispatch rules, suites on main, repo windows and guards.
- Hosted terminals (CliHost), the team gateway and team wall, the remote host VM, the phone layout.
- The dashboard: per-login views, agent board, inbox, plans, reminders, a Roadmap entry that opens Tickets Desktop's roadmap, settings in Vault.
- Watching and machine safety: stuck/stale detection, resource ownership, RAM and disk floors, health probes.
- Install, setup, redeploy, data and backups, drift and duplication audit.
- Roles and named agents with mail; milestones with evidence checks.
- Jobs and pipelines, a job scheduler with recovery, governance (MS-109); experts, many models, cross-repo jobs
  (MS-110).
- The mesh as one app (planned, E22): every dashboard's UI state replicated across all mesh nodes, presence (who looks
  where, in each node's colour), and every deploy reaching every node.

### 2.2 Never in the product
- **Azure anything** (Azure SQL probe, Azure SQL export, Blob backups, Kickstart): Azure was decommissioned
  2026-11-26 (MAT-T297). The remaining code is removed by M.ORCH-T2421.
- **Cloud worker fleets** (roadmap phase 8: container workers, Spot VMs): container and cloud worker hosting were
  closed wont-do (MAT-T246, T247); remote use is the remote-host VM plus Tailscale + RDP. Not to be confused with
  **hub-and-spoke** (members' machines joined into one Orchestrator through Relay, with central pacing), which is in
  the product: MindAttic.Relay's design §10 owns it and its MS-115 (epics M.RLY-T129, T140, T149, T163) builds the
  seams and the hub that this Orchestrator plugs into (MAT-T360 reconciliation).
- **The app bus on MindAttic.Relay**: owned by MindAttic.Relay (M.RLY-T82); the Orchestrator keeps its named-pipe bus.
- **A game director/lead pipeline** (roadmap phase 2's `game` pipeline): games ship as playable slices worked through
  ordinary tickets.
- **Passing a model to `launcher host --model`** (M.ORCH-T2058): the model already reaches the CLI through the
  provider's run command; nothing needs a Launcher flag.
- **Agents running tests to verify their own work**, open-ended bughunt sweeps as standing work, passive "wait for a
  live occurrence" watch tickets, and team billing administration.
- **Ticket storage, approval and editing**: MindAttic.Tickets owns tickets (M.ORCH-T762).
- **Local branches or worktrees for work**: one checkout on `main` (the remote-host branch flow is the only branch use).

## 3. Users and roles
- **The owner**: sets what runs, approves work, signs off milestones, watches from the desk or a phone.
- **Org members**: their own logins and CLIs, paced on their own token pools; may watch or drive hosted CLIs when
  granted.
- **Agents and subagents**: claim leaf tasks, work them in the repo's checkout on `main`, land and close them.
- **The daemon and scheduled jobs**: measure, pace, steer, sweep and run main-line suites with no LLM.
- **Other MindAttic apps**: Launcher, Tickets Desktop, Vault Desktop, Media.Viewer, Psst talk to it over the app bus
  and named pipes.

## 4. Requirements
Status is **built** (closed ticket, with evidence) or the milestone that delivers it: **MS-23** (active, see
`RELEASE.md`), **MS-109** or **MS-110**. Every unbuilt story is approved and prioritised in build order; a story is
split into tasks when the queue reaches it.

### E1. Pacing and the stop — M.ORCH-T2424 — built
Every 5-hour window is spent to its target and never past the limit, for every login.

#### F1.1 Meter and pace — M.ORCH-T2425 — built
- **S1.1.1 Pace to the target** — M.ORCH-T2426 — built
  As the owner, I want the daemon to read Claude's own 5-hour and weekly percent every 15 seconds and pace to land on
  the target (98%) at the reset, so that no budget is wasted. Evidence: `Core/Budget/Pacer.cs`, `rl-status.json`.
- **S1.1.2 Weekly reserve line** — M.ORCH-T2427 — built
  As the owner, I want every CLI on a login to stop at 100 minus the weekly reserve, so that the week is never burnt
  out. Evidence: `weekly_stop_percent`, M.ORCH-T694.

#### F1.2 Hold and stop — M.ORCH-T2428 — built
- **S1.2.1 Hold each tool call** — M.ORCH-T2429 — built
  As the owner, I want every tool call in every CLI held while the draw will not last, so that the window lands on
  target. Evidence: `pace-gate.py` PreToolUse, `pace_delay_seconds`.
- **S1.2.2 Stop at the target** — M.ORCH-T2430 — built
  As the owner, I want every tool call refused at the target, typed prompts answered unsent, the stop latched until
  the reset and a 99% fallback when the daemon is down, so that the limit is never hit. Evidence: stop latch
  (M.ORCH-T528).
- **S1.2.3 Per-CLI pacing and exempt commands** — M.ORCH-T2431 — built
  As a member, I want `/pacing off` and exempt commands to skip holds (never the stop), so that urgent work isn't
  slowed. Evidence: `settings --exempt`.

#### F1.3 Subagent allowance — M.ORCH-T2432 — built
- **S1.3.1 Allowance follows the pace** — M.ORCH-T2433 — built
  As the owner, I want up to 16 subagents at once, growing and shrinking with the pace, so that parallel work never
  overshoots. Evidence: `subagent_allowance`.

#### F1.4 Pace ledger — M.ORCH-T2434 — built
- **S1.4.1 Grade every window** — M.ORCH-T2435 — built
  As the owner, I want each finished window graded ok, under, blind or over and a limit hit filed as a fix at once, so
  that pacing failures are seen. Evidence: `orchestrator ledger`.
  `orchestrator ledger readings [end] [--account EMAIL] [--min 98]` lists the time and percent of every meter reading
  (`usage_samples`) in the 5 hours up to `end` (local time, e.g. `Nov 28 02:30`; default now) at or above `--min`
  (default 98), for one login's readings by email or, without `--account`, the global login's (M.ORCH-T3114).
- **S1.4.2 Watch the pace live** — M.ORCH-T2436 — built
  As the owner, I want `orchestrator pace-watch` to print the delay and every hold or refusal, so that I can see
  pacing's effect. Evidence: docs/FEATURES.md.

### E2. Logins and organizations — M.ORCH-T2437 — built
Several accounts, people and orgs run side by side, each paced on its own token pool.

#### F2.1 Per-CLI logins — M.ORCH-T2438 — built
- **S2.1.1 Run a CLI on another account** — M.ORCH-T559 — built
- **S2.1.2 Year-long token per login** — M.ORCH-T696 — built
- **S2.1.3 One CLI per account by default (Auto pick)** — M.ORCH-T605 — built

#### F2.2 Organizations and members — M.ORCH-T2439 — built
- **S2.2.1 Organizations above people** — M.ORCH-T655 — built
- **S2.2.2 Members table** — M.ORCH-T670 — built
- **S2.2.3 Dispatch and pacing per org** — M.ORCH-T753 — built
- **S2.2.4 Usage report** — M.ORCH-T685 — built
- **S2.2.5 /org from any CLI** — M.ORCH-T686 — built

#### F2.3 Move, rebalance and lock — M.ORCH-T2440 — built
- **S2.3.1 Move a CLI to another login** — M.ORCH-T2441 — built
  As a member, I want a CLI restarted with `claude --resume` on another login at its next idle point, so that it keeps
  its session on a fresh token pool.
- **S2.3.2 Rebalance a low login** — M.ORCH-T2442 — built
  As the owner, I want a CLI on a login past its line moved to one with 10+ points more headroom, so that work keeps
  going.
- **S2.3.3 Lock a login** — M.ORCH-T2108 (built epic: T2109-T2112) — built
- **S2.3.4 Settings > Users** — M.ORCH-T2184 — built

### E3. Ticket allocation and queue — M.ORCH-T2443 — built
Approved leaf tasks are worked around the clock by subagents in each repo's own checkout on `main`.

#### F3.1 Allocate — M.ORCH-T2444 — built
- **S3.1.1 Work tickets with /allocate** — M.ORCH-T2445 — built
  As the owner, I want `/allocate` (repo, list, wildcard or all) to claim workable tickets and run one subagent each on
  `main`, landing and closing them, so that tickets run overnight. Evidence: M.ORCH-T1122.
- **S3.1.2 Wind down with /allocate off** — M.ORCH-T572 — built
- **S3.1.3 Keep going and wake idle CLIs** — M.ORCH-T2446 — built
- **S3.1.4 Resume after the reset** — M.ORCH-T2447 — built

#### F3.2 Queue and dispatch rules — M.ORCH-T2448 — built
- **S3.2.1 One workspace queue** — M.ORCH-T2449 — built
  As the owner, I want every open ticket in one queue by priority then smallest estimate, with blocking, reservations
  and quiet hours, so that the right work runs first.
- **S3.2.2 Epics gate their tickets** — M.ORCH-T1146 — built
- **S3.2.3 Only leaf tasks are dispatched** — M.ORCH-T1901 (built epic) — built; container guard completed by
  M.ORCH-T2277.

#### F3.3 Suites on main — M.ORCH-T2450 — built
- **S3.3.1 Main-line suites** — M.ORCH-T2451 — built
  As the owner, I want the daemon to run a repo's full suite on `main` with no LLM after a landing and file one fix per
  failing test, so that agents never wait on tests.
- **S3.3.2 Feature test gate** — M.ORCH-T2398 — built

#### F3.4 Repo windows and guards — M.ORCH-T2452 — built
- **S3.4.1 Repo windows and /crossrepo** — M.ORCH-T2453 — built
- **S3.4.2 Heavy-process lease** — M.ORCH-T1680 — built
- **S3.4.3 Commit gate for shared checkouts** — M.ORCH-T1530 — built

### E4. Hosted terminals and remote access — M.ORCH-T2454 — built
#### F4.1 Hosted CLIs — M.ORCH-T2455 — built
- **S4.1.1 CliHost sessions outlive the dashboard** — M.ORCH-T925 — built
- **S4.1.2 Dock and undock** — M.ORCH-T1448 — built
- **S4.1.3 Park an idle CLI** — M.ORCH-T1739 — built

#### F4.2 Team gateway — M.ORCH-T2456 — built
- **S4.2.1 TLS gateway for hosted CLIs** — M.ORCH-T933 — built
- **S4.2.2 Broadcast and secret masking** — M.ORCH-T935 — built
- **S4.2.3 Team wall** — M.ORCH-T936 — built

#### F4.3 Remote host and phone — M.ORCH-T2457 — built
- **S4.3.1 Remote host VM** — M.ORCH-T1473 — built
- **S4.3.2 Remote branch builds** — M.ORCH-T1501 — built
- **S4.3.3 Phone layout** — M.ORCH-T1543 — built
- **S4.3.4 Phone mic and say box** — M.ORCH-T1544 — built

### E5. Dashboard — M.ORCH-T2458 — built
#### F5.1 Per-login view — M.ORCH-T2459 — built
- **S5.1.1 A tab per login** — M.ORCH-T613 — built
- **S5.1.2 Open Launcher as this person** — M.ORCH-T615 — built
- **S5.1.3 Agent board and budget tiles** — M.ORCH-T2460 — built

#### F5.2 Owner inbox and plans — M.ORCH-T2461 — built
- **S5.2.1 Owner inbox** — M.ORCH-T1689 — built
- **S5.2.2 Plans** — M.ORCH-T1826 — built
- **S5.2.3 Reminders** — M.ORCH-T1864 — built

#### F5.3 Settings and saves — M.ORCH-T2462 — built
- **S5.3.1 Settings in MindAttic Vault (LAMP)** — M.ORCH-T1308 — built
- **S5.3.2 Quickload all** — M.ORCH-T2070 — built
- **S5.3.3 5-hour timelapse** — M.ORCH-T534 — built

### E6. Watching and machine safety — M.ORCH-T2463 — built
#### F6.1 Stuck and stale work — M.ORCH-T2464 — built
- **S6.1.1 Flag stuck and stale sessions** — M.ORCH-T2465 — built
- **S6.1.2 Phone alerts** — M.ORCH-T2466 — built
- Resource ownership (Job Objects, ledger, sweeper, disk floor, heavy lease, growth caps) — M.ORCH-T1673 (built epic)
- Health probes, screen and alerts — M.ORCH-T1935 (built epic; its Azure SQL probe is removed by M.ORCH-T2421)

### E7. Install, setup and upkeep — M.ORCH-T2467 — built
#### F7.1 Install and first run — M.ORCH-T2468 — built
- **S7.1.1 Welcome window for a new PC** — M.ORCH-T1545 — built
- **S7.1.2 Self-install and repair** — M.ORCH-T2469 — built
- **S7.1.3 Redeploy with the busy gate** — M.ORCH-T2470 — built (MAT-T298, 90f4bdb9)

#### F7.2 Data and backups — M.ORCH-T2471 — built
- **S7.2.1 Orchestrator database** — M.ORCH-T2472 — built
- **S7.2.2 Backup and restore** — M.ORCH-T1983 — removed by M.ORCH-T2677 (with the Bootstrap window): backing up and
  bootstrapping a machine belong to other apps, not the Orchestrator; the mesh backups (MESH_OPERATIONS.md) stay

#### F7.3 Audit — M.ORCH-T2473 — built
- **S7.3.1 Drift and duplication audit** — M.ORCH-T2474 — built

### E8-E12. Other built epics
- **E8 Roles and named agents, agent mail** (roadmap phase 1) — M.ORCH-T1740 — built
- **E9 Goals and milestones** (roadmap phase 9: checks, forecast, steward, inbox) — M.ORCH-T1682 — built
- **E10 Roadmap page and assigned branches** — M.ORCH-T2380 — built; the page moved to Tickets Desktop (M.ORCH-T2525,
  M.TIX-T540..T542): the sidebar's Roadmap row and the Dashboard menu's item run `MindAttic.Tickets.Desktop.exe --roadmap`.
  Assigned-branch dispatch (M.ORCH-T2397) stays here.
- **E11 Top menu and Launcher functions in the dashboard** — M.ORCH-T1972 — built
- **E12 Sidebar panels** — M.ORCH-T2170 — built

### E13. Allocation runs correctly unattended — M.ORCH-T2350 — MS-23 (900)
- **F13.1 Dispatch only leaf work** — M.ORCH-T2354 — built (M.ORCH-T2131 done by M.ORCH-T2277)
- **F13.2 Safe shared-checkout landing** — M.ORCH-T2355 — MS-23 (980): task M.ORCH-T2132.
  Given a landing whose private index was seeded from a stale HEAD, when it commits, then nothing outside its
  ticket's paths changes and the push is refused otherwise.
- **F13.3 Pace hook robustness** — M.ORCH-T2356 — MS-23 (970): task M.ORCH-T2347.
- **F13.4 Docked CLIs** — M.ORCH-T2403 — built (T2406-T2408, T2410-T2414).

### E14. Week-long stability — M.ORCH-T2351 — MS-23 (800)
- **F14.1 Tunables as Vault settings** — M.ORCH-T2357 — MS-23 (890): tasks M.ORCH-T2364, T2365, T2366.
- **F14.2 Lean dashboard** — M.ORCH-T2358 — MS-23 (880): task M.ORCH-T768.
- **F14.3 Week-run evidence** — M.ORCH-T2359 — MS-23 (870): task M.ORCH-T2367 (`orchestrator health --week`).
- **F14.4 Audit reports are complete** — M.ORCH-T2363 — MS-23 (860): task M.ORCH-T2335 (report widely copied
  snippets).
- **F14.5 Main suite stays green** — M.ORCH-T2377 — MS-23 (850): tasks M.ORCH-T2368, T2369, T2371, T2372, T2373,
  T2374, T2379, T2389, T2390, T2391.

### E15. Runs local-first from R: — M.ORCH-T2352 — MS-23 (700)
- **F15.1 R: layout and run menu** — M.ORCH-T2360 — MS-23 (790): task M.ORCH-T2250 (consumer map); M.ORCH-T2251
  done by MAT-T298.
- **F15.2 Consumers moved, C: removed** — M.ORCH-T2361 — MS-23 (780): tasks M.ORCH-T2252, T2253.
- **F15.3 No Azure paths remain** — M.ORCH-T2421 — MS-23 (770): tasks M.ORCH-T2422 (Azure SQL probe), M.ORCH-T2423
  (Azure menu, export, kickstart). Given Azure is gone, when the daemon runs a week, then no health alarm or menu
  item refers to it.
- **F15.4 Follows GridGame's rename** — M.ORCH-T2419 — MS-23 (760): the Orchestrator's references to GridGame.Unity
  point at the Convergence names (related to GG-T2261).

(E16 "Loose ends", M.ORCH-T2353, was a bucket and is dissolved: its features moved into E14 and E15, MAT-T462. Its
wont-do feature F16.1 Launcher handoff, M.ORCH-T2362, is superseded by the CliHost work T2410/T2411/T2414.)

### E17. Jobs and pipelines — M.ORCH-T2475 — MS-109 (500)
#### F17.1 Jobs from a goal — M.ORCH-T2476 — MS-109 (590)
- **S17.1.1 Start a job from a goal** — M.ORCH-T2477
  As the owner, I want `orchestrator jobs start|list|show|cancel` with `--dry-run` printing fan-out and a token
  estimate, so that one goal becomes visible units in Tickets.
  Given a goal and a pipeline, when I start a job, then its epic and unit tickets exist part-of it with requires
  between stages.
- **S17.1.2 First pipelines** — M.ORCH-T2478
  As the owner, I want feature, bugfix, research and launch pipelines as versioned files, so that common jobs run the
  same way each time.
#### F17.2 Typed handoffs — M.ORCH-T2479 — MS-109 (580)
- **S17.2.1 Schema-checked handoffs** — M.ORCH-T2480
  Given a stage's input fails its schema, when the stage would start, then it doesn't and the unit says why.
- **S17.2.2 Goal ancestry and constitution** — M.ORCH-T2481
  As an agent, I want every brief to carry job goal, stage and unit plus the repo's standing rules.
#### F17.3 Unit event log and failure ladder — M.ORCH-T2482 — MS-109 (570)
- **S17.3.1 Unit event log** — M.ORCH-T2483
- **S17.3.2 Failure ladder and quarantine** — M.ORCH-T2484
  Given a unit handed back four times, when it exhausts the ladder, then it is quarantined with its history and shows
  in the owner inbox.

### E18. Job scheduler and recovery — M.ORCH-T2485 — MS-109 (400)
#### F18.1 Capacity pool and admission — M.ORCH-T2486 — MS-109 (490)
- **S18.1.1 One admission check** — M.ORCH-T2487
- **S18.1.2 Managed CLI pool** — M.ORCH-T2488
  Given a member's pool share, when units are ready, then the orchestrator opens CLIs on that login up to its share and
  never takes over the member's own CLI.
#### F18.2 Waves, proof and review — M.ORCH-T2489 — MS-109 (480)
- **S18.2.1 Waves and soft file claims** — M.ORCH-T2490
- **S18.2.2 Proof before close** — M.ORCH-T2491
- **S18.2.3 Two-stage review and bisect to the breaker** — M.ORCH-T2492
#### F18.3 Pause, resume and recovery — M.ORCH-T2493 — MS-109 (470)
- **S18.3.1 Pause and resume** — M.ORCH-T2494
- **S18.3.2 Restart report and stall rules** — M.ORCH-T2495
  Given the daemon restarts, when it comes up, then every unit that was running is listed as adopted, finished or lost,
  and lost units go back to ready with their checkpoint.

### E19. Governance and jobs view — M.ORCH-T2496 — MS-109 (300)
- **F19.1 Spend per job** — M.ORCH-T2497 (390): **S19.1.1 Job budget** — M.ORCH-T2498
- **F19.2 Jobs view** — M.ORCH-T2499 (380): **S19.2.1 Jobs view and pool bar** — M.ORCH-T2500
- **F19.3 Polish and release 2.0** — M.ORCH-T2501 (370): **S19.3.1 Release 2.0** — M.ORCH-T2502
  Given every MS-109 story is closed, when the owner runs one job end to end, then docs are current, the Release build
  is deployed and the owner signs off.

### E20. Experts and many models — M.ORCH-T2503 — MS-110 (200)
- **F20.1 Model per kind of work** — M.ORCH-T2504 (290): **S20.1.1 Capability table** — M.ORCH-T2505;
  **S20.1.2 Cross-vendor review** — M.ORCH-T2506
- **F20.2 Other vendors' CLIs** — M.ORCH-T2507 (280): **S20.2.1 Codex and Kimi runtime adapters** — M.ORCH-T2508
  (each carries the plan terms it was checked against; no vendor whose terms forbid plan sign-in through a tool)
- **F20.3 Expert routing** — M.ORCH-T2509 (270): **S20.3.1 Route to the best expert** — M.ORCH-T2510;
  **S20.3.2 Lessons and knowledge packs** — M.ORCH-T2511
- **F20.4 Triage role** — M.ORCH-T2512 (260): **S20.4.1 Triage new tickets** — M.ORCH-T2513

### E21. Jobs across repos — M.ORCH-T2514 — MS-110 (100)
- **F21.1 Repo graph and contracts** — M.ORCH-T2515 (190): **S21.1.1 Repo graph** — M.ORCH-T2516;
  **S21.1.2 Contract-first units** — M.ORCH-T2517
- **F21.2 Cross-repo integration gate** — M.ORCH-T2518 (180): **S21.2.1 Integration gate and workspace board** —
  M.ORCH-T2519
- **F21.3 Polish and release 3.0** — M.ORCH-T2520 (170): **S21.3.1 Release 3.0** — M.ORCH-T2521
  Given every MS-110 story is closed, when the owner runs one cross-repo job on mixed vendors' models, then it lands
  library first, docs are current and the owner signs off the finished Orchestrator.

### E22. Mesh-wide synchronized UI — M.ORCH-T2912 — planned (1100)
The product's core: the Orchestrator acts like one app living on two or more computers at once, so a team can run as
many CLIs as RAM and tokens allow across its PCs and still work them from any dashboard. Shared UI state lives in one
replicated store with change notifications, pushed over the existing gateway and peer keys; conflicts settle
last-writer-wins by the store's clock; an offline node catches up on reconnect. Design:
[research/MESH_UI_SYNC.md](research/MESH_UI_SYNC.md) (M.ORCH-T2914, closed). Not in MS-23; top priority by the owner's
note on the epic. Given two dashboards side by side (`orchestrator mesh compare`), when any UI value other than the CLI
selection changes on one, then it appears on the other within a second and mesh compare reads identical sidebars.
- **F22.1 Shared UI state engine** — M.ORCH-T2923 — planned: stories M.ORCH-T2925..T2931, T3029, T2968.
  Given a shared value changed on any node, when a second passes, then every other node shows it; a node that was away
  catches up on return; concurrent edits settle the same everywhere; the selected or open CLI never crosses nodes.
- **F22.2 Every dashboard state is shared** — M.ORCH-T2935 — planned: stories M.ORCH-T2936 (expand and collapse),
  T2939 (locks), T2942 (tab order and colours), T2946 (ordering, groups and filters), T2949 (settings), T2952
  (notices, banners and badges), T2972. Given two dashboards side by side, when any of these changes on one, then the
  other shows it within a second and `orchestrator mesh compare` reads identical sidebars.
- **F22.3 Presence: who looks where** — M.ORCH-T2955 — planned: stories M.ORCH-T2956 (each node has a colour and
  name), T2958 (each node publishes its view), T2960 (dashboards show presence), T2978. The selection stays per
  machine; who is looking where is shared, ephemeral state (MESH_UI_SYNC.md §2.6, §5). Given two nodes, when a CLI is
  selected on one, then the other marks that CLI in the first node's colour within a second, and the mark goes when the
  selection moves or the node leaves.
- **F22.4 Repos group by family** — M.ORCH-T2963 — planned: task M.ORCH-T2913. Given repos sharing a prefix, when the
  sidebar lists them, then they cluster under one family group whose collapsed state rides the shared store.
- **F22.5 Every deploy reaches every node** — M.ORCH-T2964 — planned: M.ORCH-T2909, T2910, T2911 built; M.ORCH-T2920,
  T2984 open; the automatic rollout is M.ORCH-T2735. Given one `orchestrator mesh deploy`, when it finishes, then
  `mesh handshake` is green at builds and every node has its vN shortcut.
- **F22.6 Lean core for CLIs on N PCs** — M.ORCH-T2965 — planned: M.ORCH-T2915 (review, `docs/research/STREAMLINE.md`),
  T2966, T2967, T2986. Given the streamline lands, when it is measured, then STREAMLINE.md shows before/after CPU, RAM
  and refresh cost on both mesh nodes.
- **F22.7 Sync proven bulletproof** — M.ORCH-T2988 — planned: M.ORCH-T2989 (automated two-node sync tests), T2996
  (field soak), T3001. Given the sync tests and soak, when the owner runs them, then the tests pass and two soak runs
  in a row are green.
- **F22.8 Docs match the synchronized mesh** — M.ORCH-T3002 — planned: M.ORCH-T3003..T3011. Given the epic's
  behaviour as built, when the docs, code comments, dissertation and Pages brochure are read, then they describe it.
- **S22.9 Synchronized UI works as one** — M.ORCH-T3017 — planned, worked last. Given every feature above is closed,
  when two dashboards run side by side, then the epic's acceptance holds end to end.

### E23. Standardized Orchestrator mesh — M.ORCH-T3308 — planned (1800)
Owner request 2026-12-06: the Orchestrator fixed, standardized and free of third-party dependencies, running
concurrently on 1..N mesh machines with 1..M Claude CLIs under 1..M Team and Max/Ultra logins. Tailscale stays in
service until MindAttic.Mesh is ready; the owner cuts over by hand, so the epic ends at ready for cut-over plus a
runbook, never an automated switch. Acceptance for the epic: on SnowCrash and Omni (and mindattic-01) the run recorded
in `docs/MESH_ACCEPTANCE.md` (M.ORCH-T3399) shows every feature below working as one, with Tailscale up throughout.

- **F23.1 CLI hosting at scale** — M.ORCH-T3309 (1890) — planned: decision M.ORCH-T3310, TermViewer `--own`
  M.ORCH-T3329, RelayTap M.ORCH-T3330 and the CliWindows setting M.ORCH-T3331 built; open: T3328, T3332, T3333, T3334,
  T3335, T3336, T3410. Given many hosted CLIs, when the dashboard runs, then its single UI thread is not the
  bottleneck: each CLI is its own window the tree focuses on click, with a compose box that queues messages (images
  from Alt+V included) and sends the next when the CLI is idle.
- **F23.2 Contracts between the parts** — M.ORCH-T3311 (1885) — planned: story M.ORCH-T3312, tasks T3313 (this
  section), T3314, T3315, T3316, T3317. Given the four joints, when `docs/contracts/` is read, then NODE_IDENTITY,
  REPO_PUSHED, CLI_LAUNCH and OVERLAY each hold a versioned record or interface in source and a JSON schema where it
  crosses a process, and section 6 lists them. Both sides of every joint require its contract.
- **F23.3 CLIs start from claude.exe** — M.ORCH-T3318 (1880) — planned. Given a login and a repo, when a CLI is
  opened, then claude.exe (or the provider's own CLI) starts directly from a `CliLaunchSpec`, with no
  MindAttic.Launcher installed (fixes Omni v669, where `MindAttic.Launcher.exe` was not found).
- **F23.4 Open Project from GitHub wip repos** — M.ORCH-T3339 (1870) — planned. Given the setup's GitHub owner and
  topic (`wip`), when Open Project opens, then it lists every tagged repo read from GitHub on that node; opening one
  missing from the node clones it beside the workspace's repos, and opening any repo pulls latest first.
- **F23.5 Users tree: a user and its CLIs** — M.ORCH-T3348 (1860) — planned. Given the sidebar, when it renders,
  then every login is a root whose only children are its CLIs, one level, in this node's section and every remote
  node's, with no repo-family groups (reverses M.ORCH-T2963, T2947, T3169) and every login's last child an "L".
- **F23.6 Pushed repos pull everywhere first** — M.ORCH-T3353 (1850) — planned: reuses M.ORCH-T3210 as its first
  story. Given a push to a repo, when it lands, then every mesh node's checkout pulls on the push notification (not
  polling) and every CLI in that folder pulls latest before its next turn, a MindAttic.Agency pre-turn hook being the
  guarantee. The event is the REPO_PUSHED contract.
- **F23.7 MindAttic.Mesh: self-hosted overlay** — M.ORCH-T3363 (1840) — planned. Given the new repo MindAttic.Mesh,
  when it runs, then nodes reach each other over a standards-based encrypted overlay (WireGuard or equally vetted
  crypto, nothing home-made) with private IPs and names per node, a self-hosted coordination server on mindattic-01,
  NAT traversal with a self-hosted relay fallback, ACLs by user, group and device tag, non-expiring node keys with
  rotation, a Windows service per node and observability. Nothing here turns Tailscale off.
- **F23.8 Orchestrator runs over either overlay** — M.ORCH-T3384 (1830) — planned. Given the overlay seam, when a node
  is set to tailscale, mindattic-mesh or both, then the Orchestrator reaches its peers through it and the two run side
  by side; Tailscale stays the default.
- **F23.9 Ready for cut-over** — M.ORCH-T3394 (1820) — planned. Given the runbook, when the owner follows it, then
  moving the mesh from Tailscale to MindAttic.Mesh is by hand with a one-step rollback per node; no ticket performs
  the cut-over.
- **F23.10 Epic membrane: the standardized mesh works as one** — M.ORCH-T3399 (1815) — planned, worked last. Requires
  every feature above (the dissertation feature is its polish, not a part). Given the run on both nodes, when it is
  recorded in `docs/MESH_ACCEPTANCE.md`, then failures become fix tickets under the feature they belong to.
- **F23.11 Polish and release: dissertations** — M.ORCH-T3400 (1810) — planned. Given the epic as built, when the
  dissertations are read, then Dissertation.LeaseFencedAgentMesh describes each feature and
  Dissertation.NestedHierarchyAbstraction the contracts, the concerns that moved and the epic's tree.

### E24. Electron desktop UI — M.ORCH-T3575 — planned (1700)
The replacement desktop UI, `MindAttic.Orchestrator.Electron.exe` (Electron and React over a headless .NET UiHost and a
Node ChatHost running the Claude Agent SDK), with a Claude Code-style chat page per Claude CLI and an Electron
counterpart for every WPF dashboard component. Owner direction 2026-12-07 (M.ORCH-T3807): one headless .NET backend and
three frontends built against it and compared by a stress test (M.ORCH-T3944): Electron + React, a Tauri 2 shell around
the same renderer (M.ORCH-T3911) and MAUI + Blazor Hybrid (M.ORCH-T3927). The product is a desktop app on Windows,
macOS and Linux; the web app and remote browser and phone clients are parked (phone access stays RDP). WPF is frozen
(M.ORCH-T3819): the app is renamed `MindAttic.Orchestrator.Wpf.exe` and runs only until parity is verified on both
nodes and the owner signs off; then its projects are archived and removed from the build (M.ORCH-T3829). Generic plumbing comes from the shared kit `MindAttic.Components.Electron.*`; the
Orchestrator owns ChatHost, the DashboardModel in Core, the mesh transport and the pages. Design:
[electron/architecture.md](electron/architecture.md), [electron/protocol.md](electron/protocol.md). Nothing here is
built yet.
#### F24.1 WPF exe is MindAttic.Orchestrator.Wpf.exe — M.ORCH-T3576 — planned
- **S24.1.1 WPF dashboard runs under its new name** — M.ORCH-T3577
  Given a node upgraded from `MindAttic.Orchestrator.Desktop.exe`, when it is started, found, flushed or deployed, then
  every path uses `MindAttic.Orchestrator.Wpf.exe`, old shortcuts and scheduled tasks are rewritten, and hosted CLIs
  survive the upgrade.
#### F24.2 Electron, UiHost and ChatHost foundations — M.ORCH-T3578 — planned
- **S24.2.1 The Electron UI exists on paper** — M.ORCH-T3579
  Given docs/electron, when an implementer starts a task, then the processes, lifetimes, protocol and parity scope are
  written down and this epic is in the SPEC.
- **S24.2.2 UiHost serves the dashboard over a local socket** — M.ORCH-T3580
  Given UiHost running, when a client sends `session.hello` with the right token, then it answers JSON-RPC calls and
  pushes state patches; a wrong token closes with 4401 and a wrong protocol version with 4426.
- **S24.2.3 The Electron app starts and connects** — M.ORCH-T3581
  Given no UiHost running, when the Electron app starts, then it starts UiHost, connects and shows live host info; a
  second start reuses the running UiHost.
- **S24.2.4 ChatHost runs beside the UI** — M.ORCH-T3582
  Given the Electron app starting, when ChatHost is not running, then one ChatHost starts per machine, authenticates its
  clients by token and runs as its own exe.
#### F24.3 Claude chat engine (ChatHost) — M.ORCH-T3583 — planned
- **S24.3.1 A chat runs on its login's own credentials** — M.ORCH-T3584
  Given a chat started for a login, when Claude runs, then it has exactly the credentials, billing record and folder
  rules a WPF-started Claude pane for that login gets, and never the Vault API key automatically.
- **S24.3.2 Claude asks and the person answers** — M.ORCH-T3585
  Given a running turn, when Claude asks for permission or asks a question, then the page shows it and the answer
  reaches Claude; interrupt, mode, model and attachments work during a chat.
- **S24.3.3 Chats survive restarts and replay** — M.ORCH-T3586
  Given an open chat, when ChatHost or the machine restarts, then its history replays when the page opens and its next
  message resumes the same Claude session.
- **S24.3.4 Chats obey the Orchestrator's rules** — M.ORCH-T3587
  Given a chat session, when it runs, then folder trust, hooks, the billing line, usage and pacing and session
  registration behave exactly as for a WPF-started Claude CLI.
#### F24.4 Claude chat page — M.ORCH-T3588 — planned
- **S24.4.1 Open a chat and read Claude's answer** — M.ORCH-T3589
  Given a Claude CLI, when the person opens its chat and sends a message, then the reply streams in as formatted text.
- **S24.4.2 Tool use reads like Claude Code** — M.ORCH-T3590
  Given Claude running a tool, when it runs and finishes, then a compact card shows it with its result, and edits show
  as diffs.
- **S24.4.3 Questions and permission asks are answered in the page** — M.ORCH-T3591
  Given Claude needs a decision, when it asks, then a card in the transcript takes the answer and sends it back.
- **S24.4.4 Compose like Claude Code** — M.ORCH-T3592
  Given the composer, when the person types, then it takes multiline text, attachments, @-mentions and slash commands,
  and can interrupt or queue against the running turn.
- **S24.4.5 The chat page feels like Claude Code** — M.ORCH-T3593
  Given a long transcript, when the person scrolls and Claude streams, then the page matches Claude Code desktop
  visually and stays smooth.
#### F24.5 Dashboard model in Core — M.ORCH-T3594 — planned
- **S24.5.1 Dashboard state runs without WPF** — M.ORCH-T3595
  Given UiHost, when it starts, then it hosts the same tabs, logins, presence and sidebar state the WPF app shows, and
  WPF reads the same model with its tests green.
- **S24.5.2 Dashboard panels' data runs without WPF** — M.ORCH-T3596
  Given any UI, when it subscribes, then notices, queues, plans, activity, people and saves come from Core.
#### F24.6 Electron shell and sidebar — M.ORCH-T3597 — planned
- **S24.6.1 The main window looks like the dashboard** — M.ORCH-T3598
  Given the Electron main window, when it opens, then the person sees the same layout, tree, login cards and other
  nodes' sections as in WPF.
- **S24.6.2 Tabs work like the dashboard's** — M.ORCH-T3599
  Given the tab strips, when the person renames, closes, reorders or moves a tab between logins, then it behaves as in
  WPF, and chats are tabs too.
- **S24.6.3 Layouts for small screens** — M.ORCH-T3600
  Given a narrow window or a phone over RDP, when it renders, then compact mode and the phone layout work as in WPF.
#### F24.7 Terminal pages — M.ORCH-T3601 — planned
- **S24.7.1 Terminal CLIs work in Electron** — M.ORCH-T3602
  Given any CliHost CLI, when the person opens it in Electron, then they can type, paste, resize, copy, scroll and use
  the mouse, with the WPF TerminalView's extras.
#### F24.8 Dashboard panels in Electron — M.ORCH-T3603 — planned
- **S24.8.1 The person hears about what needs them** — M.ORCH-T3604
  Given a notice, toast, notification or inbox item, when it is raised, then Electron shows it.
- **S24.8.2 Prompts can be queued and composed** — M.ORCH-T3605
  Given the prompt queue, when the person composes or queues a prompt, then it works as in WPF.
- **S24.8.3 Plans and agents are visible** — M.ORCH-T3606
  Given plans, phases, assigned work and agents, when the person opens their panels, then Electron shows them.
- **S24.8.4 Live views show the whole system** — M.ORCH-T3607
  Given the team wall, live activity, host stats and usage charts, when they update, then Electron shows them live.
#### F24.9 Windows and dialogs in Electron — M.ORCH-T3608 — planned
- **S24.9.1 Starting work from Electron** — M.ORCH-T3609
  Given Electron, when the person opens a CLI or a project or builds a workspace, then it works as in WPF.
- **S24.9.2 Git from Electron** — M.ORCH-T3610
  Given changes in a checkout, when the person commits and pushes from Electron, then the commit windows' flows work.
- **S24.9.3 People and accounts from Electron** — M.ORCH-T3611
  Given users, user settings, organizations and billing, when the person manages them from Electron, then the changes
  apply as from WPF.
- **S24.9.4 Settings, menus and About** — M.ORCH-T3612
  Given Electron, when the person opens settings, the main menu, shells, About or the dashboard window, then each exists
  and works.
#### F24.10 Desktop integration — M.ORCH-T3613 — planned
- **S24.10.1 Runs like a Windows app** — M.ORCH-T3614
  Given Electron, when it is started twice, opened by an `orchestrator://` link or restarted, then one instance takes it,
  the tray works, windows and the selected CLI are restored and shortcuts work.
- **S24.10.2 Windows desktop features** — M.ORCH-T3615
  Given the Electron window, when desktop pin, virtual desktops or timelapse capture are used, then they work as for
  WPF.
#### F24.11 MindAttic mesh transport — M.ORCH-T3616 — planned
- **S24.11.1 Every node has its own identity** — M.ORCH-T3617
  Given a new node, when it joins with a code approved on an existing node, then it proves itself with its own key and
  mesh certificate, and a revoked node is refused by every peer.
- **S24.11.2 Nodes find each other anywhere** — M.ORCH-T3618
  Given two enrolled nodes, when they are on one LAN or apart, then they find each other by LAN discovery or the
  MindAttic rendezvous, and fall back to the relay.
- **S24.11.3 Peers connect securely and share channels** — M.ORCH-T3619
  Given two nodes, when they connect, then one mutually authenticated encrypted link carries many independent channels.
- **S24.11.4 UI state and streams sync peer to peer** — M.ORCH-T3620
  Given the new transport, when UI state changes or a stream runs, then the mesh UI replica and live streams ride it
  with the same semantics as today.
- **S24.11.5 Tailscale is retired safely** — M.ORCH-T3621
  Given the new transport beside Tailscale, when the soak and security review pass on both nodes and the owner signs
  off, then it becomes the default and Tailscale is forbidden for mesh traffic (E25, M.ORCH-T4343).
#### F24.12 Mesh in Electron — M.ORCH-T3622 — planned
- **S24.12.1 Every node's Electron shows the same state** — M.ORCH-T3623
  Given Electron on two nodes, when shared state changes on one, then the other shows it, except the selected CLI.
- **S24.12.2 Chats and terminals on other nodes** — M.ORCH-T3624
  Given a chat or terminal CLI on another node, when the person opens or starts it from Electron, then it is visible
  and drivable through the Gateway with the same ACL and sharing rules.
#### F24.13 Build, release and install — M.ORCH-T3625 — planned
- **S24.13.1 One command builds and checks everything** — M.ORCH-T3626
  Given `run.ps1`, when it runs, then the Electron stack is built and checked beside the .NET build.
- **S24.13.2 Electron installs with its shortcuts** — M.ORCH-T3627
  Given a release, when it installs or mesh deploy ships it, then Electron is installed with its shortcuts and the same
  vN (the frozen WPF app too, only until it is retired), and a busy ChatHost survives the update.
- **S24.13.3 Automated checks guard the UI** — M.ORCH-T3628
  Given `/test`, when it runs, then Playwright smoke tests launch the packaged app.
#### F24.14 Production hardening — M.ORCH-T3629 — planned
- **S24.14.1 Failures are visible and recovered** — M.ORCH-T3630
  Given a crashed child or renderer, when it fails, then it is logged into MindAttic.Log, restarted with backoff and
  a banner shows after repeated failures, with crash dumps kept.
- **S24.14.2 Secure, fast and accessible** — M.ORCH-T3631
  Given the app, when it is reviewed, then the security lockdown holds, performance budgets are met and accessibility
  basics pass.
#### F24.15 Parity and cut-over — M.ORCH-T3632 — planned
- **S24.15.1 Electron is documented and verified** — M.ORCH-T3633
  Given docs/electron/parity.md, when it is checked on SnowCrash and Omni, then every WPF item has a passing Electron
  counterpart or a fix ticket.
- **S24.15.2 Electron is the default UI** — M.ORCH-T3634
  Given parity verified and the owner's sign-off, when a node starts, then Electron opens by default (or the
  frontend the stress test picks, M.ORCH-T3944), and WPF is archived and removed from the build (M.ORCH-T3829).

#### F24.16 Portfolio progress in SideBar — M.ORCH-T5589 — built
Given the sidebar, when it shows, then under the Foreman it says what share of every repo's stories is done and how many
tickets are open; unfolded, it lists each unfinished repo with its milestone and how far along that is; a click opens the
Roadmap in Tickets, at that repo (M.ORCH-T5591).

#### E26. The WPF shell, a fourth frontend — M.ORCH-T4333 — planned (1600)
Owner request 2026-12-08: rebuild the WPF app the way Electron, Tauri and MAUI are built, a thin shell over the shared
backend (Core, Daemon, Gateway, UiHost, CliHost, ChatHost) and mesh, so four identical applications in four
architectures run on one code base. The shell is `src\MindAttic.Orchestrator.WpfShell`, not one of the three frozen WPF
projects (M.ORCH-T3807); design and rules in [electron/wpf-shell.md](electron/wpf-shell.md). Since M.ORCH-T4578
(2026-12-09) its window is the WPF kit's `WebShellWindow` showing the same React renderer as Electron, Tauri and MAUI, so
the native XAML screens the features below first described are retired (removal is M.ORCH-T4594) and a story marked
"won't do" was ended by that decision, not left out. Acceptance for the epic: the four frontends show the same
state and call the same `cmd.*`, checked live as one (F26.9).
- **F26.1 One .NET client of the hosts** — M.ORCH-T4334 — planned. Given a .NET frontend (Blazor, MAUI, the WPF shell),
  when it reaches UiHost, then it does so through the one UI-framework-neutral library
  `src\MindAttic.Orchestrator.Client` (protocol client and slice store, finding or starting UiHost, the `/term` stream,
  the route grammar), with no second copy in any frontend.
  - S26.1.1 Frontends share one protocol client — M.ORCH-T4348 — done.
  - S26.1.2 .NET terminal stream over UiHost — M.ORCH-T4350 — done.
  - S26.1.3 One route grammar in .NET — M.ORCH-T4352 — done.
  - S26.1.4 The feature works as one — M.ORCH-T4414 — planned.
- **F26.2 WPF shell foundations** — M.ORCH-T4339 — planned. Given the shell, when it starts, then it builds, finds or
  starts UiHost, titles its window `MindAttic Orchestrator v{N} (WPF)`, shows the sidebar tree and one live CLI terminal,
  and holds no Core, Daemon, Gateway, mesh or old WPF code.
  - S26.2.1 WPF shell exists on paper — M.ORCH-T4353 — this task, M.ORCH-T4365 (E26, RELEASE.md, wpf-shell.md, AGENTS.md).
  - S26.2.2 Shell builds, opens, connects — M.ORCH-T4354 — done.
  - S26.2.3 Sidebar shows the login tree — M.ORCH-T4355 — done.
  - S26.2.4 A CLI opens as a terminal — M.ORCH-T4357 — done.
- **F26.3 Frame, menus, status bar, keys** — M.ORCH-T4340 — planned. Given the shell, when it runs, then it has
  Electron's menu bar and commands, status bar and connection banner, panels as pages and modals, and keyboard shortcuts.
  - S26.3.1 Menu bar and commands — M.ORCH-T4363 — done.
  - S26.3.2 Status bar and connection state — M.ORCH-T4371 — done.
  - S26.3.3 Panels as pages and modals — M.ORCH-T4381 — done.
  - S26.3.4 Keyboard shortcuts — M.ORCH-T4382 — won't do (the renderer has them).
  - S26.3.5 The feature works as one — M.ORCH-T4628 — planned.
- **F26.4 Code area sidebar and tabs** — M.ORCH-T4341 — planned. Given the Code area, when it is open, then it shows
  what Electron's shows around a CLI: login rows with usage and menus, the org strip, CLI rows with badges and presence,
  other machines' sections, shared tree state, drag and drop, login tabs and the CLI tab strip, and the broadcast and
  restore banners.
  - S26.4.1 Login rows, menu, org strip — M.ORCH-T4383 — done.
  - S26.4.2 CLI rows and tree state — M.ORCH-T4384 — done.
  - S26.4.3 Other machines in the sidebar — M.ORCH-T4386 — done.
  - S26.4.4 Login tabs and CLI tab strip — M.ORCH-T4388 — done.
  - S26.4.5 Broadcast and restore banners — M.ORCH-T4390 — won't do (the renderer has them).
  - S26.4.6 The feature works as one — M.ORCH-T4629 — planned.
- **F26.5 Terminals and prompts** — M.ORCH-T4342 — done. Given a CLI in the shell, when it is used, then keys, copy,
  paste, scroll, size ownership and reconnect work as in Electron.
  - S26.5.1 Terminal input and size — M.ORCH-T4393 — done.
  - S26.5.2 Usage under the terminal — M.ORCH-T4395 — won't do (the renderer has it).
  - S26.5.3 Prompt queue and compose box — M.ORCH-T4397 — won't do (the renderer has it).
  - S26.5.4 CLI or dashboard in own window — M.ORCH-T4399 — won't do here; the kit's secondary windows did it (M.ORCH-T4600).
- **F26.6 Dashboard panels** — M.ORCH-T4344 — planned. Given the shell, when a panel opens, then every Electron panel
  has its counterpart on the same slices and `cmd.*` calls: toasts, notices, inbox, notifications, assigned work, agents,
  repos, plans, phases, live activity, host stats, pacing and allocation, the dashboard's queue and audit.
  - S26.6.1 Notices, toasts, inbox, notifications — M.ORCH-T4401 — done.
  - S26.6.2 Assigned work, agents and repos — M.ORCH-T4404 — done.
  - S26.6.3 Plans and phases — M.ORCH-T4407 — won't do (the renderer has them).
  - S26.6.4 Live activity and host stats — M.ORCH-T4413 — done.
  - S26.6.5 Pacing and allocation — M.ORCH-T4424 — done.
  - S26.6.6 Dashboard queue and audit — M.ORCH-T4426 — done.
  - S26.6.7 The feature works as one — M.ORCH-T4630 — planned.
- **F26.7 Dialogs, people and settings** — M.ORCH-T4345 — planned. Given the shell, when a dialog opens, then it has
  Electron's: New CLI, Open Project, Discover Projects, Build Workspace, Welcome, the commit dialogs, User Management,
  User Settings, Users, Organizations and billing, and settings and appearance that follow the shared preferences.
  - S26.7.1 Starting work from the shell — M.ORCH-T4442 — done.
  - S26.7.2 Committing projects — M.ORCH-T4443 — won't do (the renderer has it).
  - S26.7.3 People, organizations, billing — M.ORCH-T4444 — done.
  - S26.7.4 Settings and appearance — M.ORCH-T4446 — done.
  - S26.7.5 The feature works as one — M.ORCH-T4631 — planned.
- **F26.8 Tickets and Flow areas** — M.ORCH-T4346 — done. Given the shell, when the Tickets tab opens, then the nested
  ticket tree shows with filters and working badges, as Electron's does.
  - S26.8.1 Ticket tree — M.ORCH-T4448 — done.
  - S26.8.2 Ticket map — M.ORCH-T4449 — won't do (the renderer has it).
  - S26.8.3 Flow area — M.ORCH-T4450 — won't do (the renderer has it).
- **F26.9 Desktop app that ships** — M.ORCH-T4347 — planned. Given the shell, when it is installed, then it behaves as a
  desktop app (host instructions, presence, single instance, deep links, tray, desktop pin, timelapse, compact layout),
  is built, versioned, installed and mesh-deployed beside the other three frontends, is measured by the stress harness,
  documented, and checked live as one.
  - S26.9.1 Native desktop behaviours — M.ORCH-T4452 — done.
  - S26.9.2 Builds, versions, installs — M.ORCH-T4454 — done.
  - S26.9.3 Measured with the others — M.ORCH-T4455 — planned.
  - S26.9.4 Documented and checked as one — M.ORCH-T4456 — planned.

## E25. The mesh without Tailscale — M.ORCH-T4343 — planned (1900)
Owner goal 2026-12-08: the mesh between SnowCrash and Omni runs on the Orchestrator's own transport with no reliance on
Tailscale: discovery, enrolment, NAT traversal (rendezvous and hole punch), relay fallback, encryption and deploy all
work with Tailscale absent, and all four frontends (Electron, Tauri, MAUI, the WPF shell) deploy over it and act as one
app on two computers at once. Design and threat model: [electron/mesh-transport.md](electron/mesh-transport.md); its
section 12 ends the migration with `MeshForbidTailscale` on and the `no-tailscale` doctor check ok on both machines.
This replaces E23's "Tailscale stays in service" for the mesh. Acceptance for the epic: with Tailscale stopped on both
nodes, F25.8 holds.
- **F25.1 Tailscale can be forbidden** — M.ORCH-T4385 — planned. Given `MeshForbidTailscale` on, when the node runs,
  then the Orchestrator never dials, binds or accepts on a Tailscale address or name nor starts tailscale.exe, and one
  command (`orchestrator mesh doctor`, its `no-tailscale` check) proves no mesh traffic rides it.
- **F25.2 Nodes carry the mesh's own identity** — M.ORCH-T4387 — planned. Given SnowCrash and Omni enrolled, when they
  link, then every link is mutual TLS 1.3 between a key and certificate each holds from the mesh's own CA, with nothing
  taken from Tailscale (no whois, no tailnet user).
- **F25.3 Peer calls ride the mesh link** — M.ORCH-T4389 — planned. Given two linked nodes, when one lists, starts or
  drives the other's CLIs, pokes it, pushes repos or shares tickets, chats or UI rows, then the call goes over the
  pair's mesh link and no gateway URL names a Tailscale address.
- **F25.4 Nodes on one network find each other** — M.ORCH-T4392 — built. Given two nodes on one network, when they
  start, then they find each other by signed LAN announcements and link directly, with no rendezvous, DNS name or
  Tailscale.
- **F25.5 Nodes on different networks connect** — M.ORCH-T4394 — planned. Given two nodes behind different routers,
  when they register with MindAttic's own rendezvous, then they punch a direct path or fall back to its relay, which
  sees only ciphertext, and a new machine joins with a code through it.
- **F25.6 Shared database without Tailscale** — M.ORCH-T4396 — planned. Given Tailscale absent, when any node opens
  the mesh's shared SQL databases, then it reaches them without a Tailscale address.
- **F25.7 Deploy over the mesh link** — M.ORCH-T4398 — planned. Given one `orchestrator mesh deploy`, when it runs,
  then this node's build of all four frontends and the hosts reaches the other node over its mesh link, with no SSH
  and no tailnet name.
- **F25.8 One app on two computers, Tailscale off** — M.ORCH-T4402 — planned, worked last. Given Tailscale stopped on
  SnowCrash and Omni, when Electron, Tauri, MAUI and the WPF shell run on both, then they show the same shared state
  at once, drive each other's CLIs and deploy to each other, proven live and then made the default.

## E27. Code-tab CLIs across the mesh — M.ORCH-T3484 — built in part (1900)
Owner goal 2026-12-06: twelve or more interactive Claude CLIs across SnowCrash, Omni and later nodes, worked from any
window, each read like the desktop app's Code tab, with one wall showing which needs you. Every one stays a real `claude`
CLI hosted in CliHost so pacing and `/allocate` are unchanged. First built in the WPF dashboard; SideBar keeps the engine
side and its Electron renderer carries the UI (M.ORCH-T4934 left the WPF-only stories behind). As built:
FEATURES.md "CLIs across the mesh" and MESH_ARCHITECTURE.md section k. Acceptance for the epic: with 12 or more CLIs on
two nodes, every window lists every CLI, a CLI waiting on you on either node finds you, and each paces and allocates on
the machine that runs it.
- **F27.1 Open a CLI on any node** — M.ORCH-T3485 — built, then narrowed. Given a machine, a signed-in login and a repo,
  when a CLI is started, then it runs there and opens as a tab. Since M.ORCH-T4891 a window's New CLI starts on its own
  machine only; another machine's login "+ Add" and `orchestrator mesh start` still start on that machine.
  - S27.1.1 New CLI picks machine, login, repo — M.ORCH-T3486 (WPF: M.ORCH-T3489, M.ORCH-T3490) — built in WPF; SideBar's
    New CLI has no machine pick (M.ORCH-T4891). Given New CLI, when Start is pressed, then the CLI starts on the chosen
    login and repo here, or a refusal says why.
  - S27.1.2 A peer-started CLI opens here — M.ORCH-T3487 (M.ORCH-T3488; SideBar: `cmd.mesh.openPeerTab`, M.ORCH-T4077) —
    built. Given a CLI on another machine, when its row is clicked or it is started from here, then it is a selected,
    attached tab here once that machine lists it.
  - S27.1.3 Review and fixes — M.ORCH-T3491, M.ORCH-T3529 to M.ORCH-T3537 — built. Given a peer start, when its answer
    shows, then it is masked (M.ORCH-T3536) and the dialog reads off the UI thread and announces its state.
  - S27.1.4 Open a CLI on any node works as one — M.ORCH-T3538 — open.
- **F27.2 CLI tabs read like the Code tab** — M.ORCH-T3492 — won't do in WPF; its engine parts are built.
  - S27.2.1 Each tab says what its CLI does — M.ORCH-T3493 — built in part. Given a CLI waiting on you, when any node
    lists it, then `GET /sessions` carries what it asks, masked, from the hook's data only (M.ORCH-T3495, M.ORCH-T3496).
    The tab status strip (M.ORCH-T3497) was won't do; SideBar's tabs show the badge, not the question.
  - S27.2.2 A waiting CLI finds you — M.ORCH-T3494 — built. Given a CLI on any node that starts waiting, when it does,
    then one notice is raised that opens it (M.ORCH-T3499) and Ctrl+J walks every waiting CLI longest wait first
    (M.ORCH-T3500; SideBar: M.ORCH-T4055, M.ORCH-T4106). Focus on waiting (M.ORCH-T3498) was won't do; SideBar's compose box
    takes the focus when its CLI waits (M.ORCH-T3735).
- **F27.3 Wall of every CLI** — M.ORCH-T3502 — won't do in WPF (M.ORCH-T3503 to M.ORCH-T3510); built in SideBar as the
  Team Wall (M.ORCH-T3738, M.ORCH-T4072, M.ORCH-T4073, M.ORCH-T4140). Given CLIs on several nodes, when Dashboard > Team
  Wall opens, then every CLI is a tile, those waiting on you first, only on-screen tiles read text, and a click opens it.
- **F27.4 Remote CLIs pace and allocate like local** — M.ORCH-T3511 — built; review M.ORCH-T3517 open.
  - S27.4.1 Remote-started CLIs pass the same gates — M.ORCH-T3512 (M.ORCH-T3514, M.ORCH-T3534, M.ORCH-T3550) — built.
    Given a CLI started through a peer's gateway, when it runs, then its hooks, pace gate, `/allocate` claims, ticket
    gates and billing are those of a local start on that machine.
  - S27.4.2 Pace holds show everywhere — M.ORCH-T3513 (M.ORCH-T3515) — built in part. Given a CLI held by the pace
    gate, when another node lists it, then `GET /sessions` says `paced` with its reset and an older peer reads busy.
    SideBar's tabs read it as busy; no SideBar view says Held by pace yet.
- **F27.5 Twelve CLIs across nodes work as one** — M.ORCH-T3518 — open. Docs M.ORCH-T3519 (this section); the live check
  M.ORCH-T3520 was won't do; second-pass review M.ORCH-T3521 open.

### Added by MAT-T477 (owner stories and cross-repo links)
- **F M.ORCH-T2522 Job and ticket events travel over Relay** (epic M.ORCH-T2475, MS-109)
  - S M.ORCH-T2523 Events reach every app over Relay: requires Relay's client library (M.RLY-T87); related M.RLY-T88. Given Relay is running, when a ticket closes or a job changes state, then the event appears on the Relay bus and Tickets Desktop shows it without the named pipe.

### Filed after this spec was written (MAT-T478)
Open tickets filed after the last spec pass, listed under their parent until the spec tree is rendered from the plan (M.TIX-T535).
- Under **M.ORCH-T2361** Consumers moved, C: removed
  - M.ORCH-T2253 (task) Orchestrator C: cleanup
- Under **M.ORCH-T2357** Tunables as Vault settings
  - M.ORCH-T2365 (task) Vault tunables: Budget and Scheduling
  - M.ORCH-T2366 (task) Vault tunables: Activity, Status, rest
- Under **M.ORCH-T2377** Main suite stays green
  - M.ORCH-T2369 (task) Fails on main: MindAttic.SideBar.Tests.BranchBuildsTests.Each_work_branch_i
  - M.ORCH-T2371 (task) Fails on main: MindAttic.SideBar.Tests.LinkProbeTests.A_source_that_throws_
  - M.ORCH-T2372 (task) Fails on main: MindAttic.SideBar.Tests.AgentGateTests.A_commented_gemini_fi
  - M.ORCH-T2373 (task) Fails on main: MindAttic.SideBar.Tests.PlanningTests.A_reserved_ticket_star
  - M.ORCH-T2374 (task) Fails on main: MindAttic.SideBar.Tests.LampSettingsTests.EverySettingHasIts
  - M.ORCH-T2379 (task) Fails on main: MindAttic.SideBar.Tests.SchedulerTests.A_task_under_a_non_ep
  - M.ORCH-T2389 (task) Fails on main: MindAttic.SideBar.Tests.SidebarTicketsTests.The_sidebar_has_
  - M.ORCH-T2390 (task) Fails on main: MindAttic.SideBar.Tests.LampSettingsTests.The_manifest_build
  - M.ORCH-T2391 (task) Fails on main: MindAttic.SideBar.Tests.SettingsModalTests.A_single_cog_open

## E28. Claude and Codex as one team — M.ORCH-T5595 — built in part (2000)
Owner goal 2026-12-24: OpenAI Codex is a peer of Claude in the Orchestrator. Each member's Codex sign-in runs beside their
Claude one, either vendor takes a ticket, each checks the other's work, each can ask the other, and work moves to whichever
has room. As built: SERVICES.md section 1c and electron/chathost.md
"Codex chats".
Acceptance for the epic: with both vendors signed in, a ticket runs on either one, the other vendor reviews the commit, and
with every Claude login at its cutoff the next ticket goes to Codex.
- **F28.1 Codex chats are whole** — M.ORCH-T5612 — built.
  - S28.1.1 Codex's own models — M.ORCH-T5613 (M.ORCH-T5614, M.ORCH-T5615) — built. Given a new Codex chat, when its
    model picker opens, then it lists the models Codex itself offers; with no model picked, no placeholder name is saved or
    passed to Codex.
  - S28.1.2 Right counts and its own key — M.ORCH-T5616 (M.ORCH-T5617, M.ORCH-T5618) — built. Given a turn with cached
    input, then the input count excludes the cached tokens; given a Vault OpenAI key, then the chat's Codex process carries
    it.
  - S28.1.3 A Codex CLI stands out — M.ORCH-T5619 (M.ORCH-T5620) — built. Given a Codex chat or terminal, then its sidebar
    row and chat header name its engine.
- **F28.2 Codex on its own meter** — M.ORCH-T5621 — built.
  - S28.2.1 Codex is paced by Codex — M.ORCH-T5622 (M.ORCH-T5623, M.ORCH-T5624) — built. Given Codex under its cap and
    Claude over its cutoff, when a Codex CLI calls a tool, then it isn't held; given Codex at its cap, then it is held until
    that window resets.
  - S28.2.2 Codex's use shows beside Claude's — M.ORCH-T5625 (M.ORCH-T5626) — built. Given Codex has reported limits, then
    SideBar's Pacing pane shows a Codex line with its 5-hour and weekly bars and resets.
- **F28.3 Either vendor takes a ticket** — M.ORCH-T5627 — built.
  - S28.3.1 Codex works a ticket — M.ORCH-T5628 — built. Given `orchestrator dispatch <ID> --provider Codex`, then a Codex
    chat works the ticket with its brief and the claim is Codex's (M.ORCH-T5629, built), and a live Codex session or chat
    counts as working it (M.ORCH-T5630, built).
  - S28.3.2 Work spills to the vendor with room — M.ORCH-T5631 (M.ORCH-T5632) — built. Given the spillover setting on, when
    every Claude login is at its cutoff and Codex has room, then the daemon starts the next ticket on Codex, and on Claude
    again once a login has room; off by default.
- **F28.4 Each vendor checks the other** — M.ORCH-T5633 — built in part.
  - S28.4.1 Cross-vendor review — M.ORCH-T5634 (M.ORCH-T5635, M.ORCH-T5636) — built in part. Given `orchestrator review <ticket or
    commit>`, then the other vendor reads the diff read-only and each finding is noted on the ticket and filed as a proposed
    fix. Built: the review engine (Core `CrossReview`, M.ORCH-T5635). Not built: the `orchestrator review` form that runs it,
    and the review when a ticket closes (M.ORCH-T5636).
- **F28.5 Each can ask the other** — M.ORCH-T5637 — built.
  - S28.5.1 Ask from any CLI — M.ORCH-T5638 (M.ORCH-T5639) — built. Given `orchestrator ask codex|claude <question>`, then
    the other vendor's read-only answer prints on stdout and nothing in the repo changes.
  - S28.5.2 Ask from inside a chat — M.ORCH-T5640 — built. Given a Claude chat, when it calls its `ask_codex` tool, then
    the question runs on Codex read-only and the answer is the tool's result (M.ORCH-T5641, built); a Codex chat is told how
    to ask Claude (M.ORCH-T5642, built).
- **F28.6 Docs and release** — M.ORCH-T5643 (M.ORCH-T5644): this section, the service map and the user docs.
- **F28.7 Codex CLIs in the fleet** — M.ORCH-T5609 — proposed, not approved (MAT-T853): Codex reviews each landed commit and
  a scoreboard per task type picks the model for a task.

## 5. Non-functional requirements
- Windows 11, .NET 10; the Release exe is self-contained. Python hooks run on stdlib only.
- Never past 98% of a 5-hour window or the weekly line of any login; the stop holds with the daemon dead.
- Runs a week unattended without crash, RAM blowup or lost landing (MS-23); low-RAM cutoffs at 4/2/1 GB and a disk
  floor are hard holds.
- Every tunable number is a Vault setting (ORCH-LAW-5). No secret in logs, streams or docs; tokens sealed with DPAPI.
- Data: SQL Server on localhost (`MindAttic.Orchestrator`), SQLite fallback and hook-shared state in
  `data/orchestrator.db`.

## 6. Interfaces and dependencies
**Platform repos used, by concern:** credentials and tunables: MindAttic.Vault; the plan: MindAttic.Tickets; sessions: MindAttic.Launcher; scheduled jobs: MindAttic.Scheduler; app-to-app messages: MindAttic.Relay (hub-and-spoke, Relay MS-115); notifications: MindAttic.Psst; logging: MindAttic.Log; UI controls: MindAttic.Components; agent standard and hooks: MindAttic.Agency; shipping: the run menu (MindAttic.Agency deploy-lib).

- **Uses:** MindAttic.Tickets (ticket store and CLI), MindAttic.Launcher (tabs and control pipe), MindAttic.Vault
  (settings and keys), MindAttic.Scheduler (`Orchestrator.Daemon` job), MindAttic.Psst (alerts), MindAttic.Log,
  MindAttic.Components (WPF controls), MindAttic.Media.Viewer and Capture (previews, timelapse), MindAttic.Agency
  (`deploy-lib.ps1`, the standard and its hooks), Claude Code's own files (`claude-usage.json`, transcripts).
- **Contracts of the standardized mesh (E23, M.ORCH-T3308; `docs/contracts/`, versioned, additive changes only):**
  - **Node identity** (`NODE_IDENTITY.md`, `node-identity.schema.json`, `MeshNodeIdentity` in Core/Mesh, M.ORCH-T3314):
    one record per mesh node, owned by the Orchestrator and shared with MindAttic.Mesh; consumed by the MindAttic.Mesh
    coordinator registry, the mesh agent local API and the Orchestrator membership. Never a private key.
  - **Repo pushed** (`REPO_PUSHED.md`, `repo-pushed.schema.json`, `RepoPushedEvent` in Core/Mesh, M.ORCH-T3315): the
    at-least-once, idempotent-by-event-id push event and the per-checkout stale marker; produced by push detection and
    the GitHub webhook receiver, consumed by fan-out, peer pull and the MindAttic.Agency pre-turn-pull hook.
  - **CLI launch** (`CLI_LAUNCH.md`, `CliLaunchSpec` in Core/Sessions, M.ORCH-T3316): everything needed to start a
    vanilla CLI for a login in a repo; consumed by claude.exe launch, other providers, clone-on-open and
    start-on-a-peer (`POST /sessions`, M.ORCH-T2868).
  - **Overlay seam** (`OVERLAY.md`, `IMeshOverlay` in the Term project, M.ORCH-T3317): Kind, SelfAddresses, Peers,
    ResolveAsync, IsOverlayAddress, Health; implemented by Tailscale now and MindAttic.Mesh next, whose address range
    and DNS suffix never overlap Tailscale's (100.64.0.0/10, MagicDNS).
- **Used by:** every CLI through the pace and context hooks and `orchestrator next --claim`; Tickets Desktop through
  the app bus (`docs/app-bus.md`).

## 7. Release sequence
1. **MS-23 — MindAttic.Orchestrator 1.0: a week unattended** (active; `RELEASE.md`): E13-E16.
2. **MS-109 — MindAttic.Orchestrator 2.0: jobs that finish themselves** (planned): E17-E19.
3. **MS-110 — MindAttic.Orchestrator 3.0: the right agent on the right model, across repos** (planned): E20-E21.
   The finished product.

Also outside it: **E23, the standardized Orchestrator mesh** (M.ORCH-T3308, priority 1800, planned): ends at ready for
cut-over and a runbook; the owner switches the mesh from Tailscale by hand.

Also outside it: **E24, the Electron desktop UI** (M.ORCH-T3575, priority 1700, planned): ends with Electron as
the default UI after a recorded parity check; WPF is then archived and removed from the build (M.ORCH-T3829).

Also outside it: **E25, the mesh without Tailscale** (M.ORCH-T4343, priority 1900, planned): ends with
`MeshForbidTailscale` on and the `no-tailscale` doctor check ok on SnowCrash and Omni, all four frontends acting as one
app over the mesh's own transport.

Also outside it: **E26, the WPF shell** (M.ORCH-T4333, priority 1600, planned): ends with the shell, the fourth frontend,
showing the shared renderer and checked live as one with Electron, Tauri and MAUI.

Also outside it: **E28, Claude and Codex as one team** (M.ORCH-T5595, priority 2000, built in part): ends with both vendors
taking, checking and asking about each other's work, and spillover to Codex when Claude has no room.

Outside that sequence and ahead of it in the queue: **E22, the mesh as one synchronized app** (M.ORCH-T2912, priority
1100, planned), the owner's top priority since 2026-12-04.

## 8. Change log
| Date | Change to scope | Ticket |
|---|---|---|
| 2026-11-30 | Specification written from overview, BIBLE, FEATURES, ORCHESTRATION, AGENTIC_ROADMAP, the code and ticket history; roadmap phases 2, 3, 5, 6, 7, 10 and 11 became MS-109 and MS-110; phase 8 and hub phases 3-5 moved to Never | MAT-T365 |
| 2026-11-30 | Reconciled with MindAttic.Relay: hub-and-spoke stays in the product, built by Relay's MS-115; only cloud worker fleets stay on the Never list | MAT-T360 |
| 2026-11-30 | MAT-T462 single-source pass: 4 renamed; bucket E16 "Loose ends" (M.ORCH-T2353) dissolved into E14 and E15; 2 requires added (MS-109 waits on week-run evidence T2359, MS-110 on polish 2.0 T2501); 0 platform re-points | MAT-T464 |
| 2026-11-30 | MAT-T477 owner story for Relay adoption | MAT-T477 |
| 2026-11-30 | MAT-T478 spec drift repaired: 12 open tickets filed after the spec listed in section 4 | MAT-T478 |
| 2026-11-30 | The Roadmap belongs to Tickets (the plan's owner): RoadmapPage, RoadmapViewModel, RoadmapTree, RoadmapSource and the six Roadmap settings removed; the Roadmap entry opens Tickets Desktop's roadmap | M.ORCH-T2525 |
| 2026-12-04 | The product's core named: a team's CLIs on N PCs as one synchronized app (only the CLI selection per machine, presence, every deploy on every node); epic E22 M.ORCH-T2912 added with its eight features and acceptance | M.ORCH-T3003 |
| 2026-12-06 | Standardized mesh epic E23 (M.ORCH-T3308) added with its eleven features and acceptance; section 6 lists the four contracts (node identity, repo pushed, CLI launch, overlay seam) | M.ORCH-T3313 |
| 2026-12-07 | Electron desktop UI epic E24 (M.ORCH-T3575) added with its fifteen features and every story with acceptance, all unbuilt; design in docs/electron | M.ORCH-T3642 |
| 2026-12-09 | Mesh without Tailscale epic E25 (M.ORCH-T4343) added with its eight features and acceptance; mesh-transport.md section 12 now ends with Tailscale forbidden, not kept as a fallback | M.ORCH-T4447 |
| 2026-12-10 | WPF shell epic E26 (M.ORCH-T4333; E25 was taken by the mesh without Tailscale) added with its nine features and stories, done ones marked; the window is the shared renderer since M.ORCH-T4578 | M.ORCH-T4365 |
| 2026-12-23 | F24.16 Portfolio progress in SideBar added to E24 at the owner's request | M.ORCH-T5591 |
| 2026-12-25 | Claude and Codex as one team: epic E28 (M.ORCH-T5595) added with its features, stories and acceptance | M.ORCH-T5644 |
