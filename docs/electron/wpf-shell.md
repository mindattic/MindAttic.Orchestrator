# The WPF shell

`src\MindAttic.Orchestrator.WpfShell` (`MindAttic.Orchestrator.WpfShell.exe`) is one of the four frontends, beside
Electron, Tauri and the MAUI app (epic M.ORCH-T4333). Since the owner's decision of 2026-12-09 (M.ORCH-T4578) it shows
the **same React renderer** Electron and Tauri run, in WebView2, so the four are indistinguishable by construction: the
shell supplies only its window and the native calls the renderer asks for. It references `MindAttic.Orchestrator.Client`
and `MindAttic.Orchestrator.WebShell`, never Core, the Daemon, the Gateway or the frozen WPF app
(`tools\check-wpfshell.ps1` enforces it).

## How it is put together

| Part | Where | What it does |
|---|---|---|
| Window | the WPF kit's `WebShellWindow` (`MindAttic.Components.Wpf`), made in `App.xaml.cs` | a frameless window over WebView2 that serves the renderer bundle from `renderer\` beside the exe on a virtual host, with single instance, deep links (`orchestrator://`), secondary windows (Open in own window) and its own user data folder (`%LOCALAPPDATA%\MindAttic\Orchestrator\WebView2\WpfShell`) |
| Renderer | `src\MindAttic.Orchestrator.WebView` (entry) over `src\MindAttic.Orchestrator.Electron\src\renderer` | the one renderer, built to `dist\` and copied to `renderer\`; its `ShellApi` is the WebView2 kit's `webview2Shell` |
| Relays and native calls | `src\MindAttic.Orchestrator.WebShell` (`OrchestratorWebShell.Register`) | the `bridge` and `term` streams to UiHost (the token stays in the host), `carry_out`, `window_handle`, `capture_window`, `open_admin_shell`, `app_build`, `platform` (`WPF`), `tray_daemon` and `dropped_paths` |
| Backend | `Hosting\ShellHost.cs` over the Client's `HostConnection` | finds UiHost from its discovery file or starts it from `..\UiHost` (the order is in [frontends.md](frontends.md)); UiHost starts the daemon, so the shell stands alone (M.ORCH-T4613) |

The window title is `MindAttic Orchestrator v{N} (WPF)`, N the shell's own vN.

## Built and installed

run.ps1 builds the renderer bundle once (`tools\check-electron.ps1 -Package`) and installs the shell, its `renderer\` and
WebView2's loader into `<install>\WpfShell\` beside `UiHost\`; a shell without `renderer\index.html` is not installed. A
mesh deploy carries `WpfShell\` to the other node, where `run.ps1 -Staged` installs it as it came.

## Retired

The native WPF screens (the Code, Tickets and Flow areas, panels, dialogs and the kit-gap controls under `Shell\`, `Code\`,
`Tickets\`, `Dialogs\`, `Settings\` and `KitGaps\`) are no longer built into the window; removing their files is
M.ORCH-T4594. Their kit-gap table is gone with them: a gap is now the renderer's, listed in [frontends.md](frontends.md)
section 4.

## Folder layout of src\MindAttic.Orchestrator.WpfShell

| Folder | Holds | Shown now |
|---|---|---|
| `App.xaml`, `App.xaml.cs` | opens the kit's `WebShellWindow` on the renderer bundle, takes the single-instance lock, registers `OrchestratorWebShell` | yes |
| `Hosting\` | `ShellHost`: finds or starts UiHost, the `RelayHost` the web shell's relays use | yes |
| `renderer\` (build output) | the renderer bundle copied from `src\MindAttic.Orchestrator.WebView\dist` | yes |
| `Fonts\` | Outfit, the Font preference's alternative to Segoe UI | yes |
| `Shell\`, `Code\`, `Dashboard\`, `Dialogs\`, `Live\`, `Notices\`, `Pacing\`, `People\`, `Settings\`, `Shared\`, `Slices\`, `Tickets\`, `Work\` | the native XAML screens of the first design | no, retired; removal is M.ORCH-T4594 |
| `Terminal\` | `TerminalView` over `CI.Microsoft.Terminal.Wpf` and the Client's `TermStream` | no, retired |
| `KitGaps\` | stock-control stand-ins for kit controls | no, retired |

## The module seam (superseded)

The first design gave each screen an `IShellModule` (`Shell\IShellModule.cs`) that registered its commands, pages and
panels with `ShellRegistry`, and a `Navigator` that mapped the shared route grammar to them, so a feature was one module
and the frame knew none of them. With the shared renderer the seam is the renderer's: a screen is a React page, a route
is the renderer's, and the shell adds only native calls to `OrchestratorWebShell`. New work is a renderer change (it
reaches all four frontends) or a native call there, never an `IShellModule`.

## The terminal decision (superseded)

M.ORCH-T4333's plan pass chose `Microsoft.Terminal.Wpf` (the `CI.Microsoft.Terminal.Wpf` package) over the Client's
`TermStream`, which is UiHost's `/term`, and kept `Term.Wpf` unreferenced because it references Core and speaks
TermHost's pipe frames. M.ORCH-T4578 replaced it: the terminal is the renderer's terminal page, the same one Electron,
Tauri and MAUI show, and its bytes reach UiHost through the `term` relay in `OrchestratorWebShell`, so the token stays in
the host. `Terminal\` and the package reference stay until M.ORCH-T4594 removes them. `Term.Wpf` is still not
referenced.

## Rules for shell tasks

- New native code goes in `src\MindAttic.Orchestrator.WpfShell`, or in `src\MindAttic.Orchestrator.Client` or
  `src\MindAttic.Orchestrator.WebShell` when it is framework-neutral. Add no file to the frozen `Wpf`, `Term.Wpf` or
  `TermViewer` projects (`tools\check-wpf-freeze.ps1`) and reference none of `MindAttic.Orchestrator.Wpf`, `Term.Wpf`,
  `Core`, `Daemon`, `Gateway` or `Term` from the shell (`tools\check-wpfshell.ps1`).
- The shell is thin: state is a contract slice (`OrchestratorStatePaths`), an action a `cmd.*` call
  (`OrchestratorMethodNames`), a terminal attaches through UiHost `/term` ([protocol.md](protocol.md)). No business
  rule, no mesh code and no read of the Orchestrator's files or database in the shell; a missing rule is a ticket for
  Core or UiHost.
- UI work goes into the renderer (`src\MindAttic.Orchestrator.Electron\src\renderer`), the reference all four share.
  Native controls come from the WPF kit (`MindAttic.Components.Wpf`); that repo is read-only here and gets no ticket.
- No tests until the Epic milestones (owner ruling 2026-12-08). Done is a build, `tools\check-wpf-freeze.ps1` passing,
  and a view-only live check against the running UiHost, saying in the commit what was seen and what only read.
- One commit on main naming the ticket, then `.\version.ps1` and the vN reported.

## Kit gaps

A control the kit lacks is a stock WPF control wearing the kit's brushes, kept under `KitGaps\`, with a row here. None is
in use: the window is the renderer, so a gap is the renderer's ([frontends.md](frontends.md) section 4).

| Control | Stands in for | Ticket |
|---|---|---|
| (none) | | |
