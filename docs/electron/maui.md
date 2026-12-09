# MAUI + Blazor Hybrid frontend

`MindAttic.Orchestrator.Maui.exe` is the third Orchestrator frontend, beside Electron + React and the Tauri 2 shell. It is
a .NET MAUI app that shows Blazor pages in a BlazorWebView. It is a second UI over the same backend, not a second backend
(feature M.ORCH-T3927; owner direction 2026-12-07, M.ORCH-T3807).

**State today: a scaffold that connects.** `src/MindAttic.Orchestrator.Maui` and `src/MindAttic.Orchestrator.Blazor`
exist and build (M.ORCH-T4182): one window hosting a BlazorWebView on a `Routes` component that renders nothing yet. The
app finds or starts UiHost and keeps a connection to it (M.ORCH-T4203), and the library's client reads that connection
into slices, calls and events (M.ORCH-T4204). The window title reads `MindAttic Orchestrator v{N} (MAUI)`, N from the
connected UiHost's version (M.ORCH-T4299); before a UiHost answers it is `MindAttic Orchestrator (MAUI)`. The app writes
a log file (M.ORCH-T4329). The root component renders nothing, so no page watches a slice and none is subscribed or
received (M.ORCH-T4331, seen live at v1101: the page's `#app` root was empty). `tests/MindAttic.Orchestrator.Blazor.Tests` builds with bUnit and one test
that renders `Routes` (M.ORCH-T4183), and holds the tests of the app's host finding (M.ORCH-T4287; written, not run), whose `Hosting` files are in
`MindAttic.Orchestrator.Client` (M.ORCH-T4359) and so reach it by reference. The library compiles
the generated contract types by link (M.ORCH-T4185). There are no pages, and the kit the pages need,
`MindAttic.Components.Maui` (M.COMP-T503), is not built.
This document says what the app is decided to be; each section marks what is built and what is planned. Nothing in it is a
promise that a task has landed.

## What it is

| Part | Path | What it holds | Task |
|---|---|---|---|
| MAUI app | `src/MindAttic.Orchestrator.Maui` | the window, the BlazorWebView, finding and starting the hosts, the window title, the log file | M.ORCH-T4182, T4203, T4299, T4329 |
| Blazor library | `src/MindAttic.Orchestrator.Blazor` | the pages (Razor class library), the typed client, the generated contract types | M.ORCH-T4182, T4185, T4204 |
| Test project | `tests/MindAttic.Orchestrator.Blazor.Tests` | bUnit tests of the components | M.ORCH-T4183 |
| Kit | `MindAttic.Components.Maui` (another repo) | every control a page uses | M.COMP-T503 |

The library compiles the generated C# contract types and does not reference Core (M.ORCH-T4185). The app holds no
dashboard logic: what a page shows is a contract slice, and what it does is a contract method. The slices and `cmd.*`
methods are the ones Electron uses ([protocol.md](protocol.md)).

## How it attaches to the backend

The app does not start a backend of its own. It uses the same headless hosts as the other frontends
([architecture.md](architecture.md) sections 2 to 5).

```text
+------------ MindAttic.Orchestrator.Maui.exe -------------------------+
| .NET host (MAUI)                                                     |
|   window, tray, shortcuts                                            |
|   finds or starts UiHost; the only holder of its token               |
| BlazorWebView (Razor pages from the kit)                             |
|   xterm.js for the terminal, through JS interop                      |
+----------------------------------------------------------------------+
       :                                    :                           
       : ws://127.0.0.1:<port>/ui           : ws://127.0.0.1:<port>/chat
       : JSON-RPC 2.0 + token, /term binary : JSON-RPC 2.0 + token      
       v                                    v                           
+------------------------------+     +---------------------------------+
| UiHost (.NET)                |     | ChatHost (Node)                 |
|   DashboardModel (Core)      |     |   Claude Agent SDK              |
|   slices, patches, cmd.*     |     |   one query per chat            |
+------------------------------+     +---------------------------------+
       :                                                                
       : relay attach                                                   
       v                                                                
+----------------------------------------------------------------------+
| TermHost (ConPTY, one per                                            |
| hosted CLI; outlives the UI)                                         |
+----------------------------------------------------------------------+
```

- **Same sockets, same hello.** The app connects to UiHost's `/ui` and `/term` and to ChatHost's `/chat` over loopback
  WebSocket JSON-RPC 2.0, sending `session.hello` first with the protocol version and the token. The discovery files
  (`uihost.json`, `chathost.json`) and the token files are those of architecture.md section 3.
- **Start or reuse (built, M.ORCH-T4203).** The Client library's `Hosting/HostConnection` (M.ORCH-T4359) does what architecture.md section 4 gives Electron
  main: it reads `uihost.json` and `uihost.token`, checks the token against the file's hash, and reuses a live UiHost
  when `session.hello` (role `maui`) answers. Otherwise it starts the exe detached with a fresh token in
  `MINDATTIC_UIHOST_TOKEN`, so UiHost outlives the app. The exe is searched in Electron's order: `MINDATTIC_UIHOST_EXE`
  alone when set, else beside the app, the installed `..\UiHost`, then UiHost's dev `bin` (this build's configuration
  first). It checks UiHost's process and, when that is gone, finds or starts it again with backoff, stopping after too
  many losses in a short time. A second frontend or a second window is handled by the host's named mutex, as for
  Electron. Only UiHost is handled; ChatHost is planned.
