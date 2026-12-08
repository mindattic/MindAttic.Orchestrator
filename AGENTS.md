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
