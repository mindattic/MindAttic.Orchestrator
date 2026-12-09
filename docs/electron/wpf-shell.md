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
