# MindAttic project agent entrypoint

Read the shared protocol at ..\MindAttic.Agency\AGENTS.md and this project's own
documentation. Common prompt commands are implemented by the shared runner; do not add a second
copy under a provider-specific command folder.

## This repo is MindAttic.Orchestrator (M.ORCH-T4930, M.ORCH-T5276)

This repo is MindAttic.Orchestrator (https://github.com/mindattic/MindAttic.Orchestrator, checked out as
`MindAttic.Orchestrator` in the workspace), the successor of the archived MindAttic.Orchestrator.Legacy, whose history it
carries. It was named MindAttic.Helm, then MindAttic.SideBar, before taking the Orchestrator's name; all new work is filed
and done here. Its projects, folders, namespaces and solution are still named `MindAttic.SideBar.*` / `MindAttic.SideBar.slnx`,
and its Electron UI is named SideBar. Code that finds this repo's checkout by folder name looks for `MindAttic.Orchestrator`
first and `MindAttic.SideBar` / `MindAttic.Helm` only as fallbacks (`SideBarNames.Repo`, `RepoFolders`, `RepoCheckout`), and
never creates a folder under an old name. The repo is the Electron stack alone: the Electron app and its React renderer,
UiHost, ChatHost, the daemon, Core, the CLI, CliHost, the Gateway and Rendezvous. The WPF app, the WPF shell, MAUI, Tauri,
Blazor and the WebView bundle stayed behind in the archive; UI work goes into the Electron renderer.

## The engine keeps the Orchestrator's names; SideBar is the UI (M.ORCH-T4955)

The engine runs under MindAttic.Orchestrator's runtime names for good, and its data never moves (M.ORCH-T4956 undid
M.ORCH-T4935's runtime rename and deleted its data migration). SideBar is the UI that drives it. The projects are
`src\MindAttic.SideBar.*`, but each engine project builds an Orchestrator-named exe. What keeps the Orchestrator's name:

- The engine's exes and processes: `MindAttic.Orchestrator.Daemon`, `.Gateway`, `.Rendezvous`, `.CliHost`, `.UiHost` and
  `.ChatHost`, and the TermViewer.
- The `orchestrator` CLI; `sidebar` is an alias of it.
- The data folders, always: `%APPDATA%\MindAttic\MindAttic.Orchestrator`, `%LOCALAPPDATA%\MindAttic\MindAttic.Orchestrator`,
  `%LOCALAPPDATA%\MindAttic\Orchestrator` and `%ProgramData%\MindAttic\MindAttic.Orchestrator`, and the `orchestrator.db`
  file. Nothing moves them to a `MindAttic.SideBar` folder.
- The status stream and inbox pipes (`mindattic-orchestrator-status-*`), the daemon, gateway, host and pane-broker pipes and
  mutexes (`Local\MindAttic.Orchestrator.*`), and the CliHost-side locks (`mindattic-orchestrator-broadcast`,
  `-member-keys`, `-peer-keys`).
- The keychain service and the stored member credentials, the log source and log database, the hooks, and the
  `orchestrator` and `orchestrator-desktop` app-bus and latch sources, which MindAttic.Tickets.Desktop and running
  CliHosts share.
- The SQL database `MindAttic.Orchestrator` and the hosts' `MindAttic.Orchestrator.<machine>` stores, the Vault settings
  AppId `Orchestrator`, and the Scheduler job owner `Orchestrator`.
- The live install, `R:\Apps\MindAttic.Orchestrator`.
- The ticket repo key `MindAttic.Orchestrator` and the `M.ORCH` prefix, until M.ORCH-T4934 moves them.

What says SideBar:

- The Electron dashboard: `MindAttic.SideBar.Electron.exe`, its productName and window title `MindAttic SideBar`, the `sidebar://`
  links (`orchestrator://` links still open), and the UI's own Electron profile.
- The solution `MindAttic.SideBar.slnx`, the projects, their folders and namespaces (the repo itself is MindAttic.Orchestrator).

Don't give an engine part a SideBar name or move its data; a new engine name takes the Orchestrator's, and only the UI takes SideBar's.

## Who owns what (M.ORCH-T4977)

docs/SERVICES.md maps every service (daemon, gateway, CliHost, UiHost, ChatHost, Rendezvous, the CLI, SideBar Electron,
Launcher, Tickets Desktop, Scheduler, Vault): what it owns, its contract and who reads it, the one owner of each fact
(logins, signed-in state, running CLIs, their windows, pacing, claims), and the tangles still to undo, each with its
ticket. A change that moves a fact to another owner, or adds a contract, updates it in the same piece of work.

## Version (M.ORCH-T1888)

SideBar's version is a whole number that goes up by one with every commit touching `src\`, counted from
`OrchestratorVersionBase` in `Directory.Build.props`; v1 is the migration (M.ORCH-T4933). The window title shows it as
`v{X}` (M.ORCH-T2667). After every commit, run `.\version.ps1` and tell the user the version you just committed, so they can
match it against the deployed build.

## The mesh follows LFAM, and LFAM follows the mesh (M.ORCH-T4841)

The mesh (`src\MindAttic.SideBar.Core\Mesh`, the gateway's links, UiHost's replicated state) is the built form of the
dissertation *Lease-Fenced Agent Mesh* in `..\Dissertation.LeaseFencedAgentMesh`. docs/MESH_ARCHITECTURE.md's "The design
source" table maps each LFAM rule to its code. A mesh change that breaks a rule changes the dissertation first; a change to
how the mesh behaves, or a measured cross-machine run, updates the LFAM section it implements in the same piece of work, or
files a docs ticket for it.
