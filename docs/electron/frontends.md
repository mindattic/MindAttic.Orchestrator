---
layer: design
status: living
ticket: M.ORCH-T3868
---
# Frontends and the shell boundary

Epic M.ORCH-T3575, feature M.ORCH-T3823 (One UI for every frontend), story M.ORCH-T3831 (The renderer has no
Electron-only code). Owner direction 2026-12-07 (M.ORCH-T3807).

The Orchestrator's UI is split into three layers so the same pages can run in the Electron desktop app today and in a
browser or a phone app later without a second copy. This document fixes the line between them: what each layer may
use, the `ShellApi` every native need goes through, the capability flags pages read to hide what a shell lacks, and
what the Electron kit in MindAttic.Components must add for a second shell.

What is built today is four desktop shells on the one renderer: Electron, Tauri, the WPF shell ([wpf-shell.md](wpf-shell.md)) and the MAUI app ([maui.md](maui.md)), the last two through the WebView2 kit's `webview2Shell` (M.ORCH-T4578). The browser and mobile columns below are the answers those
shells will give; the browser build (M.ORCH-T3826), remote clients (M.ORCH-T3820) and the phone apps (M.ORCH-T3827)
are parked ([architecture.md](architecture.md), Direction). They are written down now so the renderer is not built in
a way that shuts them out. Anything marked **proposal** is not in the code.

## 1. The three layers

```text
+------------------------------ shell -------------------------------+
| Electron desktop (built), browser (parked), mobile app (parked)    |
| implements ShellApi and the connection; owns tokens and native     |
+--------------------------------------------------------------------+
                                  :                                   
                                  : ShellApi + Bridge client          
                                  v                                   
+----------------------------- renderer -----------------------------+
| a web bundle: React pages, kit controls, the Orchestrator contract |
| web APIs only; nothing Electron, Node or OS-specific               |
+--------------------------------------------------------------------+
                                  :                                   
                                  : JSON-RPC 2.0 slices, cmd.*, chat.*
                                  v                                   
+-------------------------- backend hosts ---------------------------+
| UiHost /ui /term, ChatHost /chat, Gateway, TermHost, Daemon, Core  |
+--------------------------------------------------------------------+
```

(Drawn through the shared aligner, `MindAttic.Helpers.Ascii.Tool`.)

**Backend hosts.** UiHost (`src/MindAttic.Orchestrator.UiHost`: `/ui` from `UiHostOptions.SocketPath`, `/term` from
`TermSocket.Path`), ChatHost (`/chat`), the Gateway, TermHost and the Daemon over Core. They are the same for every
shell ([architecture.md](architecture.md) sections 2 to 5). What a page may read and call is exactly the Orchestrator
contract (`src/MindAttic.Orchestrator.Contract/src/contract.ts`, generated into `Core/Ui/Contract`); nothing else.

**Renderer.** `src/MindAttic.Orchestrator.Electron/src/renderer`: a web bundle built by Vite. It reads state with the
kit's host hooks typed by the contract (`host.ts`: `createHostHooks(contract)`), mounts the kit shell (`mount.tsx`:
`mountOrchestrator({ shell, native, bridge, role, root })` registers the shell's `ShellApi` and native calls, then loads
the app and calls `mountApp`; `main.tsx` is Electron's entry and another shell's entry calls the same function) and uses
web APIs (`fetch`, `navigator.clipboard`, `localStorage`, DOM drag and drop). Every native need goes through `ShellApi` (section 2), every backend need through the Bridge client. It never imports
`electron`, a Node module, or `window.mindattic` directly, and never builds a file path or a socket URL itself.

**Shell.** The process that hosts the renderer and answers `ShellApi`:

