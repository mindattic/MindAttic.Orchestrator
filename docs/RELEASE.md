---
layer: release
status: living
---
# MindAttic.Orchestrator — Release charter

> The one finish line this repo is working toward. Every open ticket in this repo sits under one of the epics
> below, and every epic is part of the milestone. Work that does not fit is out of scope until this milestone is
> reached (owner, 2026-11-27, MAT-T319).

## 1. What this is
A Windows daemon, WPF dashboard and CLI that keeps Claude agents working the workspace's tickets around the clock
(`/allocate`) and spends each 5-hour usage window to just under its limit, never over. It is for the owner and the
org's logins on the owner's PC. `MindAttic.Orchestrator.SIDEBAR` is a second checkout of this repo and has no charter
of its own.

Its core, planned (owner, 2026-12-04): a team's CLIs on N PCs are ONE synchronized app. Every dashboard on every mesh
node shows the same UI state, pushed live; only the CLI each machine has selected or open stays local; each dashboard
shows which CLI the other nodes are looking at, in their colours (presence); every deploy reaches every node. That is
epic M.ORCH-T2912 (SPEC.md E22), designed in [research/MESH_UI_SYNC.md](research/MESH_UI_SYNC.md), and it sits ahead
of this milestone's epics in the queue (see §4).

## 2. The milestone: MindAttic.Orchestrator 1.0, a week unattended {#milestone}
- **Milestone:** MS-23, "MindAttic.Orchestrator 1.0: a week unattended"
- **Published means:** an internal tool deployed by `run.ps1 -Redeploy` to `R:\MindAttic\Apps\MindAttic.Orchestrator\{Debug,Release}`,
  started at logon by the Scheduler's `Orchestrator.Daemon` job, reached remotely over Tailscale + RDP
  (docs/TAILSCALE.md).
- **The natural stopping point:** the Release build runs seven days with `/allocate` on and nobody at the desk,
  with no crash, no RAM blowup and no lost or reverted landing. Allocation hands out only leaf tasks, the pace hooks
  read state correctly under contention, every tunable number is a Vault setting, and the old `C:\Apps` deploy is
  gone. That is the owner's standing goal (2026-11-11) and the point where the tool can be left alone; everything in
  `docs/AGENTIC_ROADMAP.md` beyond it is a new milestone.

## 3. Done when (acceptance checks)
1. build — `MindAttic.Orchestrator.slnx` builds clean on main.
2. exists — `R:\MindAttic\Apps\MindAttic.Orchestrator\Release` holds the deployed dashboard and daemon, and
   `C:\Apps\MindAttic.Orchestrator` no longer exists.
3. signoff — the owner leaves `/allocate` running for a week, checks in only over Tailscale + RDP, and finds every
   landed ticket intact on main; `orchestrator health --week` (M.ORCH-T2367) shows no unexpected daemon exit and no
   low-RAM cutoff hit over those seven days.

