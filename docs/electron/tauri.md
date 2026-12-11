# The Tauri app (M.ORCH-T3911)

`src/MindAttic.Orchestrator.Tauri` is the Orchestrator's Tauri 2 shell around the one React renderer Electron, the WPF
shell and the MAUI app also host ([frontends.md](frontends.md)). Its page is `src/main.tsx`, which mounts
`MindAttic.Orchestrator.Electron/src/renderer/mount` with the Tauri kit's `ShellApi`; its Rust side is `src-tauri`, a thin
shell on the Tauri kit's `builder(Options)` (`mindattic_tauri_main`, from `MindAttic.Components\tauri`). It holds no business
logic: everything it shows comes from UiHost.

## Build

| What | How |
|---|---|
| Toolchain | Node and npm (packages from `MindAttic.Orchestrator.Electron\kit\*.tgz`, installed with `npm ci --offline`), Rust's cargo; the Rust kit is a path dependency, `..\..\..\..\MindAttic.Components\tauri\MindAttic.Components.Tauri.Main` |
| Checks alone | `tools\check-tauri.ps1`: `npm run typecheck`, `npm run build` (the CSP check, then the Vite bundle) and `cargo check` (M.ORCH-T4187) |
| Page only | `npm run build` (`csp:check` then `vite build`) |
| Dev window | `npm run app:dev` (`tauri dev`) |
| Release exe | `npm run app:release` (`scripts/version.mjs build`): `tauri build --no-bundle` with `version.ps1`'s vN as the exe's version and in the window title, then the one exe copied to `src-tauri\target\flat` (M.ORCH-T4166) |

No installer and no bundled hosts: the exe uses the system's webview (WebView2 on Windows) and finds UiHost.

## Start

The kit's `Backends` finds UiHost as every frontend does (frontends.md, M.ORCH-T4613): `MINDATTIC_UIHOST_EXE` alone when
set, else beside the app, then `<app>\..\UiHost`, then in a dev tree `MindAttic.Orchestrator.UiHost\bin\{configuration}`.
It reuses the running one from `%LOCALAPPDATA%\MindAttic\Orchestrator\uihost.json` and `uihost.token` when its hello
answers, else starts it detached; UiHost starts the daemon when none runs (M.ORCH-T4615). The page's Bridge goes through
the kit's relay (`tauriTransport`, M.ORCH-T4358), the chat pages' to ChatHost, an `Options::endpoint` found or started per
connect, and each terminal's `/term` and peer chat's `/peer-chat` through the kit's named streams, whose first frames
`src-tauri\src\streams.rs` makes (M.ORCH-T4364); each reads the kit's backend state before it connects. The kit's single instance hands a second start's command line to the first (M.ORCH-T4171).

## Install

`run.ps1` builds the app when its sources or the shared renderer are newer than the installed exe, after
`tools\check-tauri.ps1`, and installs `target\flat` into `<Release folder>\MindAttic.Orchestrator\Tauri\` beside `UiHost\`
(M.ORCH-T4192). A `-Redeploy` builds in the deploy tree under `MindAttic.worktrees`, where a junction points the Rust kit's
path at the workspace's `MindAttic.Components`. Without cargo the build is skipped and the installed app left as it is.
A mesh deploy ships the install folder with `Tauri\` in it, and `run.ps1 -Staged` installs it on each node (M.ORCH-T4194).

## ShellApi, Electron and Tauri

The renderer reads only `ShellApi` (`@mindattic/electron-react`, `platform/ShellApi.ts`). Tauri's is the kit's `tauriShell`,
whose flags come from the kit's `shell_capabilities` command, with deep links added by `src\tauriDeepLinks.ts`.

| ShellApi | Electron | Tauri |
|---|---|---|
| `kind` | `electron` | `tauri` |
| `capabilities.windowControls`, `window` | on: the frameless window's caption buttons | on: the kit's window commands; the window is frameless (`decorations: false`) |
| `capabilities.nativeMenus`, `menus` | on: the app menu, context menus and the renderer's menu commands | off; waits on the Tauri kit (M.COMP-T502, M.ORCH-T4174) |
| `capabilities.fileDialogs`, `dialog`, `pickFiles` | on: native dialogs with local paths | on: the kit's dialogs; `pickFiles` takes paths through them |
| `capabilities.deepLinks`, `deepLinks` | on: the start's link and each a second start hands over; the OS handler only while it is the default UI | on: `launch_link` once and the kit's `mindattic:second-instance` event (M.ORCH-T4171); the OS handler and start at login only while `MINDATTIC_ORCHESTRATOR_TAURI_DEFAULT_UI` is on (M.ORCH-T4177) |
| `capabilities.globalShortcuts`, `shortcuts` | on | off; waits on the Tauri kit (M.ORCH-T4174) |
| `capabilities.notifications`, `notify` | on | on: the kit's `notify` |
| `capabilities.zoom`, `zoom` | on | on: the kit's `zoom_get` and `zoom_set` |
| `capabilities.secondaryWindows`, `openWindow` | on: a route in its own window | off: the Tauri webview refuses `window.open`, so Open in own window is left out (M.ORCH-T4172) |
| `capabilities.droppedFilePaths`, `pathForFile` | on: `webUtils.getPathForFile` | off until the kit's dropped paths land (M.ORCH-T4571) |
| `openExternal` | the default browser | the default browser through the kit's `open_external` (http and https only) |
| `appInfo`, `versions` | Electron's name, version and runtime versions | the Tauri app's name and version, the Tauri version and the webview's |

Beyond `ShellApi`, the Orchestrator's own native calls (`OrchestratorNative`, `src\tauriNative.ts` over
`src-tauri\src\native.rs`) are host instructions, the desktop pin's window handle, timelapse capture and the admin shell,
each on on Windows, and `trayDaemon` for the tray (`src-tauri\src\tray.rs`, M.ORCH-T4173): WPF's menu, Show on a click,
New CLI and Restart Daemon run as `orchestrator://command/<id>` links, and closing or minimizing the window hides it there.