- **Its waits are settings.** `Hosting/BackendOptions`, made with the frontend's name (`maui`), holds the hello timeout, the discovery wait and poll, the process
  check, the backoff and the crash-loop limit, with the Electron kit's defaults. Each is overridden by an environment
  variable `MINDATTIC_{NAME}_<SETTING>`, the app's `MINDATTIC_MAUI_<SETTING>` (for example `MINDATTIC_MAUI_HELLOTIMEOUTMS`). They are not Vault settings: the app
  does not reference Core, and Electron's are the kit's defaults too.
- **A log file (built, M.ORCH-T4329).** `Hosting/FileLogProvider` is a minimal `ILoggerProvider` that appends one line per
  entry to `BackendOptions.LogPath`, `{name}.log`, so `%LOCALAPPDATA%\MindAttic\Orchestrator\maui.log`, beside UiHost's discovery file
  (`MINDATTIC_MAUI_LOGPATH` names another). A file larger than `LogMaxBytes` (5 MB, `MINDATTIC_MAUI_LOGMAXBYTES`) when the
  app starts is set aside as `.1`. It is not Core's `MindAttic.Log` sink, because the app references no Core. The host
  connection logs its steps, and the client logs each `state.snapshot` as `Slice {Path} received (seq {Seq})`, path and
  seq only; the token is not written.
- **Connection state for the pages.** `HostConnection` is a singleton service: `State` (Idle, Starting, Running,
  Restarting, Down), `Endpoint`, `LastError` and a `StateChanged` event. No page reads it yet.
- **The pages' client (built, M.ORCH-T4204).** `MindAttic.Orchestrator.Client` (M.ORCH-T4361) holds `OrchestratorClient` and
  `SliceStore`, registered by `AddOrchestratorClient`. The app gives them an `IHostLink` (`HostConnection`): the
  socket hello was already answered on, never the token. The client reads the socket, sends calls
  (`CallAsync<TResult>(method, params)`) and hands out the host's events (`On(name, handler)`). A page watches a state
  path with `Watch(path, changed)` and reads it with `Slice<T>(path)`; the first watcher sends `state.subscribe`, the
  last one leaving sends `state.unsubscribe`, and a watcher is told of changes at most once per `UiPatchBatchMs`
  (16). `state.snapshot` and `state.patch` (RFC 6902, applied in `SliceStore`) keep the value; a patch that skips a
  seq asks for a fresh snapshot. A host error is a `HostCallException` with the protocol's code; `Refused` (1004) carries
  the message to show as is, and a call not answered in `RequestTimeoutMs` (30 s) is cancelled. Both waits are
  `BackendOptions` settings. The types are the generated contract records (`MindAttic.Orchestrator.Ui.Contract`:
  `TabsSlice`, `CmdTabCloseParams`, `OrchestratorStatePaths`, `OrchestratorMethodNames`), which the library's project
  links from `src/MindAttic.Orchestrator.Core/Ui/Contract/Orchestrator.Contract.g.cs`, where the generator writes them;
  `Host/ContractJson` holds the one JSON setting, the same as UiHost's (M.ORCH-T4185; its tests written, not run).
- **A dropped socket.** When the client's read ends while UiHost's process lives, `HostConnection` goes to Restarting
  and finds the host again with the same backoff; calls in flight fail with HostUnavailable (1001). On the new socket
  the client sends `state.resume` with the epoch and each held slice's seq, and subscribes the rest afresh.
