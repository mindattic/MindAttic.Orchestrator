---
layer: design
status: living
ticket: M.ORCH-T3642
---
# Electron desktop UI: architecture

Epic M.ORCH-T3575 (Electron desktop UI), feature M.ORCH-T3578, story M.ORCH-T3579. Owner-approved plan, 2026-12-07.

**Direction, owner 2026-12-07 (M.ORCH-T3807 and its notes; the latest note wins).**

- **One backend, several frontends.** The backend is .NET and headless: UiHost, ChatHost, the Gateway, CliHost and
  the Daemon over Core. It is not rewritten for any frontend. It also talks to SQL Server on a web server (tickets and
  the UI replica store).
- **A desktop app, not a web app.** The CLIs need direct terminal access, so the product is a desktop app on Windows,
  macOS and Linux (M.ORCH-T3824). A Linux run of the core proves it is platform-agnostic (M.ORCH-T3934). The web build
  (M.ORCH-T3826) and remote browser and phone clients (M.ORCH-T3820) are parked; the Android and iPad apps
  (M.ORCH-T3827) need the remote-client path and wait with it.
- **Four frontends, one renderer, one backend (M.ORCH-T4578, 2026-12-09):** Electron, `MindAttic.Orchestrator.Electron.exe`
  (M.ORCH-T3575); Tauri 2 (M.ORCH-T3911); the WPF shell, `MindAttic.Orchestrator.WpfShell.exe` (M.ORCH-T4333); and the MAUI
  app, `MindAttic.Orchestrator.Maui.exe` (M.ORCH-T3927). All four host the same React renderer, so they are
  indistinguishable by construction; each shell supplies only its window and native calls ([frontends.md](frontends.md)).
  Each stands alone: opened by itself it finds or starts UiHost, which starts the daemon (M.ORCH-T4613). A stress test
  (M.ORCH-T3944) compares them.
- **UI only from the kits.** The renderer's UI is built only from the Electron React kit in MindAttic.Components; each
  shell's window is its platform's shell kit (Electron, Tauri M.COMP-T502, WebView2 for WPF and MAUI). No app-local one-off
  controls.
- **CLIs are headless.** A CLI never runs inside a frontend process and never depends on a UI thread. It runs in its own
  host (CliHost for terminals, ChatHost for Claude chats); a frontend attaches to its streams and sends input, and can
  close without stopping anything (section 9).
- **Three top-level tabs** (M.ORCH-T3828): Code, the existing dashboard; Tickets, the full tickets app with the nested
  hierarchy visualised (M.ORCH-T3822); and Flow, a live health dashboard of data flow, open CLIs and pipes
  (M.ORCH-T3821).
- **WPF is frozen and retired, not kept** (M.ORCH-T3817, T3819). No new WPF development. The WPF dashboard, renamed
  `MindAttic.Orchestrator.Wpf.exe` (M.ORCH-T3576), runs only until parity is verified on both nodes (M.ORCH-T3632) and
  the owner signs off; then its projects leave the build (M.ORCH-T3829; history keeps the code). Section 10.
- **Only the Orchestrator changes framework for now.** Other repos' apps stay as they are.

The rest of this document describes the Electron frontend and the backend it shares with the other two: which
processes exist, who starts whom, how long each lives, how they find and authenticate each other, what goes over each
socket, where they log and what happens when one fails. Which service owns each fact (logins, running CLIs, their windows, pacing, claims) and the
contract the others read it by is [SERVICES.md](../SERVICES.md). The wire format is in [protocol.md](protocol.md); the mesh
transport that replaces the Tailscale dependency is in [mesh-transport.md](mesh-transport.md). The design docs still to
come are listed in section 12.

## 1. What comes from the kit and what the Orchestrator owns

The generic plumbing is the shared Electron kit, `MindAttic.Components.Electron.*`
(`MindAttic.Components/docs/electron/ARCHITECTURE.md`, MAT-T587). The Orchestrator does not write its own copy of any of
it. Anything generic it finds missing is added to the kit first, then used.

