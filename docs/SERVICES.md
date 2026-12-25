---
layer: design
status: living
ticket: M.ORCH-T4977
---
# Services: who owns what

Story M.ORCH-T4961 (one owner per fact), under M.ORCH-T4957 and epic M.ORCH-T4955. The engine is the Orchestrator and keeps
its runtime names (`MindAttic.Orchestrator.*` exes, the `orchestrator` CLI, its pipes and data folders); SideBar is the UI
(M.ORCH-T4955). This page lists every service that takes part, what it owns, the contract others reach it by, and who
reads that contract. The repo is MindAttic.Orchestrator (projects still `src/MindAttic.SideBar.*`, M.ORCH-T5276); SideBar names
only the Electron UI. Then it names, for each fact, the one service that owns it, and lists the places where one
service does several jobs or two services do the same job, each with the ticket that draws its boundary.

The rule: a fact has one owner. Everyone else reads it through the owner's contract (the app bus, an `orchestrator`
verb, a socket) and keeps no copy of their own. A copy kept for a machine without the engine is allowed only when the
engine's contract is read first.

Related: processes and sockets of the UI side are in [electron/architecture.md](electron/architecture.md), the bus kinds
in [app-bus.md](app-bus.md), the mesh in [MESH_ARCHITECTURE.md](MESH_ARCHITECTURE.md), the pacing rules in
[ORCHESTRATION.md](ORCHESTRATION.md).

## 1. The services