- **Not from the kit yet.** The ticket wanted the client over the MAUI kit's protocol client and its tests on the kit's
  `ElectronTestHost`. The kit has no MAUI client (M.COMP-T503), so the client and the patching are in the library and
  move to the kit when it has them. Its tests are not written (M.ORCH-T4183 makes the test project first).
- **Written here, meant for the kit.** The ticket wanted this from the MAUI kit's host client. The kit does not exist
  (M.COMP-T503), so the code is in the app and moves to the kit when the kit has a host client.
- **The token stays in .NET.** `HostConnection` reads the token file and sends it in `session.hello`. It is not logged,
  not in the socket's address and not readable from the service. The token never enters the web view: a Razor page
  reaches the host through the library's typed client (M.ORCH-T4204), not through a socket or a token of its own.
  This mirrors "the token stays in main" for Electron.
- **No CLI runs in the app.** A CLI runs in TermHost (a terminal) or ChatHost (a Claude chat). The app attaches to its
  stream and sends input. Closing the app stops no CLI and no turn, and no CLI depends on a UI thread (M.ORCH-T3807).
- **Terminals.** The terminal page is xterm.js in the web view, fed through JS interop from UiHost's `/term` socket
  (M.ORCH-T3927, vertical slice M.ORCH-T4139). The kit's terminal component is part of M.COMP-T503.
- **Remote CLIs and the mesh** are reached through this node's UiHost and Gateway only, as for the other frontends
  (architecture.md section 9). The app never talks to another node.

## Side by side with Electron and WPF

- Both `MindAttic.Orchestrator.Electron.exe` and `MindAttic.Orchestrator.Maui.exe` install side by side, each in its own
  folder, and can run at the same time against the one installed UiHost and ChatHost (M.ORCH-T4191; both run against
  one UiHost at once). A change in one shows in the other, because both read the same slices.
- The WPF dashboard stays until it is retired and takes nothing new (M.ORCH-T3807, [wpf-freeze.md](wpf-freeze.md)).
- `run.ps1` builds and checks the MAUI app and its library (M.ORCH-T4186); a mesh deploy ships it to every Windows node
  (M.ORCH-T4193). Both are planned.

## UI comes only from the MAUI kit

Every control on a page is a Razor component from `MindAttic.Components.Maui` (M.COMP-T503). The app has no one-off
controls of its own. When a page needs a control the kit lacks, that is a note for the MindAttic.Components window and a
requires link, and the page waits. The list of what each page needs is [maui-parity.md](maui-parity.md) (M.ORCH-T4202).

## Order of work

1. The scaffold, contract types and test project (story M.ORCH-T4138; this document is one of its tasks).
2. A vertical slice (story M.ORCH-T4139): connect to UiHost, the tabs slice, one live terminal, one Claude chat page,
   the pacing and usage readout.
3. A measured comparison with Electron in `docs/electron/shell-comparison.md`: installer size, cold start, idle and
   12-CLI RAM and CPU, terminal throughput. That file is planned; it does not exist yet.
4. The rest to parity: Code (M.ORCH-T4141), Tickets (T4142), Flow (T4143), settings and dialogs (T4144), windows, tray
   and shortcuts (T4145), builds and install (T4146), and the whole working together (T4147).

The stress test (M.ORCH-T3944) decides which frontends stay.

## Limits

- **No Linux desktop target.** .NET MAUI has no Linux desktop target, so the MAUI app does not run on Linux or on a
  Raspberry Pi. Linux and Raspberry Pi are served by the Electron app and the Tauri app. The backend itself is
  cross-platform ([cross-platform.md](cross-platform.md)); only this frontend is not.
- **Targets.** The first build is Windows (M.ORCH-T4182). macOS through MAUI's Mac Catalyst target is not planned in any
  task yet.
- **Blocked on the kit.** No page can be built until the MAUI kit has the control it needs. M.COMP-T503 is open.
- **A second UI codebase.** Pages are written again in Razor, not shared with the React renderer. Parity is checked
  against the same list as Electron, row by row.
- **Not resource intensive.** The hosts own the work. The app attaches to streams, polls nothing where a slice or an
  event exists, and can close without stopping a CLI.
- **Phone and web.** Phone access is still RDP into the node (architecture.md section 8). The web build and the Android
  and iPad apps are parked.

## Related

[architecture.md](architecture.md) (processes, discovery, security), [protocol.md](protocol.md) (the wire),
[frontends.md](frontends.md) (the Electron and Tauri shell layers; MAUI is outside it), [parity.md](parity.md) (the WPF
checklist), [maui-parity.md](maui-parity.md) (the MAUI page list).
