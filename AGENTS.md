# MindAttic project agent entrypoint

Read the shared protocol at ..\mindattic-agent-standard\AGENTS.md and this project's own
documentation. Common prompt commands are implemented by the shared runner; do not add a second
copy under a provider-specific command folder.

## Version (M.ORCH-T1888)

The Orchestrator's version is a whole number that goes up by one with every commit touching `src\`; the window title shows it
as `v{X}` (M.ORCH-T2667) and the Dashboard menu's About item shows it with whether the build is Debug or Release (M.ORCH-T2402). After every commit, run `.\version.ps1`
and tell the user the version you just committed, so they can match it against the deployed build.

## WPF is frozen (M.ORCH-T3807)

The WPF projects, `src\MindAttic.Orchestrator.Wpf`, `src\MindAttic.Orchestrator.Term.Wpf` and `src\MindAttic.Orchestrator.TermViewer`,
take no new windows, view models, panels or features; the Electron UI replaces them. Allowed there: a fix for something broken,
the delegations to Core models that the dashboard-model feature makes (M.ORCH-T3594), and removal. Everything else goes to Electron.
`tools\check-wpf-freeze.ps1` enforces it: it fails when a commit after the freeze commit (its first line holds the hash) adds a new
`.cs` or `.xaml` file under the three projects; changes to existing files pass. `run.ps1` runs it before it builds. Other repos' WPF
apps are not covered.

## The WPF shell is a fourth frontend (M.ORCH-T4333)

The freeze above covers the old WPF app only. `src\MindAttic.Orchestrator.WpfShell` is a new, native WPF frontend built the same way as
Electron, Tauri and MAUI: a thin shell that finds or starts UiHost, speaks its protocol, renders state slices, sends `cmd.*` commands and
attaches terminals through UiHost's /term. Since M.ORCH-T4578 (2026-12-09) its window is the WPF kit's WebShellWindow showing the same
React renderer as Electron, Tauri and the MAUI app, so all four are one renderer in four hosts (docs/electron/wpf-shell.md);
UI work goes into the renderer, not into native WPF screens. It holds no business logic, calls no Core, Daemon,
Gateway or mesh code directly, and never references `MindAttic.Orchestrator.Wpf`. New WPF work goes there, not into the frozen three.

## The mesh follows LFAM, and LFAM follows the mesh (M.ORCH-T4841)

The mesh (`src\MindAttic.Orchestrator.Core\Mesh`, the gateway's links, UiHost's replicated state) is the built form of the
dissertation *Lease-Fenced Agent Mesh* in `..\Dissertation.LeaseFencedAgentMesh`. docs/MESH_ARCHITECTURE.md's "The design
source" table maps each LFAM rule to its code. A mesh change that breaks a rule changes the dissertation first; a change to
how the mesh behaves, or a measured cross-machine run, updates the LFAM section it implements in the same piece of work, or
files a docs ticket for it.