| Shell | Built | Hosts the renderer in | Connection to the hosts | Holds the token |
|---|---|---|---|---|
| Electron desktop | yes: `src/main/index.ts` (`createApp` from `@mindattic/electron-main`), `src/preload/index.ts` (the kit preload, `window.mindattic`) | a sandboxed `BrowserWindow` | Electron IPC to main, which relays to UiHost's loopback socket (kit `socketRelay`, renderer side `ipcTransport`) | main only (architecture.md section 3) |
| Tauri desktop | yes: `src/MindAttic.Orchestrator.Tauri` (`src/main.tsx` on the same renderer, `src-tauri/src/lib.rs`); its `ShellApi` is the Tauri kit's `tauriShell` (`@mindattic/tauri-shell`) with deep links added by `src/tauriDeepLinks.ts` (M.ORCH-T4171), on the kit's `builder(Options)` (`mindattic_tauri_main`) | the system webview (WebView2 on Windows) in a Tauri 2 window | Tauri commands and a channel to the Rust shell, which relays to UiHost's loopback socket through the Tauri kit's relay (`tauriTransport` in `@mindattic/tauri-shell`, M.ORCH-T4168, M.ORCH-T4358), and to ChatHost as its `Options::endpoint` for `bridgeFor("chat")` (M.ORCH-T4721); `/term` and `/peer-chat` are the kit's named streams in `Options::streams`, their first frames made by `src-tauri/src/streams.rs` (M.ORCH-T4170, M.ORCH-T4364), and `installMindattic()` puts `openStream` and `bridgeFor` on `window.mindattic`. No `/chat`: ChatHost reaches UiHost itself, as in Electron (M.ORCH-T4178) | the Rust shell only: the Tauri kit's `Backends` (`mindattic_tauri_main`, named in `src-tauri/src/lib.rs`) reads it from the discovery folder, again before each relay connect so a UiHost that took over is followed, or makes it when it starts UiHost (M.ORCH-T4599), and the relay adds it to `session.hello` |
| WPF shell | yes: `src/MindAttic.Orchestrator.WpfShell` (`App.xaml.cs` opens the WPF kit's `WebShellWindow` on the bundle from `src/MindAttic.Orchestrator.WebView`, M.ORCH-T4588); its `ShellApi` is the WebView2 kit's `webview2Shell` (`@mindattic/webview2-shell`) and its own verbs and streams are `OrchestratorWebShell.Register` (`src/MindAttic.Orchestrator.WebShell`, M.ORCH-T4585) | WebView2 in a frameless WPF window, the bundle served from `renderer\` on a virtual host | the kit's WebView2 channel to the host, whose `bridge`, `term` and `chat` streams relay to UiHost's `/ui` and `/term` and to ChatHost (`BridgeRelay`, `ChatHostFinder`; M.ORCH-T4585, M.ORCH-T4719); page side `webviewTransport.ts`, `webviewStreams.ts`, `webviewBridge.ts` | the host only: `Hosting/ShellHost.cs` over the Client's `HostConnection` reads it when it finds or starts UiHost, and the relays add it; the page never sees it |
| Browser | parked (M.ORCH-T3826, T3820); **proposal** | a tab, served by the Gateway | a direct WebSocket to the Gateway, which relays to UiHost and ChatHost on that node | the Gateway; the page holds a short-lived session token (section 4) |
| Mobile | parked (M.ORCH-T3827); design is M.ORCH-T3998; **proposal** | a native app's web view | the same direct WebSocket to the Gateway as the browser | the app's secure storage keeps the paired-device key, never a host token |

**Every frontend stands alone (M.ORCH-T4613).** Each of the four finds UiHost in the same order: `MINDATTIC_UIHOST_EXE`
alone when set; else beside the app, then the installed `<app>\..\UiHost` (Electron also its packaged `resources\backend`);
then, in a dev tree, `MindAttic.Orchestrator.UiHost\bin\{configuration}\net10.0-windows`. Electron's `createApp({ backend })`,
Tauri's `Backend` (`src-tauri/src/lib.rs`) and the .NET frontends' `HostDiscovery.ExeCandidates` (Client) each spell that
order. UiHost, once primary, starts the daemon when none runs (M.ORCH-T4615), so whichever frontend is opened alone also
gets pacing, the hooks' holds and the Gateway. Each frontend is installed in its own folder beside `UiHost\`
(`Electron\`, `WpfShell\`; Tauri M.ORCH-T4192, MAUI M.ORCH-T4191).

The Tauri shell (M.ORCH-T3911) is a second desktop shell around the same renderer; its `ShellApi` is the Tauri kit's `tauriShell`, the kit's `builder(Options)` gives it single instance, window state and UiHost as its backend, and its native calls (M.ORCH-T4132)
are Rust commands (`src-tauri/src/native.rs`). Its Rust side is a thin shell: it finds or starts UiHost as a separate, detached
process and passes frames through; no FFI, no second transport, and it never stops a host. `npm run app:release`
(`scripts/version.mjs build`, M.ORCH-T4166) builds it with `version.ps1`'s vN as the exe's version and in the window title and copies
the one exe to `src-tauri/target/flat`: no installer, no bundled hosts, the system's webview. The WPF shell and the MAUI app host the renderer in WebView2 through `MindAttic.Orchestrator.WebShell`
([wpf-shell.md](wpf-shell.md), [maui.md](maui.md)).

**State at v1101 (live sweeps of 2026-12-08; no test suite was run on this work).**

- Window title. All four frontends read `MindAttic Orchestrator v{N} ({Platform})`: N is the version UiHost reports,
  each shell supplies its name (`Electron`, `Tauri`, `WPF`, `MAUI`). `mountOrchestrator` takes `title { platform, apply }`;
  Tauri's `apply` is `getCurrentWindow().setTitle` (M.ORCH-T4299, 5418ec0f).
- Electron. All 32 routes show content or a proper empty state with no console errors (M.ORCH-T4313, M.ORCH-T4321).
  Fixed in those sweeps: the presence report flood (36eb2a40), command table ordering (13ab3568), the page scrollbar,
  the sidebar scrollers, the login name width, the usage chart width, a terminal following a session another viewer
  sizes (ab42647a), panel modals returning to the page they were opened over (8236cb22) and a right-click on a tab
  selecting it (93c8b2b1). Not built: the Flow graph page (the Flow area shows "The flow graph isn't in this app yet."),
  the Team Wall, CLI tab and tree-row context menus beyond Change Color (M.ORCH-T3597) and the chat pages (the ChatHost
  chain). Open: M.ORCH-T4317, the ticket route does not scroll the ticket into view because the kit tree has no scroll-to.
- Tauri. Same renderer; all 32 routes match Electron (M.ORCH-T4324). The page's CSP allows inline styles
  (`style-src 'self' 'unsafe-inline'`, 66988360). The native interface is bound (1e39ff9b, `src/tauriNative.ts`): host
  instructions, desktop pin, timelapse capture and the admin shell are reported on, on Windows. The tray
  (`src-tauri/src/tray.rs`, M.ORCH-T4173) has WPF's menu and takes `trayDaemon`; closing or minimizing the window hides it
  there. Secondary windows are reported off, because the Tauri webview refuses `window.open`
  (7146e7e0): Dashboard window opens the dashboard in the window and a CLI page leaves out Open in own window. External
  links go to the default browser through the Rust command `open_external`, which takes only an http or https address
  with a host (a880ee16, M.ORCH-T4330). The window is frameless and the kit's `tauriShell` reports window controls, zoom,
  native file dialogs and notifications on (its `shell_capabilities`); native application menus, global shortcuts,
  secondary windows and dropped-file paths are still off and wait on the Tauri kit (M.COMP-T502, M.ORCH-T4571).
  orchestrator:// links route, the start's and each a second start hands over (M.ORCH-T4171); the app registers itself
  for them and at login only while `MINDATTIC_ORCHESTRATOR_TAURI_DEFAULT_UI` is on (M.ORCH-T4177). Open: M.ORCH-T4328,
  About shows "Electron Unknown" (kit).
- WPF shell (read from the code and the git log to M.ORCH-T4719; no test suite was run). The window is the WPF kit's
  WebShellWindow on the shared renderer bundle, registered as Platform `WPF`, so its routes are Electron's (M.ORCH-T4588);
  the title reads `MindAttic Orchestrator v{N} (WPF)` in the window and the in-page title bar (M.ORCH-T4611). Built in the
  host: Open in own window, and closing the main window leaves those open (M.ORCH-T4600, M.ORCH-T4609); a later launch's
  route or orchestrator:// link opens in the page (M.ORCH-T4601); its own WebView2 user data folder (M.ORCH-T4606); the
  page's clipboard reads granted and zoom left to the page's own keys (M.ORCH-T4590); a dropped file's path through
  `dropped_paths` (M.ORCH-T4607); WPF's tray menu, hiding to the tray on close or minimize (M.ORCH-T4531); the chat
  pages' `chat` stream to ChatHost (M.ORCH-T4719); its own exe icon (M.ORCH-T4651). Not built: native application
  menus and global shortcuts (the kit reports them off), a second launch's other arguments (`--quickload-all`, capture,
  replica) and the tray's restart error balloon. The retired native screens are still in the folder until M.ORCH-T4594.
- MAUI. The window is the MAUI kit's WebShellWindow on the shared renderer bundle (`src/MindAttic.Orchestrator.WebView`,
  copied to `renderer\`), with `MindAttic.Orchestrator.WebShell.WinUI` (the WebShell sources built against WinUI's
  WebView2) registered as Platform `MAUI`, as the WPF shell does (M.ORCH-T4589). Not yet like Electron: Open in own
  window (M.ORCH-T4603), deep links from a second launch (M.ORCH-T4604) and the notification unread count (M.ORCH-T4605).

## 2. ShellApi

**Proposal.** One object the renderer gets from the shell at start, typed in the renderer as an interface; each shell
supplies its implementation. Today the only implementation would wrap the kit preload's `window.mindattic`
(`bridge`, `window`, `dialog`, `app`, `desktop`; `@mindattic/electron-bridge/src/preload/api.ts`). Building the seam in
the renderer is M.ORCH-T3901; the lint rule that refuses code reaching around it is M.ORCH-T3920.

| Need | Desktop (Electron) | Browser | Mobile |
|---|---|---|---|
| Main window | the kit's `createApp` window; frameless controls through `window.mindattic.window` (`minimize`, `toggleMaximize`, `close`, `isMaximized`, `onMaximizedChange`) | the tab; window controls hidden | the app's single screen; window controls hidden |
| Secondary windows (pop-out terminal, chat) | **kit gap K4**: main can create windows (`createWindow`) but the renderer has no call to open one | `window.open` of a route on the same origin; a blocked popup falls back to a route in the same tab | none: the route opens in the main screen (`secondaryWindows` off) |
| Tray | `createApp({ menus: { trayMenu } })`, replaced at run time by `desktop.setMenus({ trayMenu, trayToolTip })`; clicks arrive as `desktop.onMenuCommand` with `source: "tray"` | none (`tray` off) | none (`tray` off) |
| Notifications | **kit gap K5**: the kit's permission handler denies the web `Notification` permission and main has no notification call; until then the kit's in-page `NotificationCenter` and `Toast` | the web `Notification` API after the person allows it; in-page toast otherwise | the platform's local notification through the app; push is out of scope |
| File open and save dialogs | `window.mindattic.dialog.openFile` and `saveFile`, returning local paths | `<input type="file">` for open (contents, no path) and a download for save | the platform picker through the app (contents, no path) |
| Clipboard | `navigator.clipboard` (the kit already uses it in `CodeBlock` and `Terminal`); a read needs `clipboard-read` in `createApp({ permissions })` | `navigator.clipboard`, write on a user gesture; read asks the person | the web view's `navigator.clipboard` |
| Deep links (`orchestrator://`) | `desktop.takeDeepLink` and `desktop.onDeepLink`, parsed by main (`createApp({ protocol: "orchestrator" })`, route table M.ORCH-T3750) | the same routes as URL paths on the Gateway's origin, read from `location` | the platform's app link opens the app on the route |
| Open an external link | `<a target="_blank">` or `window.open`; main's navigation lock sends it to the default browser (`shell.openExternal` in the kit's `security/navigation.ts`) | `window.open(url, "_blank", "noopener")` | the system browser through the app |
| File drag and drop | DOM drop events; the renderer gets `File` objects. **kit gap K6**: the sandboxed preload exposes no `webUtils.getPathForFile`, so a drop has no local path | DOM drop: contents, no path | none (`fileDrop` off) |
| Secure storage | not in the renderer: secrets live in Vault and are read by .NET only (architecture.md section 8). The renderer keeps only non-secret per-window state in `localStorage` | the session token lives in memory; the sign-in is the Gateway's cookie | the paired-device key in the platform keystore, held by the app, never by the renderer |
| Window state | saved and restored by main (`windows/windowState.ts`) | the browser's | the platform's |
| Zoom | menu roles `zoomIn`, `zoomOut`, `resetZoom` in the app menu; **kit gap K7**: no renderer call to read or set the zoom factor | the browser's zoom; the page offers none | pinch zoom off; the page's own text-size setting |
| Shortcuts | `createApp({ shortcuts })`, `desktop.shortcuts()`, `desktop.onShortcut`, `desktop.onShortcutFailures`; `global` and `local` scopes | in-page key handlers only (the kit's `useShortcut`); no `global` scope | none beyond a hardware keyboard's in-page keys |
| Connection | `createBridge()` with the default `ipcTransport()` through main's relay to `/ui`; `/term` and `/chat` the same way once main relays them (createApp carries one backend today, see M.ORCH-T3649's commit) | **proposal**: `webSocketTransport(browserBridgeUrl())` with `browserSessionToken()` (both in the kit's Bridge) to the Gateway, which relays to the node's UiHost and ChatHost | the same as the browser, against the paired node's Gateway |
| Host instructions (`HostInstruction` in the contract: `openFile`, `revealFile`, `openTicket`, `openTicketsApp`, `openRoadmap`, `showCommitProjects`, `showCommitAll`) | carried out by the shell: open or reveal a local file, open Tickets Desktop or an `orchestrator://` route | `openTicket` and the roadmap as routes or a Tickets web link; `openFile` and `revealFile` unavailable (`localFilePaths` off) | as the browser |

**Rules for the table.**

- A row the shell cannot answer is not a runtime error: its capability flag (section 3) is off and the page hides the
  control. A page never calls a `ShellApi` member whose flag is off.
- `ShellApi` carries native things only. Anything the backend can answer (a file's contents in a repo, a ticket, a
  setting) is a contract method, so all shells get it for free.
- No token, secret or socket URL crosses into the renderer in any shell.

## 3. Capabilities

**Proposal.** `ShellApi.capabilities`, a fixed record of booleans read once at start. Pages and contributions read it
to hide what the shell lacks; none of them checks which shell it is in.

| Flag | Desktop (Electron) | Browser | Mobile | Hides when off |
|---|---|---|---|---|
| `tray` | on | off | off | tray settings, "hide to tray" |
| `desktopPin` | on | off | off | the pin toggle |
| `virtualDesktops` | on (Windows only) | off | off | move-to-desktop and per-desktop layout items |
| `timelapse` | on (screen capture is a local process) | off | off | the timelapse page and its controls |
| `localFilePaths` | on | off | off | `openFile`, `revealFile`, paths in dialogs and drops, "open folder" items |
| `secondaryWindows` | on once kit gap K4 is closed (Tauri reports off) | on (popups) | off | pop-out buttons |
| `globalShortcuts` | on | off | off | shortcut rows with `global` scope |
| `nativeNotifications` | on once kit gap K5 is closed | on after the person allows it | on | the notification sound and "notify me" options fall back to toasts |
| `fileDrop` | on | on (contents only) | off | drop targets |

**What the WPF shell reports.** The WebView2 kit's `shell_capabilities` (`WebShellHost` in
`MindAttic.Components.WebView2.Host`): `windowControls`, `fileDialogs`, `deepLinks`, `zoom`, `secondaryWindows` and
`notifications` (Windows toasts, the shell being built for `net10.0-windows10.0.19041.0`) on; `nativeMenus`,
`globalShortcuts` and `droppedFilePaths` off. The Orchestrator's own `native_capabilities` (`OrchestratorWebShell`):
`hostInstructions`, `desktopPin`, `timelapse`, `adminShell`, `appBuild` and `droppedPaths` on, and `trayDaemon` on
because the shell has a tray. The MAUI app registers the same `OrchestratorWebShell`.

