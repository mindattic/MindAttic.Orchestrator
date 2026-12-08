---
layer: design
status: living
ticket: M.ORCH-T3642
---
# Electron desktop UI: architecture

Epic M.ORCH-T3575 (Electron desktop UI), feature M.ORCH-T3578, story M.ORCH-T3579. Owner-approved plan, 2026-12-07.

MindAttic.Orchestrator gets a second desktop UI, `MindAttic.Orchestrator.Electron.exe`: Electron and React over a
headless .NET UiHost and a Node ChatHost that runs Claude through the Claude Agent SDK. The WPF dashboard is renamed
`MindAttic.Orchestrator.Wpf.exe` (M.ORCH-T3576) and keeps working beside it until parity is verified on both nodes
(M.ORCH-T3632). This document says which processes exist, who starts whom, how long each lives, how they find and
authenticate each other, what goes over each socket, where they log and what happens when one fails. The wire format is
in [protocol.md](protocol.md); the mesh transport that replaces the Tailscale dependency is in
[mesh-transport.md](mesh-transport.md).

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

- **ChatHost** (`src/MindAttic.Orchestrator.ChatHost`): the Claude Agent SDK engine. It speaks the kit's envelope and
  hello, but its sessions, events, transcripts and launch rules are the Orchestrator's.
- **DashboardModel** (`src/MindAttic.Orchestrator.Core/Ui/Dashboard`): the UI-neutral model of everything the WPF
  dashboard shows and does, extracted from the WPF view models one area at a time (M.ORCH-T3594). WPF and UiHost both
  hold one.
- **The Orchestrator UI contract** (`Core/Ui/Protocol` and the generated `contract.ts`): its slices, `cmd.*` methods,
  `chat.*` methods and events.
- **The pages**: shell contributions, sidebar, tabs, chat page, terminal page, panels and dialogs.
- **The mesh transport** (M.ORCH-T3616) and the Gateway's chat routes (M.ORCH-T3711).

## 2. Processes

```text
+------------------ MindAttic.Orchestrator.Electron.exe ------------------+
| Electron main (@mindattic/electron-main)                                |
|   windows, tray, orchestrator:// links, single instance, logs           |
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
| TermHost (ConPTY, one per    |     | Gateway (7443, TLS)                |
| hosted CLI; outlives the UI) |     |   /sessions, /chats, /mesh/*       |
| Daemon and Core services     |     |   peers: Tailscale HTTP today,     |
|                              |     |   MindAttic transport (QUIC) next  |
+------------------------------+     +------------------------------------+
```

(Drawn through the shared aligner, `MindAttic.Helpers.Ascii.Tool`. The Gateway calls ChatHost, not the other way round.)

| Process | Exe | Started by | Instances | Lifetime | Listens on |
|---|---|---|---|---|---|
| Electron main | `MindAttic.Orchestrator.Electron.exe` | the person (shortcut, logon autostart once default, `orchestrator://` link) | one per Windows user session (single-instance lock; a second start hands its args to the first and exits) | until Quit from the tray or menu; closing the last window hides to the tray | nothing |
| Renderer | (Electron child) | Electron main, one per window | one per window | the window's; a crash is reloaded by main | nothing |
| UiHost | `MindAttic.Orchestrator.UiHost.exe` | Electron main, detached; or reused | one per machine and Windows user | survives renderer reloads and main restarts; exits `UiHostIdleExitMinutes` (Vault setting, default 10) after its last client disconnects | `127.0.0.1:<free port>`, paths `/ui` and `/term` |
| ChatHost | `MindAttic.Orchestrator.ChatHost.exe` (Node single-executable application) | Electron main, detached; or reused; the Gateway may also start it for a peer's chat | one per machine and Windows user | outlives the UI like TermHost: never exits while a chat is open or a turn is running; with no open chats and no clients it exits after `ChatHostIdleExitMinutes` (default 10) | `127.0.0.1:<free port>`, path `/chat` |
| claude.exe | the login's own Claude Code | ChatHost through the SDK (`pathToClaudeCodeExecutable`) | one per open chat | the chat's; ended by `chat.close`, ChatHost exit, or an SDK error | stdio to ChatHost only |
| TermHost, Daemon, Gateway | unchanged | as today | as today | as today; a redeploy never stops a TermHost (ORCH-LAW-8) | as today |

The WPF dashboard and the Electron app can run at the same time on one machine. Both read the same DashboardModel state
from Core services and the mesh replica, so a change in one shows in the other.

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
| UiHost crashes | Main restarts it. Slices come back by snapshot. Commands in flight fail with a typed `HostUnavailable` error; the page shows it and does not retry a non-idempotent command on its own. |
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
- **`/term` (UiHost).** Binary WebSocket per terminal page: attach to one TermHost session through the same relay the
  WPF TerminalView uses, scrollback replay on attach, then output bytes one way and input and resize the other
  (M.ORCH-T3692). TermHost itself is unchanged.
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
  as for a WPF-started Claude CLI (M.ORCH-T3662, T3663); turns count toward usage and pacing (T3661). A chat is a tab
  like any CLI.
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
- `orchestrator://` links are parsed by main against a fixed route table (M.ORCH-T3750); an unknown route is logged and
  dropped, never passed to a shell.
- Remote access is never through these sockets. A peer reaches chats and terminals on this machine only through the
  Gateway's `/sessions` and `/chats` routes with its peer key and the existing ACL and sharing rules (M.ORCH-T3711),
  over Tailscale today and the MindAttic transport later ([mesh-transport.md](mesh-transport.md)).

## 9. The mesh

Each node runs its own Electron, UiHost and ChatHost. UiHost publishes slices from the mesh-replicated state
(`MeshUiReplica`, MESH_ARCHITECTURE.md section j), so Electron UIs on every node, and WPF beside them, show the same
state except the selected CLI, which is per machine (M.ORCH-T3756). Remote chats and terminals are listed, started and
driven through the Gateway (M.ORCH-T3757, T3758, T3759). Nothing in UiHost or ChatHost talks to another node directly.

The Flow tab draws these processes, their sockets and pipes and each mesh link with its channels, with what each carries
and its health: [flow.md](flow.md).

## 10. Parity scope

**In scope:** every WPF window, panel, menu item, modal, tray action, shortcut and behaviour gets an Electron
counterpart (features M.ORCH-T3597 to T3613), plus the Claude chat page, which WPF does not have. The checklist is
`docs/electron/parity.md` (M.ORCH-T3765), one row per WPF item with its Electron counterpart and pass or fail on
SnowCrash and Omni.

**Not in scope:** ticket screens (Tickets Desktop is the ticket UI), a web or phone app (phone access stays RDP into the
node, which shows the phone layout), and any change to TermHost, the Daemon or pacing rules.

**Cut-over:** Electron becomes the default (logon autostart, `orchestrator://` handler, primary shortcut, tray and
dashboard hand-offs) only after the parity checklist passes on both nodes and the owner signs off (M.ORCH-T3766). WPF
stays installed and launchable from its own shortcut.

## 11. Settings

Every number above is a Vault setting (ORCH-LAW-5), shown in Settings and `orchestrator settings`:
`UiHostIdleExitMinutes` (10), `ChatHostIdleExitMinutes` (10), `BackendStartTimeoutSeconds` (15),
`BackendRestartLimit` (5) and `BackendRestartWindowMinutes` (10), `UiPatchBatchMs` (16), `UiHelloTimeoutSeconds` (5).
The values in brackets are defaults.
