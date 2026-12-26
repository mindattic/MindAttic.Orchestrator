---
layer: contract
status: skeleton
ticket: M.ORCH-T3642
---
# Electron UI protocol

Skeleton written with [architecture.md](architecture.md) (M.ORCH-T3642). The envelope, hello, auth and snapshot/patch
rules are the kit's (`@mindattic/electron-bridge`, `MindAttic.Components.Electron.Host`); the method and slice names below
are the Orchestrator's.

## 0. The contract

One schema-first file declares the Orchestrator's methods, state paths and events (M.ORCH-T3644):
`src/MindAttic.SideBar.Contract/src/contract.ts` (package `@mindattic/orchestrator-contract`), written with the kit's
`t` schema builder and `defineContract`. Nothing else declares the wire shapes: Electron and ChatHost import it and call
UiHost through the kit's `createTypedClient`, and `npm run build` there runs the kit's `mindattic-contract` generator
with `--records-out` and `--methods-out`. It writes `Orchestrator.Contract.g.cs` (namespace
`MindAttic.SideBar.Ui.Contract`, needing only System.Text.Json: a record per params, result, state and event shape,
the enums, and the `OrchestratorMethodNames`, `OrchestratorStatePaths` and `OrchestratorEventNames` constants),
`contract.schema.json`, the same contract as JSON Schema, and `Orchestrator.Methods.g.cs`, the `[HostMethod]` interface
`IOrchestratorMethods` for the kit's `AddContract<TMethods, TImpl>()`. A shape used in more than one place is named with
`.named(...)` (`HostInstruction`, `HostInstructionKind`, `InboxAction`, `InboxActResult`, `BillingMode`, `BuildKind`,
`HostInfo`) so its C# type has that name; the rest are named after their method, state path or event. The flow for a change: edit `contract.ts`, run `npm run build` in that package, commit `contract.ts` with the
generated files; never edit a generated file. Framing, hello, tokens, `state.snapshot`/`state.patch` and resume come
from the kit; neither Core nor UiHost holds framing code.

