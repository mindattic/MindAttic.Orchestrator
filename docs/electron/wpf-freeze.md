# WPF freeze: open MindAttic.Orchestrator tickets by class

On 2026-12-07 the owner suspended all development of the WPF Orchestrator; it is being rebuilt on Electron under epic
M.ORCH-T3575 (direction recorded on M.ORCH-T3807). This file lists every open `M.ORCH-T*` ticket outside that epic,
sorted into three classes, so the queue stops handing out WPF work. Snapshot of the ticket database taken 2026-12-07
(evening); the 176 open tickets under M.ORCH-T3575 are left out.

## Counts

| Class | Tickets | What was done |
| --- | --- | --- |
| wpf-only | 32 | all labelled `wpf-frozen` and put back to proposed (M.ORCH-T3466, first left alone because a session was working it, has since been labelled too) |
| shared | 245 | Nothing; Electron uses this work too (12 further open tickets filed since the snapshot are Electron, cross-platform or docs work; they are not in the table below and need no action) |
| unclear | 16 | Nothing; the owner decides (M.ORCH-T3516 has since been labelled `wpf-frozen` by someone else) |
| **Total** | **293** | |

## How each class was decided

- **wpf-only**: the work of the ticket itself is the WPF UI: code under `src/MindAttic.Orchestrator.Wpf` (XAML, views, view
  models, windows, the wall, the compose box), a read-only review of such code, or a live check of how the WPF
  dashboard looks or behaves. A feature or story is in this class only when its whole scope is WPF UI.
- **shared**: Core, Cli, Gateway, TermHost, the daemon, the mesh, pacing, allocation, hooks, scripts, databases, docs
  and tests failing on main. A feature, story or epic that mixes shared and WPF work stays here; only its WPF leaves
  were frozen (see the last section).
- **unclear**: a ticket that names a dashboard deliverable without saying whether it is WPF code, or one leaf that
  mixes WPF and shared work in similar amounts, or a proof that can only be run on the WPF dashboard.

## Undo

Both changes are reversible, per ticket: `tickets ticket label remove <ID> wpf-frozen` and
`tickets ticket approve <ID>`. `tickets ticket list --repo MindAttic.Orchestrator --label wpf-frozen` lists the frozen
tickets. No ticket was closed, reopened, reworded or relinked.

## wpf-only (32)

Not frozen, because a session had it recorded as being worked at the time: M.ORCH-T3466. It is still approved and carries no label.

