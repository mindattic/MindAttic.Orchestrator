# The app bus (M.ORCH-T879)

The dashboard (SideBar's Electron app, `MindAttic.SideBar.Electron.exe`; before it `MindAttic.Orchestrator.Wpf.exe` and `MindAttic.Orchestrator.Desktop.exe`) and Tickets.Desktop are separate apps that share one local message bus. The
Orchestrator daemon (`MindAttic.Orchestrator.Daemon.exe`; the engine keeps the Orchestrator's names, M.ORCH-T4955) is the hub. The bus is the status bus of M.ORCH-T854 and M.ORCH-T872: two named pipes, each carrying
one JSON envelope per line (NDJSON, UTF-8, no BOM). Both pipes accept only the current Windows user.

| Pipe | Direction | Use |
|---|---|---|
| `mindattic-orchestrator-status-<user>` | daemon to subscribers | Connect, then read lines until the pipe closes. Any number of apps may subscribe at once. |
| `mindattic-orchestrator-status-in-<user>` | writers to daemon (the inbox) | Connect, write one or more lines, then disconnect. |

`<user>` is `Environment.UserName` with every character that isn't a letter or digit replaced by `-`.

Every line is an envelope:

```json
{"kind":"open-ticket","v":1,"at":"2026-10-25T12:00:00Z","pid":1234,"payload":{"id":"M.ORCH-T879","from":"orchestrator-desktop","to":"tickets-desktop"}}
```

A subscriber skips any kind it doesn't read, and any `v` higher than the version it reads. A field added to a payload
keeps its version; a breaking change bumps it. Payload property names are read case-insensitively.

The contract is `src/MindAttic.SideBar.Core/Status/AppBus.cs`. It depends only on System.Text.Json, so Tickets
can carry a copy of it.

## Behaviour on connect and reconnect

- When an app connects, the daemon first sends the full status state (`state`), then the messages it keeps: the last
  snapshot's figures, every app's latest `app-present`, every live CLI session's latest `activity` (the activity
  snapshot), the latest `logins`, and the latest `members`, `orgs`, `settings`, `pause` and `reminders` of its own store, and every topic's latest `changed`. After that it sends each message as it happens. A heartbeat
  arrives every 20 seconds. If the stream is silent for 65 seconds, treat it as dead and reconnect.
- When the daemon is down, the pipe doesn't exist. Keep working without it and retry the connection with a backoff
  (1 second, doubling up to 10 seconds). Send `app-present` again after every connect, because the daemon forgets
  presences when it restarts.
- When the stream drops, forget every presence you were holding. The next connection sends them all again.
- Writing to the inbox is best effort. If the connect fails (no daemon, or every listener busy), give up immediately
  (use about a 100 ms timeout) and use the fallback described for that kind.

## Message kinds

### `ticket` (v1): a ticket changed

The daemon publishes these from the ticket database's change feed (`TicketsDb.Activity`, polled every 2 seconds). A
change made by the tickets CLI, Tickets.Desktop or the Orchestrator therefore reaches every app, and neither writer has
to publish it. The Orchestrator also publishes `claimed` and `released` at the moment it claims or releases a ticket
(`orchestrator next --claim`, allocate, Start/Release, reaping). The daemon then drops the feed's copy of that change.

| Field | Meaning |
|---|---|
| `id` | Ticket id, e.g. `M.ORCH-T879` |
| `event` | `filed`, `approved`, `unapproved`, `rejected`, `claimed`, `released`, `closed`, `wont-do`, `reopened`, `reworded`, `assigned`, `prioritized`, `linked`, or `changed` (any other field) |
| `repo`, `summary` | The ticket's repo and summary. Feed events only. |
| `field`, `old`, `new` | The database field that changed and its values. Feed events only. |
| `login`, `session` | Who works the ticket. Set for `claimed`. |
| `seq` | The feed's event number. Null when the Orchestrator published the event itself. |
| `atUtc` | When the change happened. |
| `source` | `tickets-db` or `orchestrator` |

Subscribers should refresh whatever shows that ticket. The dashboard re-reads its Queue tabs (`ReloadTicketQueues`).
While its stream is up it no longer polls them every minute.

### `app-present` (v1): an app is listening

`{"app":"tickets-desktop","pid":4321,"handles":["open-ticket"],"atUtc":"..."}`

Each app sends this to the inbox on every connect. The daemon keeps the latest one per app and passes them to every
subscriber that connects. A presence counts only while its `pid` is alive. Before sending a request, check that the
target app is present and that its `handles` list includes the request kind. If it isn't, use the request's fallback.

- The dashboard sends `{"app":"orchestrator-desktop","handles":["show-worker"]}`.
- Tickets.Desktop should send `{"app":"tickets-desktop","handles":["open-ticket"]}`.
- MindAttic.Media.Viewer sends `{"app":"viewer","handles":["show-preview"]}`.

### `open-ticket` (v1): the Orchestrator asks Tickets.Desktop to show a ticket

`{"id":"M.ORCH-T879","from":"orchestrator-desktop","to":"tickets-desktop"}`

The dashboard sends this when a ticket id or title is clicked, including in the Queue's Active, Pending, Closed and
Won't do tabs. It sends it only while Tickets.Desktop is present and handles `open-ticket`. Before sending, it calls
`AllowSetForegroundWindow(pid)` for Tickets.Desktop's pid, so Tickets.Desktop may bring its own window forward.
Fallback: when Tickets.Desktop isn't present, or the send fails, the dashboard starts
`MindAttic.Tickets.Desktop.exe --root <workspace> --ticket <ID>`. That starts it if needed, and its single-instance
handoff passes the id to a copy that's already running.

### `show-worker` (v1): Tickets.Desktop asks the Orchestrator to show who is working a ticket

`{"id":"M.ORCH-T879","login":"someone@example.com","session":"<claude session id>","from":"tickets-desktop","to":"orchestrator-desktop"}`

`login` and `session` are optional. Send what the ticket's `ticket_work` row says (`TicketsDb.Work(id)`). When both
are missing, the dashboard uses its own claim on the ticket. The dashboard first looks for the CLI tab running that
session and shows it. Failing that, it selects the person whose login works the ticket. Either way it comes forward.
If no one is working the ticket, its status line says so. Send this only while `orchestrator-desktop` is present and
handles `show-worker`. Call `AllowSetForegroundWindow(<its pid>)` before sending. Fallback: start
`MindAttic.Orchestrator.Wpf.exe`, which only brings the dashboard forward.

### `show-preview` (v1): an agent asks MindAttic.Media.Viewer to show a preview set (M.ORCH-T2133)

`{"set":"R:\\MindAttic\\Media\\Preview\\Gadfly\\2026-11-23T14.05.11_GAD-T725_exam-caption","select":"002_phone.png","ticket":"GAD-T725","title":"Exam caption","from":"capture-agent","to":"viewer"}`

| Field | Meaning |
|---|---|
| `set` | Required. The preview set's folder, a full path (the folder of numbered media and `preview.json` that MindAttic.Media.Capture writes, through MindAttic.Media.Capture.Sets). |
| `select` | Optional. The file to show first, by its name in the set. |
| `ticket`, `title` | Optional. The set's ticket and title, for the viewer to show. |
| `from` | Who asks (`capture-agent`, `preview-ability`, ...). |
| `to` | `viewer`, or empty for any app that handles it. |

Any process may send it, including an agent with no desktop of its own (a scheduled one-shot, a headless CLI): the daemon
runs in the owner's interactive session and puts the set on the owner's desktop. MindAttic.Media.Viewer sends
`{"app":"viewer","handles":["show-preview"]}` as its presence, and on `show-preview` with `to` `viewer` or empty opens the
set (selecting `select`) and comes forward.

How the daemon handles it: it relays the line to every subscriber, as any request. Then, when no live `viewer` presence
handles `show-preview`, it shows the set itself: it starts `C:\Apps\MindAttic.Media.Viewer\MindAttic.Media.Viewer.exe "<set>"
[--select <file>]`, and when that isn't installed it opens the set's media file named by `select`, else its first media
file by name, with the file's default app (Photos). It only ever opens an image, video or audio file. A `to` naming another
app, a `set` that isn't an existing full path, or a `v` above 1 gets no fallback.

How a client sends it (MindAttic.Media.Capture's PreviewLauncher, the /preview ability):

1. Connect to the inbox pipe `mindattic-orchestrator-status-in-<user>` (local server `.`, `<user>` as above) with a connect
   timeout of about 100 ms.
2. Write the envelope as one UTF-8 line ending in `\n`, then close the pipe:

   ```json
   {"kind":"show-preview","v":1,"at":"2026-11-24T12:00:00Z","pid":1234,"payload":{"set":"R:\\MindAttic\\Media\\Preview\\Gadfly\\2026-11-23T14.05.11_GAD-T725_exam-caption","select":"002_phone.png","ticket":"GAD-T725","title":"Exam caption","from":"capture-agent","to":"viewer"}}
   ```

   In .NET with the contract: `StatusInbox.TrySend(StatusEnvelope.Of(AppBus.ShowPreview, new ShowPreviewRequest { ... }, AppBus.Version))`.
   In PowerShell:

   ```powershell
   $user = ($env:USERNAME -replace '[^A-Za-z0-9]', '-')
   $pipe = [System.IO.Pipes.NamedPipeClientStream]::new('.', "mindattic-orchestrator-status-in-$user", 'Out')
   $pipe.Connect(100)
   $line = @{ kind = 'show-preview'; v = 1; at = (Get-Date).ToUniversalTime().ToString('o'); pid = $PID
              payload = @{ set = $set; select = $select; ticket = $ticket; title = $title; from = 'preview-ability'; to = 'viewer' } } |
           ConvertTo-Json -Compress
   $bytes = [System.Text.UTF8Encoding]::new($false).GetBytes($line + "`n")
   $pipe.Write($bytes, 0, $bytes.Length); $pipe.Dispose()
   ```

3. A client that is itself on the desktop and already subscribes may check the `viewer` presence first and, without it, start
   the viewer itself. A client that can't connect (no daemon) falls back on its own: start the viewer, else open the first
   media file, else print the set's path. Once the line is written, the daemon owns showing it; there is no reply.

### `term-session` (v1): a hosted CLI started, changed or ended (M.ORCH-T925)

Each CliHost (one detached process per hosted CLI, M.ORCH-T924) writes these to the inbox, and the daemon relays them
to every subscriber unchanged (it keeps none). The payload is the host's registry record plus `event`:

```json
{"event":"changed","id":"73ff73abb9c6","hostPid":68708,"hostStartUtc":"2026-10-26T16:43:17.4825894Z","pipe":"mindattic-term-ryand-73ff73abb9c6","title":"RD: Repo [Claude]","login":"someone@example.com","configDir":"C:\\Users\\x\\.claude-accounts\\someone@example.com","repo":"Repo","cwd":"D:\\Projects\\Repo","commandLine":"powershell.exe ...","cols":120,"rows":30,"state":"exited","exitCode":0,"startedUtc":"2026-10-26T16:43:17.5476658Z","protocol":1}
```

| Field | Meaning |
|---|---|
| `event` | `started` (the host registered, its CLI is starting), `changed` (title, size or state), or `ended` (the host is exiting and its registry file is gone) |
| `id`, `pipe` | The session id and the pipe a viewer attaches to (`mindattic-term-<user>-<id>`) |
| `hostPid`, `hostStartUtc` | The host process and when it started. A process with that pid that started at another time is a reused pid. |
| `title` | The CLI's last OSC 0/2 title, else the host's `--title` |
| `login`, `configDir`, `repo`, `cwd`, `commandLine` | Who it runs as, what for, where, and what it runs. Optional fields are left out when null. |
| `cols`, `rows` | The session's size |
| `state`, `exitCode` | `running`, or `exited` with the CLI's exit code while the host lingers for a viewer |
| `startedUtc`, `protocol` | When the session started, and the pipe protocol version the host speaks |

The host sends with a 50 ms connect timeout, off its CLI's path, and drops a message it can't send. The bus is only
the fast path: the registry files under `%LOCALAPPDATA%\MindAttic\MindAttic.Orchestrator\terms\<id>.json` are the truth
(`TermSessions.Enumerate()` in `src/MindAttic.SideBar.Term`), so a subscriber reads them on start and after a
reconnect. The contract is `src/MindAttic.SideBar.Term/TermBus.cs` and `TermSessionRecord.cs`. In .NET, read it
with `bus.On<TermSessionEvent>(TermBus.Kind, handler, TermBus.Version)`.

### `term-watchers` (v1): a remote viewer attached or detached (M.ORCH-T935)

The team gateway (`src/MindAttic.SideBar.Gateway`) writes one of these to the inbox each time a remote viewer
attaches to a hosted session or detaches from it, and once as it starts and as it stops. The daemon relays it unchanged.
The dashboard's Terminals tab uses it to show the owner a "being watched" banner on that CLI.

```json
{"event":"attached","watcher":{"connection":"51234-3","sessionId":"73ff73abb9c6","viewer":"ryand","mode":"watch","from":"<tailscale-ip>","sinceUtc":"2026-10-26T17:02:11.5Z"},"watchers":[{"connection":"51234-3","sessionId":"73ff73abb9c6","viewer":"ryand","mode":"watch","from":"<tailscale-ip>","sinceUtc":"2026-10-26T17:02:11.5Z"}],"gatewayPid":51234}
```

| Field | Meaning |
|---|---|
| `event` | `attached`, `detached`, or `reset` (the gateway started or is stopping, so nobody is attached) |
| `watcher` | Who attached or detached. Left out for `reset`. |
| `watcher.connection` | This attachment's id, unique for the gateway's run |
| `watcher.sessionId` | The hosted session it watches (a `term-session` id) |
| `watcher.viewer` | Who: the bearer token's subject |
| `watcher.mode` | `watch` (read-only) or `interact` |
| `watcher.from`, `watcher.sinceUtc` | The viewer's address, and when it attached |
| `watchers` | Every remote viewer attached now, to any session. A reader replaces what it knew with this list. |
| `gatewayPid` | The gateway process |

It never carries a token, a key or a byte of terminal output. The bus is only the fast path: the gateway also rewrites
`%LOCALAPPDATA%\MindAttic\MindAttic.Orchestrator\gateway\watchers.json` on each change and deletes it as it stops, so a
subscriber reads `TermWatchersBus.Current()` on start and after a reconnect. That method returns nothing unless the
gateway runs. The contract is `src/MindAttic.SideBar.Term/TermWatchers.cs`. In .NET, read it with
`bus.On<TermWatchersEvent>(TermWatchersBus.Kind, handler, TermWatchersBus.Version)`.

### `activity` (v1): what one CLI session is doing now (M.ORCH-T962)

The current picture of one session, not a log: the latest message for a `session` replaces the last, so a missed message
loses nothing. Designed in `docs/spikes/activity-feed.md` (section 5).

```json
{"kind":"activity","v":1,"at":"2026-10-26T12:00:00Z","pid":1234,"payload":{
  "session":"6f1c...","provider":"codex","repo":"MindAttic.Orchestrator",
  "state":"working","tool":"apply_patch","target":"AppBus.cs","verb":"Editing",
  "ticket":"M.ORCH-T962","seq":412,"atUtc":"2026-10-26T12:00:00.120Z"}}
```

| Field | Meaning |
|---|---|
| `session` | The CLI's session id (the key; a newer message replaces the older) |
| `provider` | `claude`, `codex`, `gemini` or `kimi` |
| `repo`, `login` | The repo, and the login's email. `login` is left out when unknown or the session is private. |
| `state` | `working`, `idle`, `asking` (the reason is never sent), `held` (by the pace gate), or `ended` (the CLI exited) |
| `tool` | The tool name. MCP tools collapse to `mcp`. Absent when idle. |
| `target` | Short and masked, at most 80 characters: a file's base name, a host, a pattern, or a shell command's description or program name. Never a raw command or tool input. |
| `verb` | An optional human phrase (`Editing`) |
| `ticket` | The ticket the session works, when known |
| `subagents` | How many subagents it runs, when known |
| `summary` | Reserved: a masked last-message summary of at most 120 characters. v1 never sends it. |
| `seq` | A per-session counter. Drop a message with a lower `seq` than one already shown for that session. |
| `atUtc` | When the hook saw it |

Where it comes from: the hooks keep one record per session in `~/.claude/session-context/activity/<session>.json`
(the context gate writes them for Codex and Gemini, M.ORCH-T964). The daemon watches that folder
(`ActivityFeedPublisher`: a file watcher, plus a slow rescan every `ActivityRescanSeconds`) and publishes each changed
record. A hook may also write an `activity` line to the inbox, and it takes the same path.

Coalescing: the daemon sends at most one message per session per `ActivityCoalesceSeconds` (0.5 by default, so two a
second). A newer picture inside the gap is held, and the latest goes out when the gap passes. A picture that differs from
the last one sent only in `seq` and `atUtc` isn't sent. Every text field (`target`, `verb`, `summary`) passes the shared
activity masker (`SecretShapes.MaskActivity`, M.ORCH-T963) and is cut to its length, and only the fields above ever go
out, whatever else the record holds.

Snapshot and end: the daemon keeps the latest message per session and hands them all to each subscriber as it connects,
so a late viewer is complete at once. A session whose record says `ended`, or that sends nothing for
`ActivityEndedMinutes` (10 by default) while its CLI's process is gone, is sent once as `ended` and no longer kept. The
three times are Vault settings. The contract is `ActivityPayload` in `src/MindAttic.SideBar.Core/Status/AppBus.cs`.
In .NET, read it with `bus.On<ActivityPayload>(AppBus.Activity, handler, AppBus.ActivityVersion)`.

### `logins` (v1): every login on this machine (M.ORCH-T4978)

The whole list each time, in the dashboard's order, so the latest replaces the last and a missed message loses nothing. Read it
instead of scanning `.claude-accounts` yourself.

```json
{"kind":"logins","v":1,"at":"2026-12-14T12:00:00Z","pid":1234,"payload":{"atUtc":"2026-12-14T12:00:00Z","logins":[
  {"email":"someone@example.com","displayName":"Someone","color":"#3A7BD5","signedIn":true,"locked":false,"apiKey":false,
   "org":"MindAttic","plan":"Max","fiveHourPercent":41.5,"fiveHourResetUtc":"2026-12-14T14:00:00Z",
   "weeklyPercent":63.2,"weeklyResetUtc":"2026-12-18T09:00:00Z"}]}}
```

| Field | Meaning |
|---|---|
| `email` | The login's email (the key). Empty for a global sign-in whose email isn't known yet. |
| `displayName` | The name the dashboard shows for it. The API key's reads `API key (…4921)`. |
| `color` | Its colour as `#RRGGBB` (the mesh's shared pick when one is set), when it has one. |
| `signedIn` | Whether it is signed in. |
| `locked` | Whether it is locked, so it takes no work. |
| `apiKey` | Whether it is the API key's login. |
| `org`, `plan` | Its org and its plan, when known. |
| `fiveHourPercent`, `fiveHourResetUtc` | The 5-hour window's percent used (to a tenth) and when it resets. Null before any reading. |
| `weeklyPercent`, `weeklyResetUtc` | The week's percent used (to a tenth) and when it resets. Null before any reading. |
| `atUtc` | When the list was read. |

Where it comes from: after each snapshot the daemon works every login's card out as the dashboard does (`LoginCardsFeed`)
and publishes the list when any field differs from the last one sent (`LoginsPublisher`). A sign-in shows within a refresh; a
lock or unlock publishes `locks`, which brings the daemon's next refresh forward at once. The daemon keeps the latest for apps
that connect later. The contract is `LoginsPayload` in `src/MindAttic.SideBar.Core/Status/AppBus.cs`. In .NET, read it with
`bus.On<LoginsPayload>(AppBus.Logins, handler, AppBus.LoginsVersion)`.

### `clis` (v1): every CLI running on this machine (M.ORCH-T4979)

The whole list each time, so the latest replaces the last and a missed message loses nothing. A CLI missing from a newer list
has ended. Read it instead of enumerating the CliHost registry, the viewer slots and the badges yourself.

```json
{"kind":"clis","v":1,"at":"2026-12-14T12:00:00Z","pid":1234,"payload":{"machine":"DESKTOP-1","atUtc":"2026-12-14T12:00:00Z","clis":[
  {"session":"73ff73abb9c6","login":"someone@example.com","repo":"Repo","kind":"claude","pid":51220,"hostPid":68708,
   "window":true,"windowPid":70112,"state":"busy","startedUtc":"2026-12-14T11:58:02Z"}]}}
```

| Field | Meaning |
|---|---|
| `machine`, `atUtc` | The machine the CLIs run on, and when the daemon looked. |
| `session` | The CliHost session id (the key; the same id as `term-session`'s `id`). |
| `login`, `repo` | The login's email (null for the global login) and the repo it works in. |
| `kind` | The CLI program (`claude`, `codex`, `kimi`, ...), or `launcher` for a Launcher menu. |
| `pid`, `hostPid` | The CLI's own process (null until its badge names it) and its CliHost process. |
| `window`, `windowPid` | Whether its own window is shown (a viewer holds the session's viewer slot, `TermViewerSlot`), and that window's process (a TermViewer, or an `attach`), null while hidden or not found yet. |
| `state` | `busy`, `idle` or `asking`, as its badge reads (`TermActivity`; paced counts as busy). Null while not known. |
| `startedUtc` | When its host started it. |

Where it comes from: the daemon (`CliBusPublisher`) looks at every running session in `TermSessions.Enumerate()` (an
exited CLI whose host only lingers is left out), each one's viewer slot and the badges file, once a second and at once when a
hosted CLI starts or ends (the hub's `TermSessionChanged`), and publishes the list when any field differs from the last one
sent. So a CLI appearing, its window opening or closing, its turn starting or ending and the CLI ending each show within a
second. A window's pid is searched for (by the session id on its command line) only while its slot is held, at most once per
10 seconds while it isn't found. The daemon keeps the latest for apps that connect later. The contract is `CliList` in
`src/MindAttic.SideBar.Core/Status/AppBus.cs`. In .NET, read it with `bus.On<CliList>(AppBus.Clis, handler, AppBus.ClisVersion)`.

### `changed` (v1): a topic changed, read it again (M.ORCH-T5725)

A notice that something others show has changed. It never carries the new value: read that from its owner.

```json
{"kind":"changed","v":1,"at":"2026-12-25T12:00:00Z","pid":1234,"payload":{
  "topic":"ticket","key":"M.ORCH-T5725","machine":"DESKTOP-1","epoch":"5f0c...","seq":42}}
```

| Field | Meaning |
|---|---|
| `topic` | What changed, in lower case (below). |
| `key` | Which one of the topic, e.g. a ticket's id. Left out when it's the topic as a whole. |
| `machine` | The machine whose daemon numbered the notice. |
| `epoch` | That daemon's run. It is new at each start; compare it for equality only. |
| `seq` | The topic's number in that run: 1, 2, 3... |

Sending: any process writes `topic`, and `key` when it has one, to the inbox. In .NET that is `ChangeBus.Say(topic, key)`,
which drops the notice when no daemon runs and never throws. The daemon fills in the rest and sends the notice to every
subscriber. A writer never numbers its own.

The daemon also says a topic itself, straight after a kind that already carries it, so don't say these when you publish the kind:

| Topic | Said after |
|---|---|
| `ticket` | each `ticket`; `key` is the ticket's id |
| `snapshot` | each `figures` or `snapshot` |
| `usage` | each `usage` |
| `clis`, `logins` | each message of that kind |
| `members`, `orgs`, `settings`, `reminders`, `usage-cutoffs`, `weekly-allowances`, `login-locks` | each message of that kind from the daemon's own store |

Every other value saved to the live store is said as it commits, by the process that saved it (`StateBus`, M.ORCH-T5726). A write
that leaves the value as it was says nothing:

| Topic | Said when |
|---|---|
| `store:<name>` | the state row `<name>` is saved, updated or deleted, e.g. `store:machine-care`; `reminders`, `usage-cutoffs`, `weekly-allowances` and `login-locks` are state rows too, so they say this one as well |
| `assignments` | the tickets handed to sessions change |
| `agents` | an agent is added, paused, resumed or retired |

Reading: keep the last `epoch` and `seq` you saw per `machine` and `topic`. When the epoch is the same and `seq` is one
higher, reading `key` alone is enough. When a number was skipped, the epoch is another, or you have just connected, you may
have missed changes, so read the whole topic.

The daemon keeps the latest notice per topic, and per machine for a peer's, and hands them all to each subscriber as it
connects. A peer's notice (its `machine` is another one) keeps the numbers its own daemon gave it. One that is no newer than
that peer's latest in the same epoch is dropped. The contract is `src/MindAttic.SideBar.Core/Status/ChangeBus.cs`. In .NET,
read it with `bus.On<ChangeNotice>(AppBus.Changed, handler, ChangeBus.Version)`.

## Fallback viewers (M.ORCH-T960)

When the dashboard is down, every hosted CLI appears in its own standalone window and keeps working. No new kind is
needed: the daemon reads the registry, and the windows fold back on the dashboard's existing `app-present`.

- **Dashboard down.** The daemon (one at a time, by the `Local\MindAttic.Orchestrator.FallbackViewers` mutex) looks once a
  second. The dashboard is up while both its single-instance mutex (`Local\MindAttic.Orchestrator.Dashboard.Instance`) and its
  show event (`...Dashboard.Show`) exist; it is down once neither has been seen for 5 seconds in a row (`DashboardDownWatch`).
- **Opening.** While it is down, each running session in `TermSessions.Enumerate()` without a viewer gets
  `MindAttic.Orchestrator.TermViewer.exe --session <id>`, the newest under `<install dir>\TermViewer\<version>\`
  (`TermViewerInstalls`). A viewer holds `Local\MindAttic.Orchestrator.TermViewer.<id>` while open, which is how the daemon knows
  the session has one. A session started while the dashboard stays down (the Launcher) gets a window within about a second. A
  window the person closed (exit 0) stays closed until the dashboard has come back; one that crashed opens again.
- **Folding back: the viewer folds itself.** The dashboard reattaches every session as it starts (M.ORCH-T926) and sends
  `app-present` (`orchestrator-desktop`) on its bus connection. Each TermViewer subscribes to the bus, and on that presence, once
  the dashboard's mutex and show event confirm it is up, it closes quietly. The dashboard sends nothing per session. Two backups
  cover a bus that is down. First, the viewer checks the dashboard every 2 seconds and folds on two up checks in a row. Second,
  a protocol 1 host serves one viewer at a time, so the dashboard's reattach replaces the viewer's connection, and a viewer
  that loses its connection while the dashboard is up folds at once. A protocol 2 host (M.ORCH-T930) keeps both viewers
  attached, so there the fold rests on the presence signal and the 2-second check alone.
- **Closing** a TermViewer only detaches; the CLI keeps running. Its Session menu's "End CLI" kills the host's process tree.

## The Orchestrator's own state (M.ORCH-T891)

Five kinds carry what the dashboard used to learn only by rereading the store: `members`, `orgs`, `settings`, `pause`
and `reminders`, each at v1. The contract is `src/MindAttic.SideBar.Core/Status/StateBus.cs`.

Each message is the whole of its kind, read back from the store right after the change, so the latest one is the
truth and one missed loses nothing. Numbers and times are carried at full precision. Whoever makes the change
publishes it as the write commits (`StoreChanges` in the store layer says each write):

- the dashboard (Settings, the theme switch, the pause button), through the inbox, off its UI thread;
- the `orchestrator` CLI (`members add|set|remove`, `org members add|set|remove`, `orgs add|rename|remove|member|unmember|repo`,
  `settings`, `budget`, `remind`, `remind --cancel`), through the inbox before the command exits;
- the daemon (a reminder sent or pruned, a member's name and role synced from claude.ai), straight to its hub.

A process publishes only once it turns publishing on (`StateBus.Enable`): the CLI, the dashboard and the daemon do, a
test never does. The daemon also publishes all five as they stand when it starts, so a dashboard connecting gets them
whatever changed while no daemon ran. It keeps the latest of each kind for its own store only, and a change to its own
store brings its next plan forward.

Every payload has these fields:

| Field | Meaning |
|---|---|
| `store` | The full path of the orchestrator database it was read from. Apply only messages whose `store` is your own (compared ignoring case): a scratch or another workspace's store says nothing about yours. |
| `atUtc` | When it was read back. |

The rest of each payload:

| Kind | Fields |
|---|---|
| `members` | `members`: every member of the organization, by email (`Email`, `Name`, `Role`, `Tier`, `Status`, `JoinedUtc`, `UpdatedUtc`). |
| `orgs` | `orgs`: every org, the default one first (`Id`, `Name`, `Position`); `members`: every login placed in one (`OrgId`, `Person`, `Login`, `Provider`). |
| `settings` | `settings`: the whole of the orchestrator's settings, as `OrchestratorSettings` writes them. |
| `reminders` | `pending`: every reminder not sent yet, soonest first (`Id`, `Text`, `DueUtc`, `To`, `CreatedUtc`, `Failures`, `LastError`). |

Nested records keep their own property names; every payload is read case-insensitively. The dashboard lays each over
what it shows at once: the roster and the orgs re-split the person tabs, the pause and the reminders go straight to
every tab, and settings reload an open Settings panel that has no edits. With these on the stream, the dashboard no
longer polls while its stream is up and its daemon builds the snapshots. It polls only while disconnected (every 5s
shown, 60s hidden), or while it holds the status lease itself (every 5s shown, 15s hidden).

## What M.TIX-T158 implements in Tickets.Desktop

1. Subscribe to the status pipe, reconnecting as described under "Behaviour on connect and reconnect", and read only
   `ticket`, `app-present` and `open-ticket`. Never let a bus failure reach the UI: contain and log it.
2. After each connect, write `app-present` with `{"app":"tickets-desktop","pid":<own pid>,"handles":["open-ticket"]}`
   to the inbox.
3. On `ticket`: refresh the list and detail views that show that ticket's id. Coalesce bursts of events.
4. On `open-ticket` where `to` is `tickets-desktop` or empty: select the ticket, as `--ticket` does, and bring the
   window forward.
5. Add a "Show who is working it" action to a ticket that is being worked. It sends `show-worker` to the inbox, with
   `login` and `session` taken from `ticket_work`, and starts the dashboard when it isn't present.
6. Tickets.Desktop and the tickets CLI don't need to publish ticket changes. The daemon's change feed carries every
   write to the database.