Naming: dashboard actions are `cmd.<area>.<verb>` (section 5), ChatHost methods `chat.*` (section 7), state paths the
dashboard's slices (section 4), events named without the `event.` prefix (`toast`, `notify`, `focusTab`, `sound`). Each
method, slice and event is added to `contract.ts` by the task that implements it. Declared so far: every `cmd.*` method
of section 5, the `host.info` state path `{ machine, nodeId, appVersion: "vN", build: "Debug" | "Release",
uptimeSeconds, capabilities }` (`capabilities`: the Windows-only features this OS has, M.ORCH-T3956), the `dashboard` state path (`DashboardSlice { meshUiOffline }`: the model's own state), the `tabs`
state path (`TabsSlice`: every login's tabs in order and the moves in flight), `hostStats` (`HostStatsSlice`: this
machine's drives and RAM, the memory guard's `MemoryState`, the disk floor's `DiskHold`, the /allocate switch, connected
members, every mesh node's `NodeHostStats` and `daemonRunning`, whether this machine's daemon holds its mutex, null
until a host reads it, M.ORCH-T4088), `sessions` (`SessionsSlice { saving, loading, shown, chosen }`: `shown` the CLI tab a window last had on screen, null for none, and `chosen` by login email the tab it last had there, both kept over a restart, M.ORCH-T4349), `plans` (`PlansSlice`:
every saved plan newest first, whether the list is open, its texts and the Roadmap's done share), `notices`
(`NoticesSlice`: the status-bar messages not dismissed, as `StatusNotice`), `notifications` (`NotificationsSlice`: the shared
toasts alive, each a `ToastItem` of its id and `ToastRow`), `inbox` (`InboxSlice`: the `InboxRow`s waiting on the owner),
`waiting` (`WaitingSlice`: the CLIs waiting on the person, oldest first), `prompts` (`PromptsSlice`: every CLI's
`PromptQueueState` with its `QueuedPrompt`s), `phases` (`PhasesSlice`: every repo's `PhaseRow` on the Roadmap with its
`PhaseEpic`s), `activity` (`LiveActivitySlice`: the running sessions with no ticket, as `LiveActivityRow`), `billing`
(`BillingSlice`: who every CLI bills and what the last switch said), `logins` (`LoginsSlice`: every `LoginCard` with its
5-hour and weekly `UsageWindow`), `charts` (`ChartsSlice`: every `LoginChart`, its `ChartSeries` and cutoffs), `presence` (`PresenceSlice`: by CLI
session id, the other nodes' `PresenceMarkInfo`), `sidebar` (`SidebarSlice`: every `SidebarMachine` > `SidebarLogin` >
`SidebarCli`, each node's expansion and each login's lock included), `assigned` (`AssignedSlice`: the Assigned to picker's
`PersonEntry`s and each login's `LoginAssigned`, its `WorkTicket`s assigned, unassigned and on its Queue's four tabs),
`agents` (`AgentsSlice`: each login's `LoginAgents`, an `AgentEntry` per agent not retired), `repos` (`ReposSlice`: every
`RepoTileEntry` and the cross-repo queue's `QueueRowEntry`s in rank order), `users` (`UsersSlice`: every login's `UserRow`
and each roster member's `UserCredentialRow`, whether a credential is saved and what the last Save or Delete said, never
the password), `orgs` (`OrgsSlice`: every `OrgRow` pill, the default first, and the org shown), `ticketTree`
(`TicketTreeSlice`: every `TicketTreeRepo` and, in tree order, the `TicketTreeNode`s under whatever a login expanded, each
with its parent, level, status, approval, priority, estimate, blocked flag, leaf roll-up and `TicketWorker`), `unattended`
(`UnattendedSlice`: the master /allocate switch, the memory guard's level, every `UnattendedLogin` but the API key's in its
`UnattendedState` with its line, until when, its usage against its own cutoffs, its working and queued tickets and its
`UnattendedCli`s, and the CLIs no login is known for; a CLI on another mesh machine names it in `node`, null on this one), `guard` (`GuardSlice`: whether the memory guard is on, its
`MemoryLevel`, the `MemoryReading` it judged and why, dormant or not, its `MemoryLines`, how many more subagents fit, what
it holds back, whether new work is held by hand and its last `GuardAction`s), and the four
UiHost events.

Where the generator writes (M.ORCH-T3789): `--records-out` is `src/MindAttic.SideBar.Core/Ui/Contract`
(`Orchestrator.Contract.g.cs` and `contract.schema.json`), so the records compile in Core, which needs nothing from
ASP.NET Core and stays UI-neutral and WPF-safe; `--methods-out` is `src/MindAttic.SideBar.UiHost/Contract`
(`Orchestrator.Methods.g.cs`, the one file that uses the kit host). The package keeps no generated copy. UiHost binds the
interface with `builder.AddContract<IOrchestratorMethods, OrchestratorMethods>()` and keeps `host.info` in the kit's state
store (`HostInfoService`: the machine name, this node's mesh NodeId or empty when it isn't enrolled, `vN` from the
build's version, Debug or Release, and uptime since the host started, refreshed every minute). Each `cmd.*` method runs
the same-named command on UiHost's own `DashboardModel` (M.ORCH-T3645; started with the host on a `ThreadPoolUiScheduler`,
stopped at exit, and built over this machine's settings `JsonStore` and the `OrchestratorOptions` loaded from it,
M.ORCH-T3816), its params handed over as their JSON and its result read back as the contract's record; refusals and
commands only WPF runs answer the 2000-range errors of section 3.

One codegen path (M.ORCH-T3719): the Contract package's `npm run build` is the only place the generator runs. The
Electron app depends on that package (`@mindattic/orchestrator-contract`, a `file:` link) and imports its contract, and its
`build` and `release` scripts run `gen:contract` (that package's build) first; run `npm ci` in the Contract package once
before. The JSON Schema export is `src/MindAttic.SideBar.Core/Ui/Contract/contract.schema.json`. Two drift checks
regenerate into a temp folder and compare with the checked-in files, failing when `contract.ts` changed without a build:
`npm test` in the Contract package (`test/generated.test.ts`) and the NUnit `ContractDriftTests`.

Slices (M.ORCH-T3646): a Core area model implements `IUiSliceSource` (`Core/Ui/IUiSliceSource.cs`: its contract state
path, its current slice as a plain record whose JSON matches the path's contract type, and `Changed`). UiHost's
`SliceAdapter` publishes every source registered as `IUiSliceSource` into the kit's state store at its path, once at
start and then once per burst of `Changed`, gathered for `UiHostSliceCoalesceMs` (default 33, 0 to 1000; the kit store
diffs and pushes but doesn't batch). So far: `DashboardModel` itself at `dashboard` (M.ORCH-T3771),
`DashboardModel.Tabs` at `tabs`, and (M.ORCH-T3772) `DashboardModel.HostStats` at `hostStats`, `DashboardModel.Sessions`
at `sessions` and `DashboardModel.Plans` at `plans` (the dashboard's one plans list, which WPF's root tab now shows),
`DashboardModel.Notices`' four `UiSliceValue` sources at `notices`, `notifications`, `inbox` and `waiting` (each set as WPF
works it out), `DashboardModel.Prompts` at `prompts` (read from the shared replica's `queue/` rows),
`DashboardModel.Plans.PhasesSource` at `phases` (set when the Roadmap is read), and `DashboardModel.LiveActivity` at
`activity` and `DashboardModel.Billing` at `billing` (WPF's global tab feeds both), and `DashboardModel.Logins`' two
`UiSliceValue` sources at `logins` and `charts` (set by `LoginCardsModel.Update`, which WPF doesn't call yet),
`DashboardModel.Presence.Source` at `presence` (set by each `Snapshot` WPF takes, and in UiHost by `DashboardModel.PresenceFeed`, M.ORCH-T4074) and `DashboardModel.Sidebar` at
`sidebar` (set by `SidebarModel.Update`, which WPF doesn't call yet). Expansion and locks have no slice of their own: the
sidebar carries them. `DashboardModel.Work`'s three `UiSliceValue` sources publish at `assigned`, `agents` and `repos`
(WPF's global tab sets them as it applies the people and tickets, the agents read and the plan), `DashboardModel.Users.Source`
at `users` (the rows set with each tabs apply, the credentials when User Management reads or changes them) and
`DashboardModel.Orgs.Source` at `orgs` (the global tab's `OrgsModel`, published with each pill update and org switch), and
`DashboardModel.TicketTree` at `ticketTree` (M.ORCH-T3872: read-only from the ticket database through the process's
`TicketCache`, read again only when the store's change version moved, looked at every 15 s while UiHost runs; only the
children of what some login expanded with `cmd.tickets.expand` are in it). `DashboardModel.Unattended` publishes at `unattended`
(M.ORCH-T3876: read from the store's settings, cutoffs, allowances and locks, the account roster, the CLI roster, the
shared memory guard and the ticket cache every 15 s while UiHost listens; `orchestrator unattended` prints the same). In a mesh
UiHost's slice also lists the other members' CLIs (M.ORCH-T4306, `UnattendedPeers`): each member a gateway is paired with here
is asked its roster at its gateway's `GET /mesh/allocate` with this machine's peer key (a peer's token only), off the pass's
thread and at most once per 15 s, and the slice is read again when theirs change; one that doesn't answer or is older lists none.
`GuardModel` publishes at `guard` (M.ORCH-T3877: `MemoryGuard.Shared`'s judgment at each poll while UiHost listens; its last
actions are the ones this process took or saw, the guard's last reclaim included, not the daemon's sheds).

## 1. Envelope

JSON-RPC 2.0, one message per WebSocket text frame, UTF-8, camelCase, one shared `JsonSerializerOptions` in .NET.

- Request: `{ "jsonrpc": "2.0", "id": 7, "method": "cmd.tab.rename", "params": { ... } }`
- Response: `{ "jsonrpc": "2.0", "id": 7, "result": { ... } }` or `{ ..., "error": { "code", "message", "data" } }`
- Notification (either direction): no `id`.
- Cancellation: notification `$/cancel` `{ "id": 7 }`. The handler sees a cancelled token; the response is error
  `-32800`.
- Every client request has a timeout (default 30 s, per-method override in the contract). A timed-out request is
  cancelled and fails with `Timeout` on the client.

## 2. Hello

The first frame from the client, within `UiHelloTimeoutSeconds`:

```json
{ "jsonrpc": "2.0", "id": 1, "method": "session.hello",
  "params": { "token": "<from the token file>", "protocolVersion": 1, "client": "electron-main", "clientVersion": "vN",
              "capabilities": ["state.patch", "resume"], "role": "electron" } }
```

`role` (kit Electron Host 3.0.0, M.ORCH-T3801; `src/MindAttic.SideBar.UiHost/CallerRoles.cs`) is what the caller is;
a client that sends none has the role `""`, held to the same rules as `test`.

| Role | Who | May call on UiHost |
|---|---|---|
| `electron` | the Electron renderer's bridge | `host.info` and every `cmd.*` method |
| `tauri` | the Tauri shell's renderer (M.ORCH-T4163) | the same as `electron` |
| `maui` | the MAUI app (M.ORCH-T4163) | the same as `electron` |
| `wpfshell` | the WPF shell (M.ORCH-T4333) | the same as `electron` |
| `chathost` | the Node ChatHost | the same as `electron`, plus the ChatHost-only methods (`chat.launchEnv`, `log.write`) |
| `test` | a test fixture's client | the same as `electron`; never the ChatHost-only methods |
| `remote` | a paired remote client, as the Gateway relay (M.ORCH-T3960) declares it (M.ORCH-T4761) | only the remote allow-list below |

ChatHost-only methods (`chat.launchEnv`, `log.write`, as they reach the contract) call `CallerRoles.RequireChatHost` and
answer 1006 Forbidden to every role but `chathost`, the four frontends included.

**UiHost's remote allow-list** (`CallerRoles.RemoteAllowed`): views and reads that change nothing on this machine but the
caller's own view.

- `cmd.tickets.expand`, `cmd.tickets.collapse`, `cmd.tickets.reveal`
- `cmd.sidebar.setExpanded`
- `cmd.sessions.page`
- `cmd.notices.dismiss`
- `cmd.notifications.markRead`
- `cmd.wall.watch`

It is an allow-list, not a deny-list. `OrchestratorMethods` calls `CallerRoles.RefuseRemote` as the kit creates it for
each call, so every contract method (`host.info`, `chat.launchEnv` and every other `cmd.*`, one added later included)
answers a `remote` caller 1006 Forbidden with `data: { role, allowed }` (`allowed` sorted) until it is listed, and writes
one warning line naming the session id and the method, never the params. Every other role passes that check unchanged.

The kit's own methods, `host.shutdown` and `state.*`, are not contract methods, so they are outside UiHost's check. A remote relay must therefore not declare the shutdown capability in its hello until the kit can refuse it
by role (M.COMP-T666).

**ChatHost's remote allow-list** (`remoteAllowed` in `src/MindAttic.SideBar.ChatHost/src/roles.ts`, section 7):
`chat.list`, `chat.subscribe`, `chat.unsubscribe`, `chat.history`, `chat.send`, `chat.permission.respond`, `chat.respond`,
`chat.question.respond`. Left off on purpose: `chat.create` and `chat.reopen` (they start a session with a launch
environment), `chat.searchFiles` (it reads the machine's files), `chat.rename`, `chat.close`, `chat.setMode`,
`chat.setModel` and `chathost.drain`. `CallerRoles.guard` wraps every method mapped on the host, so a method added later is
refused to a remote caller until it is listed; the refusal is the bridge's `forbidden` (1006) with
`data: { role: "remote", allowed }` and one warning line naming the method and session, never the params. The Node bridge
does not expose hello's `role` to a method, so a ChatHost session is `local` unless whatever accepts the remote connection
calls `CallerRoles.markRemote(sessionId)` (and `forget(sessionId)` on close). Nothing does yet; the Gateway relay
(M.ORCH-T3960) will.

Result: `{ "protocolVersion": 1, "host": "UiHost" | "ChatHost", "hostVersion": "vN", "pid", "capabilities": [...],
"sessionId" }`.

| Close code | Meaning |
|---|---|
| 4400 | first frame was not `session.hello`, or it was malformed |
| 4401 | wrong token |
| 4408 | no hello within the timeout |
| 4426 | protocol version not supported; close reason carries the host's version |
| 4429 | client fell too far behind (send queue over its cap); reconnect and resume |

Capabilities let an older Electron talk to a newer host and the reverse: a feature is used only when both sides list it.

## 3. Errors

| Code | Name | When |
|---|---|---|
| -32700, -32600, -32601, -32602, -32603 | JSON-RPC standard | parse, invalid request, unknown method, bad params, internal |
| -32800 | Cancelled | `$/cancel` or the client timed out |
| 1001 | HostUnavailable | the service behind the method is down (Daemon, database, CliHost) |
| 1002 | NotFound | the tab, login, chat or session id does not exist |
| 1003 | Conflict | the target changed since the client's `rev`; `data` carries the current value |
| 1004 | Refused | a rule refused it (pace cutoff, lock, ACL); `message` is shown to the person as is |
| 1005 | Busy | the target is mid-operation (a running turn, a deploy) |
| 1006 | Forbidden | the caller's hello `role` may not call this method (section 2); `data: { role, allowed }` |
| 2000 | NotAvailableHere | a `cmd.*` command declared in Core that only the WPF host runs so far; `message` names it, `data: { method }` |
| 2001 | CommandRefused | Core refused a `cmd.*` command (params of another shape, or its check found them wrong); `message` is Core's problems, `data: { method, problems }` |
| 2002 | UnknownCommand | the contract names a `cmd.*` command Core doesn't declare; `data: { method }` |

`message` is plain English for the person; `data` never carries a secret.

## 4. State slices

These are the kit's own methods (`@mindattic/electron-bridge`'s `StateMirror` and `MindAttic.Components.Electron.Host`'s
`StateStore` and `PatchPublisher`); a slice is named by its state path (M.ORCH-T4370):

- `state.subscribe { paths: ["tabs", "logins"] }` (the `state` capability) returns `{ paths }`, then one `state.snapshot`
  per path. An unknown path is refused, and so is `paths` that isn't an array of strings.
- `state.snapshot { path, epoch, seq, value }`: the whole slice, the host's `epoch` (a string, new at each host start)
  and the path's `seq`.
- `state.patch { path, seq, ops }` (sent only to a session with the `state.patch` capability; one without it gets a
  `state.snapshot` at each change): RFC 6902 ops turning the value at `seq - 1` into the value at `seq`. A client drops a
  patch at or below the seq it has; one that skips a seq, or doesn't apply, makes it call `state.subscribe` for that path
  again and wait for the snapshot.
- `state.resume { epoch, paths: { "tabs": 41 } }` (the `state.resume` capability), after a reconnect, with the epoch and
  each path's last seq the client has: returns `{ replayed, snapshots }` (the paths in each), then the missed
  `state.patch` notifications for a path whose seq is still in the host's kept patches under the same epoch, else a
  `state.snapshot`.
- `state.unsubscribe { paths }` returns `{}`.
- Patches are batched for `UiHostSliceCoalesceMs` (per slice, in UiHost's `SliceAdapter`); seqs are per path and start
  again with each host start, when the new `epoch` makes every resume a snapshot.

Slices (filled in by M.ORCH-T3646 and the Core extraction tasks T3679 to T3690): `host`, `tabs`, `logins`, `usage`,
`presence`, `sidebar`, `notices`, `inbox`, `queue`, `plans`, `work`, `agents`, `activity`, `hostStats`, `people`,
`orgs`, `settings`.

### Who drives each slice (M.ORCH-T4022)

A slice is live in UiHost with no WPF only when Core reads its data itself; one set only from the WPF project stays at
its empty value in a WPF-less UiHost. The audit of every published `IUiSliceSource` and `UiSliceValue`, and the ticket
moving each WPF-fed one into Core (all required by the cut-over, M.ORCH-T3766):

Everything Core polls for these slices runs as a `BackgroundPoll` (M.ORCH-T5539): one thread for local reads and one for reads over
the network, both at `SideBarPollPriority` (`Lowest`), one pass at a time, each poll every `SideBarPollSeconds` (20) after its last
pass ended. A poll with a setting of its own waits for the longer of the two. The page's own polls (`renderer/shared/poll.ts`) take the
interval from `preferences.pollSeconds` and run in idle callbacks. What is pushed (the status stream's readings, shared rows, chat
and terminal output) and a refresh a command asks for don't wait for a poll. The exception is a member PC's look for consent requests,
every `HubConsentPollSeconds` (5), since one lapses after 30 seconds.

A feed that is told when its data changes is a `PushedRead` instead (M.ORCH-T5727), and has no interval. It reads at its start, when
one of its topics is signalled on `DashboardModel.Topics`, and on `Soon()`. Signals within `SideBarPushGatherMs` (50) make one read;
one that comes during a read makes one more. The topics are the bus's `changed` notices ([app-bus.md](../app-bus.md)) plus `agent-state`,
`activity` and `mesh-poke`, which no notice numbers. After a reconnect only a topic with a newer number is read again; a daemon with
another epoch makes every pushed feed read, and the three kinds with no number are read on every connect. What UiHost writes itself
signals its own feeds directly, so they follow it with no daemon running. Polls move to pushed reads one by one.

| Slice | Driven by | Follow-up |
|---|---|---|
| `phases` (and the `plans` Roadmap percent) | Core: `DashboardModel.Roadmap` (`RoadmapWatch`) reads the Roadmap while the model runs, again when the ticket database's change version moves; WPF pokes it on each ticket change | - |
| `ticketTree` | Core: `TicketTreeModel.WatchAsync` | - |
| `dashboard` | Core: the shared UI replica's offline state | - |
| `unattended`, `guard` | Core: `UnattendedModel` and `GuardModel` read as `BackgroundPoll`s while UiHost listens | - |
| `foreman` | Core: `ForemanFeed` reads the daemon's `foreman` state row (`Foreman/ForemanLoop.cs`), the `ForemanMode` setting and whether the daemon runs as a `BackgroundPoll`, and again at once when `cmd.settings.set` saves `ForemanMode` | M.ORCH-T5555 |
| `stories` | Core: `StoriesFeed` reads the ticket database as a `BackgroundPoll`, only when its change version moved: stories done of all, open tickets, and each unfinished repo's milestone | M.ORCH-T5591 |
| `providerUsage` | Core: `ProviderUsageFeed` after each `LoginsFeed` pass: the 5-hour and weekly limits every provider but Claude (Codex) reported of itself, from its snapshot's `ProviderUsage`, with the `ProviderCapPercent` setting | M.ORCH-T5626 |
| `logins`, `charts` | Core: `DashboardModel.LoginsFeed` (`LoginCardsFeed`) every `SideBarPollSeconds` (or `DashboardPollSeconds` when longer), with the status stream's pushed meter readings (`LiveReadings`, followed by `DashboardModel.FollowStatusAsync`) laid over the cards as they land; WPF no longer feeds them | - |
| `sidebar` | Core: `SidebarFeed` builds this machine's section from the cards and tabs, and every other machine's from `DashboardModel.MeshFeed`'s mesh read every `MeshDashboardReadSeconds` (none outside a mesh); the same read gives `LoginsFeed` the other nodes' roster readings, and while WPF isn't running (`DashboardPresence`) it publishes this machine's logins' usage from the cards, as WPF's mesh read does when it is. A remote start's or stop's answer stays under its login (`MeshFeed.Said`, set by `cmd.mesh.startOnPeer`, `cmd.mesh.stopOnPeer` and a peer `cmd.cli.new`) | M.ORCH-T4061 |
| `assigned`, `agents`, `repos` | Core: `DashboardModel.WorkFeed` after each `LoginsFeed` pass, from its snapshot and logins plus the plan, the agents, the closed tickets and the names; WPF still sets its own model | M.ORCH-T4024 |
| `users`, `orgs` | Core: `DashboardModel.PeopleFeed` after each `LoginsFeed` pass: every login's row from its tab, lock and CLI tabs, the roster's credential state every `UsersCredentialReadSeconds` (never a password), the orgs read and their pills; WPF still sets its own model | M.ORCH-T4025 |
| `projects` | Core: `ProjectsModel` from the tagged roster (`ProjectRoster.LoadTaggedAsync`) when UiHost starts and on each `cmd.projects.refresh`: each repo's name, folder and whether it's cloned here, or why the roster is empty | M.ORCH-T4053 |
| `audit` | Core: `AuditRunModel` from the last saved audit report (`AuditRunner.Latest`) when UiHost starts and after each `cmd.audit.run`: when it ran and over what, its drift, missing shared files and duplicates, whether a run is going and why the last one failed | M.ORCH-T4078 |
| `layout` | Core: `LayoutModel` from the shared UI state's `sidebar/width` row (`MeshUiKeys.SidebarWidth`) and its `sidebar/compact` row (`MeshUiKeys.SidebarCompact`, Compact layout on or off, M.ORCH-T4123), republished when another node writes either; the width's renderer half waits on the kit's controlled AppFrame sidebar width (M.ORCH-T4023) | M.ORCH-T4064 |
| `preferences` | Core: `PreferencesModel` from the settings' Theme and Font (`{ theme, font }`, theme Light or Dark), read again at each poll and at once when a `setting/` row reaches the shared UI state, so a change made in WPF, the Vault or on another node (`MeshSettings.Follow`) is followed | M.ORCH-T4086 |
| `welcome` | Core: `WelcomeCommands` over `WelcomeModel.Process` (`WelcomeSlice { status: WelcomeStatus { missingTools, claudeMissing, gitHubSignedIn, workspaceRoot, workspaceEmpty, claudeSignedIn, firstRepo, needed }, needed, note, busy, createdRepo }`), read once off the caller when the slice is first asked for and published again on each `WelcomeModel.Changed`; no token is in it | M.ORCH-T4199 |
| `plans` rows, `activity` | Core: `DashboardModel.PlansActivityFeed` after each `LoginsFeed` pass: the saved plans of the workspace and the snapshot's repos, and the snapshot's agent board; WPF still sets its own model | M.ORCH-T4026 |
| `tabs` | Core: `DashboardModel.TabsFeed` after each `LoginsFeed` pass mirrors this machine's hosted CLIs (`TermSessions.Enumerate`) under their logins, each one's badge (`TermActivity`) as its status and a locked login's tabs locked; WPF still mirrors its own strip into its own model | M.ORCH-T4046 |
| `hostStats`, `billing` | Core: `DashboardModel.HostStatusFeed` after each `LoginsFeed` pass: this machine's drives, RAM, memory and disk guards, allocate's switch, the host's connected members and whether the daemon is running (`Installer.DaemonRunning`, M.ORCH-T4088), every node's RAM and CPU from `MeshFeed`'s last read, and the snapshot's billing; WPF still sets its own model | M.ORCH-T4046 |
| `flow.topology`, `flow.metrics` | Core: `FlowTopologyModel` (`{ nodes: FlowNode { id, kind, machine, label }, edges: FlowEdge { id, kind, from, to, sub, path } }`) from the edges UiHost's own `FlowRegistry` counts (its `/ui` sessions, `/term` pages and their CliHost pipes, its app bus edge) and the nodes at their ends, published again only when an edge comes or goes (`FlowRegistry.Changed`); `FlowMetricsModel` (`{ at, edges: by edge id FlowEdgeMetrics { bytesSentPerSecond, bytesReceivedPerSecond, messagesSentPerSecond, messagesReceivedPerSecond, queue, lastActivity, errors, roundTripMs } }`), sampled by UiHost's `FlowMetricsSampler` once per `FlowSampleMs` and only while a session is subscribed to `flow.metrics` (`HostSession.IsSubscribed`), so with no subscriber it keeps its last value; `queue` is null, no edge's owner reporting one. Not in them yet: the processes with no edge here, from the discovery files, `TermSessions` and the process tree (M.ORCH-T4428), and the edges other processes count, the Gateway's `/mesh/flow` and the daemon's among them (M.ORCH-T4430) | M.ORCH-T3948 |
| `prompts` | Core: `PromptsModel` follows the shared UI replica's queue rows | - |
| `sessions` | Core: `SessionsModel`'s saving and loading flags, set only by quick save and load: Quick Save All runs in Core (M.ORCH-T4111), and so does Quick Load All (M.ORCH-T4112), so UiHost shows both. At UiHost's start `StartRestore` (M.ORCH-T4085) reopens the last run's tabs whose CliHost died, with no prompt as WPF does, then (M.ORCH-T4290) runs Quick Load All on its own when the newer of the last save state and that autosave was saved after the state last restored: a CLI that outlived the last run gets only its /crossrepo and /allocate back, a reopened one its `/quickload` or a "carry on". It keeps the open CLIs in the session-restore file for the next start, each with the Claude session its badge names (`TermActivityEntry.SessionId`, M.ORCH-T4292), so it reopens with `claude --resume`. None of it runs while a running WPF dashboard owns that file. The tab a window reports on screen (`cmd.presence.report`) and each login's last one there are kept in that file (M.ORCH-T4302) and, while `StartRestore` tracks, on the slice as `shown` and `chosen` (`CliHostOpenClis.Kept` through `SessionsModel.Keep`, M.ORCH-T4349; `chosen` lists a login only while that tab is open on this machine). The renderer's main window, still on its start page when the sessions and tabs slices first arrive (no saved page, no start link), opens on `shown` if that tab is open, and a login's page opens on its `chosen` tab; a page asked for stands | - |
| `waiting`, `notices` | Core: `DashboardModel.NoticesFeed` after each `LoginsFeed` pass: the CLIs asking the person, this machine's hosted ones by their badge (`TermActivity`) and every online peer's from `MeshFeed`'s last read, through `NoticesModel.Waiting.Update`, and the status bar's notices (`StatusNotices.Gather`: the snapshot's warnings, the host readout's disk hold and allocate pause, the mesh read's outage and schema lag, the shared UI's offline state, the stale checkouts and the waiting joins) through `NoticesModel.Shown`, capped at `MaxNotices`; WPF gathers its own the same way | M.ORCH-T4055 |
| `notifications`, `inbox` | Core: `DashboardModel.InboxFeed`: after each `LoginsFeed` pass the owner inbox of its snapshot and plan (`OwnerInbox`), with the host's consent requests on a member's PC (`DashboardModel.Consents`, a `ConsentPoll` every `HubConsentPollSeconds` that WPF's `ConsentsNow` delegates to; `ReadConsents` stands in for it in tests), into `NoticesModel.Inbox`, and the shared toasts read through `NoticesModel.Live` on each pass, whenever a toast's shared row changes and when the next live one expires, the expired rows deleted; WPF still sets its own model | M.ORCH-T4056, M.ORCH-T4063 |
| `presence` | This window's row: Electron reports its shown and open tabs and last input through `cmd.presence.report`, which Core `PresenceModel.Publish`es as WPF's presence timer does; the slice of the other nodes' marks is worked out in Core by `PresenceFeed` (`PresenceModel.Snapshot` over the shared replica's presence rows and `MeshFeed`'s last read, each node named as the sidebar names it), after every mesh read and presence row change, as WPF's ShowPresence does | M.ORCH-T4057, M.ORCH-T4074 |

## 5. UiHost methods

- `cmd.*`: one method per dashboard action (M.ORCH-T3691), declared in Core's `DashboardCommands` (on
  `DashboardModel.Commands`) with its params record, result record and params check; the WPF dashboard calls the same
  names through `MainViewModel.RunCommand`. Params arrive as the record's JSON (web casing); a command that takes none
  accepts null. Each takes ids, never display text. A refusal (unknown name, params of another shape, a failed check,
  or a command the host doesn't run) returns its problems, never a guess. A command needing the window's own process
  (open or reveal a file, open Tickets Desktop) returns a `HostInstruction { kind, target, launch? }` that Electron main or WPF
  carries out; UiHost never opens a window. The ticket kinds carry `launch`, Tickets Desktop's path and arguments, since
  only Core knows where it is installed; Electron's renderer hands the result to `carryOut` (app/hostInstruction.ts) and Main
  runs it (shared/hostInstruction.ts), starting no program but Tickets Desktop (M.ORCH-T4031). Billing is only ever set by a person's explicit `cmd.billing.set`.

  | Method | Params | Result | WPF origin | Run by |
  |---|---|---|---|---|
  | `cmd.tickets.open` | `OpenTicketCommand { id }` | `HostInstruction openTicket` | any ticket link (OpenInTicketsCommand) | Core |
  | `cmd.tickets.app` | none | `HostInstruction openTicketsApp` | the Tickets button (OpenTicketsAppCommand) | Core |
  | `cmd.roadmap.show` | `repo?` | `HostInstruction openRoadmap` | Dashboard menu > Roadmap (ShowRoadmapCommand); the sidebar's Stories strip, at a repo | Core |
  | `cmd.tickets.expand` | `ExpandTicketCommand { id, login? }` (a repo or a ticket; no login: the global login) | bool (newly expanded) | the ticket tree's chevron (Electron) | Core |
  | `cmd.tickets.collapse` | `CollapseTicketCommand { id, login? }` | bool (was expanded) | the ticket tree's chevron (Electron) | Core |
  | `cmd.tickets.reveal` | `RevealTicketCommand { id, login? }` | `TicketReveal { repo, ancestors }` or null (no such ticket) | tickets/{id} and find by ID for a ticket the slice hasn't loaded (Electron) | Core (TicketTreeModel.Reveal, M.ORCH-T4062): its repo and every ancestor expanded for the login, so the slice loads it |
  | `cmd.plans.toggle` | none | bool (open) | the menu bar's Plans button (TogglePlansCommand) | host |
  | `cmd.plans.close` | none | bool | the Plans list's close button, Esc (ClosePlansCommand) | host |
  | `cmd.plans.open` | `OpenPlanCommand { path }` (full path) | `HostInstruction openFile` | a plan row's title (OpenPlanCommand) | Core |
  | `cmd.plans.reveal` | `RevealPlanCommand { path }` (full path) | `HostInstruction revealFile` | a plan row's folder button (RevealPlanCommand) | Core |
  | `cmd.sidebar.setExpanded` | `SetExpandedCommand { machine, login?, expanded }` | bool | a sidebar node's chevron | Core |
  | `cmd.prompts.reorder` | `PromptReorder { sessionId, itemId, index >= 0 }` | bool (moved) | dragging a queued prompt | Core |
  | `cmd.prompts.remove` | `PromptRemove { sessionId, itemId }` | bool (removed) | a queued prompt's remove button | Core |
  | `cmd.prompts.edit` | `PromptEdit { sessionId, itemId, text }` (text not blank) | bool (changed) | a queued prompt's Edit, F2 or a double-click (PromptQueueModel.Edit, M.ORCH-T4169) | Core (PromptCommands.Edit): the item's text replaced in the shared queue; false when it is sending or gone, or the text is the same |
  | `cmd.prompts.deliverNow` | `PromptDeliverNow { sessionId, itemId }` | bool (moved) | a queued prompt's send-next button | Core |
  | `cmd.prompts.image` | `PromptImageRequest { sessionId, sha256, ext? }` | string or null (a `data:` URL; null when the queue doesn't hold it or it's over PromptImageMaxKB) | a queued image's thumbnail (M.ORCH-T4029) | Core |
  | `cmd.prompts.queue` | `PromptQueueCommand { sessionIds, text, images: { name, mime, dataBase64 }[] }` (the k-th image named by `[Image #k]`) | `PromptQueued { queued, problems }` (the CLIs queued on, or why none) | the compose box's Send (PromptComposeBox) | Core (PromptCommands.Queue, M.ORCH-T4050): each image stored in each CLI's queue (PromptImages.Put, refused over PromptImageMaxKB), the text renumbered (PromptComposeDraft.Finish), queued as this machine; terminal CLIs only, a chat CLI's send is ChatHost's `chat.send` (M.ORCH-T4069) |
  | `cmd.notices.dismiss` | `DismissNotice { id, text }` | bool (dismissed) | the notices window's Dismiss | Core |
  | `cmd.notifications.markRead` | `MarkNotificationsRead { ids }` (at least one) | bool (any deleted) | a toast's dismiss or open (DismissToastCommand, OpenToastCommand) | Core |
  | `cmd.inbox.act` | `InboxAct { id, action, assignee?, by? }` (a row shown; approve, clear, release, delegate, workNow, approveAddition, declineAddition, as the row allows) | `InboxActed { message, changed, release?, start? }` | an inbox row's Approve, Clear, Release, Delegate, Work it now, Approve/Decline addition | Core (WPF also refreshes, releases and starts) |
  | `cmd.queue.start` | `StartQueueCommand { id, login? }` (none: its assignee's, else the login a new tab gets) | `QueueActed { ok, message }` | a queue row's Start (QueueRowViewModel.StartCommand) | Core (QueueCommands, M.ORCH-T4047): the ticket from the last login cards pass's plan (a fresh pass when that doesn't have it workable), opened through the Dispatcher in its repo's own checkout on main; refused for one not in the queue, already worked, unapproved, held by a moving CLI, the API key or a login not signed in |
  | `cmd.queue.release` | `ReleaseQueueCommand { id }` | `QueueActed { ok, message }` | a queue row's Release (QueueRowViewModel.ReleaseCommand) | Core (QueueCommands, M.ORCH-T4047): drops the claim; refused for a ticket nobody claims or a moving CLI holds |
  | `cmd.sessions.quicksaveShown` | `{ sessionId? }` | bool | Dashboard menu > Quicksave this CLI (QuicksaveShownCommand) | host |
  | `cmd.sessions.quickSaveAll` | none | bool | Dashboard menu and tray > Quick Save All (QuickSaveAllCommand) | Core: `OpenCliSaveAll` over the host's open CLIs (`OpenClis.For`); false when one is already running |
  | `cmd.sessions.quickLoadAll` | none | bool | Dashboard menu and tray > Quick Load All (QuickLoadAllCommand) | Core: `OpenCliLoadAll` (M.ORCH-T4112) restores the newer of the last save state and the last run's autosave over the host's open CLIs (`OpenClis.For`): a tab not open is reopened through the seam (`IOpenClis.Reopen`), then each CLI gets `/quickload` on its handoff, else a "carry on", then its /crossrepo and /allocate; false when one is already running |
  | `cmd.report.usage` | none | `HostInstruction openFile` | Dashboard menu > Usage report (UsageReportCommand) | Core (LoginCommands, M.ORCH-T4036) |
  | `cmd.users.addLogin` | `AddLoginCommand { email, displayName? }` | bool | Users > Add login (AddAccountCommand) | Core (LoginCommands, M.ORCH-T4036) |
  | `cmd.users.signIn` | `SignInCommand { email? }` (none: sign in all) | bool, once the browser step is open (or why not); the `users` slice's `signIn` says what to do next and why a sign-in failed | a login card's Sign in, Sign in all | Core (LoginCommands, M.ORCH-T4036), run by the daemon's `engine.logins.signIn` (M.ORCH-T5057) |
  | `cmd.users.signOut` | `SignOutCommand { email }` | bool | a login card's Log out (LogOutCommand) | Core (LoginCommands, M.ORCH-T4036) |
  | `cmd.users.rename` | `RenameLoginCommand { email, newName }` | bool | user settings' name (SaveUserSettingsCommand) | Core (LoginCommands, M.ORCH-T4036) |
  | `cmd.users.lock` | `LockLoginCommand { email, locked }` | bool | a login's Lock / Unlock (ToggleLockCommand) | Core (LoginCommands, M.ORCH-T4037) |
  | `cmd.users.delete` | `DeleteLoginCommand { email }` (refused for the API key, the global login and a login running CLIs) | bool | Settings > Users > Delete (DeleteLoginCommand) | Core (LoginCommands, M.ORCH-T4037) |
  | `cmd.users.saveCredential` | `SaveCredentialCommand { email, password }` (never logged or handed back) | bool | a member's credential Save (UserCredential.Save) | Core (LoginCommands, M.ORCH-T4037) |
  | `cmd.users.deleteCredential` | `DeleteCredentialCommand { email }` | bool | a member's credential Delete (UserCredential.Delete) | Core (LoginCommands, M.ORCH-T4037) |
  | `cmd.orgs.limit` | `SetOrgLimitCommand { email, weeklyPercent?, fiveHourPercent?, reset }` (0 to 100) | bool | user settings' limits, Reset | Core |
  | `cmd.orgs.allow` | `AllowOrgCommand { email, until? }` (ISO 8601; none is the login's weekly reset; never the API key) | bool | /org allow, Pacing and allocation's Allow past target | Core |
  | `cmd.orgs.disallow` | `DisallowOrgCommand { email }` | bool | /org disallow, Pacing and allocation's Disallow | Core |
  | `cmd.orgs.switch` | `SwitchOrgCommand { orgId }` | bool | the org switcher | Core (LookCommands, M.ORCH-T4044) |
  | `cmd.billing.set` | `SetBillingCommand { mode }` (team or api) | bool | the billing switch | host |
  | `cmd.mesh.startOnPeer` | `StartOnPeerCommand { machine, login, repo, prompt? }` | bool (started) | another machine's + Add (MainViewModel.StartOnPeerAsync) | Core (PeerCommands, M.ORCH-T4061): through that machine's gateway paired here (GatewayClient.StartOnPeerAsync); the machine runs its own checks; "Starting…", then its answer, stays under the login in the sidebar |
  | `cmd.mesh.stopOnPeer` | `StopOnPeerCommand { gateway, sessionId }` | bool (stopped) | another machine's CLI Stop (MainViewModel.StopOnPeerAsync) | Core (PeerCommands, M.ORCH-T4061): through that machine's gateway (GatewayClient.StopOnPeerAsync), the session's login and name from the last mesh read; its answer stays under the login |
  | `cmd.mesh.openPeerTab` | `OpenPeerTabCommand { gateway, sessionId }` | bool (opened) | another machine's CLI row (MainViewModel.OpenPeerTab) | Core (PeerCommands.Open, M.ORCH-T4077): the session from the last mesh read becomes a tab in the `tabs` slice (id gateway/session, under its login there, node the gateway), kept in TabsModel.Peers while its gateway lists it or can't be reached; false, with a line under the login, when no gateway to its machine is paired here |
  | `cmd.cli.new` | `NewCliCommand { login, repo, machine?, prompt?, provider?, model?, kind?, elevated?, commandLine?, title? }` (repo: a roster repo or a folder's full path; kind terminal or, Claude only, chat; commandLine: a raw Windows command line run in repo in place of a provider's CLI, title its tab's name, else the folder's) | bool | Dashboard menu > New CLI…, Ctrl+Shift+N (NewCliWindow's Start; Electron's NewCliDialog) | Core: a terminal CLI started headless here, its tab docking once its host registers or, with machine another mesh machine's node id, started by that machine's gateway paired here, whose Core applies its own guards (M.ORCH-T4038) (WPF opens its own tab instead; a chat answers false until ChatHost opens chats). With commandLine (M.ORCH-T4304, for the stress harness's fake CLIs) the command line runs as it is under a CliHost on no login: login isn't read or checked, no provider, agent id, config folder or key is set, the RAM and disk guards still apply, and machine, chat and elevated are refused. Whoever holds the UiHost token can so start any command as the signed-in Windows user, which the owner accepted; it stays behind the loopback listener and the token like every `cmd.*`, and each start logs a warning naming the tab and folder, never the command line. WPF's handler answers false for it |
  | `cmd.cli.providers` | none | `CliProvider[] { key, name, models }` (the Launcher's, its current model first) | the New CLI dialog's provider and model lists | Core |
  | `cmd.tab.close` | `CloseTabCommand { tabId }` | bool (closed) | a CLI tab's close button (the page asks first): Core's `TabActions` ends its hosted session on this machine and drops the tab from the tabs slice; a peer machine's tab, or a host that won't end, answers false (M.ORCH-T4034) | Core |
  | `cmd.tab.rename` | `RenameTabCommand { tabId, title }` | bool | a CLI tab's Rename…: the tabs slice's title (M.ORCH-T4034) | Core |
  | `cmd.tab.setColour` | `SetTabColourCommand { tabId, colour? }` (#RRGGBB; none: its login's) | bool (changed) | a CLI tab's Change Color | Core (TabActions.Recolor, M.ORCH-T4086): the tabs slice's color, shared across the mesh |
  | `cmd.term.key` | `TermKeyCommand { sessionId, key, shift?, ctrl? }` (Enter, Escape, the arrows, Tab, Shift+Tab or Ctrl+C by `KeyboardEvent.key` name; any other is refused) | bool (written) | the compose box's keys while its draft has no text and no images | Core (TermKeyCommands, M.ORCH-T4188): `ComposeKeys.Passthrough`'s win32-input-mode sequence written to the session's CliHost pipe; false for a tab of another node or a CLI that has exited |
  | `cmd.tab.restart` | `RestartTabCommand { tabId }` | bool (asked) | a terminal page's Restart session (orchestrator restart) | Core (TabActions, M.ORCH-T4045): its CliHost's pid, else its folder, names the live CLI (AccountMove.Find), which gets a restart-resume on the same login and session; a peer machine's tab is refused |
  | `cmd.cli.toChat` | `CliToChatCommand { tabId }` | string? (the chat's id) | a terminal page's Open as chat | Core (CliToChat, M.ORCH-T4857): an idle Claude CLI's CliHost, found by pid in the live roster (AccountMove.Find), is closed and its Claude session reopened in ChatHost on the same login and folder (`chat.create`'s `resume`, M.ORCH-T4855), showing its earlier turns (M.ORCH-T4856), or, when an open chat already resumes that session, that chat brought back (`chat.close`, `chat.reopen`) instead of a second one (M.ORCH-T5151); null for another machine's tab, a chat, one working or asking, no live CLI found, a running or asking chat over the same session, or ChatHost's open chats unreadable
  | `cmd.cli.allToChat` | none | string (what it did) | Dashboard > Open every CLI as a chat | Core (CliToChat.ConvertAllAsync, M.ORCH-T4865): every idle local terminal CLI goes through `cmd.cli.toChat`'s conversion one at a time; the answer counts those turned, those busy or asking, and those that stayed terminals
  | `cmd.cli.pids` | `CliPidsCommand { tabId }` | `{ pid, hostPid }`, each null when unknown | a CLI tab's Copy PID and Copy host PID | Core (CliPids, M.ORCH-T4869): its CliHost's pid from the running sessions, its Claude pid from the live CLI roster found by that host's pid |
  | `cmd.tab.undock` | `UndockTabCommand { tabId }` | bool | a CLI tab's Undock | Core (TabDock, M.ORCH-T4870): marks the session's pane file undocked, which the tabs feed leaves out, and sends `undock` on the term bus; the CLI runs on headless |
  | `cmd.tab.dock` | `DockTabCommand { tabId }` | bool | Dock sessions | Core (TabDock): clears the mark and re-announces the session as started |
  | `cmd.tab.undocked` | none | `UndockedTab[]` (`tabId`, `title`) | the list Dock sessions shows | Core (TabDock.Undocked): this machine's running undocked sessions, oldest first |
  | `cmd.presence.report` | `ReportPresenceCommand { shown?, open, lastInputAt }` | bool | what the window shows (MainViewModel.PublishPresence): sent on a route or tabs change and every 5 seconds | Core (PresenceModel, M.ORCH-T4057): the settings read afresh, then published, or the row cleared once idle past PresenceIdleMinutes; nothing outside a mesh |
  | `cmd.audit.run` | `RunAuditCommand {}` | bool (started; false while one is running) | the Dashboard window's Audit tab > Run audit | Core (AuditRunModel, M.ORCH-T4078): both audit tiers over the workspace off the caller (AuditRunner.Scan), saved as the latest and published in the `audit` slice |
  | `cmd.layout.sidebarWidth` | `SetSidebarWidthCommand { width }` (120 to 1600 pixels) | bool (changed) | the sidebar's splitter (Electron; WPF never synced it) | Core (LayoutModel, M.ORCH-T4064): written to the shared UI state's `sidebar/width` row, so every mesh node's layout slice takes it |
  | `cmd.layout.compact` | `SetCompactLayoutCommand { on }` | bool (changed) | Dashboard > Compact layout (Electron; WPF goes compact by its window's size) | Core (LayoutModel, M.ORCH-T4123): written to the shared UI state's `sidebar/compact` row, so every mesh node's layout slice takes it |
  | `cmd.desktop.pin` | `PinDesktopCommand { hwnd, mode }` (hwnd in decimal; mode setting or desktop1) | bool (moved) | Electron main's window handle (getNativeWindowHandle) at startup and each time it comes to the front, as WPF's DesktopPinWatcher pins MindAttic windows | Core (DesktopCommands, M.ORCH-T4066): to Desktop 1 by DesktopPinPolicy.ShouldPin through VirtualDesktops, the setting mode only while Default to Desktop 1 is on |
  | `cmd.timelapse.due` | `TimelapseDueCommand {}` | bool (a frame is due) | Electron's timelapse check every minute (TimelapseCapture.TickAsync) | Core (TimelapseCommands, M.ORCH-T4068): each finished 5-hour window (the global login's reset) stitched into its GIF under TimelapseFrames.DefaultRoot with TimelapseGif, then true while Timelapse is on and the newest frame on disk (WPF's too) is TimelapseIntervalMinutes old |
  | `cmd.timelapse.frame` | `TimelapseFrameCommand { png }` (base64) | bool (saved) | the frame Electron main captured of its window (webContents.capturePage) | Core (TimelapseCommands, M.ORCH-T4068): saved in the frames folder under now's UTC time (TimelapseFrames.Save); refused when it isn't a PNG |
  | `cmd.broadcast.pause` | `PauseBroadcastCommand { sessionId?, all?, paused }` | bool | the CLI banner's Pause broadcast (Ctrl+Shift+B) and Pause all: this machine's broadcast settings as WPF's banner changes them (resuming one while all are paused resumes all), the mesh poked, the `broadcast` slice (`BroadcastSlice`: pauseAll and the session ids paused on their own) published (M.ORCH-T4035) | Core |
  | `cmd.tab.move` | `MoveTabCommand { tabId, toLogin, toNode? }` (refused when the tabs slice has it on that login, unless toNode names another machine: the CLI starts fresh there, then its tab here closes) | bool | a CLI tab's Move to, dropping a tree CLI on a login | host |
  | `cmd.tabs.reorder` | `ReorderTabCommand { tabId, before?, after? }` | bool | a CLI tab dragged along its login's strip: its place in the tabs slice, after `after`, else before `before`, else last; false for no such tab or a neighbour that isn't one of that login's other tabs (M.ORCH-T4079) | Core (TabActions) |
  | `cmd.logins.reorder` | `ReorderLoginsCommand { machine?, login, before?, after? }` | bool (moved) | a sidebar login dragged among its machine's logins (LoginReorderDrag): after `after`, else before `before`, else last; machine is the sidebar node id, none this machine; false outside a mesh, for a machine or login the tree doesn't show and for a neighbour that isn't another login of that machine (M.ORCH-T4081) | Core (SidebarRules.Reorder): written to the mesh's shared login order, so every node's sidebar takes it |
  | `cmd.daemon.restart` | none | bool | tray > Restart Daemon | Core (DashboardCommands, M.ORCH-T4090): Installer.EnsureDaemon on the installed exe, which starts the daemon when none runs; WPF's tray and Electron's menu and tray both send it |
  | `cmd.project.open` | `OpenProjectCommand { login, repo?, kind }` (no repo: General Prompt; kind a provider key) | bool | Projects menu > Open Project…, a login's + Add | Core (ProjectsModel, M.ORCH-T4053): headless through NewCli.Start in the roster repo's folder (one not cloned here is refused) or, with no repo, at the workspace root |
  | `cmd.projects.refresh` | `{ login? }` | bool | Git menu and a login's menu > Refresh projects | Core (ProjectsModel, M.ORCH-T4053): the roster read again (ProjectRoster.LoadTaggedAsync) into the projects slice |
  | `cmd.projects.discover` | `DiscoverProjectsCommand {}` | `DiscoveredRepo[] { name, path }` | a login's menu > Discover projects… (DiscoverProjectsAsync) | Core (ProjectsModel, M.ORCH-T4054): the git repos under the workspace root not on the roster (ProjectDiscovery.FindUnregistered) |
  | `cmd.projects.add` | `AddProjectsCommand { paths }` | integer (added) | Discover Projects' Add (DiscoverProjectsWindow) | Core (ProjectsModel, M.ORCH-T4054): the picked folders discover lists now appended to the roster (ProjectDiscovery.Append), then the project list read again; any other folder skipped |
  | `cmd.commit.start` | `{ all?, login? }` | `HostInstruction showCommitProjects` or `showCommitAll` (target: login) | Git menu, a login's menu and the toolbar > Commit and push projects…, Commit + push all dirty projects… | Core |
  | `cmd.commit.changes` | none | `ProjectChanges[] { name, path, changed? }` | Commit and push projects' list: each roster project on this machine with its changed-file count (none: not a git checkout) | Core (CommitRuns, M.ORCH-T4102): ProjectCommit.ChangedFiles, 6 at a time |
  | `cmd.commit.run` | `{ projects, message }` (roster names; refused with none picked or a blank message) | `CommitRunResult { pushed, nothingToDo, failed, error? }` | Commit and push projects' Commit and push | Core (CommitRuns): ProjectCommit.CommitAndPushAll, each result an `event.commitResult { project, outcome, detail, ticketId?, ticketCreated }` as it lands (MindAttic.Tickets last, then the ticket database's sync) and logged; a failure of the run is contained in `error` |
  | `cmd.commit.all` | `{ message? }` (none: "Commit working changes") | integer exit code (0, 1 when a project failed, -1 when it couldn't start) | Commit + push all dirty projects' Commit + push all | Core (CommitRuns.CommitAllAsync, which WPF's window runs too): each printed line an `event.commitLine { line }` |
  | `cmd.login.setColour` | `SetLoginColourCommand { login, colour? }` (#RRGGBB; none: its email's) | bool | a login's Change Color | Core (LookCommands, M.ORCH-T4044) |
  | `cmd.unattended.pauseAll` | `PauseAllCommand { lockLogins? }` | bool (anything changed) | the Unattended page's Pause all (Electron): the master /allocate switch off, with lockLogins every login locked by hand (never the API key) | Core |
  | `cmd.unattended.resumeAll` | none | bool | the Unattended page's Resume all: /allocate on, and the locks a pause all set lifted | Core |
  | `cmd.allocate.set` | `SetAllocateCommand { sessionIds?, target?: others or all, on }` (the CLIs named; others: every open CLI but those; all: every one) | integer (CLIs changed) | a CLI's /allocate switch (Electron), as a typed `/allocate -target` does; sent only by a person's click, never by an agent | Core (UnattendedCommands, M.ORCH-T4096): `CliMarks.SetAllocate` on this machine's open CLIs from the unattended slice: on adds the CLI's own repo to its `allocate` mark (not when its repo isn't known) and clears `noallocate`; off clears `allocate` and sets `noallocate` to wind. In a mesh the other members a gateway is paired with here are asked too (M.ORCH-T4293), each through its gateway's `POST /mesh/allocate` and this machine's peer key (`GatewayClient.SetAllocateOnPeerAsync`), and what they changed is added to the answer: others and all as they are, sessions named only when they aren't this machine's; that machine applies it to its own roster's CLIs (`UnattendedCommands.SetAllocateHere`) and audits it, and one that doesn't answer or is older counts none. The unattended slice lists the other machines' CLIs too (M.ORCH-T4306), so each has its switch on Electron's pacing panel. The master switch still decides whether anything is handed out |
  | `cmd.guard.reclaim` | none | bool | the memory guard panel's Reclaim now: the guard's reclaim pass at once, its note kept as an action | Core |
  | `cmd.guard.setThresholds` | `GuardThresholdsCommand { startPercent?, tightGb?, criticalGb?, emergencyGb?, perSubagentGb?, tightCommitPercent?, criticalCommitPercent?, emergencyCommitPercent?, resumeMarginGb?, resumeMarginCommit? }` | bool | the panel's lines: each given one written to its MemoryGuard* setting as the Settings modal and CLI write it; refused when none is given or one is outside its range | Core |
  | `cmd.guard.hold` | `GuardHoldCommand { hold }` | bool (it changed) | the panel's Hold / Release new work: the master /allocate switch off or on | Core |
  | `cmd.settings.set` | `SetSettingCommand { setting, value? }` (a scalar Vault setting by name, value as text, inside its own range and choices; not the workspace root or alert recipient) | bool | the Orchestrator's settings | Core |
  | `cmd.settings.openVault` | `OpenVaultCommand { setting? }` (a setting's full name to scroll to) | bool (false when MindAttic.Vault.Desktop isn't installed and isn't running; why is logged) | the cog: Settings in MindAttic Vault | Core (PreferencesModel, M.ORCH-T4086): `OrchestratorVaultSettings.OpenInVault` |
  | `cmd.welcome.recheck`, `.tools.install`, `.github.connect`, `.claude.signIn { email }`, `.workspace.startEmpty { folder }`, `.workspace.use { folder }`, `.repo.create { name, isPrivate, description }`, `.build { folder }`, `.build.answer { yes }` | as named (a blank email or folder and a name that isn't a repo name are refused) | bool (false: a step is already running; `.build.answer`: it isn't asking) | the Welcome's steps and Build MindAttic's workspace | Core (WelcomeCommands, M.ORCH-T4199): `WelcomeModel`'s RefreshAsync, InstallToolsAsync, ConnectGitHubAsync, SignInClaudeAsync, StartEmptyWorkspaceAsync, UseWorkspaceAsync, CreateFirstRepoAsync, BuildAsync started off the caller and said as `event.welcome.build`, and AnswerApps |
  | `cmd.providers.list` | none | `ProviderChoices { default, providers: ProviderChoice[] { key, name, model?, models } }` | Settings > Provider and Model | Core (ProviderCommands, M.ORCH-T4083): `LauncherProviders.All`, each one's model and the models to offer (`ModelsFor`), and the default provider |
  | `cmd.providers.setModel` | `SetProviderModelCommand { provider, model? }` (none: the CLI's default) | bool (false, why logged, when the Launcher has no such provider or its settings couldn't be written) | Settings > Model > a provider's model | Core (ProviderCommands): `LauncherProviders.SetModel` rewrites the provider's run command |
  | `cmd.providers.setDefault` | `SetDefaultProviderCommand { provider }` | bool (changed) | Settings > Provider | Core (ProviderCommands): the provider General Prompt and projects open on, kept while UiHost runs (as WPF's `OpenProjectWindow.ProviderKey`); the page passes it as `cmd.project.open`'s kind |
  | `cmd.project.settings` | `OpenProjectSettingsCommand { tabId }` | `ProjectSettingsAnswer { opened, reason? }` | Settings > Project settings | Core (ProviderCommands): the Launcher's settings file opened in its editor when the tab's repo is on the Launcher's roster (`LauncherProjectSettings.SettingFor`), else why not |

  "host" commands are declared with their checks in Core and handled by whoever hosts the model (WPF today); UiHost
  answers them with error 2000 (NotAvailableHere) until each is handled without a window. A tab is named by its
  tabs-slice id and a login by its email (the global login's own). A `cmd.inbox.act` result's `release` and `start` are left to the host: it releases that claim, or
  starts that ticket once its refreshed plan says it is workable; Electron's Inbox sends `cmd.queue.release` or `cmd.queue.start` for them.
- `chat.launchEnv { login?, cwd, billing?, provider? }` (ChatHost only; any other role is refused with 1006): `ChatLaunch
  { claudeExe, cwd, env, billing, settingSources }`, what Core's `ClaudeLaunchEnv.For` builds for that login (none: the
  global login) as for a dashboard Claude pane. `env` is the variables to set on top of ChatHost's own (null removes
  one) and holds the login's token or the Vault key in plain text, so neither side logs it; `billing` in the params is
  `api` only when the person chose the API key for that chat, and in the result is `token`, `login` or `api`
  (M.ORCH-T3767). `provider` is the chat's (none: Claude); a Codex chat's `env` also holds the Vault's OpenAI key as
  `OPENAI_API_KEY` when there is one (`ProviderCredentials.EnvironmentFor`, M.ORCH-T5618).
- `log.write { component, records: [{ at, level, message, props }] }`.
- `event.*` notifications from UiHost: `event.toast`, `event.notify`, `event.focusTab`, `event.sound`, a commit run's `event.commitResult` and `event.commitLine` (M.ORCH-T4102), and the workspace build's `event.welcome.build` (`WelcomeBuildEvent { kind: line, cloned, askApps, appsDone or error, text?, cloned, alreadyThere, failed?, retries?, apps?, message? }`, M.ORCH-T4199).

## 6. `/term`

UiHost's `/term` (M.ORCH-T3692, `src/MindAttic.SideBar.UiHost/Term`) is one WebSocket per terminal page, attached to
one CliHost session through the same frame stream the WPF TerminalView's `RelayConnection` uses: the session's pipe
(its registry record's, else `TermProtocol.PipeName(id)`), opened with Core's `TermSendKeys.ConnectPipeAsync`. UiHost
says an interactive owner's Hello with the page's size (120x30 when it gave none), as the dashboard does. CliHost and
its wire are unchanged.

- **First frame (text, page to host):** `{ token, sessionId, cols, rows }`. The token is the launch token `/ui`'s
  `session.hello` proves; it is never in the URL. Refusals close the socket: 4400 not that shape, 4401 wrong token, 4408
  nothing within the kit's hello timeout, 4404 no live host serves the session (5 seconds to reach its pipe).
- **Host to page:** binary messages are output bytes (raw VT). On attach the session's replay comes first: a
  `{ type: "resize", cols, rows }` text message with the replayed screen's size, then its data (which may start with a
  full reset, `ESC c`) and its re-asserted modes as binary; every Output after it is binary too. A Size frame from the
  host is `{ type: "resize", cols, rows, owned }` (`owned`: whether this page owns the session's size; one that doesn't
  shows it at that size and letterboxes). The CLI's exit is `{ type: "exit", code }` (also sent on attach once it has
  exited). When the host's stream ends the socket closes with 1000. The host's other frames (Modes, Title, Typing,
  Live) are not forwarded.
- **Page to host:** binary messages are input bytes (an Input frame each); `{ type: "resize", cols, rows }` is a Resize
  frame. Other text is ignored.
- **Sizes:** one message carries at most 64 KB either way; larger output goes as several messages, and a larger message
  from the page closes the socket with 1009.
- **A peer machine's tab** (a tabs slice entry with a `node`, M.ORCH-T4248): the stream is that machine's session, opened
  through its gateway (`PeerTabStream`); each try, the first and every one after a drop, may take
  `PeerTermConnectTimeoutSeconds` (default 5, 1 to 120). When the stream drops the socket stays open and the page gets
  `Reconnecting to <peer>…` (the gateway's name here), then it is tried again at the next mesh read, or after
  `PeerTermReattachSeconds` (default 5, 0 to 3600; 0 waits for a mesh read) when none came sooner. Keys typed meanwhile
  are held up to `MirrorPendingInputMaxBytes` and sent once it is back; past that the page gets
  `Keys typed while reconnecting passed <N> bytes: none of them will be sent.` and none are. Both notices are binary
  output bytes (a yellow line of their own), not a message type. A session that is gone ends the attach.
- **Electron:** main owns the socket and relays it to the renderer over a MessagePort as the same binary and text
  messages (no base64 JSON).

## 7. ChatHost methods

ChatHost (`src/MindAttic.SideBar.ChatHost`, Node and the Claude Agent SDK) is its own host on the kit's NodeHost. Its
wire types are `src/protocol/chat-rpc.ts` (methods) and `src/protocol/chat-events.ts` (events, no imports, so a UI can
hold a copy). A chat is one SDK query in streaming input mode; it starts at the first `chat.send` and, when it ends, the
next `chat.send` starts one that resumes the Claude session. An open chat lives in ChatHost's memory; each chat's events
are also written to its transcript and every chat made is listed in the chats index, so a chat's history outlives it
and ChatHost (M.ORCH-T3653, M.ORCH-T3654, M.ORCH-T3658, M.ORCH-T4434, M.ORCH-T3659, M.ORCH-T3657, M.ORCH-T3655).

### Methods

Built (registered in `main.ts`):

- `chat.create { login, cwd, model?, permissionMode?, title? }` answers `{ chatId }`. `login` is the login email, `""` the
  global login. `permissionMode` is one of `default`, `acceptEdits`, `bypassPermissions`, `plan`, `dontAsk`, `auto`.
  `title` is the cwd's folder name when not given, until the first `chat.send` names it after its message's first line
  with text, cut to 60 characters (the 60th an ellipsis when cut), unless `chat.rename` named it first. ChatHost asks
  UiHost's `chat.launchEnv` (section 5) for the `claude.exe`, folder and environment; that environment holds a
  credential and is never logged.
- `chat.list` answers `ChatInfo[]`: `{ chatId, login, cwd, title, state, sdkSessionId, model, permissionMode, provider }`.
  `state` is `idle` (no turn), `running` (a turn is running or queued) or `waiting` (a tool waits for its permission
  answer). `sdkSessionId`, `model` and `permissionMode` are null until known or given; `provider` is the engine
  `chat.create` named (Codex, Gemini or Kimi), null for Claude.
- `chat.send { chatId, text, attachments? }` answers `{ messageId }` once the message is on the chat's query or held.
  A message needs text or at least one attachment, else -32602. See Attachments and Queued messages.
- `chat.dequeue { chatId, messageId }` answers `{}` once a held message is dropped; it never goes to Claude. 1002 when
  the message is not held (never was, or already went to Claude).
- `chat.interrupt { chatId }` answers `{}` once the query has the interrupt (the SDK's `interrupt()`). The running turn
  ends with its `turn.end` as usual (an `error` before it, as for any error result); held messages stay held and the
  oldest goes next. With no query running it does nothing.
- `chat.setMode { chatId, mode }` answers `{ permissionMode }`, the mode now in effect, which the SDK may set other than
  the one asked for; `mode` is one of the `chat.create` modes. It applies to the running query and every later one, and
  sends `mode.changed`. A query is allowed `bypassPermissions` only when it starts in that mode, so switching a query
  started in another mode to it ends that query, and the next message starts one that resumes the session in
  `bypassPermissions`; while a turn runs that switch is refused with 1004 (interrupt first or let it end).
  `bypassPermissions` is never a default: a chat is in it only when the person picks it, at `chat.create` or here.
  The one exception is a ticket dispatched to Codex (M.ORCH-T5629), whose chat the dispatcher creates in it: Codex's sandbox
  would stop it pushing and closing the ticket.
- `chat.setModel { chatId, model }` answers `{}` once the running query takes the model (the SDK's `setModel`); a chat
  with no query running starts its next one with it. Sends `model.changed`.
- `chat.models { chatId }` answers `[{ value, displayName, description }]`, the SDK's `supportedModels()`; `value` is
  what `chat.setModel` takes.
- `chat.commands { chatId }` answers `[{ name, description, argumentHint }]`, the SDK's `supportedCommands()`; `name`
  is typed after a slash. `chat.models` and `chat.commands` start the chat's query (and its `claude.exe`, which spends
  nothing until a message is sent) when none is running, so 1001 when UiHost is not running.
- `chat.permission.respond { chatId, requestId, decision, message?, updatedInput? }` answers `{}` once a waiting
  `permission.request` is answered; `chat.respond` is the same method. `decision` is `allow`, `allowAlways` or `deny`.
  See Tool permissions.
- `chat.question.respond { chatId, requestId, answers, other? }` answers `{}` once a waiting `question.request` is
  answered. See Questions.
- `chat.subscribe { chatId, fromSeq? }` answers `{ events, nextSeq, permissions, questions }`. See Events.
- `chat.unsubscribe { chatId }` answers `{}`. Unsubscribing from a chat the session is not subscribed to is not an error.
- `chat.searchFiles { chatId, query, limit? }` answers `[{ path, score }]`, best first. See File search.
- `chat.history { chatId, beforeSeq?, limit }` answers `{ events, hasMore }`: the newest `limit` (1 to 500) records of
  the chat's transcript whose seq is below `beforeSeq` (the newest when not given), oldest first, and whether older
  ones are left. It answers for an open chat and a closed one; one with no transcript yet answers `{ events: [],
  hasMore: false }`. A block still being written is not in it until it ends. See Transcript.
- `chat.close { chatId }` answers `{}`: ends the chat's query and its `claude.exe`, drops the chat and its events from
  memory, writes what of its transcript is left and sets its `closedAt` in the chats index.
- `chat.reopen { chatId }` answers `{}` once a closed chat in the chats index is open again, as a restored one is (see
  Resume): no `claude.exe` until a message or control needs one, seqs continuing its transcript, its next query resuming
  its `sdkSessionId`; its `closedAt` goes back to null. A chat already open is left as it is.
- `chathost.drain { timeoutMs }` (M.ORCH-T3714, what run.ps1 asks before it replaces ChatHost) answers `{ drained: true }`
  and stops ChatHost as soon as no turn is running and no message is held; still busy at `timeoutMs` it answers
  `{ drained: false, turnsRunning, heldMessages }` and keeps running. The next ChatHost restores the open chats (see Resume).
- `chat.rename { chatId, title }` answers `{}` once an open or closed chat is renamed and the chats index holds the new
  title; an open chat sends `title.changed`. `title` is trimmed, 1 to 200 characters.

Errors a chat method gives (section 3):

- -32602: params not of the shape above (`message` lists each path and problem), including an empty `chatId`, a `limit`
  outside 1 to 200 (1 to 500 for `chat.history`), a `fromSeq` or `beforeSeq` below 1, a `mode` not in the list, or a
  `chat.send` with neither text nor attachment.
- 1001 HostUnavailable: UiHost is not running, so `chat.create` (and the first send of a chat that has no query) cannot
  get the launch environment.
- 1002 NotFound: `No chat <id> is open.` for any method naming a chat ChatHost does not hold; for `chat.history`,
  `chat.reopen` and `chat.rename`, `No chat <id> is known.` for one neither open nor in the chats index; for
  `chat.dequeue`, a message not held; for `chat.permission.respond` or `chat.question.respond`, a request not waiting
  (never was, or already answered or denied).
- 1004 Refused: an attachment was refused (see Attachments), `chat.setMode` to `bypassPermissions` while a turn runs, or
  `allowAlways` for a request whose `allowAlways` is false, or a `chat.question.respond` that leaves a question
  unanswered, picks more than one option of a single-select question, or names a question or option the request lacks.
  `message` is shown to the person as is.

### Tool permissions

Each tool Claude Code asks about (one no standing rule or the permission mode allows; a chat in `bypassPermissions` or
`acceptEdits` runs what that mode allows without asking) waits for the person (M.ORCH-T3655). ChatHost's `canUseTool`
sends `permission.request { requestId, toolUseId, toolName, input, suggestions, title, description, allowAlways }` and
holds the call until `chat.permission.respond` answers it; the chat is `waiting` while any request is. `suggestions` are
the SDK's `PermissionUpdate` rules Claude Code offers to keep, `title` and `description` its prompt text (null when it
gives none). `allowAlways` is false when it offers no rule or must not offer one, and then only `allow` and `deny` are
taken.

- `allow` runs the tool with `updatedInput` when given, else its own input.
- `allowAlways` does the same and hands Claude Code the request's own `suggestions` as `updatedPermissions`, so it keeps
  those rules as Claude Code does when the person picks "always allow"; ChatHost writes no rule of its own.
- `deny` refuses it; Claude is told `message`, or "The person denied this tool." when none is given.

A request is never allowed but by an answer. One still waiting when the person interrupts the chat, the chat closes,
its query ends or Claude Code cancels the call is denied, with a message saying which. Every request that ends sends
`permission.resolved { requestId, decision }` so each page drops its prompt. Waiting requests live in memory only; a
page that reloads gets them from `chat.subscribe`'s `permissions`, oldest first, whatever its `fromSeq`.

### Questions

When Claude uses AskUserQuestion, `canUseTool` sends `question.request { requestId, toolUseId, questions: [{ question,
header, multiSelect, options: [{ label, description }] }] }` instead of a `permission.request` and holds the call until
`chat.question.respond { chatId, requestId, answers, other? }` answers it (M.ORCH-T3656); the chat is `waiting` while
any request is. `answers` gives each question's chosen label, or labels for a multi-select one, by question text;
`other` gives the free text typed for a question. Every question needs an answer. A single-select question's free
text replaces its option; a multi-select one's follows its labels. ChatHost joins each question's answer with ", ", as
Claude Code does, and runs the tool with them as its input's `answers`. A request still waiting when the chat is
interrupted or closed, its query ends or the call is cancelled is denied. Every request that ends sends
`question.resolved { requestId, answers }`, `answers` null when it was denied. A page that reloads gets the waiting
ones from `chat.subscribe`'s `questions`, oldest first.

### Events

A chat's SDK messages become one sequenced stream. Every event is flat: `{ chatId, seq, at, kind, ...fields }`. `seq`
starts at 1 and has no gaps within a chat; `at` is ISO 8601 UTC. `parentToolUseId` names the subagent tool call a block
belongs to; null is the chat's own reply.

- `session.init { sdkSessionId, model, tools, slashCommands, permissionMode, cwd }`
- `session.resumed { sdkSessionId }`: a query started to resume the chat's Claude session did; its `session.init`
  follows. See Resume.
- `session.resumeFailed { reason }`: a query started to resume the chat's Claude session ended or threw before the
  session started (`reason` redacted), so the messages put on it go to a fresh query, whose `session.init` follows. No
  `error` or `turn.end` is sent for them. See Resume.
- `title.changed { title }`: after `chat.rename`, or the first message naming a chat made without a title.
- `turn.start { turnId, userMessageId }`: `userMessageId` is the `chat.send` `messageId` the turn answers (the SDK's
  `user_message_uuid`, else the oldest queued); null when Claude Code started the turn itself.
- `text.delta { blockId, text, parentToolUseId }` and `thinking.delta { blockId, text, parentToolUseId }`: text comes
  from the partial stream, and from a whole assistant message only when it was not streamed.
- `block.end { blockId }`
- `tool.input.delta { toolUseId, name, partialJson }`: a piece of the call's input JSON as it is written; `name` is on
  the first.
- `tool.use { toolUseId, name, input, parentToolUseId }`: the whole call, after its deltas.
- `tool.result { toolUseId, isError, content, truncated, parentToolUseId }`: `content` is text, cut at 20000
  characters (`truncated` true when cut); a part that is not text is named by its type, like `[image]`.
- `todo.update { items: [{ content, status, activeForm }] }`: from the TodoWrite tool.
- `turn.end { turnId, usage: { input, output, cacheRead, cacheCreation }, costUsd, durationMs, stopReason }`: the
  turn's own usage and estimated cost.
- `error { message, retryable }`: an API error, an error result, or the query ending or throwing (the message is
  redacted); a query that ends ends every turn running on it with an `error` and a `turn.end`. A held message that
  cannot be sent (its query could not start) gives an `error` with no turn, and the next held message follows.
- `mode.changed { permissionMode }`: after `chat.setMode`, the mode now in effect.
- `model.changed { model }`: after `chat.setModel`.
- `queue.changed { pending: [{ messageId, text, attachmentCount }] }`: the held messages, oldest first, whenever one is
  held, dropped by `chat.dequeue` or sent to Claude.
- `permission.request { requestId, toolUseId, toolName, input, suggestions, title, description, allowAlways }` and
  `permission.resolved { requestId, decision }`: see Tool permissions.
- `question.request { requestId, toolUseId, questions }` and `question.resolved { requestId, answers }`: see Questions.

Delivery:

- **Backlog.** `chat.subscribe` answers the events from `fromSeq` on, `nextSeq`, the seq the next event gets, and
  `permissions`, the requests waiting for an answer. Without `fromSeq` it answers `events: []`: only what follows is
  sent. A client wanting everything sends `fromSeq: 1`.
- **Live.** While at least one client session is subscribed to a chat, each new event goes out as the notification
  `event.chat.event` (the kit sends a host's events as `event.<name>`, `chatEventName` is `chat.event`) with the event
  as `params`. The kit's NodeHost has no per-session notification, so it goes to every connected client that has
  `events`, not only the subscribers. A client therefore filters by `chatId` and drops an event whose `seq` it already
  has. With no subscriber to a chat, nothing is sent; events are still kept and come back through `fromSeq`.
- **Gap.** A client that sees a live seq above the one it expected subscribes again with `fromSeq` set to the first one
  missing. Subscribing before the backlog is applied leaves no gap: take `events`, then apply live events with
  `seq >= nextSeq`, deduped by `seq`.
- **From disk.** Events older than the first one ChatHost holds in memory (`firstSeq`, 1 for a chat made since
  ChatHost started, one past its transcript's newest seq for a restored or reopened one, M.ORCH-T3660) come from the
  transcript, compacted as `chat.history`'s are, and memory's follow, all taken in the tick the subscription starts. A
  compacted record stands for several seqs, so the seqs it skips are not a gap: a client compares live seqs only, never
  the backlog's or `chat.history`'s.
- An open chat's events are kept in memory for its life; there is no cap yet.

### Transcript

Each chat's events are appended to `%LOCALAPPDATA%\MindAttic\Orchestrator\chats\{chatId}.jsonl`, one JSON record a line,
in seq order (M.ORCH-T3659):

- A block's `text.delta`s or `thinking.delta`s are held until its `block.end` and written as one record at the
  `block.end`'s seq: `text.block { blockId, text, parentToolUseId }` or `thinking.block { blockId, text, parentToolUseId }`,
  `text` the deltas joined. A block still open when its turn ends or the chat closes is written as it stands, at its
  last delta's seq. The live stream never sends these two kinds; only `chat.history` and a backlog from disk do.
- `tool.input.delta` is not written (the `tool.use` after it holds the whole input), and `tool.use`'s and
  `permission.request`'s `input` is written with secrets redacted.
- Every other event is written as sent.

So a transcript's seqs have gaps where deltas were: the seqs of compacted deltas and of `tool.input.delta`s are skipped.
Lines are written when a turn ends, when the chat closes and when 256 are waiting, one write at a time per chat; a line
torn by ChatHost stopping mid-write is skipped when read and closed off before the next write. ChatHost's stop waits for
the transcripts and the index to be written.

The chats index, `chats\chats.json` beside them, lists every chat made: `[{ chatId, login, cwd, title, sdkSessionId,
model, permissionMode, createdAt, updatedAt, closedAt }]` (ISO 8601 UTC times, `closedAt` null while open). It is read
once when ChatHost starts and written whole through a temporary file. A chat is added at `chat.create`; `sdkSessionId`,
`model` and `permissionMode` are set at `session.init`, `mode.changed` and `model.changed`; `updatedAt` moves at each
`turn.end`; `closedAt` is set at `chat.close` and cleared at `chat.reopen`; `title` changes at `chat.rename` and at the
first message of a chat made without one; `sdkSessionId` goes back to null at `session.resumeFailed`.

### Resume

When ChatHost starts it reads the chats index and restores each chat whose `closedAt` is null (M.ORCH-T3660). A restored
chat is listed by `chat.list` and takes every method, but starts no `claude.exe` until a message or a control
(`chat.models`, `chat.commands`) needs one; its next event's seq is one past the newest its transcript holds. Its first
query is started with the SDK's `resume` set to the kept `sdkSessionId`; when Claude Code says the session started, the
chat sends `session.resumed` and then `session.init`. A query that ends or throws before that sends
`session.resumeFailed`, drops the kept `sdkSessionId`, and puts the messages it took, in order and ahead of any held
message, on a fresh query without `resume`, which answers them as usual.

### Queued messages

A message sent while a turn runs, or while other messages are held, is held by ChatHost, not given to Claude: `chat.send`
answers its `messageId` at once and `queue.changed` lists it. When the running turn ends (its `turn.end`, an interrupt
included, or its query ending), the oldest held message goes to Claude and starts the next turn, and `queue.changed`
lists what is left. `chat.dequeue` drops one before then. Held messages live in memory only: they are lost if the chat
closes or ChatHost stops. `ChatInfo.state` is `running` while a turn runs, whatever is held.

### Attachments

`attachments` is a list of:

- `{ kind: "image", mediaType, dataBase64 }`: `mediaType` is `image/png`, `image/jpeg`, `image/gif` or `image/webp`. The
  bytes are kept at `%LOCALAPPDATA%\MindAttic\MindAttic.Orchestrator\prompt-images\<sha256>.<ext>`, where Core's
  `PromptImages` keeps a queued prompt's, and go to Claude as a base64 image block ahead of the text.
- `{ kind: "file", path }`: a file or folder inside the chat's cwd, absolute or relative. It goes after the text as an
  `@relative/path` mention (forward slashes, quoted as `@"a b/c.txt"` when the path has a space), once, and not again
  when the text already has it.

Refused with 1004: an image of another type, not base64, empty, or over 5 MB (5 * 1024 * 1024 bytes; the limit does not
read Core's `PromptImageMaxKB` yet); a path that is not there or, links followed, is not inside the chat's cwd (the cwd
itself too). The image is not put on the mesh's `queueimg` row.

### File search

`chat.searchFiles` lists the cwd's files from `git ls-files` (tracked, and untracked that is not ignored; relative to the
cwd; none outside a repo) and keeps each folder's list for 30 seconds. `limit` is 20 when not given, 200 at most. The
score is a case-blind subsequence match: runs of adjacent characters, the start of a path part or word, and the file's
name count for more; a longer path counts for less. Ties go to the shorter path. The query is only compared with those
paths. An empty query matches every file.

### The .NET terminal client

`src/MindAttic.Orchestrator.Client/Term/TermStream.cs` speaks section 6 for the MAUI and WPF shell frontends
(M.ORCH-T4362). `HostConnection.OpenTermAsync(sessionId, cols, rows)` opens `ws://127.0.0.1:{port}/term` within the hello
timeout and sends the first frame `{ token, sessionId, cols, rows }` itself, with the token hello was answered with, so
the token is in no address, no log line and no public member. It throws when UiHost is not connected, when the socket
cannot be opened, for a session id over 200 characters, or for a size outside 1 to 4096.

- `TermStream` raises `Output` (binary bytes, a reused buffer: copy what is kept), `Resized (cols, rows, owned)` (`owned`
  null when the host did not say), `Exited (code)` and `Closed (code, reason)` once. Call `Start()` after the handlers
  are set.
- `SendInputAsync` sends binary messages of at most 64 KB in order; `ResizeAsync` sends `{ type: "resize", cols, rows }`.
  Other host text is ignored.
- `Closed` carries the host's close code, 1006 when the socket is lost and 1000 when closed here. `TermCloseCode` names
  1000, 1006, 1009 (message too big), 1013 (UiHost not connected, a frontend's own), 4400, 4401, 4404 and 4408 as in
  section 6.

### Open question

Whether the `ChatEvent` union and the chat methods move into `contract.ts` (and so the generated C# records and
`contract.schema.json`) is undecided. Today they live only in ChatHost's `chat-rpc.ts` and `chat-events.ts`, and a UI that
renders chats holds a copy (Electron's `src/shared` copy and its drift check are not done). Moving them would give the
.NET frontends the same types; keeping them out leaves ChatHost, not UiHost, the owner of the chat wire.