| ID | Type | Summary |
| --- | --- | --- |
| M.ORCH-T768 | feature | Follow-up to M.ORCH-T763: remove the Repos-tile view model the dashboard no longer shows (MainViewM… |
| M.ORCH-T2358 | feature | The dashboard keeps no view model for views it no longer shows |
| M.ORCH-T2741 | feature | Dashboard mesh sidebar shows each node's version and commit, behind nodes in orange |
| M.ORCH-T2742 | feature | Notifications bell gets an orange notice per mesh node behind on a core app |
| M.ORCH-T2760 | feature | Settings > Deploy Latest: greyed with the gate's reason, else confirms the green commits and starts… |
| M.ORCH-T2761 | feature | Deploy Latest progress window, one row per node, survives the dashboard restart; failures under the… |
| M.ORCH-T2786 | docs | Field audit on SnowCrash and Omni: with both on the same vN (orchestrator mesh handshake), run mesh… |
| M.ORCH-T2791 | feature | WPF: a mirrored pane shows the listed agent state as a local pane shows its own (busy indicator, st… |
| M.ORCH-T2796 | feature | WPF: Rename and Change Color on a mirrored tab write through the host's gateway; the mirror applies… |
| M.ORCH-T2799 | feature | WPF: a mirrored tab's menu offers Stop, Restart and Move to, routed through the host's gateway, wit… |
| M.ORCH-T2864 | feature | Lost host tab (MESH_ARCHITECTURE.md i): a mirrored tab whose host is lost stays open at its last fr… |
| M.ORCH-T2948 | feature | The Queue and Audit views' filters, sort and picked repo are shared through the UI-state store |
| M.ORCH-T2966 | chore | Once shared UI state is pushed, the dashboard's timed mesh reads (MeshDashboardReadSeconds, Dashboa… |
| M.ORCH-T3309 | feature | The dashboard hosts many CLIs without its single WPF UI thread becoming the bottleneck: each CLI ge… |
| M.ORCH-T3410 | feature | CLI hosting at scale works as one: on SnowCrash and Omni with a dozen CLIs across a Team and a Max/… |
| M.ORCH-T3454 | feature | Each CLI's dashboard tab shows its live terminal text while CliWindows puts the CLI in its own wind… |
| M.ORCH-T3466 | feature | Membrane: TerminalPaneViewModel (src/MindAttic.Orchestrator.Wpf/ViewModels/TerminalsViewModel.cs: U… |
| M.ORCH-T3492 | feature | Each hosted CLI's ScreenTerminal tab, local or mirrored, reads like the desktop app's Code tab: it… |
| M.ORCH-T3493 | feature | Every CLI tab, on any node, shows its CLI's state (working, waiting on you, idle), how long, its ti… |
| M.ORCH-T3494 | feature | A CLI on any node that starts waiting on you pulls the user to it: focus, a tab flag, a notice on e… |
| M.ORCH-T3497 | feature | Each CLI tab, local and mirrored, gets a one-line status strip between the tab strip and its Screen… |
| M.ORCH-T3498 | feature | When the selected tab's CLI turns waiting-on-you (local hook state, or a mirrored tab's listed Aski… |
| M.ORCH-T3502 | feature | One wall shows every open CLI across machines as live tiles with each one's state, ticket, question… |
| M.ORCH-T3503 | feature | The wall draws every CLI with the headless ScreenTerminal instead of HWND renderers, scrolls virtua… |
| M.ORCH-T3504 | feature | Each wall tile says its machine, state, ticket, question and login pace, waiting CLIs first, and op… |
| M.ORCH-T3505 | feature | TeamWallTile (src/MindAttic.Orchestrator.Wpf/TeamWallTile.cs) renders its CLI with the headless Scr… |
| M.ORCH-T3506 | feature | TeamWallWindow (src/MindAttic.Orchestrator.Wpf/TeamWallWindow.cs) drops paging, which existed only… |
| M.ORCH-T3507 | feature | The wall opens inside the dashboard as a view beside the CLI tabs (src/MindAttic.Orchestrator.Wpf/M… |
| M.ORCH-T3508 | feature | Each tile's header (src/MindAttic.Orchestrator.Wpf/TeamWallTile.cs) shows the machine, the state as… |
| M.ORCH-T3509 | feature | Clicking a tile, or Enter on a focused one, selects that CLI's dashboard tab, opening it first thro… |
| M.ORCH-T3510 | chore | Read-only best-practices review of the 'Wall of every CLI' feature's changes (git log --grep for it… |
| M.ORCH-T3520 | chore | Live check, no code, after M.ORCH-T3466 (the one-machine dozen check): open 12 or more CLIs split a… |

## shared (245)

| ID | Type | Summary |
| --- | --- | --- |
| M.ORCH-T2350 | feature | Allocation runs correctly for days with no one watching: shared-checkout landings are safe and the… |
| M.ORCH-T2351 | feature | The Orchestrator runs a week unattended: every tunable is a Vault setting, the dashboard does no de… |
| M.ORCH-T2352 | feature | The Orchestrator runs local-first from R:\MindAttic\Apps with nothing pointing at C: copies or the… |
| M.ORCH-T2357 | feature | Every tunable timing or threshold number in Core is an OrchestratorVaultSettings value, live-dialab… |
| M.ORCH-T2359 | feature | One command shows a weeks daemon restarts, crashes, peak RAM and commit charge, the evidence for th… |
| M.ORCH-T2360 | feature | The R: deploy layout is decided and run.ps1 builds and publishes on the shared deploy-lib with the… |
| M.ORCH-T2361 | feature | PATH, hooks and scheduled tasks point at R:, and the old C:\Apps\MindAttic.Orchestrator deploy is d… |
| M.ORCH-T2377 | fix | The main-line test suite stays green: every test failing on main after the 2026-11-27 run passes ag… |
| M.ORCH-T2419 | chore | COORDINATE: point MindAttic.Orchestrator's references to GridGame.Unity (and GridGame.Studio, Asset… |
| M.ORCH-T2421 | feature | No Azure paths remain: nothing probes, backs up to, wakes or offers Azure (decommissioned 2026-11-2… |
| M.ORCH-T2475 | feature | Roadmap phase 2: a goal becomes a job, run as a pipeline of role stages that hand off typed documen… |
| M.ORCH-T2476 | feature | orchestrator jobs start <pipeline> <goal> files the job's epic and its unit tickets through the Tic… |
| M.ORCH-T2477 | feature | As the owner, I want orchestrator jobs start/list/show/cancel with --dry-run printing the fan-out a… |
| M.ORCH-T2478 | feature | As the owner, I want feature, bugfix, research and launch pipelines as versioned files, so that com… |
| M.ORCH-T2479 | feature | Stages hand off spec, plan, contract, review and checkpoint documents that are checked against a sc… |
| M.ORCH-T2480 | feature | As an agent, I want a stage to refuse an input document that fails its schema, so that no stage sta… |
| M.ORCH-T2481 | feature | As an agent, I want every brief to carry job goal, stage and unit plus the repo's standing rules, s… |
| M.ORCH-T2482 | feature | Every unit transition is an appended event, and a handed-back unit climbs a ladder instead of retry… |
| M.ORCH-T2483 | feature | As the owner, I want each unit state change appended as an event with who, when and why, so that wh… |
| M.ORCH-T2484 | feature | As the owner, I want a handed-back unit retried by the same expert once, then a stronger model, the… |
| M.ORCH-T2485 | feature | Roadmap phases 3 and 5: units are matched to agents and logins by room, and any job pauses, resumes… |
| M.ORCH-T2486 | feature | Every login's room is one pool the scheduler plans against through one admission check |
| M.ORCH-T2487 | feature | As the owner, I want pace, RAM, disk and role fit decided by one Admission result read by the CLI,… |
| M.ORCH-T2488 | feature | As a member, I want to say how much of my login the pool may use and have the orchestrator open and… |
| M.ORCH-T2489 | feature | Units run in waves, close only with proof, and pass a two-stage review |
| M.ORCH-T2490 | feature | As the owner, I want units with no unmet prerequisite run together and disjoint files preferred, so… |
| M.ORCH-T2491 | feature | As the owner, I want a unit to close only with its commit on origin/main, its build result and its… |
| M.ORCH-T2492 | feature | As the owner, I want a reviewer stage (does it meet the spec, then is it good) and a red main bisec… |
| M.ORCH-T2493 | feature | Drain or checkpoint any job, unit, agent or role and resume it into its own session |
| M.ORCH-T2495 | feature | As the owner, I want a daemon restart to list running units as adopted, finished or lost, and a uni… |
| M.ORCH-T2496 | feature | Roadmap phase 6: spend per job and role is visible and capped, and jobs are a dashboard view; then… |
| M.ORCH-T2497 | feature | Per-job and per-role spend with an optional job budget that pauses only that job |
| M.ORCH-T2498 | feature | As the owner, I want a token budget per job that pauses only that job when reached, so that a runaw… |
| M.ORCH-T2501 | feature | Fit and finish, docs current, and the owner's sign-off on Orchestrator 2.0 |
| M.ORCH-T2502 | feature | As the owner, I want docs/overview.md, FEATURES.md and ORCHESTRATION.md current, a Release redeploy… |
| M.ORCH-T2503 | feature | Roadmap phases 7 and 10: each unit goes to the expert and model with the best record for it |
| M.ORCH-T2504 | feature | A capability table as data picks the model per role and tier, learning from this workspace's record |
| M.ORCH-T2505 | feature | As the owner, I want the allowed and preferred models per kind of work kept as a setting with price… |
| M.ORCH-T2506 | feature | As the owner, I want the reviewer on a different vendor from the author when one is signed in, so t… |
| M.ORCH-T2507 | feature | IAgentRuntime adapters drive Codex and Kimi under each person's own sign-in, paced like Claude |
| M.ORCH-T2508 | feature | As the owner, I want Codex and Kimi adapters with a readiness check and the plan terms they were ch… |
| M.ORCH-T2509 | feature | An expert is a role plus a specialty, routed by declared match and track record |
| M.ORCH-T2510 | feature | As the owner, I want each unit routed by repo, component and first-pass record, with model and effo… |
| M.ORCH-T2511 | feature | As an agent, I want my brief to carry the repo's docs and recorded lessons for the component, so th… |
| M.ORCH-T2512 | feature | Every new ticket gets a component, estimate, complexity score and prerequisites before routing |
| M.ORCH-T2513 | feature | As the owner, I want each new ticket triaged into one unit or a job by its complexity score, so tha… |
| M.ORCH-T2514 | feature | Roadmap phase 11: one job spans several repos, contract first, library before consumers; then the p… |
| M.ORCH-T2515 | feature | A scanned repo graph orders units, and a boundary change starts with a contract unit |
| M.ORCH-T2516 | feature | As the owner, I want which repo consumes which scanned from project and package references, so that… |
| M.ORCH-T2517 | feature | As the owner, I want a cross-repo change to start with a contract unit the provider lands and publi… |
| M.ORCH-T2518 | feature | Dependent repos build against new packages after a cross-repo landing |
| M.ORCH-T2519 | feature | As the owner, I want each dependent repo built against the new packages with a fix filed where it b… |
| M.ORCH-T2520 | feature | Fit and finish, docs current, the owner's sign-off: the finished Orchestrator |
| M.ORCH-T2521 | feature | As the owner, I want a cross-repo job run end to end on mixed models, docs current and a Release re… |
| M.ORCH-T2522 | feature | The Orchestrator publishes and receives job and ticket events on the shared Relay bus instead of it… |
| M.ORCH-T2523 | feature | As the owner, I want the Orchestrator's job and ticket events on Relay, so that every app sees them… |
| M.ORCH-T2527 | feature | Wave dispatch: from the waterfall, start one CLI per independent group of prerequisite-free leaves… |
| M.ORCH-T2532 | feature | Change intake steps 1 and 4: pause new claims at a safe point and resume scoped agents from their h… |
| M.ORCH-T2533 | chore | Where a non-epic ticket filed without a parent is seated and flagged, so none enters the plan unsea… |
| M.ORCH-T2534 | chore | Where a non-epic ticket filed without a parent is seated and flagged, so none enters the plan unsea… |
| M.ORCH-T2538 | feature | Run MindAttic.Orchestrator.Daemon on Linux (Ubuntu) hosts, avoiding Windows Server licensing where… |
| M.ORCH-T2540 | feature | N standalone Orchestrators on one tailnet form a symmetric mesh: any machine starts a CLI on any lo… |
| M.ORCH-T2541 | docs | The mesh's design (authority, trust, interact, pacing, placement, failure, migration, verification)… |
| M.ORCH-T2542 | docs | The owner reads one design document that settles every open question of the mesh and approves the b… |
| M.ORCH-T2547 | feature | Every machine reads and writes one ticket queue through the mesh's authority; a ticket is claimed e… |
| M.ORCH-T2552 | feature | The Orchestrator assigns each ticket to the best machine and login by machine and login headroom, a… |
| M.ORCH-T2553 | feature | The owner approves tickets and the mesh decides where each runs, with logins and limits abstracted… |
| M.ORCH-T2554 | feature | The rig and the laptop pass an owner-run acceptance check as one mesh |
| M.ORCH-T2573 | feature | Each peer publishes free RAM, CPU and running CLIs (the existing machine probes, MemoryReclaim/memo… |
| M.ORCH-T2574 | feature | A pure scorer ranks (machine x login) candidates for a ticket from machine and login headroom as th… |
| M.ORCH-T2575 | feature | The authority hands a claimed ticket to the chosen peer, which starts the CLI on the chosen login a… |
| M.ORCH-T2576 | feature | The dispatch loop keeps placing approved tickets until every login reaches its threshold, never ove… |
| M.ORCH-T2579 | chore | Host the mesh's shared ticket/claims/org databases on the existing Gadfly server mindattic-01 (Hetz… |
| M.ORCH-T2583 | feature | Hundreds to thousands of NUnit tests that emulate a mesh of N Windows machines in one process: each… |
| M.ORCH-T2597 | fix | setup-node.ps1: skip the administrator part (and its UAC prompt) when everything it does is already… |
| M.ORCH-T2619 | feature | Owner 2026-12-02: the workspace root (e.g. D:\Projects\MindAttic\ here, C:\Projects\MindAttic\ on t… |
| M.ORCH-T2630 | feature | Gaps the verified literature review (DNHA-T52) found in the mesh design. Source: R:\Temp\claude\c41… |
| M.ORCH-T2637 | feature | Client request IDs make ambiguous-timeout claim retries idempotent; random tie-break when peers sco… |
| M.ORCH-T2639 | feature | Owner 2026-12-03: once Nested Hierarchy Abstraction (DNHA-T54) and Mesh Network Orchestration (DNHA… |
| M.ORCH-T2642 | feature | Mark a transaction across MindAttic.Tickets and MindAttic.Mesh when the Orchestrator closes, and ma… |
| M.ORCH-T2653 | feature | Random tie-break when mesh peers score the same work (Omega herd): Allocate.Next ordering among equ… |
| M.ORCH-T2654 | feature | Jitter the first lease renew and publish after a shared-database outage (metastable recovery surge)… |
| M.ORCH-T2708 | feature | Mesh-wide collaboration: CLIs on every mesh node talk to each other, nodes reach each other over Ta… |
| M.ORCH-T2712 | chore | Wave 1 full test run for MindAttic.Orchestrator (owner granted tests for the overnight goal; the da… |
| M.ORCH-T2724 | feature | Mesh node on a C:-only machine (omni): apps, temp and cache folders all configurable, no D:/R: requ… |
| M.ORCH-T2725 | feature | New mesh node pulls the owner's settings, keys and state from SnowCrash automatically once it has j… |
| M.ORCH-T2726 | feature | MindAttic.Orchestrator.Scout: one Taildropped file + one UAC prompt and a running node installs, co… |
| M.ORCH-T2728 | chore | Mesh tools, release.ps1, run.ps1 and the Inno installer default to the configured or C:\MindAttic f… |
| M.ORCH-T2730 | chore | Once the core apps read the configured folders, setup stops mapping D:/R: (opt-in -MapLegacyDrives… |
| M.ORCH-T2735 | feature | Deploying the Orchestrator (or another core app) on one node updates every mesh node to the same bu… |
| M.ORCH-T2740 | feature | Daemon updates this node's behind core apps to the mesh target commit when it starts or ticks, once… |
| M.ORCH-T2743 | feature | mesh doctor versions check (warn behind, fail behind too long) and MESH_OPERATIONS synchronized-dep… |
| M.ORCH-T2745 | feature | Self-healing mesh: any live node can invite, install, update and repair any other (SnowCrash includ… |
| M.ORCH-T2746 | docs | Dissertation.LeaseFencedAgentMesh: self-installing, self-healing mesh chapter with full examination… |
| M.ORCH-T2748 | docs | One standard, tested 'add a mesh node' procedure in docs/MESH_OPERATIONS.md, built from the omni fi… |
| M.ORCH-T2751 | feature | Settings > Deploy Latest: latest green commit to every mesh node at once, restart, handshake; Setti… |
| M.ORCH-T2757 | feature | run.ps1 keeps the previous N Orchestrator app and CLI builds on disk as a silent safety net; releas… |
| M.ORCH-T2758 | feature | release deploy-latest step 4: canary on this PC (deploy, restart, handshake, doctor, smoke), stops… |
| M.ORCH-T2759 | feature | release deploy-latest step 5: after the canary, mesh deploy and handshake each other node, stop at… |
| M.ORCH-T2763 | feature | orchestrator release previous [--json]: list the builds run.ps1 keeps under <install>\Previous (fol… |
| M.ORCH-T2772 | feature | /test results are published mesh-wide per exact commit; /deploy on any node refuses unless that com… |
| M.ORCH-T2775 | feature | Same Orchestrator on two PCs, indistinguishable: state syncs within seconds, any CLI on either node… |
| M.ORCH-T2776 | feature | Live mirror: SnowCrash and Omni run the same Orchestrator session, indistinguishable and interchang… |
| M.ORCH-T2781 | feature | A command proves on the deployed SnowCrash and Omni builds that a CLI session typed into on either… |
| M.ORCH-T2782 | feature | orchestrator mesh mirror-check <node> [--both] [--json]: starts a probe session on the node, types… |
| M.ORCH-T2785 | feature | orchestrator mesh mirror-check <node> [--both] [--json]: runs MirrorCheck against <node>'s gateway… |
| M.ORCH-T2787 | feature | A CLI hosted on the other node looks and acts in this dashboard exactly as on its host: same agent… |
| M.ORCH-T2788 | feature | A mirrored tab shows the same agent state its host shows (busy/idle, model, ticket being worked, co… |
| M.ORCH-T2789 | feature | Gateway GET /sessions carries each hosted session's agent state (agent id, CLI pid, model, busy/idl… |
| M.ORCH-T2794 | feature | Renaming or recolouring a CLI's tab on either node shows on the other within seconds: the name and… |
| M.ORCH-T2797 | feature | Stop, Restart and Move to on a mirrored tab run on the node that hosts the CLI and report back the… |
| M.ORCH-T2803 | feature | Typing into a shared CLI from either node never loses a keystroke and always shows who is typing, i… |
| M.ORCH-T2810 | feature | Decide how a CLI session keeps going, or is shown, when the node hosting it sleeps, reboots or lose… |
| M.ORCH-T2822 | feature | Recompute every minute: project usage at reset from the recent burn; when over the 95% target, hold… |
| M.ORCH-T2823 | feature | Allocation runs correctly unattended works as one: wire its features together and prove the epic's… |
| M.ORCH-T2830 | feature | R: layout and run menu works as one: wire its stories together and prove the feature's acceptance e… |
| M.ORCH-T2833 | feature | GET /sessions lists agent state: GatewaySession (GatewayApp.cs) gains agent/cliPid/model/ticket/con… |
| M.ORCH-T2837 | feature | Consumers moved, C: removed works as one: wire its stories together and prove the feature's accepta… |
| M.ORCH-T2844 | feature | No Azure paths remain works as one: wire its stories together and prove the feature's acceptance en… |
| M.ORCH-T2845 | feature | Week-run evidence works as one: wire its stories together and prove the feature's acceptance end to… |
| M.ORCH-T2852 | fix | Kernel token leak on every mesh node: paged-pool 'Toke'/'SeAt' objects grow with almost no handles… |
| M.ORCH-T2853 | fix | Diagnose on this node (tools\ new script tools\token-leak-probe.ps1, no src changes): sample paged-… |
| M.ORCH-T2855 | fix | If task 1 shows a non-Orchestrator source (sshd, Tailscale, scheduled-task wakeups, WMI provider ho… |
| M.ORCH-T2859 | feature | Tests for GET /sessions agent state (M.ORCH-T2833): in GatewayTests, give TestGateway.StartAsync a… |
| M.ORCH-T2861 | feature | Session host lease (MESH_ARCHITECTURE.md i): mesh_session_hosts (session_id key, machine, agent_id,… |
| M.ORCH-T2862 | feature | Session shadow (MESH_ARCHITECTURE.md i): gateway GET /sessions/{id}/shadow?offset=N (peer token onl… |
| M.ORCH-T2863 | feature | Shadow the session's uncommitted work (MESH_ARCHITECTURE.md i): the shadow response also carries a… |
| M.ORCH-T2865 | feature | Resume here (MESH_ARCHITECTURE.md i): orchestrator session resume <session> [--login] (and the tab… |
| M.ORCH-T2866 | feature | Claim hand-over (MESH_ARCHITECTURE.md i): MeshClaims.HandOver(ticket, fromMachine, fromGeneration,… |
| M.ORCH-T2867 | feature | The old host returns (MESH_ARCHITECTURE.md i): when a machine's session host renew affects 0 rows,… |
| M.ORCH-T2869 | feature | Auto-resume (MESH_ARCHITECTURE.md i): Vault setting SessionAutoResume (off by default); when on, a… |
| M.ORCH-T2871 | feature | Acceptance and tests for session continuity (MESH_ARCHITECTURE.md i): add steps to MESH_ACCEPTANCE.… |
| M.ORCH-T2879 | fix | Run tools\token-leak-probe.ps1 -Elevate on SnowCrash (needs someone at the console to approve UAC;… |
| M.ORCH-T2912 | feature | Every dashboard on every mesh node shows the same UI state at all times, pushed live over RPC betwe… |
| M.ORCH-T2923 | feature | Every shared dashboard value lives in one replicated store that every node reads and writes, and ev… |
| M.ORCH-T2935 | feature | Every piece of dashboard UI state other than the selected or open CLI (expand/collapse, locks, tab… |
| M.ORCH-T2946 | feature | Login order inside each group, repo-family groups' collapse, and the Queue and Audit views' filters… |
| M.ORCH-T2955 | feature | Each dashboard shows which CLI every other mesh node has selected or open, in that node's own colou… |
| M.ORCH-T2964 | feature | Every deploy lands the same build on every mesh node, records the commit each node really runs, and… |
| M.ORCH-T2965 | chore | The code and its CPU, RAM and refresh cost are streamlined around the product's core, a group of CL… |
| M.ORCH-T2968 | feature | Shared UI state engine works as one: store, push, catch-up, conflict rule, local registry and the u… |
| M.ORCH-T2984 | feature | Every deploy reaches every node works as one: one mesh deploy leaves every node on the same vN with… |
| M.ORCH-T2986 | feature | Lean core for CLIs on N PCs works as one: the review's items landed and the measured savings record… |
| M.ORCH-T2988 | feature | Mesh-wide UI sync is proven by automated two-node tests (convergence, ordering, catch-up, conflicts… |
| M.ORCH-T2989 | feature | NUnit tests drive two or more emulated nodes through the shared UI-state store and push path and ch… |
| M.ORCH-T2990 | feature | Test fixture: N emulated nodes make random shared UI writes; after the pushes settle, every node's… |
| M.ORCH-T2991 | feature | Test fixture: a run of writes from one node to related keys applies in the same order on every node… |
| M.ORCH-T2992 | feature | Test fixture: a node offline during writes (and one restarted mid-push) holds every missed change w… |
| M.ORCH-T2993 | feature | Test fixture: concurrent writes to one key from two nodes converge to the same value everywhere by… |
| M.ORCH-T2995 | feature | Test fixture: through two in-process gateways and the real push path, a write on one node is applie… |
| M.ORCH-T2996 | feature | A scripted soak drives shared UI changes across SnowCrash and Omni round after round and checks the… |
| M.ORCH-T2999 | feature | Run tools/mesh-sync-soak.ps1 for 50 rounds on SnowCrash and Omni (both on the same vN by mesh hands… |
| M.ORCH-T3000 | feature | Run the soak again for 50 rounds after run 1's fixes land; green twice in a row (this run and the o… |
| M.ORCH-T3001 | feature | Sync proven bulletproof works as one: every sync test passes in the owner's run and two soak runs i… |
| M.ORCH-T3002 | docs | Every document, the dissertation, code comments and the GitHub Pages brochure describe the Orchestr… |
| M.ORCH-T3004 | docs | docs/MESH.md, MESH_OPERATIONS.md and MESH_ACCEPTANCE.md describe shared UI state, presence, how to… |
| M.ORCH-T3005 | docs | docs/TAILSCALE.md and docs/REMOTE_HOST.md describe what the sync channel sends across the tailnet,… |
| M.ORCH-T3006 | docs | README.md, docs/overview.md, FEATURES.md, DATA_STORES.md and app-bus.md describe one app on N compu… |
| M.ORCH-T3007 | docs | Code comments in Core/Mesh, the Gateway and the WPF view models describe the shared store and push;… |
| M.ORCH-T3008 | docs | The GitHub Pages brochure (.github/brochure.json, published by .github/workflows/docs.yml) presents… |
| M.ORCH-T3009 | docs | Dissertation.LeaseFencedAgentMesh chapters 3 (system model) and 4 (coordination) describe replicate… |
| M.ORCH-T3010 | docs | Dissertation.LeaseFencedAgentMesh chapter 8 (evaluation) and the verification-ledger appendix repor… |
| M.ORCH-T3011 | feature | Docs match the synchronized mesh works as one: every document, comment, the dissertation and the br… |
| M.ORCH-T3016 | fix | No mesh node leaks kernel paged pool (Toke/SeAt token objects) fast enough to threaten a week unatt… |
| M.ORCH-T3103 | chore | Silo each project's databases on its own Hetzner Cloud volume: /mnt/orchestrator (MindAttic.Mesh, M… |
| M.ORCH-T3107 | feature | Either keyboard, no lost keys works as one: wire its stories together and prove the feature's accep… |
| M.ORCH-T3120 | feature | Prompts sent to a CLI (typed in the dashboard on any node, send-keys, dispatch) are queued per CLI… |
| M.ORCH-T3121 | feature | The mesh hands out dozens of tickets at once without running a node out of RAM or commit charge and… |
| M.ORCH-T3133 | feature | Pace steering settings: add PaceSteerTargetPercent (default 95, the steering target; PaceTargetPerc… |
| M.ORCH-T3135 | feature | Projection and hold maths in Budget/Pacer.cs: project each login's 5-hour use at reset from the rec… |
| M.ORCH-T3137 | feature | Hook text for pace steering: Pace.SubagentNote/AgentNote in Budget/Pacer.cs and the PreToolUse/User… |
| M.ORCH-T3154 | feature | MindAttic.Orchestrator, tests only (NextHere, NodeAdmission, claim release with fake readings for t… |
| M.ORCH-T3203 | feature | Move every database still on SnowCrash to mindattic-01 on its own Hetzner volume: /mnt/idiotproof (… |
| M.ORCH-T3204 | feature | Database connectivity test in every repo that has a database: each app (and its CLI/daemon where it… |
| M.ORCH-T3205 | feature | Turn off SQL Server and LocalDB on SnowCrash once every app runs off mindattic-01: stop and disable… |
| M.ORCH-T3206 | feature | Any Windows 11 computer reachable through Tailscale can join the Orchestrator mesh as a MeshNode: d… |
| M.ORCH-T3217 | feature | Every app with a database opens it on mindattic-01 through Vault's ConnectionStrings:<Name> project… |
| M.ORCH-T3231 | feature | MindAttic.Orchestrator ops, run ON SnowCrash: a COPY_ONLY backup of every user database on MSSQLSER… |
| M.ORCH-T3232 | feature | MindAttic.Orchestrator ops, run ON SnowCrash, only once 'db local-check' exits 0 and the final back… |
| M.ORCH-T3237 | feature | Queued prompts works as one: wire its stories together and prove the feature's acceptance end to end |
| M.ORCH-T3308 | feature | MindAttic.Orchestrator fixed, standardized and free of third-party dependencies: it runs concurrent… |
| M.ORCH-T3318 | fix | Opening a CLI starts claude.exe (or the provider's own CLI) directly, its directory and login set b… |
| M.ORCH-T3327 | fix | CLIs start from claude.exe works as one: on Omni (no Launcher installed) and SnowCrash, open Genera… |
| M.ORCH-T3353 | feature | Whenever a repo is pushed, every mesh node's checkout of it pulls at once on a push notification (n… |
| M.ORCH-T3359 | feature | As the owner, I want pushes made outside the mesh (GitHub web, another machine) to reach every node… |
| M.ORCH-T3361 | chore | Owner step: create the GitHub webhook for github.com/mindattic pointing at the receiver, store its… |
| M.ORCH-T3362 | feature | Pushed repos pull everywhere works as one: with CLIs in the same repo on SnowCrash and Omni, a push… |
| M.ORCH-T3363 | feature | A new repo MindAttic.Mesh replaces Tailscale with a self-contained, standards-based encrypted overl… |
| M.ORCH-T3364 | feature | As the owner, I want the build-vs-adopt choice for the overlay made on evidence and the MindAttic.M… |
| M.ORCH-T3365 | feature | Research and decide build vs adopt for MindAttic.Mesh: WireGuard for Windows / wireguard-nt, headsc… |
| M.ORCH-T3366 | chore | Owner step: approve and create github.com/mindattic/MindAttic.Mesh (topic wip), then an agent scaff… |
| M.ORCH-T3367 | chore | Give MindAttic.Mesh a USER_STORIES.md and project code in the ticket database (tickets repos rollou… |
| M.ORCH-T3368 | feature | As the owner, I want a self-hosted coordination server on mindattic-01 that enrolls nodes, hands ou… |
| M.ORCH-T3369 | feature | Coordinator node registry storing MeshNodeIdentity, enrollment with a one-time join token the owner… |
| M.ORCH-T3370 | feature | ACL policy file (users, groups, device tags: who may reach whom on which ports), validated on load… |
| M.ORCH-T3371 | feature | The coordinator runs on mindattic-01 as a service with a TLS endpoint, its state in the existing ba… |
| M.ORCH-T3372 | chore | Owner step: open the Hetzner firewall on mindattic-01 for the coordinator, STUN and relay ports nam… |
| M.ORCH-T3373 | feature | As the owner, I want a Windows service on each node that holds the encrypted tunnel, keeps its peer… |
| M.ORCH-T3374 | feature | Windows service that creates the tunnel (wireguard-nt or the adopted client), enrolls with the coor… |
| M.ORCH-T3375 | feature | The agent answers <node>.<suffix> from the coordinator's registry, and a Windows NRPT rule routes o… |
| M.ORCH-T3376 | feature | A localhost-only API (named pipe, or loopback HTTP with an ACL) giving this node's MeshNodeIdentity… |
| M.ORCH-T3377 | feature | As the owner, I want nodes to find a direct path through NAT and fall back to a self-hosted relay w… |
| M.ORCH-T3378 | feature | Self-hosted STUN on mindattic-01 (RFC 8489), endpoint exchange through the coordinator and simultan… |
| M.ORCH-T3379 | feature | Self-hosted relay on mindattic-01 (DERP-like) forwarding only already-encrypted packets, so the rel… |
| M.ORCH-T3380 | feature | As the owner, I want node keys rotated and revoked without downtime and the mesh's state visible, s… |
| M.ORCH-T3381 | feature | Node key rotation on demand and on a schedule with an overlap window and no dropped sessions; revok… |
| M.ORCH-T3382 | feature | A mesh status CLI and a coordinator page showing peers, path (direct or relayed), handshake age, by… |
| M.ORCH-T3383 | feature | MindAttic.Mesh works as one: SnowCrash, Omni and mindattic-01 on the overlay alongside Tailscale: r… |
| M.ORCH-T3384 | feature | The Orchestrator reaches its peers through an overlay seam with Tailscale as the first implementati… |
| M.ORCH-T3389 | feature | As the owner, I want the Orchestrator to install, enroll and use MindAttic.Mesh next to Tailscale,… |
| M.ORCH-T3390 | feature | IMeshOverlay implemented over the MindAttic.Mesh agent's local API, resolving <node>.<suffix> names |
| M.ORCH-T3391 | feature | setup-node.ps1, setup-common.ps1 and the installer install and enroll the MindAttic.Mesh agent besi… |
| M.ORCH-T3392 | feature | MeshMembers/MeshJoin publish MeshNodeIdentity with each overlay's address; peers dial by the node's… |
| M.ORCH-T3393 | feature | Orchestrator over either overlay works as one: SnowCrash and Omni set to 'both': gateway, UI sync,… |
| M.ORCH-T3394 | docs | Everything the owner needs to move the mesh from Tailscale to MindAttic.Mesh by hand, with a one-st… |
| M.ORCH-T3395 | docs | As the owner, I want a tested runbook to cut each node over to MindAttic.Mesh and roll it back to T… |
| M.ORCH-T3396 | docs | docs/MESH_CUTOVER.md (in MindAttic.Mesh, linked from the Orchestrator's docs/MESH_OPERATIONS.md): p… |
| M.ORCH-T3397 | docs | On Omni, set MeshOverlay both, then tailscale, then both, confirming the mesh stays whole each time… |
| M.ORCH-T3398 | docs | Owner step: read the runbook and accept it; the owner then performs the cut-over by hand whenever t… |
| M.ORCH-T3400 | docs | Polish and release: the dissertations describe the standardized mesh as built: Dissertation.LeaseFe… |
| M.ORCH-T3401 | docs | As the owner, I want Dissertation.LeaseFencedAgentMesh to describe each feature of the standardized… |
| M.ORCH-T3404 | docs | Update Dissertation.LeaseFencedAgentMesh chapter 3 (3.4 The case): a CLI is vanilla claude.exe unde… |
| M.ORCH-T3406 | docs | Update Dissertation.LeaseFencedAgentMesh chapter 4 (a new section on fresh checkouts) and chapter 2… |
| M.ORCH-T3407 | docs | Update Dissertation.LeaseFencedAgentMesh chapter 7 (7.2-7.3) and 2.8: the self-hosted overlay, the… |
| M.ORCH-T3408 | docs | Update Dissertation.LeaseFencedAgentMesh chapter 8 (Evaluation): the overlay as a replaceable subst… |
| M.ORCH-T3409 | docs | Update Dissertation.LeaseFencedAgentMesh chapters 9 and 11: migration with a one-step rollback as t… |
| M.ORCH-T3434 | feature | Tunables as Vault settings works as one: wire its stories together and prove the feature's acceptan… |
| M.ORCH-T3435 | chore | Move the remaining timing consts to Vault settings (follow-up of M.ORCH-T2366, which moved 17): His… |
| M.ORCH-T3452 | feature | Dozens of agents, endless run works as one: wire its stories together and prove the feature's accep… |
| M.ORCH-T3511 | feature | A CLI started from another node's dashboard is exactly a local CLI to its host: same hooks, pace ga… |
| M.ORCH-T3512 | feature | A CLI started through a peer's gateway goes through every gate a locally opened one does: hooks, pa… |
| M.ORCH-T3517 | chore | Read-only best-practices review of the 'Remote CLIs pace and allocate like local' feature's changes… |
| M.ORCH-T3519 | docs | Update docs/FEATURES.md (New CLI on any node, the tab status strip, waiting focus, notices and Ctrl… |
| M.ORCH-T3545 | feature | Two nodes operate as one app in live sync works as one: wire its stories together and prove the fea… |
| M.ORCH-T3559 | fix | The generated pace/context gates (AgentGate.cs -> ~/.claude/*_gate_impl.py) never hold or block a C… |
| M.ORCH-T3560 | fix | pace/context gate: a stop-latch (orchestrator.local.db state row + ~/.claude/session-context/stop-l… |
| M.ORCH-T3562 | fix | ~/.claude/pace-gate.py and context-gate.py import their impl bare: wrap in try/except so an import… |
| M.ORCH-T3566 | fix | Fails the feature gate: MindAttic.Orchestrator.Tests.ClixmlTests.BrokenXmlComesOutAsItCame — Assert… |
| M.ORCH-T3567 | fix | Fails the feature gate: MindAttic.Orchestrator.Tests.TimelapseCaptureTests.A_minimized_window_still… |
| M.ORCH-T3568 | fix | Fails the feature gate: MindAttic.Orchestrator.Tests.TermRelaunchTests.A_relaunch_onto_the_API_key_… |
| M.ORCH-T3569 | fix | Fails the feature gate: MindAttic.Orchestrator.Tests.MeshLoginsTests.The_table_holds_the_email_and_… |
| M.ORCH-T3570 | fix | Fails the feature gate: MindAttic.Orchestrator.Tests.MeshEmulator.MeshEmulatorDbTests.The_logins_gr… |
| M.ORCH-T3571 | fix | Fails the feature gate: MindAttic.Orchestrator.Tests.MeshEmulator.MeshEmulatorDbTests.The_logins_gr… |
| M.ORCH-T3790 | feature | orchestrator mesh rotate-key on a node that isn't an issuer sends its KeyRotation.RotationRequest t… |
| M.ORCH-T3808 | feature | Gateway wiring and doc for node capacity over links (rest of M.ORCH-T3800, core landed in 5af1a937)… |

## unclear (16)

| ID | Type | Summary | Why unclear |
| --- | --- | --- | --- |
| M.ORCH-T2494 | feature | As the owner, I want orchestrator jobs pause\|resume with drain and checkpoint modes and matching d… | CLI jobs pause/resume plus 'matching dashboard buttons' in one story |
| M.ORCH-T2499 | feature | The dashboard shows milestone, job, stage, unit and the agent, login and machine carrying it | unbuilt dashboard view (jobs); no WPF file named - freeze, or re-target to Electron? |
| M.ORCH-T2500 | feature | As the owner, I want a Work view running milestone > job > stage > unit > agent with a pool bar of… | unbuilt dashboard 'Work view'; no WPF file named - freeze, or re-target to Electron? |
| M.ORCH-T2868 | feature | Where a new CLI starts (MESH_ARCHITECTURE.md i): the dashboard's new-CLI menu gains 'Start on' (Thi… | WPF new-CLI menu plus GatewayClient start and mesh hints in one task |
| M.ORCH-T2967 | chore | Re-measure dashboard and daemon CPU, RAM and refresh cost on SnowCrash and Omni after the streamlin… | re-measures dashboard (WPF) and daemon cost; waits on frozen T2966 |
| M.ORCH-T2972 | feature | Every dashboard state is shared works as one: every story's state rides the one store and mesh comp… | membrane proven on two dashboards side by side; store is shared, repaint is WPF |
| M.ORCH-T2978 | feature | Presence works as one: node colours, published views and marks joined, proven with two nodes lookin… | presence membrane: shared store plus marks drawn in the WPF dashboard |
| M.ORCH-T3017 | feature | Mesh-wide synchronized UI works as one: with two dashboards side by side every change other than CL… | epic membrane proven by watching two WPF dashboards; the sync itself is shared |
| M.ORCH-T3399 | feature | Standardized Orchestrator mesh works as one: on SnowCrash and Omni (and mindattic-01), Team and Max… | epic membrane: recorded run mixes WPF items (CLI windows, users tree, Open Project) with shared ones |
| M.ORCH-T3484 | feature | Twelve or more interactive Claude CLIs across SnowCrash, Omni and future nodes, opened from any das… | epic designed around WPF ScreenTerminal tabs and the wall, but holds shared gateway/pace work too |
| M.ORCH-T3485 | feature | From any dashboard, open an interactive Claude CLI on any mesh node's signed-in login and repo (thi… | open a CLI on any node: gateway start (shared) plus the dashboard's New CLI and tab (WPF) |
| M.ORCH-T3501 | chore | Read-only best-practices review of the 'CLI tabs read like the Code tab' feature's changes (git log… | read-only review covering WPF tab code and shared hook/gateway code |
| M.ORCH-T3516 | chore | Live check, no code: from SnowCrash's dashboard start a CLI on Omni with New CLI, and one on SnowCr… | live check of shared claim/pace behaviour, driven from the WPF dashboard |
| M.ORCH-T3518 | feature | Epic membrane: the features joined and proven together: documented, live-checked with 12 or more CL… | epic membrane feature: docs (shared), a WPF live check (frozen) and a mixed review |
| M.ORCH-T3521 | chore | Read-only second pass after the feature reviews' fixes and the live check: re-read every file this… | read-only second-pass review over WPF and shared files |
| M.ORCH-T3538 | feature | Open a CLI on any node works as one: wire its stories together and prove the feature's acceptance e… | membrane of T3485; proof needs the WPF dashboard's New CLI and tab |

## Shared or unclear parents that hold frozen tickets

These were left as they are, but some or all of their remaining children are frozen, so they cannot close until
the frozen work is redone on Electron, thawed or dropped.

| Parent | Class | Frozen children |
| --- | --- | --- |
| M.ORCH-T2351 | shared | M.ORCH-T2358 |
| M.ORCH-T2735 | shared | M.ORCH-T2741, M.ORCH-T2742 |
| M.ORCH-T2751 | shared | M.ORCH-T2760, M.ORCH-T2761 |
| M.ORCH-T2781 | shared | M.ORCH-T2786 |
| M.ORCH-T2788 | shared | M.ORCH-T2791 |
| M.ORCH-T2794 | shared | M.ORCH-T2796 |
| M.ORCH-T2797 | shared | M.ORCH-T2799 |
| M.ORCH-T2810 | shared | M.ORCH-T2864 |
| M.ORCH-T2946 | shared | M.ORCH-T2948 |
| M.ORCH-T2965 | shared | M.ORCH-T2966 |
| M.ORCH-T3308 | shared | M.ORCH-T3309 |
| M.ORCH-T3484 | unclear | M.ORCH-T3492, M.ORCH-T3502 |
| M.ORCH-T3518 | unclear | M.ORCH-T3520 |