| From the kit | Package | Used for |
|---|---|---|
| Backend socket, per-start token, discovery file, method registry, state store that diffs into patches | `MindAttic.Components.Electron.Host` (NuGet) | UiHost's `/ui` endpoint (M.ORCH-T3643, T3645, T3646) |
| JSON-RPC 2.0 framing, `session.hello`, timeouts, cancellation, snapshot/patch with revs, resume, backoff, typed client, preload, contract generator | `@mindattic/electron-bridge` | Both sockets, the preload API, `contract.ts` codegen (T3644, T3649, T3719) |
| `createApp`: single instance, `orchestrator://` registration, window state, tray and menus, shortcuts, backend start-or-reuse and supervision, crash dumps, logging, secure defaults | `@mindattic/electron-main` | Electron main (T3647, T3650, T3664, T3717) |
| Controls (one `Button`, TreeView, TabStrip, Modal, Toast, Terminal, MarkdownView, CodeEditor, DataGrid ...) and hooks (`useHostState`, `useHostCall`, `useHostEvent`) | `@mindattic/electron-react` | Every page |
| App frame, routing, command palette, About and Settings pages, connection banner, contributions | `@mindattic/electron-shell` | The main window (T3721) |
| Tokens and themes | `@mindattic/electron-tokens` | Orchestrator theme and variants (T3648) |
| Vite, tsconfig, ESLint, electron-builder, `vN` version | `@mindattic/electron-build` | Build and release (T3712) |
| Playwright fixtures, fake Host | `@mindattic/electron-testing` | Smoke tests (T3761), run only on `/test` |

The Orchestrator owns:

- **ChatHost** (`src/MindAttic.SideBar.ChatHost`): the Claude Agent SDK engine. It speaks the kit's envelope and
  hello, but its sessions, events, transcripts and launch rules are the Orchestrator's.
- **DashboardModel** (`src/MindAttic.SideBar.Core/Ui/Dashboard`): the UI-neutral model of everything the WPF
  dashboard shows and does, extracted from the WPF view models one area at a time (M.ORCH-T3594). WPF and UiHost both
  hold one.
- **The Orchestrator UI contract** (`Core/Ui/Protocol` and the generated `contract.ts`): its slices, `cmd.*` methods,
  `chat.*` methods and events.
- **The pages**: shell contributions, sidebar, tabs, chat page, terminal page, panels and dialogs.
- **The mesh transport** (M.ORCH-T3616) and the Gateway's chat routes (M.ORCH-T3711).

## 2. Processes

Each part runs under its own name (M.ORCH-T4955): the dashboard is SideBar's, `MindAttic.SideBar.Electron.exe`; the engine
below it keeps the Orchestrator's names for good, `MindAttic.Orchestrator.UiHost.exe`, `.ChatHost.exe`, `.CliHost.exe`,
`.Daemon.exe`, `.Gateway.exe` and `.Rendezvous.exe`, with the Orchestrator's data folders. The source projects are all
`src\MindAttic.SideBar.*`. The Tauri, WPF shell and MAUI rows below are the archived Orchestrator's and kept its names.

