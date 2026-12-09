# The MAUI app

`MindAttic.Orchestrator.Maui.exe` (`src/MindAttic.Orchestrator.Maui`) is one of the four frontends, beside Electron, Tauri
and the WPF shell (feature M.ORCH-T3927). Since the owner's decision of 2026-12-09 (M.ORCH-T4578) it shows the **same React
renderer** Electron and Tauri run, in WinUI's WebView2, so the four are indistinguishable by construction. It is a client of
the hosts, not a host: it references `MindAttic.Orchestrator.Client` and `MindAttic.Orchestrator.WebShell.WinUI`, never Core.

## How it is put together

| Part | Where | What it does |
|---|---|---|
| Window | the MAUI kit's `WebShellWindow` (`MindAttic.Components.Maui`) | serves the renderer bundle from `renderer\` beside the exe on a virtual host, with single instance, deep links, secondary windows and its own WebView2 user data folder (`%LOCALAPPDATA%\MindAttic\Orchestrator\WebView2\Maui`, M.ORCH-T4606) |
| Renderer | `src/MindAttic.Orchestrator.WebView` over `src/MindAttic.Orchestrator.Electron/src/renderer` | the one renderer; the csproj copies `WebView\dist` to `renderer\` |
| Relays and native calls | `src/MindAttic.Orchestrator.WebShell.WinUI` (the WebShell sources built against WinUI's WebView2) | the same verbs and streams as the WPF shell's ([wpf-shell.md](wpf-shell.md)), with `platform` `MAUI` |
| Backend | the Client's `HostConnection` with `BackendOptions("maui")` | finds UiHost from its discovery file or starts it from `..\UiHost`; UiHost starts the daemon, so the app stands alone (M.ORCH-T4613); its log is `%LOCALAPPDATA%\MindAttic\Orchestrator\maui.log` and its waits are `MINDATTIC_MAUI_<SETTING>` variables |

The window title is `MindAttic Orchestrator v{N} (MAUI)`, N the app's own vN (stamped from git as the WPF shell's is,
M.ORCH-T4611). The token never enters the web view: the relays add it to UiHost's hello. No CLI runs in the app; closing it
stops no CLI.

## Built and installed

run.ps1 publishes the app self-contained and unpackaged (the .NET runtime and the Windows App SDK in its folder,
`WindowsAppSDKSelfContained`) with its `renderer\` into `<install>\Maui\` beside `UiHost\` (M.ORCH-T4191), only when its
sources or the bundle changed. A mesh deploy carries `Maui\` to the other node, where `run.ps1 -Staged` installs it
(M.ORCH-T4523).

## Limits

- **Windows only.** .NET MAUI has no Linux desktop target; Linux and the Raspberry Pi are served by Electron and Tauri.
  macOS through Mac Catalyst is not planned.
- **Size.** The self-contained folder is about 280 MB, against Tauri's one exe on the system's WebView2.

## Retired

The Blazor pages and library (`src/MindAttic.Orchestrator.Blazor`, its bUnit test project) and the MAUI kit's Razor page
plan are no longer the app's UI; removing them is M.ORCH-T4595. The per-page MAUI parity list ([maui-parity.md](maui-parity.md))
is retired with them: parity is the one renderer's, checked side by side in M.ORCH-T4584.