A flag is a fact about the shell, not a setting; the person does not change it. A shell that gains a feature turns its
flag on, and nothing in the pages changes.

**The backend's OS (M.ORCH-T3956, M.ORCH-T4644).** A feature can need both the shell and the OS the backend runs on. UiHost's
`host.info` carries `capabilities`, the Windows-only features its OS has: `registry`, `virtualDesktops`, `desktopPin`,
`timelapse`, `pagefile` and `windowHygiene`, all six on Windows and none on macOS or Linux. The renderer shows such a feature
only when the shell flag is on and `hasCapability(host.info, name)` is true (`src/renderer/hostInfo.ts`); the desktop pinner
and the timelapse recorder already check both.

## 4. What the kit must give

The kit (`MindAttic.Components/docs/electron/ARCHITECTURE.md`, section 2) promises that "the React renderer talks only
to the Bridge client, which has two transports: Electron IPC to the local socket (desktop) and a direct WebSocket from
the browser (web)". Part of that exists. Nothing in MindAttic.Components is changed here; each gap is named for the
kit's window under M.COMP-T484.

| Gap | What is there | What is missing |
|---|---|---|
| K1. Browser session endpoint | Bridge client: `webSocketTransport`, `browserBridgeUrl` (`/bridge` on the page's origin), `browserSessionToken` (`POST /bridge/session` with the sign-in cookie, single-use token). Host: `ElectronHostOptions.AllowedOrigins` and an origin check in `HostSocketEndpoint` | the .NET Host serves no `/bridge/session` endpoint, so a browser cannot get a token; and a way for a gateway in front of the Host (the Orchestrator's Gateway) to issue it for a signed-in user |
| K2. Web build preset | `@mindattic/electron-build`'s Vite presets for main, preload and renderer (renderer target `chrome130`, loaded from `dist/renderer` by main) | a web preset: a static bundle with a configurable base path, a browser target list, the CSP as response headers instead of main's, no preload, and an output the Gateway (or any ASP.NET host) can serve |
| K3. Shell-neutral API | `window.mindattic` (`bridge`, `window`, `dialog`, `app`, `desktop`), Electron-only; the React kit's dialogs service and TitleBar call it directly | a `ShellApi` interface with capability flags (sections 2 and 3) in the kit, with the Electron implementation over the preload and a browser implementation over web APIs, so the kit's own controls stop reaching for `window.mindattic` and every app shares one seam |
| K4. Secondary windows | `createWindow` in `@mindattic/electron-main` | a preload call to open a window on a route and to know which window a page is in |
| K5. Notifications | the permission handler denies everything not listed | a main-process notification call through the preload (title, body, click routes to a deep link) |
| K6. Dropped file paths | sandboxed preload, no Node in the renderer | `webUtils.getPathForFile` exposed through the preload, behind the `localFilePaths` capability |
| K7. Zoom | menu roles only | get and set the zoom factor from the renderer, saved with the window state |
| K8. More than one backend | `createApp({ backend })` supervises one backend; the renderer has one Bridge | a second supervised backend (ChatHost beside UiHost) and a Bridge per backend, so `/chat` reaches the renderer the same way `/ui` does (noted on M.ORCH-T3649) |

Until K3 lands, M.ORCH-T3901 builds the Orchestrator's seam as one renderer module that wraps `window.mindattic`; the
module is the only file allowed to touch it, and it is replaced by the kit's when the kit ships one.

## 5. The rule for renderer tasks

Paste into the Rules of every renderer task under this epic:

```text
- Renderer code is plain web code: no import of electron, node:* or a Node package, and no window.mindattic outside the ShellApi module.
- Every native need goes through ShellApi (docs/electron/frontends.md section 2); hide a control whose capability flag is off.
- Every backend need is a contract slice or method; no socket URL, token or local path is built in the renderer.
```
