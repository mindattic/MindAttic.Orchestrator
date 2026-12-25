# Engine and UI: the plan (M.ORCH-T5022, rewritten for choice B in M.ORCH-T5114, corrected in M.ORCH-T5040)

Agreed with the owner on 2026-12-14. This is the one place that says what the Orchestrator and SideBar are, and the order of
the work that gets them there. Read it before any Orchestrator or SideBar work. The goal behind it is written in the
description of epic MAT-T666 ("Every database back on local"), and each stage below names the ticket that does it. Ticket
states are as of 2026-12-25; `tickets ticket show <id>` has the current one.

> Moved here from the old MindAttic.Orchestrator repo on 2026-12-15 (M.ORCH-T5275), when that repo became the archived
> MindAttic.Orchestrator.Legacy and this repo took the MindAttic.Orchestrator name. Open tickets from before Helm began
> (2026-12-13) were dropped for a fresh start (M.ORCH-T5274).

## What the owner wants: choice B

"A real CLI is better than a fake CLI." Every CLI is a real terminal, and SideBar is the switcher beside it (M.ORCH-T5110).

- **Each CLI is its own Windows Terminal window**, attached to its own CliHost process. You type into the
  real terminal, never into a copy SideBar draws.
- **SideBar is a sidebar docked to the left edge of the screen.** It shows a tree of users, each with their CLIs under them. Each
  user's row shows their weekly and 5-hour use, with the percent and the time to each reset (week only on an Ultra login).
- **Clicking a CLI in the tree brings its real window front and center**, opening it when none is open. Another machine's CLI
  opens the same way, in a window attached to it (M.ORCH-T5480).
- **CLIs can be tiled side by side** beside SideBar (6 = 3x2, 18 = 6x3) and dragged away to detach. Each stays its own process
  and window.
- **SideBar and the CLIs never share a process.** Closing, crashing or upgrading SideBar never stops a CLI, and a CLI can't break
  SideBar's UI.

Why separate processes: a UI crash must never kill a CLI, the UI stays responsive, and other UIs or machines can see the
same CLIs.

Rejected the same day, and why:
- **SideBar draws each terminal (xterm.js over the CliHost pipe).** It was built and works, but typing into a drawn copy is
  worse than typing into Windows Terminal.
- **Reparenting a terminal window into SideBar (SetParent).** Windows Terminal doesn't allow it, and a foreign window inside
  Electron breaks focus, resizing, DPI scaling and switching.

## One repo, two jobs

This repo holds the whole stack: engine and UI (M.ORCH-T5276). Nothing is moved out of it or cut from it to split the two.
The split is by process and by job:

| Part | Job | Holds |
|---|---|---|
| **Engine** | Coordinates. Has no screens. | Daemon, CliHost, Gateway, the `orchestrator` CLI, the Engine API |
| **SideBar** | The only UI. Shows and switches CLIs, and holds no business logic (M.ORCH-T5052). | SideBar Electron, and UiHost |

## Names

| Name | What it is |
|---|---|
| SideBar | The UI. This plan and many ticket titles call it Helm |
| `MindAttic.SideBar.*` | This repo's projects, engine ones included; they keep that name for now |
| CLI window | `orchestrator attach` in Windows Terminal, `wt -w cli-<session>`: the real terminal the owner types into |
| CliHost | One process per CLI (formerly TermHost, renamed in M.ORCH-T5271). Owns the CLI and its scrollback, and serves its pipe |
| Daemon | Coordinates logins, pacing, tickets, projects and placement. The only thing that starts or stops a CliHost. Scheduler starts it |
| Engine API | `engine.*` on the daemon, the one way into the engine: JSON-RPC on the shared `MindAttic.Components.Electron.Host` kit, with a discovery file and a token. No gRPC: Electron can't speak it without a proxy, and it would be a second contract system |
| Gateway | The mesh edge. Another machine's CLIs show up as if they were local |

**ChatHost retires.** It runs every chat inside one Node process, which breaks the one-process-per-CLI rule. Chat becomes
CliHost's `chat` mode. Until then ChatHost runs the Claude and Codex chats.

## Data

- **Every database is local, in SQL Server 2025** (`R:\Databases\localhost`), and so is the engine store. No SQLite, no sync.
  The exceptions are Gadfly* and KnowYourMech, which stay online on mindattic-01.
- The engine store moved off SQLite (MAT-T679, closed; M.ORCH-T5034 to T5037).
- Moving the other databases is MAT-T674: SQL Server's latest update (MAT-T675), the restores (MAT-T678), every app on
  localhost (MAT-T680, speed check MAT-T682 done), no sync and no stray remote links (MAT-T681), then the moved ones offline
  on mindattic-01 with their data kept (MAT-T673) and the inventory updated (MAT-T684). [DATABASES.md](../DATABASES.md) says
  which stores have moved.

## The mesh

On 2026-12-14 the mesh was parked (MAT-T674, MAT-T683). It is being worked again: since 2026-12-15 the plan is for Omni to
reach every shared table only through the SnowCrash hub's Gateway, never SQL, over MindAttic's own transport
(M.ORCH-T5153, story M.ORCH-T5160).