| Service | Process | Owns | Contract | Who subscribes |
|---|---|---|---|---|
| Daemon | `MindAttic.Orchestrator.Daemon.exe` (`Core/Setup/DaemonHost.cs`, loop in `Core/Daemon*.cs`); one per machine user, `Local\...Daemon` mutex; a client machine's daemon exits and its host's runs (M.ORCH-T1473) | pacing and limits (`StatusAggregator`, `AccountPacer`, `LimitWaker`, `AllocateWaker`, rebalance, login locks), the app bus hub (it alone numbers the `changed` notices, M.ORCH-T5725), `/allocate` claims on this machine, mesh leases and the prompt queue pump, plus the chores listed in section 3 | the status pipe and its inbox (`mindattic-orchestrator-status-<user>`, `...-status-in-<user>`, [app-bus.md](app-bus.md)); the store's state rows (section 1b; `rl-status`, `claims`, `login-locks`, `account-moves`, `api-failovers`, `stop-latch`, `stop-resumes`, `claude-usage`); `~/.claude/rl-status.json`; the Engine API (section 1a) | the hooks (`pace-gate.py`, AgentGate) read `rl-status`; UiHost, the CLI and the statusline read the rows; Tickets Desktop and Media.Viewer read the bus; UiHost, the CLI and the Launcher call the Engine API |
| Gateway | `MindAttic.Orchestrator.Gateway.exe` (`src/MindAttic.SideBar.Gateway`); one per machine user, started and restarted by the daemon's `GatewaySupervisor` | this machine's face to its peers and members: tokens, grants, ACLs, peer links | HTTPS on 7443: `/health`, `/auth/token`, `/sessions` (list, start, tab, restart, move), `/chats`, `/consents`, `/tickets`, `/branches`, `/mesh/*` (join, enrol, link, poke, ui-live, store, db-credential) | peer gateways, UiHost (`PeerTabStream`, remote chats), `orchestrator gateway` and `mesh` verbs |
| CliHost | `MindAttic.Orchestrator.TermHost.exe` (`src/MindAttic.SideBar.CliHost`); one per running CLI, started detached by `TermLauncher.Start` in the daemon only (UiHost asks it through `engine.cli.start`, M.ORCH-T5045), never stopped by a redeploy (ORCH-LAW-8) | one CLI on a pseudo-terminal: its process, scrollback and viewers | its pipe `mindattic-term-<user>-<sessionId>` (`Term/TermProtocol.cs`); its registry files `terms\<id>.*` (`.pane`, `.relaunch`, `.log`); a `term-session` message to the daemon's inbox when it starts, changes or ends | UiHost's `/term` bridge, fallback viewers and TermViewer, the gateway's `TermBridge`, `orchestrator send` and the prompt queue (`TermSendKeys`) |
| UiHost | `MindAttic.Orchestrator.UiHost.exe` (`src/MindAttic.SideBar.UiHost`); one per machine user, started or reused by a frontend | the `DashboardModel` and the state slices built from it, the mesh UI replica (`MeshUiReplica`), each window's selected CLI and open modal | `ws://127.0.0.1:<port>/ui` (`state.*`, `cmd.*`, `event.*`, `log.write`) and `/term`; discovery `uihost.json` and its token ([protocol.md](electron/protocol.md)). It starts no CLI: `cmd.cli.new` and a restored tab go to the daemon's `engine.cli.start` (M.ORCH-T5045); its tabs are the daemon's `engine.cli.list` (the registry when the daemon doesn't answer within `EngineCliListWaitSeconds`, 5 by default), so a restarted SideBar or UiHost reattaches to every running CLI and restarts none (M.ORCH-T5049) | SideBar Electron main (and the paused Tauri, WPF shell and MAUI frontends) |
| ChatHost | `MindAttic.Orchestrator.ChatHost.exe` (Node, `src/MindAttic.SideBar.ChatHost`); one per machine user | Claude chats: one Agent SDK `query()` per chat, their transcripts `chats\<chatId>.jsonl` | `ws://127.0.0.1:<port>/chat` (`chat.*`, `chat.event`); discovery `chathost.json`; asks UiHost for `chat.launchEnv` | SideBar Electron main, the gateway's `/chats` for a peer |
| Rendezvous | `MindAttic.Orchestrator.Rendezvous` (`src/MindAttic.SideBar.Rendezvous`); on mindattic-01 only, a Linux systemd unit `mindattic-rendezvous` under `/mnt/HC_Volume_107837455/rendezvous`, deployed by `scripts/deploy-rendezvous.ps1` (M.ORCH-T5157) | meeting and relaying mesh nodes that can't reach each other directly; the signed roster of revoked nodes | HTTPS on 7446: `/presence`, `/peers`, `/roster`, `/punch`, `/signals`; UDP echo on 7446; the relay, the join mailbox and the DB tunnel ([rendezvous-runbook.md](electron/rendezvous-runbook.md)) | every node's gateway |
| `orchestrator` CLI | `orchestrator.exe` (`src/MindAttic.SideBar.Cli`; `sidebar` is the same CLI) | nothing of its own: it is the command contract over Core | verbs such as `accounts`, `login`, `members`, `org`, `start`, `next --claim`, `send`, `clis`, `move`, `billing`, `settings`, `mesh`, `gateway` | agents and skills, scripts, the Launcher, the owner |
| SideBar Electron | `MindAttic.SideBar.Electron.exe` (`src/MindAttic.SideBar.Electron`); a redeploy that changes it stops every process (main and children, under this name or the older `MindAttic.Orchestrator.Electron`) whose exe is in `<Release folder>\MindAttic.SideBar\Electron` or `<Release folder>\MindAttic.Orchestrator\Electron`, closing its windows first and force-stopping after `-AppStopGraceSeconds` (5) for up to `-AppStopTimeoutSeconds` (20), retries a copy that finds a file in use `-CopyRetries` (3) times, then starts the new build (M.ORCH-T5208) | windows, tray, `sidebar://` links, the UiHost and ChatHost tokens; no business logic but what section 2a still lists | none it serves; it is a client of UiHost and ChatHost | none |
| Launcher | `MindAttic.Launcher.exe` (MindAttic.Launcher repo) | its console menu, commit-all and backup; on a machine without the engine, CLIs in Windows Terminal tabs through `host` | `MindAttic.Launcher.exe host`; pipes `mindattic-host-{provider}-{pid}` (input) and `mindattic-control-{provider}-{pid}` (restart-resume, [ORCHESTRATION.md](ORCHESTRATION.md)); its `settings.json` | the engine's `HostSessionScanner` and `AccountRebalancer` |
| Tickets Desktop | `MindAttic.Tickets.Desktop.exe` (MindAttic.Tickets repo) | the ticket UI; tickets themselves are the Tickets library's (`Tickets.db`, SQL `MindAttic.Tickets`) | sends `open-ticket` and `show-worker` and reads `ticket`, `term-session` and `activity` on the app bus (source `tickets-desktop`) | SideBar (the `show-worker` request) |
| Scheduler | MindAttic.Scheduler's scheduled tasks | starting jobs at logon and on a timer | the `Orchestrator.Daemon` job (at logon, kept running) and the `Orchestrator`-owned BranchQueue job; jobs are removed in Scheduler, never by the engine (M.ORCH-T475); the engine only asks the daemon job to run (section 1b) | the daemon (it is started by it) |
| Vault | MindAttic.Vault (library and Vault.Desktop) | settings and secrets | the settings AppId `Orchestrator` (`%LOCALAPPDATA%\MindAttic\Orchestrator\settings.json`, overlaid on the database's `settings` table); the keyring `%APPDATA%\MindAttic\LLM\providers.json`; login tokens `%APPDATA%\MindAttic\ClaudeLogins\tokens.json` (DPAPI) | the daemon (`store.WatchVault`, a change applies live), UiHost, the CLI, the gateway (`VaultSecrets`), ChatHost through `chat.launchEnv`, the Launcher's credentials rows |

## 1a. The Engine API

The one way into the engine (M.ORCH-T5041, Orchestrator's `docs/plans/ENGINE-UI-PLAN.md`). The daemon serves it, and only
the daemon holding its mutex: JSON-RPC 2.0 on the shared `MindAttic.Components.Electron.Host` kit at
`ws://127.0.0.1:<port>/engine`, loopback only. Its discovery file and user-only token are the kit's `uihost.json` and
`uihost.token` under `%LOCALAPPDATA%\MindAttic\Orchestrator.Engine`; a caller says `session.hello` with that token, as a
frontend does to UiHost's `/ui`. The contract is `src/MindAttic.SideBar.Contract/src/engine.ts`; `npm run build` there
generates `Core/Engine/Contract/Engine.Contract.g.cs` and its `contract.schema.json`, and the daemon's
`Contract/Engine.Methods.g.cs`. `EngineEndpoint.ApiVersion`, answered by `engine.ping`, goes up when a method's shape
changes. In-process callers use `EngineDirect` (Core); from a shell, `orchestrator engine <method> [params-json]`.

**Invariant: only the daemon starts or stops a CLI** (M.ORCH-T5047). Every CLI's CliHost has the daemon as its parent;
UiHost and SideBar Electron ask through `engine.cli.start` and `engine.cli.stop`, and a SideBar or UiHost restart leaves every
CLI running. Two checks hold it: `CliStarters.Check`, which `TermLauncher.Start` and `StartElevated` call first, refuses
inside UiHost and the Gateway; and `tools/check-cli-starters.ps1`, which `run.ps1` runs before it builds, fails when a
`TermLauncher` start, a `NewCli.StartHere` or `StartPane`, or a process start naming CliHost or claude sits outside its
list of daemon-side files. The `orchestrator` CLI asks too (M.ORCH-T5105): `start` sends its tab request as
`engine.cli.start`'s `pane`, `release-smoke` and `soak` start theirs undocked the same way and end them with `engine.cli.stop`,
as `clis stop` does; with the daemon (`MindAttic.Orchestrator.Daemon.exe`) unreachable they fail saying so and start nothing.
SideBar's sign-ins run in the daemon too, each in a CliHost of its own (`engine.logins.signIn`, M.ORCH-T5057). The `claude auth`
calls themselves (`AccountSwitch`, `LoginTokens`), which `orchestrator login` makes, are not in the check: they open a login flow
or read a token and end, never a working CLI session. Its exemptions still open: ChatHost's chats until CliHost's chat mode retires it, and the
Launcher's own tabs (M.LNCH-T265 and M.LNCH-T266, which call `engine.cli.start`).

| Method | Params | Result | Since |
|---|---|---|---|
| `engine.ping` | none | `apiVersion`, `version`, `pid`, `startedAt`, `machine` | M.ORCH-T5042 |
| `engine.logins.list` | none | `logins`: each login's `email`, `alias`, `initials`, `tabColor`, `plan` as its sign-in names it, `planKind` (`ultra`, `team`, `other`, `none`), `signedIn` (as itself, not borrowed) and `locked`; read from `AccountDirs` and `LoginLook` (`EngineCatalog`) | M.ORCH-T5043 |
| `engine.logins.signIn` | `email` | `ok`, `id` (the sign-in's CliHost session id) and `message` (what the person does next, or why it wasn't opened). The daemon runs `orchestrator login --account <email> --result <file>` in a CliHost of its own (`EngineSignIns`): `claude auth login` on that login's own config folder, its browser page in the login's own profile, the check of who signed in, and the long-lived token. One at a time; never the API key | M.ORCH-T5057 |
| `engine.logins.signInState` | `id` | `state` (`waiting`, `signedIn`, `failed`), `message` and `plan` once signed in; a sign-in open longer than the setting `SignInWaitMinutes` is closed and failed. Never a token or a code | M.ORCH-T5057 |
| `engine.projects.list` | none | `projects`: each roster repo's `name`, `path`, `repoUrl` and whether it is `cloned` here (`ProjectRoster`) | M.ORCH-T5043 |
| `engine.cli.start` | `login` (an email, empty for the global login), `project` (a roster name or a full path), `mode` (`terminal` or `chat`); optional `provider`, `model`, `prompt`, `elevated`, `commandLine` and `title` (a raw command line on no login), or `pane`, a whole tab request (`PaneBroker`'s JSON) started exactly as given | `ok`, `id` (the CliHost session id, pipe `mindattic-term-<user>-<id>`, or the chat's id) and `message`. The daemon checks it as the New CLI dialog did (roster, checkout, lock, sign-in, memory and disk guards; `NewCli.StartHere`) and starts the CliHost itself with that login's environment, so it is the CliHost's only parent (`EngineCliOwner`); `chat` opens through ChatHost | M.ORCH-T5044 |
| `engine.cli.stop` | `id` | `ok`, `message`; the CliHost and its CLI end (`CliHostKill`) | M.ORCH-T5044 |
| `engine.cli.list` | none | `clis`: every CliHost in the registry with its `id`, `pipe`, `hostPid`, `title`, `login`, `repo`, `cwd`, `state`, `startedUtc`, `isMenu` and its tab request `pane` | M.ORCH-T5044 |

## 1b. The store

With `%APPDATA%\MindAttic\MindAttic.Orchestrator\database.json` naming a SQL Server database (`orchestrator db migrate`;
this machine's is `MindAttic.Orchestrator.<machine>` on localhost), that database is the orchestrator's only store, and
nothing is synced to or from a SQLite file (M.ORCH-T5034):

- The organization's data (`OrchestratorServer.Tables`): settings, assignments, the saved state, accounts, members, the pace
  ledger and usage history, reminders, roles, agents, grants and the gateway audit. In a mesh the organization tables go to
  the shared mesh database instead.
- What only this machine's processes share (`OrchestratorServer.MachineTables`, schema 14, M.ORCH-T5094), each row under the
  machine's name: `leases`, `gate_events`, `subagent_slots`, `subagent_wants`, `cli_marks`, `session_states`,
  `machine_state` (the volatile state rows, `OrchestratorDb.Local`), `resources` and `agent_messages`. The daemon, UiHost,
  the CLI and the hooks (through pyodbc and ODBC Driver 18, M.ORCH-T5096) all read and write them there.
- `data/orchestrator.db` and `data/orchestrator.local.db` are retired (M.ORCH-T5097): at each start the daemon opens the
  server (bringing its schema up to date), moves every row only the files still hold into it under this machine's key
  (`OrchestratorMigration.RetireFiles`: the machine tables, the local state rows and `term_audit`; a row already on the
  server is kept unless the file's is newer; re-runnable), logs the counts, and only then renames both files aside to
  `*.retired-<stamp>`, never deleting them. It gives up for that start, changing nothing, past the `SqliteRetireSeconds`
  setting, 120 by default. The settings, assignments and saved state in the file are the server's old copies and are not
  moved back.
- Nothing opens either file while SQL Server is configured but the owner-run `orchestrator db back` (the rollback, which
  copies the server into a fresh file and turns SQL Server off) and `orchestrator db migrate`; `orchestrator db status`
  counts a missing file as empty without making it. `data/orchestrator.sql`, the readable dump, is still written from the
  server, but the daemon's git sync, which commits it beside the `.db`, stops once the `.db` is gone; the tracked
  `data/orchestrator.db` then shows as deleted in the checkout until that deletion is committed.
- The engine log (M.ORCH-T5036) is the `MindAttic_Log` table in the same database, written by MindAttic.Log's SQL Server
  sink (`OrchestratorLog`). Each process queues entries in memory (at most `LogQueueMaxEvents`, 10,000 by default; past it
  new entries are dropped) for a background thread, so a slow or down server never holds up a caller or the daemon. A
  command waits at most `LogExitWaitMs` (2,000 by default) at exit for its last entries, then ends without them. A repeating
  event is collapsed before it is queued (M.ORCH-T5568): `LogFloodBurst` (5) entries per `LogFloodSeconds` (60), then one line
  per interval counting the rest; Fatal and the health events always pass. The
  hourly prune deletes this application's rows older than `LogKeepDays` in `DELETE TOP (LogPruneBatchRows)` batches for at
  most `LogPruneMaxSeconds`. The old `MindAttic.Log.db` is not copied whole: the same hourly run copies only its last
  `LogMoveKeepDays` (14 by default) of rows into the table, resumable through `MindAttic.Log.db.moved`, then renames the
  file aside to `*.retired-<stamp>`. `orchestrator health --week` reads the table.

With no SQL Server configured (another machine, a test's scratch store), everything stays in the two SQLite files as before.

## 1c. Claude and Codex

Epic M.ORCH-T5595 (SPEC.md E28). Codex is not a service of its own: it runs inside the services above, on the machine's Codex
sign-in (`CODEX_HOME`, else `~/.codex`), which Codex owns.

| Fact or job | Owner | Contract |
|---|---|---|
| Codex's models | Codex (`models_cache.json` in its home) | read by ChatHost's Codex engine (the chat's picker) and by Core's `CodexModels` (New CLI, Settings) |
| Codex chats | ChatHost (`engines/codex.ts`), one `codex exec --json` turn per message | `chat.create` with `provider` `Codex` ([electron/chathost.md](electron/chathost.md)) |
| Codex's OpenAI key | Vault; UiHost hands it out for a Codex chat, and for a Claude chat's `ask_codex` question | `chat.launchEnv` with provider `Codex` |
| Codex's use (its 5-hour and weekly meter) | daemon: `ProviderLogReader` reads Codex's session logs, and whichever process keeps the pace status publishes the limits and the cap | the machine-local `provider-limits` state row (`Budget/ProviderLimitsState.cs`), read by `pace-gate.py codex`, Codex's `PreToolUse` hook: it holds, then refuses, a tool call while either window is at `ProviderCapPercent` (90) and hasn't reset, and a missing or old row holds nothing. UiHost's `providerUsage` slice draws the same use in SideBar's Pacing pane |
| Dispatch to Codex | Core's `Dispatcher` | `orchestrator dispatch <ID> --provider Codex`; the claim and assignment say Codex, and a live Codex session or open Codex chat counts as working the ticket |
| Which vendor automatic dispatch starts on | daemon (`Scheduling/ProviderChoice.cs`) | the `ProviderSpillover` setting (`orchestrator settings --spillover off\|codex`, off by default): Claude while any login that may take the ticket has room, else Codex under its cap; a ticket assigned to a person is always Claude's |
| Reviewing the other vendor's commits | Core's `CrossReview`, over `VendorAsk`; `CrossReviews` notes it on the ticket and files the findings | `orchestrator review <ticket\|commit> [--by codex\|claude]`, or the daemon's gate runner (section 3b) as each ticket closes while `CrossReviewOnClose` is on; what it has still to review is the machine-local `cross-review` state row |
| Asking Codex from a Claude chat | ChatHost (`engines/askCodex.ts`) | the `mcp__orchestrator__ask_codex` tool: a read-only `codex exec` in the chat's folder, 10 minutes, three at once, the answer capped |
| Asking either vendor from a shell | CLI `ask` over Core's `VendorAsk` | `orchestrator ask <codex\|claude> "<question>"`, headless and read-only; a Codex thread's first message tells it how to ask Claude |

## 1b. Who starts each process

One starter and one restarter per process (M.ORCH-T4999). Anything else that finds a process missing asks its owner, and
starts the exe itself only when the owner can't. Every process also has a single-instance guard, so two starts at the same
moment still leave one running.

| Process | Owner | At logon | After a crash | During a `run.ps1` deploy | SideBar's window opens first | Guard |
|---|---|---|---|---|---|---|
| Daemon | Scheduler's `\MindAttic\Scheduler\Orchestrator.Daemon` job | the job | `DaemonWatch`, in UiHost and in the gateway, asks the job once two checks in a row find no daemon (`DaemonWatchSeconds`, 30) | `--install` stops it, copies the exe, then asks the job | UiHost's `DaemonWatch` asks the job as UiHost starts | `Local\MindAttic.Orchestrator.Daemon` |
| Gateway | the daemon's `GatewaySupervisor` | the daemon's first tick | the daemon's next tick, then after `GatewayFirstRetryMinutes`, doubling to `GatewayMaxRetryMinutes` | the daemon stops it and starts the newer build | nothing: it comes with the daemon | `Local\mindattic-orchestrator-gateway` |
| UiHost | SideBar Electron (the kit's backend supervisor) | nothing: it comes with the window | Electron restarts it with backoff (it stops after 5 crashes in a minute, until SideBar opens again); with no window open it stays down, since only a window needs it | `Restart-UiHost` moves a running one to the new build | Electron starts it, or reuses the running one | the kit's mutex |
| ChatHost | UiHost's `ChatHostStarter` | nothing: it comes with UiHost | `ChatHostStarter`, after `ChatHostRestartSeconds`, doubling to `ChatHostRestartMaxSeconds` | `Restart-ChatHost` drains the old one, then starts the new build | UiHost starts it. Electron starts one too if none is live when a chat connects | ChatHost's own lock |
| CliHost | `TermLauncher` in the daemon | nothing: only a request starts a CLI | nothing: its CLI ended with it; `TermRelaunch` starts one again only for a move or a billing switch it began itself | nothing: a running one is never stopped (ORCH-LAW-8) | nothing | one per session id; `CliStarters.Check` and `tools/check-cli-starters.ps1` say who may start one |

**Asking for the daemon.** Every path goes through `Installer.EnsureDaemon`: UiHost, the gateway, an install, `orchestrator
daemon`, `orchestrator db cutover`, `orchestrator machine` and the tray's Restart Daemon. It does nothing when a daemon runs.
Otherwise it runs the job, which ignores a second request, and waits up to `DaemonAskWaitSeconds` (30) for a daemon to be up.
It starts the exe directly only when there is no job, the job refuses (it is disabled), or no daemon came up in time. The
caller never waits longer than that, and a late start by the job exits on the mutex. A deploy over SSH asks the job too
(`Start-DaemonByOwner` in `interactive-session.ps1`), so the daemon runs in the desktop session.

**Keeping it down on purpose.** An install and `db cutover` hold `Global\MindAttic.Orchestrator.DaemonHold` while they work, and
`EnsureDaemon` asks for nothing while it exists. Windows drops it if its holder dies.

**With no owner to ask.** A PC without MindAttic.Scheduler has only the per-user Run value, which nothing can run on request:
the Run value starts the daemon at logon, and `EnsureDaemon` starts the exe directly at any other time. On Linux and macOS the
owner is the daemon's own systemd unit or launchd agent. A headless node (`orchestrator node run`) is its own supervisor: it
starts and restarts both the daemon and the gateway, so neither `GatewaySupervisor` nor `DaemonWatch` acts there.

**What nothing covers.** If the daemon and the gateway both die with no SideBar window open, the daemon comes back at the next
logon or when SideBar opens. The job's own "restart on failure" doesn't help: Task Scheduler didn't restart a killed program
in two and a half minutes with a one-minute interval (measured on a throwaway task, 2026-12-25, M.ORCH-T5696).

**What the job's daemon starts.** Task Scheduler puts the daemon in a Windows job object that forbids breaking away. What must
outlive the daemon (each CliHost, the gateway) goes through `Breakaway.Start`, which then creates it as a child of the user's
shell, outside that job (`ShellParent`, M.ORCH-T5696). So their parent process is Explorer, and ending the task leaves them
running. If no shell can be used, the process starts inside the job and the log warns, category `Breakaway` (a CliHost's own
start warns in its `terms\<id>.log`). An elevated CLI is such a case if its host starts inside the job, because the shell isn't
elevated. The daemon stays the task's own program, so the task shows Running while it runs.

The job runs at Task Scheduler's below-normal priority, which every CLI would inherit, so the daemon first puts itself back at
normal (`NormalPriority`).

## 2. One owner per fact

| Fact | Owner | Where it is kept | Contract | Copies still kept elsewhere, and the ticket that removes each |
|---|---|---|---|---|
| Which logins exist, their email, name, alias, colour and initials | engine (`Sessions/AccountDirs.cs`) | `%USERPROFILE%\.claude-accounts\<email>\mindattic-account.json`, the `accounts` table | `orchestrator accounts --json`; the bus `logins` kind (M.ORCH-T4978) | Launcher's `ClaudeAccounts` and `LoginLook` scan (M.LNCH-T259); Tickets Desktop (M.TIX-T1042) |
| Signed in, locked | engine (`AccountDirs.SignedIn`, `Budget/LoginLock.cs`) | each login folder's credentials and token, the `login-locks` row | the same as logins (M.ORCH-T4978) | Launcher (M.LNCH-T259) |
| Updates waiting for a member's own machine (M.ORCH-T5007) | engine (`MemberUpdates`, on that machine only) | `updates.json` (the owner's signed notices, from roster gossip) and `member-updates.json` (the keeper's last no and the last install of each app), beside the node key | UiHost's `memberUpdates` slice with `cmd.update.accept` and `cmd.update.decline`; `orchestrator node update --accepted` installs; the daemon accepts under `MemberAutoUpdate` | none |
| Members of the organization | engine (`Budget/MemberRoster.cs`) | the `members` table | `orchestrator members`, `org` | none |
| Usage (5-hour and weekly percent, resets) | daemon (`StatusAggregator`, the meter) | the `claude-usage` row and the `accounts` table; the statusline's `~/.claude/claude-usage.json` is read as an input, the later of the two counting (M.ORCH-T528) | the bus `logins` kind (M.ORCH-T4978), `orchestrator accounts` | Launcher's hidden `ClaudeStatusService` (M.LNCH-T259) |
| Pacing: the pace, the stop, the subagent allowance | daemon (`StatusAggregator`, `AccountPacer`) | the `rl-status` row and `rl-status.json`; the `stop-latch` row | the same row and file; the hooks enforce it. The pace gate also refuses a new subagent on its own, pacing on or off, once its login's own 5-hour or weekly reading (the week alone with no 5-hour window) is at or past the `NoNewSubagentsPastPercent` setting, "No new subagents past (% used)", 90 by default (M.ORCH-T5030). After a stop the daemon (`StopResumer`, under the limit-wake lease) records each hosted CliHost CLI that was busy or paced at its login's stop in the machine-local `stop-resumes` row beside `stop-latch`, due at that window's reset (the weekly one for a weekly stop or an Ultra login) plus `ResumeAfterStopDelaySeconds`, 60 by default; once due, with the login back under its cutoffs and the CLI idle, the record is dropped and saved, then `/do` is queued on the session's prompt queue, which types it once (M.ORCH-T5033). The daemon alone holds the dispatch (status) lease and writes all of this; UiHost's `DashboardModel` aggregator is a `Follower` that never takes or takes over the lease, never writes the pace or publishes a snapshot and never asks Claude's meter: it shows the daemon's published snapshot (M.ORCH-T5046) | none (the hooks and UiHost only read it) |
| Billing mode | engine (`orchestrator billing`) | `~/.claude/session-context/billing.json` | the file; `ClaudeLaunchEnv` builds a CLI's environment from it | Launcher's `ProviderCredentials` and `ClaudeBillingMode` build their own (M.LNCH-T261) |
| Running CLIs | daemon (`EngineCliOwner` over `TermLauncher`, the CliHosts' registry; `engine.cli.*`) | `terms\<id>.*` and each CliHost's pipe | the bus `term-session` and `clis` kinds (M.ORCH-T4979); `orchestrator clis --json` (M.ORCH-T4982) | Launcher's host tabs (M.LNCH-T260); Tickets Desktop's own reads (M.TIX-T1042) |
| Open chats | ChatHost (`SessionManager`, `chats\chats.json`) | `chats\chats.json` (a chat with no `closedAt` is open) and `chats\<chatId>.jsonl` | `chat.list`, `chat.close`, `chat.reopen`; UiHost's `chats` slice (`ChatHostLink`, `ChatsModel`). A terminal tab is never kept without its CLI: the tabs slice is rebuilt from `engine.cli.list` on every pass, so a CLI that ended is gone from it on the next pass. A chat stays open with no claude.exe running (that is how chats idle), so what ends one is: `ArchiveIdleChatHours` (72 by default), and, after each `chat.list`, UiHost closing an idle chat that resumes the same Claude session as another open chat once it has stayed one for `StaleChatGraceSeconds`, "Stale chat clean-up (seconds)", 120 by default, zero never (`ChatSweep`, M.ORCH-T5146). That sweep is the safety net: a life raft's terminal turned back into a chat (`CliToChat`) reads `chat.list` afresh first and brings back the open chat already over its session (`chat.close` then `chat.reopen`) instead of making a twin, closes any other idle twin, leaves the terminal alone while a twin is running or asking, and touches nothing when the list can't be read (M.ORCH-T5151). The kept twin is a running or waiting one, else the one active last, else the newest; a closed twin is archived, not deleted (`chat.reopen` brings it back), each close is logged with why, and with ChatHost unreachable nothing is closed. The same pass closes a lone idle chat that does nothing: nothing sent or done in it (its newest event other than a query starting, seeded from each `chat.subscribe` answer) for `IdleChatCloseMinutes`, "Close an unused chat after (minutes)", 30 by default, zero never, counted from no earlier than UiHost first listed it, so a restarted UiHost waits a whole span and a chat a save-state restore or the crash fallback reopened and nobody used goes after it (`ChatSweep.Unused`, M.ORCH-T5215). So the sidebar lists an idle chat only while it is in use; running and waiting chats are never closed. Opening a chat's page without sending anything is not seen by UiHost and does not count as use; a closed chat comes back with `chat.reopen` | none |
| A CLI's window (shown, its pid) | engine (`FallbackViewers`, `CliVisibility`, the viewer slot) | the CliHost's viewer slot | `orchestrator attach` and `clis show\|hide\|focus\|stop` (M.ORCH-T4980, T4981, T4982); `cmd.cli.focus` and the window state in UiHost's slices (M.ORCH-T4983). Each CLI is its own Windows Terminal window, `wt -w cli-<session>`; SideBar draws no copy of this machine's terminal CLIs (owner's choice B, M.ORCH-T5111). `cmd.cli.focus` brings a CLI's window forward, opening it when none is, and leaves its screen, place and size alone; a sidebar **+ Add** (`cmd.project.open`) opens the new CLI's window the same way once the daemon starts it. `cmd.cli.solo` (focus mode, M.ORCH-T5125) does the same and minimises every other CLI window; `cmd.cli.peek` (the hover preview, M.ORCH-T5127) reads a CLI's last screen lines once from its CliHost. `cmd.cli.answer` and `cmd.cli.reply` (M.ORCH-T5129) type into its CliHost: Enter or Escape to the question the person saw, or a line then Enter into its input box while it is still in the state the line was written for (`CliAnswer`, M.ORCH-T5571). Another machine's CLI (tab id `gateway/session`) has its own window here too, `wt -w cli-<machine>-<session>` running `orchestrator attach <machine>:<session> --supervised`; closing it only detaches, and its peek, answer and reply go over the mesh link's rpc channel to its own machine, which decides (M.ORCH-T5480). `cmd.cli.tile` (the sidebar's Arrange strip, a login's Tile its CLIs, Dashboard > Tile all CLIs) lays chosen CLIs' windows out in a cols x rows grid over the work area of the screen the pointer is on, auto-sized when no grid is given (M.ORCH-T5115, M.ORCH-T5118); the sidebar's pins come with it (`pinned`) and those windows stay put while the grid fills the largest free part of the screen (M.ORCH-T5144). `cmd.cli.focus` takes the pins too: after an arrangement, a CLI not on screen takes a cell held by an unpinned window, which is minimised (M.ORCH-T5143); the engine remembers the last arrangement in memory. The pins stay the renderer's own (localStorage); the engine keeps none. SideBar itself is the slide-in sidebar (M.ORCH-T5117, T5119, T5120): off screen until a 0.5 s rest on the left edge or its hotkey, settings in `%LOCALAPPDATA%\MindAttic\SideBar\slide.json`; docs/electron/slide-sidebar.md has all of it | Launcher's `wt -w <alias>` login windows (M.LNCH-T260) |
| Restarting a CLI (billing switch, account move, rebalance) | engine (`TermRelaunch`, `AccountMove`) | `terms\<id>.relaunch`, the `account-moves` row | `orchestrator move`; `cmd.*` from the UI | Launcher's `HostControlPipeServer` and `ClaudeRestartGate` (M.LNCH-T261) |
| Splitting a CLI's off-repo work to new CLIs | engine (`orchestrator split`, `SplitCommand`; `Sessions/CliMarks.cs`) | the new CLI's prompt queue; the old CLI's `cli_marks` rows (kind `split`, repo -> new session; kind `forward`, subagent -> new session); a note on each handed-over ticket | `orchestrator split <repo> --account <email> --brief <file> [--ticket ID]... [--from <session>] [--forward-from <agent>\|all]` (M.ORCH-T5331, T5333) and `orchestrator clis queue move <FROM> --to <TARGET> [--repo R] [--id I]` (M.ORCH-T5330); the prompt-submit gate reads the `split` mark and sends a prompt naming a split-off repo to the new CLI (M.ORCH-T5332), and its SubagentStop sends a `forward` subagent's report there. The `/split` ability (MindAttic.Agency `shared/abilities/split.md`, M.ORCH-T5334) is the one caller that gathers the session's off-repo tickets, quotes, queued prompts and subagents, asks the login per repo and writes the brief | none |
| Ticket claims | the mesh authority (`Mesh/MeshClaims.cs`, `mesh_claims`) | `mesh_claims`; this machine's `claims` row; the ticket's `working` field | `orchestrator next --claim` | three records of one claim, joined into one authority by M.ORCH-T2547 |
| Which hosted CLIs sit idle, why, and what each would get next | daemon (`Foreman/ForemanLoop.cs`, a thread and a lease of its own; nothing runs while the `ForemanMode` setting is `off`) | the `foreman` state row, this machine's own | `orchestrator foreman [--json]` (M.ORCH-T5553); with the mode `on` it also turns `/allocate` on in an idle CLI and queues it one prompt as `foreman` (`Foreman/ForemanHands.cs`, M.ORCH-T5554), and `AllocateWaker` stands down | none |
| Which other repo a CLI works while its own is dry | engine (`orchestrator next`: `Scheduling/RepoSwitch.cs` picks it, `Allocate.NextOrSwitch` claims there) | the CLI's `cli_marks` row, kind `switch`, one repo name; gone when its own repo has work again and it holds no claim there, or when the CLI closes | the pace gate (lets the CLI's subagents edit and close there while `/allocate` is on or winding down) and the context gate (carries it to a chat's next `claude.exe`); `CliWork` asks the same question without claiming, for `AllocateWaker` and the Foreman (M.ORCH-T5611) |
| Each repo's last story review: when, what it closed, ordered and proposed | the same daemon thread (`Foreman/ForemanReview.cs`, M.ORCH-T5559), which runs `tickets ticket review` for repos with an open CLI; in a mesh one machine at a time, under the `FOREMAN_REVIEW:<repo>` lease in `mesh_claims` | `Reviews` in the `foreman` state row; the closes, priorities and proposals themselves are MindAttic.Tickets' | `orchestrator foreman [--json]` | none |
| Which CLIs are parked, and what resumes each | the same daemon thread parks them and wakes them for new work (`Foreman/ForemanParking.cs`, M.ORCH-T5558; only with the mode `on` and `ForemanParkAfterMinutes` above 0, its default); UiHost resumes one on a click | `terms\<id>.parked` beside the session registry (`Sessions/ParkedClis.cs`), this machine's own; what woke one in the `foreman-parking` state row | the sidebar row, `orchestrator foreman` | none |
| Tickets | the Tickets library | `Tickets.db`, SQL `MindAttic.Tickets` | the `tickets` CLI and library; the bus `ticket` kind | none (the daemon only commits its dumps, section 3a) |
| The project roster: projects, tab colours, aliases, agent providers | engine (`Sessions/ProjectRoster.cs`) | `%LOCALAPPDATA%\MindAttic\MindAttic.Orchestrator\agent-settings.json` (seeded once from the Launcher's, M.ORCH-T3441) | read in-process by UiHost and the CLI | Launcher's own `settings.json` (M.LNCH-T262) |
| Messages to the owner: alerts, Needs-you, nags, reminders, Psst texts, what's new in the owner inbox | engine (`Reminders/OwnerMessages.cs`, M.ORCH-T4998); `Notifier`, `PsstClient` and `PsstAlerts` are its transports, and nothing else sends through them | the `owner-messages` state row, this machine's own: what went out within the repeat window, and what quiet hours hold | in process: the daemon's `Alert` and `Owner.Text`, `ReminderSender`, and the CLI's `disk-cleanup` and `settings --notify` test. UiHost sends none; one it ever needs goes through the same class. One rule: an urgent message always goes at once; any other isn't repeated within `OwnerDedupeMinutes` (0, off, by default) and is held during `OwnerQuietHours` (none by default), then sent as one message by the daemon's tick. A reminder set for a time goes at that time. Minting a member's gateway token (`orchestrator gateway token`) puts its renewal reminders in the `reminders` state row (`Reminders/GatewayTokenReminders.cs`, M.ORCH-T5694), in place of that member's pending ones | none in code. Renewal reminders scheduled with `psst remind` before M.ORCH-T5694 stay Psst's until the daemon holding the reminders lease takes them over: each goes into the `reminders` row first, then Psst's job is cancelled. One Psst can't cancel is said in the daemon's log and tried again, and may come twice; one due within minutes and not yet taken over is left to Psst. No other Psst reminder is touched |
| Settings | Vault | the `Orchestrator` AppId's settings | Vault.Desktop, `orchestrator settings`; in SideBar, the sidebar's settings cog lists them through `cmd.settings.list` (every setting `cmd.settings.set` takes, with its section, kind, value, default, range, choices and help, M.ORCH-T5131) and saves through `cmd.settings.set` | none |
| A window's selected CLI and open modal | that window (UiHost, per client) | in memory | none; never replicated (M.ORCH-T3756) | none |

## 2a. Decisions UiHost and SideBar still make

Story M.ORCH-T5052 (Helm holds no business logic): UiHost and SideBar Electron's renderer only show and relay, and every
decision is the daemon's. These don't yet (M.ORCH-T5053). "Owner" is who should decide; each row's ticket moves it there,
and the row leaves this table when it has. UiHost's decisions are mostly Core code it runs in its own process (`Ui/` is
`Core/Ui/Dashboard/`, `renderer/` is `src/MindAttic.SideBar.Electron/src/renderer/`). Formatting what a slice says, and
sending a person's click as a command, are not decisions and are not listed.

| Decision | Made today in | Owner | Ticket |
|---|---|---|---|
| Pace math: each login's cutoffs, weekly allowance, whether it has a 5-hour window, past cutoff, usage credits, off | UiHost: `Ui/Logins/LoginCardsFeed.cs`; `Ui/Flow/` grades logins from those cards | daemon | M.ORCH-T5674 |
| Login state: signed in, locked, plan | UiHost reads `AccountDirs` and `LoginLocks` itself (`LoginCardsFeed`, `Ui/People/PeopleFeed.cs`, `Ui/Unattended/`, `Ui/NewCli.cs`); sign-ins run in the daemon (M.ORCH-T5057), started and followed from `Ui/People/LoginCommands.cs`, which still clears the browser session first, goes through Sign in all and signs out | daemon (`engine.logins.list`) | M.ORCH-T5675 |
| CLI placement: which logins can take a new or moved CLI, why not, and the default login, provider and kind | renderer: `dialogs/newCli.ts`, `dialogs/openProject.ts`, `people/people.ts`, `tabs/drops.ts`, `tabs/LoginTabs.tsx` | daemon | M.ORCH-T5676 |
| Ticket choice: the plan of what is queued, who may work it, what waits and each person's room | UiHost runs `Scheduler.Plan` (`Ui/Work/WorkFeed.cs`, `Ui/Notices/InboxFeed.cs`, `Ui/Work/QueueCommands.cs`, `ChatAllocator`) | daemon | M.ORCH-T5677 |
| Ticket choice: which queued ticket each idle chat gets under `/allocate` | UiHost: `Chats/ChatAllocator.cs` runs `Scheduling/ChatAllocate.cs` | daemon | M.ORCH-T5678 |
| Ticket choice: a queue row's Start and release, the inbox's claim and delegate | UiHost: `Ui/Work/QueueCommands.cs` and `Ui/Notices/InboxCommands.cs` run `Dispatcher` and the inbox actions. `Dispatcher`'s terminal path calls `TermLauncher.Start`, which `CliStarters.Check` refuses in UiHost | daemon | M.ORCH-T5679 |
| Which CLIs are reopened after a restart and by Quick Save All and Quick Load All, with their `/allocate` and `/crossrepo` | UiHost: `Ui/Sessions/StartRestore.cs`, `OpenCliLoadAll.cs`, `OpenCliSaveAll.cs` | daemon | M.ORCH-T5680 |
| Which stale twin or unused chats are closed | UiHost: `Chats/ChatHostLink.cs` applies `Ui/Chats/ChatSweep.cs` | daemon | M.ORCH-T5682 |
| When a terminal CLI is stopped and reopened as a chat | UiHost: `Ui/CliToChat.cs` (`KeepAsChats`) | daemon | M.ORCH-T5683 |
| Which hand-opened processes are CLIs, and whose login each runs on | UiHost: `Ui/Tabs/AdoptedClis.cs` | daemon (`engine.cli.list`) | M.ORCH-T5684 |
| CLI placement: the arrangement's cells, which window is minimised for another, holding windows in place, focus mode | UiHost: `Ui/CliWindows*.cs`, `Ui/CliVisibility.cs` | daemon | M.ORCH-T5685 |
| A CLI is stuck: its screen unchanged for 15 minutes | renderer: `sidebar/stuckWatch.ts`, `StuckWatcher.tsx` | daemon; the time a Vault setting | M.ORCH-T5686 |

## 3. Responsibilities tangled inside the daemon

The daemon is one 15-second loop (`Daemon.Run`) that does much more than pacing. Each group below shares that loop, so a
slow step in one delays every other, and none of them has a contract of its own. Each has the ticket that draws its
boundary.

| Tangle | What runs in the loop today | Boundary | Ticket |
|---|---|---|---|
| Repo gates | nothing since M.ORCH-T4995: the mainline suite, branch builds and merges, feature gate, milestone checks, release gate and audit run in `GateRunner` | one gate runner with its own lease, status row and thread, off the pacing loop (section 3b) | M.ORCH-T4995, done |
| Machine care | nothing since M.ORCH-T4996: RAM and pagefile watch, the SQL Server memory cap, disk watch and cleanup, temp and extraction pruning, the resource-ledger sweep, health probes and health rows run in `MachineCare` | one machine-care service with its own timer and lease, whose readings the daemon, UiHost and the mesh read (section 3c) | M.ORCH-T4996, done |
| Starting other processes | the gateway (`GatewaySupervisor`), fallback viewers (off since M.ORCH-T5116: under choice B a CLI's own Windows Terminal window, opened from the sidebar, replaces the life raft), hook repair (`EnsureHooks`), relaunches (`TermRelaunch`) | one starter and one restarter per process, in section 1b; anything else asks the owner | M.ORCH-T4999 |
| Claims | `/allocate` claims in the `claims` row, the ticket's `working` field and `mesh_claims`, kept in step by the loop | one claim authority | M.ORCH-T2547 |
| The app bus | the status pipe and its inbox live and die with the daemon process; logins and running CLIs are not on it yet | the bus carries logins and CLIs, so no other app scans for them | M.ORCH-T4978, M.ORCH-T4979 |

## 3a. Data sync: one owner per store

The database and git chores run in `DataSync` (`Core/DataSync*.cs`, M.ORCH-T4997), inside the daemon process on a thread of
its own, so none of them is a step of the pacing tick. Only the holder of the `git-chores` lease runs them. A pass comes
at the daemon's own refresh interval and runs the chores one after another, so no two overlap; each keeps its own interval, and one run is stopped past `SyncTimeoutSeconds`, all
Vault settings. A chore that fails is said in the daemon's log and the next one still runs.

| Store | The one writer | When |
|---|---|---|
| The settings row, from Vault's `Orchestrator` settings | `DataSync.SyncVaultSettings`, without the lease | when the Vault file changes, and every pass |
| `data/orchestrator.db`, the mirror of SQL Server | `DataSync.MirrorIfDue`, making good what a write's own copy missed | `MirrorSeconds` |
| `data/orchestrator.db` and `.sql` in git | `DataSync.SyncOrchestratorDbIfDue`; in a mesh, the machine with the `dump_commit` lease | `OrchestratorDbSyncMinutes`, and as the daemon stops |
| `Tickets.db` and its dump in git | the `tickets db sync` command, started by `DataSync.SyncTicketsDbIfDue` | `TicketsDbSyncMinutes`, never while a `tickets db reconcile` (Scheduler's nightly job) runs here |
| The `roles` table, from the role files | `DataSync.SyncRolesIfChanged` | when a role file changes |
| `mesh_repo_pushes`, and this machine's checkouts after a peer's push | `DataSync.TakeGitHubPush`, `TakePeerRepoPush` and `KeepRepoPushes` | as a push arrives, and a catch-up every pass |
| `setup-host.ps1`'s SQL Server versions | `DataSync.RunSqlFreshnessIfDue`, on its own task (winget takes minutes) | daily at `SqlFreshnessCheckAt` |
| Tickets filed from GitHub issues | `DataSync.RunGitHubIntakeIfDue` | `GitHubIntakeMinutes` while `GitHubIntake` is on |

A reconcile that starts while a sync already runs isn't held back from here: that takes a lock in the `tickets` CLI.

## 3b. The repo gates: one runner

The gates run in `GateRunner` (`Core/GateRunner*.cs`, M.ORCH-T4995), inside the daemon process on a thread of its own, so a slow
gate never delays pacing, wakes or the bus. The daemon's tick only hands it the latest snapshot.

- **Lease:** `mainline-tests`, one for all of them (the name the suites' lease always had). Only its holder starts a suite, build,
  merge, check or audit, and it's asked again as each suite, build or merge starts. A daemon that stops with one still running keeps the
  lease until that ends. `DataSync`'s `git-chores` lease is separate, and neither service asks for the other's.
- **Status:** the machine-local `gate-runner` state row (`GateRunnerStatus`): which daemon runs the gates and when it last did,
  and each gate's last step, what it has running and why it last failed. Nothing reads it yet.
- **A pass** comes at the daemon's refresh interval and gives each gate one step, in order; the milestone checks and the audit run
  beside the rest. A gate still in its last step gets no other. A gate that takes longer than `GateStepWaitSeconds` is left to
  finish while the others go on; past `GateHungMinutes` it counts as hung and the lease is let go for a while. A gate that
  throws is said in the daemon's log and the others still run.
- **Cross reviews** (M.ORCH-T5636) are its last gate: with `CrossReviewOnClose` on, the other vendor's review of each ticket that
  closes, one at a time, while that vendor has room. They wait on a model, not the machine, so no memory or disk hold applies.
- **What may start** is as before: `MainTestsEnabled` (suites, bisects and the feature gate), `RemoteBranchBuilds` and
  `AuditEveryHours`, read afresh each pass; no suite or build starts while memory is short or the disk is under its floor.

## 3c. Machine care: one reading of the machine

The machine's housekeeping runs in `MachineCare` (`Core/MachineCare*.cs`, M.ORCH-T4996), inside the daemon process on a timer of its own
(`MachineCareSeconds`, 15), so none of it is a step of the pacing tick. Each look starts the jobs that are due, each on its own task and never
twice at once, so one that hangs or fails holds up no other. It is said in the log once, after `MachineCareStuckMinutes` (10) when it hangs.

| Job | When | Which daemon |
|---|---|---|
| The RAM guard's and the disk floor's judgments, the drives, the disk watch and self-cleanup, the SQL Server keeper | every look | every one: they guard the machine, and the lease is a row in the database they keep alive |
| Machine health, what an agent costs, the health lines and the hub's links probe | `HealthSampleSeconds` | every one; only the lease holder learns agent costs |
| The SQL Server memory cap (never under 4096 MB) | when `SqlServerMaxMemoryMb` changes | the `machine-care` lease holder |
| The pagefile check | `PagefileCheckHours` | the lease holder |
| Ended sessions' temp folders and the resource-ledger sweep | `SessionTempPruneMinutes` | the lease holder |
| The probe CLIs | `HealthProbeMachineSeconds`, `HealthProbeLinksSeconds` | the lease holder |
| Health rows, and once per process the old builds' unpacked files | `HealthSampleSeconds` | the machine's own daemon process, never one run inside a CLI |

**The readings** (`MachineCareReadings`): RAM, volumes, the RAM guard's level, the disk hold, machine health, and how each job stands. The
daemon and the mesh rows it publishes read them in the process; UiHost reads the machine-local `machine-care` state row, which only the lease
holder writes. Each reading has its own time. One older than `MachineCareStaleSeconds` (60) is not used, and its reader measures for itself.
The repo gates (section 3b) are handed nothing until RAM and disk space have each been judged once.

**Not on it:** `MemoryGuard.Shared` and `DiskGuard.Shared` still judge in each process that starts work, as before. Old-log pruning, the process
reaper and the old side-by-side versions are still in the pacing loop.

## 4. Duplicated between the Launcher and the engine

The Launcher came first and still does, for its own tabs, things the engine now owns. On a machine with the engine
installed the Launcher reads the engine's contract; its own copy stays only for a machine without the engine.

| What both do | Launcher | Engine | Ticket |
|---|---|---|---|
| List logins and their look | `ClaudeAccounts`, `AccountScope`, `LoginLook` scan `.claude-accounts` | `AccountDirs`, the `accounts` table | M.LNCH-T259 (reads M.ORCH-T4978) |
| Start a CLI | `host` in a Windows Terminal tab | `TermLauncher` under its own CliHost; `orchestrator start --window` | M.LNCH-T260, M.ORCH-T4982, M.ORCH-T3318 |
| A window per CLI (was one per login until M.ORCH-T5111), titled with the login's initials and coloured as the login | `wt -w <alias>` (M.ORCH-T616) | the CLI window opener, `wt -w cli-<session>` | M.ORCH-T4981, M.ORCH-T5111, M.LNCH-T260 |
| List running CLIs | its own host tabs, found by the engine's `HostSessionScanner` | the CliHost registry | M.LNCH-T260 (reads M.ORCH-T4979) |
| A Claude CLI's billing environment | `ProviderCredentials.Apply`, `ClaudeBillingMode`, `ClaudeAuthStatus` | `ClaudeLaunchEnv` | M.LNCH-T261 |
| Restart-resume on a billing switch or account move | `HostControlPipeServer`, `ClaudeRestartGate` | `TermRelaunch` | M.LNCH-T261 |
| The project roster and tab colours | its `settings.json` | `agent-settings.json` (`ProjectRoster`) | M.LNCH-T262 |
| Usage and pace for a login | `ClaudeStatusService` (hidden) | the daemon's `rl-status` and the `logins` kind | M.LNCH-T259 |