```text
+---------------------- MindAttic.SideBar.Electron.exe ----------------------+
| Electron main (@mindattic/electron-main)                                |
|   windows, tray, sidebar:// links, single instance, logs                   |
|   starts or reuses UiHost and ChatHost; the only holder of their tokens |
| preload (window.mindattic: typed IPC, no Node in the renderer)          |
| renderer (React, sandboxed): shell, sidebar, panels, chat, terminals    |
+-------------------------------------------------------------------------+
       :                                    :                              
       : ws://127.0.0.1:<port>/ui           : ws://127.0.0.1:<port>/chat   
       : JSON-RPC 2.0 + token, /term binary : JSON-RPC 2.0 + token         
       v                                    v                              
+------------------------------+     +------------------------------------+
| UiHost (.NET, kit Host)      |     | ChatHost (Node single exe)         |
|   DashboardModel (Core)      |     |   one Agent SDK query() per chat   |
|   state slices and patches   |     |   the login's own claude.exe       |
|   cmd.* methods, /term       |     |   transcripts and resume           |
|   log.write -> OrchestratorLog <---+   log.write, chat.launchEnv        |
+------------------------------+     +------------------------------------+
       :                                    :                              
       : relay attach, app bus, settings,   : Gateway /chats for peers     
       : MeshUiReplica, Tickets.db          :                              
       v                                    v                              
+------------------------------+     +------------------------------------+
| CliHost (ConPTY, one per    |     | Gateway (7443, TLS)                |
| hosted CLI; outlives the UI) |     |   /sessions, /chats, /mesh/*       |
| Daemon and Core services     |     |   peers: Tailscale HTTP today,     |
|                              |     |   MindAttic transport (QUIC) next  |
+------------------------------+     +------------------------------------+
```

(Drawn through the shared aligner, `MindAttic.Helpers.Ascii.Tool`. The Gateway calls ChatHost, not the other way round.)

| Process | Exe | Started by | Instances | Lifetime | Listens on |
|---|---|---|---|---|---|
| Electron main | `MindAttic.SideBar.Electron.exe`, productName `MindAttic SideBar`, its own Electron profile | the person (shortcut, logon autostart once default, `sidebar://` link; `orchestrator://` links still open) | one per Windows user session (single-instance lock; a second start hands its args to the first and exits) | until Quit from the tray or menu; closing the last window hides to the tray | nothing |
| Renderer | (Electron child) | Electron main, one per window | one per window | the window's; a crash is reloaded by main | nothing |
| UiHost | `MindAttic.Orchestrator.UiHost.exe` | Electron main, detached; or reused | one per machine and Windows user | survives renderer reloads and main restarts; exits `UiHostIdleExitMinutes` (Vault setting, default 10) after its last client disconnects | `127.0.0.1:<free port>`, paths `/ui` and `/term` |
| ChatHost | `MindAttic.Orchestrator.ChatHost.exe` (Node single-executable application) | Electron main, detached; or reused; the Gateway may also start it for a peer's chat | one per machine and Windows user | outlives the UI like CliHost: never exits while a chat is open or a turn is running; with no open chats and no clients it exits after `ChatHostIdleExitMinutes` (default 10) | `127.0.0.1:<free port>`, path `/chat` |
| claude.exe | the login's own Claude Code | ChatHost through the SDK (`pathToClaudeCodeExecutable`) | one per open chat | the chat's; ended by `chat.close`, ChatHost exit, or an SDK error | stdio to ChatHost only |
| CliHost | `MindAttic.Orchestrator.TermHost.exe` | the daemon only, through the Engine API's `engine.cli.start` (M.ORCH-T5044, T5045, T5047) | one per CLI | outlives every UI: a SideBar or UiHost crash or restart never stops it, and a redeploy never does (ORCH-LAW-8) | its pipe `mindattic-term-<user>-<id>` |
| Daemon, Gateway | `.Daemon.exe`, `.Gateway.exe` | as today | as today | as today | the daemon also serves the Engine API at `127.0.0.1:<free port>/engine` (docs/SERVICES.md 1a, M.ORCH-T5042) |

**Frontends.** The diagram and table show the Electron frontend. The other three take the place of the top box and attach
to the same UiHost sockets with the same hello; nothing below the top box changes.