- Claims, leases, node rows and the org writes are served by the hub (M.ORCH-T5168, T5169, T5651, closed).
- Still open: mail, pins and pushes (M.ORCH-T5170), UI state and org (M.ORCH-T5171), doctor and CLI in hub mode
  (M.ORCH-T5172), the rendezvous relay on mindattic-01 (M.ORCH-T5157, T5585) and the owner's acceptance run (M.ORCH-T5200).

The mesh is not part of MAT-T666's tree; its documents are [MESH.md](../MESH.md) and [MESH_ARCHITECTURE.md](../MESH_ARCHITECTURE.md).

## The owner's flow, end to end

1. SideBar lists the logins (`engine.logins.list`) as the tree's top rows, each with its usage. Every Team login, the API key
   and the Ultra login are signed in from SideBar (M.ORCH-T5056).
2. A login's Add picks one or many projects (`engine.projects.list`), and SideBar asks the daemon to start each
   (`engine.cli.start`). The daemon starts one CliHost each, with that login's environment (M.ORCH-T5060).
3. Each CLI shows under its login. Clicking it runs `cmd.cli.focus`: its window opens if needed and comes to the front.
4. Tile its CLIs, or Tile all CLIs, runs `cmd.cli.tile`. Closing a window leaves the CLI running; clicking it brings it back.
5. A login that reaches its cutoff stops, and one minute after the window resets (the week for Ultra) its CLIs get `/do`.

## The order of the work

Each step is about one ticket. A step is checked by its build or a dry run; tests run only when the owner asks.

### Stage 0: the engine stops stalling (M.ORCH-T5022, closed)
The daemon's calls to SQL Server on mindattic-01 ran one after another at 109 ms each, which stalled it for 4.5 to 5.3
minutes about every 12 minutes.
- **0a.** Done for this machine's data (M.ORCH-T5023, MAT-T679). The other databases: MAT-T674, under Data above.
- **0b.** Dropped: no separate data service beside a shared database, since the databases are local (M.ORCH-T5024, wont-do).
- **0c.** Done: the Gateway backs off from a peer that doesn't answer (M.ORCH-T5025).
- **0d.** Done: the local log database is capped (M.ORCH-T5026).

### Stage A: the daemon coordinates, SideBar only shows (M.ORCH-T5038)
- Done: the Engine API (M.ORCH-T5042 to T5045), and only the daemon starts and stops CLIs (M.ORCH-T5041).
- Done: Scheduler starts the daemon (M.ORCH-T5051).
- Each CLI survives SideBar (M.ORCH-T5048): reattaching is done (M.ORCH-T5049); the live crash check is open
  (M.ORCH-T5050: kill SideBar while CLIs print, restart it, and nothing is lost).
- SideBar and UiHost decide nothing (M.ORCH-T5052): each decision still made there moves to the daemon
  (M.ORCH-T5674 to T5680 and T5682 to T5686).

### Stage B: the switcher (M.ORCH-T5110)
- A click brings a CLI's window front and center (M.ORCH-T5111).
- Done: each login row shows its use and resets (M.ORCH-T5112), the sidebar docks to the left edge (M.ORCH-T5113), CLIs
  tile side by side (M.ORCH-T5115).
- Open: an X on each row closes that CLI's window (M.ORCH-T5116); the slide-in sidebar (M.ORCH-T5117, T5119, T5120).

### Stage C: every user, and work that never stops
- Done: no new subagent past 90%, and `/do` after the reset (M.ORCH-T5030, under M.ORCH-T5054).
- Every user runs many CLIs (M.ORCH-T5055): sign-in from SideBar (M.ORCH-T5056) and many at once (M.ORCH-T5065) are open;
  the login tree (M.ORCH-T5031), Add (M.ORCH-T5060) and a CLI that behaves like Windows Terminal (M.ORCH-T5062) are done.

### Stage D: deploy and accept (M.ORCH-T5067)
- Deploy the daemon, Gateway and SideBar from one commit with `run.ps1 -Redeploy` (M.ORCH-T5069).
- Accept live: several users with several CLIs each (M.ORCH-T5071), then a stop and the automatic `/do` (M.ORCH-T5072).

### Stage E: prove it and record it
- `/test` to 100% (M.ORCH-T5074), architecture review (M.ORCH-T5076), `/test` (M.ORCH-T5078), best-practice audit
  (M.ORCH-T5080), `/test` (M.ORCH-T5087), all under M.ORCH-T5073.
- The findings go into the dissertations (M.ORCH-T5089).

### Stage F: leftovers and renames
- Once the owner allows renames (only the coordinating CLI running), the WPF projects, the old Orchestrator Electron and the
  legacy `MindAttic.Orchestrator.exe` go (M.ORCH-T5090: T5091 to T5093).
- CliHost's `chat` mode and ChatHost's retirement have no ticket in MAT-T666's tree.

## Sources
- The architecture map and the live health check from 2026-12-14 are summarised in M.ORCH-T5022.
- [SERVICES.md](../SERVICES.md) says which part owns each fact, the CLI window's included. It stays the detailed map.