## 4. Epics, in priority order
| Priority | Epic (ticket) | What it delivers | Features |
|---|---|---|---|
| 1900 | M.ORCH-T4343 The mesh without Tailscale (planned; outside MS-23's acceptance; SPEC.md E25) | SnowCrash and Omni on the Orchestrator's own transport with Tailscale absent: discovery, enrolment, rendezvous and hole punch, relay, encryption and deploy, all four frontends acting as one app; done when `MeshForbidTailscale` is on and `orchestrator mesh doctor`'s `no-tailscale` check is ok on both machines | M.ORCH-T4385 Tailscale can be forbidden (forbid on: no dial, bind, accept or tailscale.exe; one command proves it), M.ORCH-T4387 Nodes carry the mesh's own identity (mutual TLS 1.3 from the mesh's own CA, no whois), M.ORCH-T4389 Peer calls ride the mesh link (no gateway URL on a Tailscale address), M.ORCH-T4392 Nodes on one network find each other (done: signed LAN announcements, direct link), M.ORCH-T4394 Nodes on different networks connect (own rendezvous, punch or ciphertext-only relay, join by code), M.ORCH-T4396 Shared database without Tailscale (shared SQL with no Tailscale address), M.ORCH-T4398 Deploy over the mesh link (all four frontends and the hosts, no SSH, no tailnet name), M.ORCH-T4402 One app on two computers, Tailscale off (same state, each other's CLIs, deploys; proven live, then default) |
| 1600 | M.ORCH-T4333 The WPF shell (planned; outside MS-23's acceptance; SPEC.md E26) | the fourth frontend, `src\MindAttic.Orchestrator.WpfShell`: a thin window (the WPF kit's WebShellWindow) over UiHost showing the same renderer as Electron, Tauri and MAUI, done when it is checked live as one with them | M.ORCH-T4334 One .NET client of the hosts, M.ORCH-T4339 WPF shell foundations, M.ORCH-T4340 Frame, menus, status bar, keys, M.ORCH-T4341 Code area sidebar and tabs, M.ORCH-T4342 Terminals and prompts (done), M.ORCH-T4344 Dashboard panels, M.ORCH-T4345 Dialogs, people and settings, M.ORCH-T4346 Tickets and Flow areas (done), M.ORCH-T4347 Desktop app that ships (acceptance in SPEC.md E26; design in [electron/wpf-shell.md](electron/wpf-shell.md)) |
| 1100 | M.ORCH-T2912 Mesh-wide synchronized UI (planned; outside MS-23's acceptance, the owner's top priority) | a team's CLIs on N PCs as one app: shared UI state pushed live, presence, every deploy on every node | M.ORCH-T2923 Shared UI state engine, M.ORCH-T2935 Every dashboard state is shared, M.ORCH-T2955 Presence: who looks where, M.ORCH-T2963 Repos group by family, M.ORCH-T2964 Every deploy reaches every node, M.ORCH-T2965 Lean core for CLIs on N PCs, M.ORCH-T2988 Sync proven bulletproof, M.ORCH-T3002 Docs match the synchronized mesh (acceptance in SPEC.md E22) |
| 900 | M.ORCH-T2350 Allocation runs correctly unattended | only leaf work dispatched, safe landings, robust pace hooks | M.ORCH-T2354 Dispatch only leaf work (990, done), M.ORCH-T2355 Safe shared-checkout landing (980), M.ORCH-T2356 Pace hook robustness (970) |
| 800 | M.ORCH-T2351 Week-long stability | Vault tunables, no dead dashboard work, week-run evidence, complete audits, green main | M.ORCH-T2357 Tunables as Vault settings (890), M.ORCH-T2358 Lean dashboard (880), M.ORCH-T2359 Week-run evidence (870), M.ORCH-T2363 Audit reports are complete (860), M.ORCH-T2377 Main suite stays green (850) |
| 700 | M.ORCH-T2352 Runs local-first from R: | deploy on the shared deploy-lib to R:, consumers moved, C: removed, no Azure paths | M.ORCH-T2360 R: layout and run menu (790), M.ORCH-T2361 Consumers moved, C: removed (780), M.ORCH-T2421 No Azure paths remain (770), M.ORCH-T2419 Follows GridGame's rename (760) |

The former E16 "Loose ends" (M.ORCH-T2353) was a bucket; it is dissolved into the epics above (MAT-T462).

Tasks: M.ORCH-T2132 (980); M.ORCH-T2347 (970); M.ORCH-T2364, T2365, T2366 (890); M.ORCH-T768 (880); M.ORCH-T2367
(870); M.ORCH-T2250 (790); M.ORCH-T2252, T2253 (780); M.ORCH-T2335 (680); M.ORCH-T2422, T2423 (670); M.ORCH-T2368,
T2369, T2371-T2374, T2379, T2389-T2391 (610).

The whole product, including the milestones after this one (MS-109 Orchestrator 2.0: jobs that finish themselves;
MS-110 Orchestrator 3.0: the right agent on the right model, across repos), is in [SPEC.md](SPEC.md).

## 5. Out of scope (not before this milestone)
- Roadmap phases 2, 3, 5 and 6 (jobs, job scheduler, pause/resume, governance) — MS-109; phases 7, 10 and 11 (many
  models, experts, cross-repo jobs) — MS-110. See SPEC.md §7.
- Permanently out (SPEC.md §2.2): hub-and-spoke phases 3-5 and off-host/cloud workers (phase 8), the app bus on
  MindAttic.Relay (owned by M.RLY-T82), Azure probes/backups/kickstart, `launcher host --model`.
- Open-ended bughunt sweeps; a confirmed bug is filed as its own task instead.
- Passive "wait for a live occurrence" watches, and team billing administration.

## 6. Current verified state
- Pacing, the stop, `/allocate`, per-CLI logins, lock and move, health probes: in daily use (README).
- Resource ownership (M.ORCH-T1673, all children closed): Job Objects, resource ledger and sweeper, startup orphan
  sweep, disk floor, heavy-process lease, growth caps.
- Low-RAM cutoffs: `Core/Activity/MemoryGuard.cs`; disk floor: `Core/Activity/DiskGuard.cs`.
- Week-long log growth bounded (M.ORCH-T1611, cb9bc66b).
- Pacer tunables are Vault settings (M.ORCH-T2336, d41ae8cf).
- Bughunts of Core and AgentGate landed (M.ORCH-T2312..T2346, e.g. 0345d5c7, 64162dbf, a81bce72).

## 7. Decision record
- 2026-11-27 — charter drafted from README, docs/AGENTIC_ROADMAP.md, docs/HEALTH.md and the open tickets; Legion
  vote: **Approve**, 7 of 9 (plurality, quorum reached). Dissent: one voter thought the out-of-scope list named
  things unrelated to the Orchestrator's core; another asked that M.ORCH-T2131 be kept, which it already is.
- 2026-11-27 — M.ORCH-T1201 and M.ORCH-T1923..T1925 closed as duplicates of the Relay tickets (M.RLY-T82, T44,
  T45), at the Relay triage's request.
- Triage (M.ORCH-T2348): 40 open (39 Orchestrator + 1 SIDEBAR, excluding this job and M.ORCH-T2349) → done 5,
  duplicate 5, wont-do 19, kept 11, new tasks 4 (plus 4 epics and 10 features). M.ORCH-T2349 (MAT-T321) left
  untouched by instruction.
- 2026-11-30 — MAT-T365 consolidation (MAT-T360): 51 open (41 Orchestrator + 10 SIDEBAR) → done 2, superseded 11,
  wont-do 3, kept 33 (4 proposed test fixes joined M.ORCH-T2377), left-claimed 0; new milestone gap M.ORCH-T2421 Retire
  Azure paths (2 tasks); spec: built 58 stories (+5 built epics), MS-23 23 tasks, MS-109 13 stories, MS-110 8 stories.
- 2026-12-04 — the owner names the mesh as one synchronized app the product's core ("the only thing that matters");
  epic M.ORCH-T2912 joins §4 at priority 1100 and SPEC.md as E22 (M.ORCH-T3003).
- 2026-12-09 — the owner's goal of 2026-12-08, the mesh with Tailscale absent, joins §4 as epic M.ORCH-T4343 at
  priority 1900 and SPEC.md as E25; the migration in docs/electron/mesh-transport.md §12 now ends with Tailscale
  forbidden, not kept as a fallback (M.ORCH-T4447).

## macOS release steps (M.ORCH-T3959)

On a Mac with `pwsh`, Node and the Developer ID certificate in a keychain, and the Apple entry in the Vault store
(`~/Library/Application Support/MindAttic/Apple/signing.json`: `identity`, `keyId`, `issuerId`, `privateKey`):
`cd src/MindAttic.Orchestrator.Electron; npm run dist:mac:signed`. Details in `docs/electron/cross-platform.md`.