| Frontend | Exe (installed in) | UI | Shell kit (MindAttic.Components) | Ticket |
|---|---|---|---|---|
| Electron | `MindAttic.SideBar.Electron.exe` (`Electron\`) | the React renderer | Electron kit | M.ORCH-T3575 |
| Tauri 2 | `MindAttic.Orchestrator.Tauri.exe` (`Tauri\`) | the same renderer in the system's WebView2; the Rust shell relays to UiHost | Tauri kit (M.COMP-T502) | M.ORCH-T3911 |
| WPF shell | `MindAttic.Orchestrator.WpfShell.exe` (`WpfShell\`) | the same renderer in WebView2 | WPF WebShell kit | M.ORCH-T4333, T4578 |
| MAUI | `MindAttic.Orchestrator.Maui.exe` (`Maui\`) | the same renderer in WinUI's WebView2 | MAUI WebShell kit | M.ORCH-T3927, T4578 |

More than one frontend can run at the same time on one machine, and the WPF dashboard beside them until it is retired
(section 10). All read the same DashboardModel state from Core services and the mesh replica, so a change in one shows
in the others. The stress test (M.ORCH-T3944) decides which frontend stays.

**The words for a CLI** (owner, 2026-12-13, M.ORCH-T4925). Three pieces, each with one job; none of them is inside
another's process.

| Word | What it is | Its job | Code |
|---|---|---|---|
| **CLI** | the program itself (claude.exe, codex, a raw shell) on a pseudo-terminal, under its own CliHost, started detached by the daemon (UiHost asks through `engine.cli.start`) | the work; it runs headless whether or not anything shows it, and outlives every UI | `EngineCliOwner` over `TermLauncher.Start` (Core), `MindAttic.Orchestrator.TermHost` |
| **bridge** | UiHost's `/term` socket, one per page, joined to the CliHost's pipe as one of its viewers | carries the CLI's console output out and typed input in, and nothing else; a peer machine's CLI comes through `PeerTabStream` | `UiHost/Term/TermSocket.cs`; Electron main relays it (`shared/termWire.ts`) |
| **CLIProxy** | the page a frontend shows for a CLI: its screen drawn as Windows Terminal draws it (xterm on WebGL, Cascadia Mono 12pt, the repo's MindAttic-<repo> scheme, M.ORCH-T5028) and an input box under it that sends every key as it is pressed (each key, and what the screen sends by itself, in [terminal-keys.md](terminal-keys.md)), with the login's usage strip under that | renders what the bridge carries and sends what is typed; it never starts, hosts or owns the CLI | `renderer/terminal/BridgePage.tsx`, `termConnection.ts` |

When the owner says "the CLI" about what Orchestrator shows, that is the CLIProxy; the responsibilities stay as the table
puts them. Messages typed into a CLI from outside a page (`orchestrator send`, the prompt queue) also go in through CliHost's
pipe as a viewer (`TermSendKeys`), never through a frontend. A chat (ChatHost, section 6) is not a CLI and has no CLIProxy.

**Platforms** (M.ORCH-T3824). The backend and the desktop app run on Windows, macOS and Linux. What this document
states in Windows terms is the Windows case of a per-platform seam, fixed by
[cross-platform.md](cross-platform.md) (section 12):

- "Windows user session" and "Windows user" read as the signed-in OS user.
- `%LOCALAPPDATA%\MindAttic\Orchestrator\` is the per-user application data folder of the OS.
- CliHost hosts a CLI on ConPTY on Windows and on a Unix pseudo-terminal elsewhere (M.ORCH-T3843).
- User-only ACLs and DPAPI become user-only file modes, the Keychain and the Linux secret service (M.ORCH-T3844).
- Named mutexes, logon autostart and the Daemon's and Gateway's scheduled tasks have launchd and systemd counterparts
  (M.ORCH-T3847).
- The core is proven on Linux by building and running it there, not by inference (M.ORCH-T3934).

## 3. Discovery and authentication

Folder: `%LOCALAPPDATA%\MindAttic\Orchestrator\`.

| File | Written by | Contents |
|---|---|---|
| `uihost.json` | UiHost after it binds | `{ "pid", "port", "protocolVersion", "startedAt", "exe", "build": "vN", "tokenFile", "tokenSha256" }` |
| `chathost.json` | ChatHost after it binds | same shape |
| `uihost.token`, `chathost.token` | the same process, before the discovery file | 32 random bytes from the OS CSPRNG, base64url, one line |

Rules:

- **Loopback only.** Both hosts bind `127.0.0.1` and refuse any connection whose remote address is not loopback. Neither
  is reachable from the LAN or the mesh; remote use goes through the Gateway (section 8).
- **A new token every start.** The token file's ACL is set to the current Windows user only (inheritance removed,
  SYSTEM and Administrators not added) before the token is written. The discovery file never holds the token, only its
  path and SHA-256, so a reader can check the token file was not swapped.
- **The token stays in main.** Electron main reads it and sends it in `session.hello`. The renderer never sees it: the
  preload exposes calls and subscriptions, not the socket or the token.
- **Hello first.** The first frame on any socket must be `session.hello` with the token and protocol version. A wrong
  token closes with WebSocket code 4401; an unsupported protocol version closes with 4426 and the version the host
  speaks, so main can say "UiHost is vN, this app needs vM" instead of looping. Any other first frame closes with 4400.
  Hello must arrive within 5 s.
- **Atomic writes.** Token and discovery files are written to a temp name and renamed. A host deletes its discovery file
  on clean exit; a stale file is detected by its pid not running or its hello failing.

## 4. Start-or-reuse and supervision

Electron main does the same for UiHost and ChatHost, through `@mindattic/electron-main`'s backend supervisor:

1. Read the discovery file. If it exists, its pid is alive and is the expected exe, read the token, open the socket and
   send `session.hello`. On success, reuse it.
2. Otherwise start the exe detached (no console, its own process group, not a child Job of Electron, so it survives
   main) with `--parent-pid` for logging only. Wait up to `BackendStartTimeoutSeconds` (default 15) for a new
   discovery file whose `startedAt` is after the start, then hello.
3. Two Electron windows or the WPF app racing to start the same host: each host takes a named mutex
   (`Local\MindAttic.Orchestrator.UiHost`, `...ChatHost`) before binding. The loser exits 0 at once; the racing client
   goes back to step 1.
4. Health: main pings every 15 s (WebSocket ping); 30 s without a pong is a failure.
5. On a failure or a closed socket main reconnects with jittered backoff (0.5 s doubling to 10 s). If the pid is gone it
   restarts the host. After 5 restarts in 10 minutes it stops restarting and the shell shows the connection banner with
   the log path and a Retry button (M.ORCH-T3717).
6. On reconnect the Bridge resumes subscriptions from the last rev or seq it holds; a host that can't serve that point
   sends a fresh snapshot (protocol.md section 4).
7. Quit stops neither host. UiHost leaves on its own once idle; ChatHost keeps open chats alive.

Other failures:

| Failure | What happens |
|---|---|
| Renderer crashes or hangs | Main reloads the window; the page re-subscribes and rebuilds from snapshots. No state lives only in the renderer except unsent composer text, kept in session storage. |
| Electron main crashes | Hosts keep running. The next start reuses them. Running chat turns continue. |
| UiHost crashes | Main restarts it. Slices come back by snapshot. Commands in flight fail with a typed `HostUnavailable` error; the page shows it and does not retry a non-idempotent command on its own. Every CLI keeps running: the new UiHost's tabs come from the daemon's `engine.cli.list` (the CliHosts' registry when the daemon doesn't answer), and each view reattaches through `/term` with its scrollback replayed; none is restarted (M.ORCH-T5049). |
| ChatHost crashes | Running turns are lost from the point of the crash; transcripts hold every event already written. Main restarts it; every open chat is back in `chat.list` and resumes its Claude session by `sdkSessionId` on its next message (M.ORCH-T3660). |
| claude.exe exits mid-turn | ChatHost ends the turn with a `turn.error` event naming the exit code and stderr tail (secrets redacted); the chat stays open and the next message starts a resumed query. |
| Redeploy (`run.ps1`) | Obeys the busy gate. The new UiHost replaces the old one at once (clients reconnect transparently). The new ChatHost starts only after the old one has drained: no turn running; then the old one exits and chats resume by session id (M.ORCH-T3714). |
| Port in use, bind fails | The host picks another free port; discovery always tells the real one. |
| Discovery folder not writable | The host exits non-zero with the reason in its log; main shows it in the banner. |

## 5. What goes over each socket

Summary; the full wire is [protocol.md](protocol.md).

- **`/ui` (UiHost).** JSON-RPC 2.0 text frames. `state.subscribe` to named slices (`tabs`, `logins`, `presence`,
  `sidebar`, `notices`, `queue`, `plans`, `activity`, `people`, `host` ...), each answered by `state.snapshot` then
  `state.patch` notifications (RFC 6902 with a per-slice `rev`). `cmd.*` methods for every action the WPF menus,
  buttons and tray take (M.ORCH-T3691). `event.*` notifications for one-shot things (toast, sound, focus a tab).
  `log.write` for ChatHost's and main's records.
- **`/term` (UiHost).** Binary WebSocket per terminal page: attach to one CliHost session through the same relay the
  WPF TerminalView uses, scrollback replay on attach, then output bytes one way and input and resize the other
  (M.ORCH-T3692). CliHost itself is unchanged.
- **Screen text (CliHost's pipe).** A session's visible rows as plain text, for what shows a CLI without attaching to it.
  Asked once (`TermScreenText.RequestAsync`, M.ORCH-T4071) or watched (`TermScreenText.WatchAsync`, M.ORCH-T5749): the host
  sends the text at the start and then when it differs, at most as many times a second as the watcher asks
  (`WallReadsPerSecond`, 4 by default). A watcher is not a viewer: no replay, no size, no keyboard. A host does nothing for it
  while no one watches. A CliHost started before M.ORCH-T5749 can't be watched, and `WatchAsync` says so by returning false; ask
  that session once at a time instead.
- **`/chat` (ChatHost).** JSON-RPC 2.0. `chat.create|list|send|subscribe|history|respond|interrupt|setMode|setModel|
  searchFiles|dequeue|close` and `chat.event` notifications carrying one sequenced `ChatEvent` union (M.ORCH-T3654).

The renderer reaches both through main: `window.mindattic.ui.*` and `window.mindattic.chat.*`. Main relays frames, owns
the sockets and applies per-window backpressure (a window that stops reading gets a snapshot when it catches up rather
than an unbounded queue).

The renderer reaches main only through the kit preload; which native things it may use, and how the desktop, browser
and mobile shells answer each, is [frontends.md](frontends.md).

## 6. ChatHost and Claude

- **Same Claude as WPF.** ChatHost drives the same `claude.exe` the WPF path launches for that login, through the SDK's
  `pathToClaudeCodeExecutable`. It does not use a bundled Claude.
- **Same environment.** ChatHost does not work out credentials itself. It asks UiHost for `chat.launchEnv(login, cwd)`,
  which returns what Core's `ClaudeLaunchEnv` (M.ORCH-T3652) builds for a WPF pane: the login's long-lived token or its
  login folder, `ANTHROPIC_API_KEY` and `ANTHROPIC_AUTH_TOKEN` removed, `MINDATTIC_CLAUDE_BILLING` set, never the Vault
  API key automatically (ORCH-LAW-1). ChatHost holds the result in memory for that chat's process only and never writes
  or logs it.
- **One query per chat.** Each chat is one long-lived SDK `query()` in streaming-input mode fed by an async queue
  (M.ORCH-T3653). Permission asks come through `canUseTool` and wait for `chat.respond`; `AskUserQuestion` likewise.
- **Same rules.** Folder trust, hooks (pace gate, context gate), the billing line and session registration work exactly
  as for a WPF-started Claude CLI (M.ORCH-T3662, T3663). A chat is a tab like any CLI.
- **Usage.** A chat's turns count toward its login's usage, pacing, 5-hour and weekly cutoffs and the dashboard's usage
  bars by the path a terminal CLI's do (M.ORCH-T3661): its claude.exe writes its transcript under the login folder's
  `projects`, which is linked to `~/.claude/projects` (`AccountDirs.SharedDirectories`) where Core's `TranscriptReader`
  reads every session's tokens, and the context gate, which runs because the chat loads the `user` setting source,
  records the login folder as the session's `config_dir` (`ContextCycler.OnOwnLogin`), so `StatusAggregator` and
  `AccountPacer` put its tokens on that login. ChatHost reports no usage of its own: a second report would count each
  turn twice. `turn.end`'s usage and cost are for the chat's own view.
- **Transcripts.** `%LOCALAPPDATA%\MindAttic\Orchestrator\chats\<chatId>.jsonl`, deltas compacted into whole blocks,
  plus `chats\index.json`. They are registered with the resource ledger and pruned with the transcript rules
  (ORCH-LAW-7).

## 7. Logging

- UiHost logs through `OrchestratorLog.Start("UiHost")` into MindAttic.Log like every other Orchestrator process.
- ChatHost and Electron main send structured records to UiHost's `log.write` (components `ChatHost`, `Electron`).
  When UiHost is unreachable they append to a local rotating JSONL file,
  `%LOCALAPPDATA%\MindAttic\Orchestrator\logs\<component>.jsonl` (5 MB x 3), and forward it when UiHost is back.
- Renderer warnings and errors reach main's log through the preload. Crash dumps go to the same `logs` folder.
- Redaction happens at the writer, before forwarding: tokens, `sk-ant-` keys, OAuth tokens, `Authorization` headers and
  the hello token are replaced by `[redacted]` (M.ORCH-T3716). Chat text is not logged; event kinds and ids are.

## 8. Security

- Renderer: `contextIsolation` on, `sandbox` on, `nodeIntegration` off, CSP with no remote script and no `eval`,
  navigation and new windows locked to the app's own origin, permission handler denies everything not listed, external
  links open in the default browser through main.
- Sockets: loopback only, per-start token in a user-only file, hello within 5 s, protocol version checked, message size
  capped (1 MB text; `/term` frames 64 KB), per-connection send queue capped.
- No secret reaches the renderer or a log. Vault stays the only key store; it is read by .NET (UiHost and Core) only.
- `sidebar://` and `orchestrator://` links are parsed by main against a fixed route table (M.ORCH-T3750); an unknown route is logged and
  dropped, never passed to a shell.
- Remote access is never through these sockets. A peer reaches chats and terminals on this machine only through the
  Gateway's `/sessions` and `/chats` routes with its peer key and the existing ACL and sharing rules (M.ORCH-T3711),
  over Tailscale today and the MindAttic transport later ([mesh-transport.md](mesh-transport.md)).
- Phone access today is Tailscale and RDP into the person's own node, where the app shows its phone layout
  (M.ORCH-T3597). That stays the documented way. Remote clients that are not mesh nodes, a browser or a phone app
  reaching a node as a paired device (M.ORCH-T3820), and the web build they would load (M.ORCH-T3826) are parked: the
  product is a desktop app because the CLIs need direct terminal access. If they are taken up again, their design is
  [remote-clients.md](remote-clients.md) (section 12), and RDP stays documented until the web app's live check passes.

## 9. The mesh

Each node runs its own frontend, UiHost and ChatHost. UiHost publishes slices from the mesh-replicated state
(`MeshUiReplica`, MESH_ARCHITECTURE.md section j), so the frontends on every node, and WPF until it is retired, show
the same state except the selected CLI, which is per machine (M.ORCH-T3756). Remote chats and terminals are listed,
started and driven through the Gateway (M.ORCH-T3757, T3758, T3759). Nothing in UiHost or ChatHost talks to another
node directly.

CLIs are headless and never hosted in a UI process (M.ORCH-T3807). Between machines the path is CLI, its host (CliHost
or ChatHost), that node's Gateway, the MindAttic mesh, the other node's Gateway, its host, its CLI. A frontend attaches
only to its own node and reaches remote CLIs through it, so the mesh keeps working with every frontend closed.

Every frontend uses the same loopback WebSocket JSON-RPC of [protocol.md](protocol.md). The Tauri shell's Rust side is
thin: it launches the .NET hosts as sidecars and connects to those sockets; there is no FFI and no gRPC, and no backend
logic moves into Rust (M.ORCH-T3911).

The Flow tab draws these processes, their sockets and pipes and each mesh link with its channels, with what each carries
and its health: [flow.md](flow.md).

## 10. Parity scope

**In scope:** every WPF window, panel, menu item, modal, tray action, shortcut and behaviour gets an Electron
counterpart (features M.ORCH-T3597 to T3613), plus the Claude chat page, which WPF does not have. The checklist is
`docs/electron/parity.md` (M.ORCH-T3765), one row per WPF item with its Electron counterpart and pass or fail on
SnowCrash and Omni.

**Also in scope since 2026-12-07** (M.ORCH-T3807), each under its own feature:

- Ticket screens: the Tickets tab holds the full tickets app (M.ORCH-T3822), beside Code and Flow (M.ORCH-T3821) as the
  three top-level tabs (M.ORCH-T3828).
- The other three frontends, Tauri 2 (M.ORCH-T3911), the WPF shell (M.ORCH-T4333) and MAUI (M.ORCH-T3927), all on the one
  renderer since M.ORCH-T4578, checked side by side (M.ORCH-T4584) and compared by the stress test (M.ORCH-T3944).
- macOS and Linux (M.ORCH-T3824, T3934).

**Parked:** the web app (M.ORCH-T3826), remote browser and phone clients (M.ORCH-T3820) and the Android and iPad apps
(M.ORCH-T3827). The product is a desktop app; phone access stays RDP into the node, which shows the phone layout.

**Not in scope:** a rewrite of the backend, and any change to pacing rules.

**Cut-over and retirement:** a frontend becomes the default (logon autostart, `orchestrator://` handler, primary
shortcut, tray and dashboard hand-offs) only after the parity checklist passes on both nodes and the owner signs off
(M.ORCH-T3766); which frontend that is, or whether more than one stays, is the stress test's answer (M.ORCH-T3944).
WPF is not kept after that: it is frozen now (M.ORCH-T3819), and once the default is in, its projects are archived and
leave the build (M.ORCH-T3829, audited by M.ORCH-T3867). History keeps the code.

## 11. Settings

Every number above is a Vault setting (ORCH-LAW-5), shown in Settings and `orchestrator settings`:
`UiHostIdleExitMinutes` (10), `ChatHostIdleExitMinutes` (10), `BackendStartTimeoutSeconds` (15),
`BackendRestartLimit` (5) and `BackendRestartWindowMinutes` (10), `UiPatchBatchMs` (16), `UiHelloTimeoutSeconds` (5).
The values in brackets are defaults.

## 12. Design docs

| Doc | Says | Design task | State |
|---|---|---|---|
| [SERVICES.md](../SERVICES.md) | every service, what it owns, its contract and who subscribes; one owner per fact; the daemon's tangles and the Launcher's duplicates, each with its ticket | M.ORCH-T4977 | written |
| [frontends.md](frontends.md) | the backend, renderer and shell layers and ShellApi | M.ORCH-T3868 | written |
| [flow.md](flow.md) | the Flow graph, its metrics, health rules and slices | M.ORCH-T3874 | written |
| [cross-platform.md](cross-platform.md) | every Windows-only use and the plan for the platform seams | M.ORCH-T3878, T3879, T3881, T3910 | audit of Core and hosts written; scripts and the plan to come |
| tickets-tab.md | how the full tickets app runs inside the Orchestrator without a second copy | M.ORCH-T3870 | to come |
| wpf-retirement.md | every reference to the WPF projects and the order they leave the build | M.ORCH-T3867 | to come |
| [remote-clients.md](remote-clients.md) | how a browser or mobile app that is not a mesh node pairs with and reaches a node | M.ORCH-T3883 | written as design; nothing built, parked with M.ORCH-T3820 |
| mobile.md | the mobile shell, its device key, notifications and builds | M.ORCH-T3998 | parked with M.ORCH-T3827 |
