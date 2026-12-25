# Features reference (M.ORCH-T2150)

Commands and options below are as `src\MindAttic.SideBar.Cli\Program.cs` registers them. `orchestrator <command> --help`
always prints the live list. Ticket IDs say where a behaviour came from.

Contents: [Team gateway](#team-gateway) · [Broadcast](#broadcast) · [Milestones](#milestones) · [Branches](#branches) ·
[Named agents](#named-agents) · [Mail](#mail) · [Inbox](#inbox) · [Health probes](#health-probes) ·
[Dock, undock and quickload-all](#dock-undock-and-quickload-all) · [pace-watch](#pace-watch) ·
[CLIs across the mesh](#clis-across-the-mesh)

## Team gateway

What it is for: letting teammates (or your own other PC) watch, and when you allow it type into, the CLIs hosted on this
machine, over HTTPS. A separate process, `MindAttic.Orchestrator.Gateway` (M.ORCH-T933). Off by default.

Turn it on and off:

```
orchestrator gateway                 show settings, whether it runs, the certificate pin
orchestrator gateway on              the daemon starts it within a tick
orchestrator gateway off             the daemon stops the one it started
```

You never start the process yourself. `gateway on` saves the setting and the daemon starts, restarts or stops the gateway to
match it.

Options (each saved to settings; "none" clears the ones that take a value):

| Option | Default | Meaning |
|---|---|---|
| `--bind <ip>` | `127.0.0.1` | Listen address. Loopback exposes nothing; use a Tailscale/VPN address or `0.0.0.0` for a team. |
| `--port <n>` | `7443` | HTTPS port, 1 to 65535. |
| `--cert-path <pfx>` | none | A PFX file; its password is read from `MINDATTIC_GATEWAY_CERT_PASSWORD`. |
| `--cert-thumbprint <hex>` | none | A certificate in CurrentUser\My or LocalMachine\My. |
| `--dev-cert-names <a,b>` | none | Extra DNS names or IPs for the dev certificate (a Tailscale name or 100.x address). |
| `--owner <identity>` | the Windows user | The machine owner, the subject of its tokens. |
| `--token-minutes <n>` | `15` | Token lifetime, 1 to 60. |

With neither `--cert-path` nor `--cert-thumbprint` it serves a self-signed dev certificate. Clients pin its SHA-256;
`orchestrator gateway` prints the pin of the running one.

Who may do what:

```
orchestrator gateway grant <who> watch|interact [--session <id>] [--for 2h]
orchestrator gateway revoke <who> [--session <id>]
orchestrator gateway grants [--all]
orchestrator gateway audit [--since 2h|<date>] [--limit N]
orchestrator gateway token <who> [--scope watch|interact] [--minutes N]
```

- `<who>` is a member by email, the part before the @, name, first name, login alias or initials. They must already be in
  the members table (`orchestrator members add <email>`). On a member's own machine its keeper may also name `node:<machine>`,
  one of the owner's machines, for `interact` (docs/contracts/GATEWAY_SCOPES.md).
- Members of the same org may watch by default. Interacting needs a grant. `--for` takes `30m`, `2h`, `1d`, up to `30d`;
  interact defaults to 1 hour, watch never expires unless `--for` is given.
- A grant or revoke is written to the gateway's snapshot at once. A stream that lost its access closes within seconds
  (the gateway rechecks every 10 seconds).
- `audit` shows who attached, detached and typed, as counts. Content is never recorded. Default 200 newest records.
- `token` prints a bearer token for a member to hand them. Without `--scope` it is interact when they hold a live interact
  grant, else watch. Without `--minutes` it lasts 365 days; with it, 1 to 60 minutes.

Watching a teammate's gateway (the dashboard's Team Wall, M.ORCH-T936):

```
orchestrator gateway remote add <name> <url> --pin <sha256> [--person <who>] [--token <token>]
orchestrator gateway remote remove <name>
orchestrator gateway remote list [--check]
```

`add` asks for the token when it is left out; it is stored sealed with DPAPI for this Windows user. `list --check` also asks
each gateway for its sessions. Remote entries never restart your own gateway.

Endpoints the process serves: `GET /health`, `POST /auth/token`, `GET /sessions`, `/sessions/{id}/stream` (WebSocket),
`POST /sessions` and `DELETE /sessions/{id}` (member-started CLIs on a host), `GET /consents`, `POST /consents/{id}`,
`POST /tickets` and `POST /branches` (the owner's own client). Its own CLI, for a hand run:
`MindAttic.Orchestrator.Gateway [serve] | token | owner-key | fingerprint`, with `--data-dir` (default
`%LOCALAPPDATA%\MindAttic\MindAttic.Orchestrator\gateway`) and a repeatable `--dev-cert-name`.

Limits:

- Tokens: asking `POST /auth/token` takes the owner key or a member's own key. Failed attempts are throttled per address
  (HTTP 429); wrong keys are logged and audited.
- `POST /tickets` takes the owner's interact token, or an active member's interact token for an allowlisted set of verbs
  run as that member. `POST /branches` takes only the owner's interact token and only the `branches` verbs.
- Secrets in streams are masked (token shapes, plus the Vault's values once loaded). See [Broadcast](#broadcast).
- Running a host for members on their own PCs is in [docs/REMOTE_HOST.md](REMOTE_HOST.md) and
  [docs/TAILSCALE.md](TAILSCALE.md).

## Broadcast

What it is for: choosing what the gateway shows remote viewers. Nothing is shared by default (M.ORCH-T935).

```
orchestrator broadcast                          every hosted session: shared, masked, paused, who is watching
orchestrator broadcast share|unshare <session|all>
orchestrator broadcast pause|resume <session|all>
orchestrator broadcast mask|unmask <session>
```

- `<session>` is a hosted session's id or the start of one (it must match exactly one). `all` works for share, unshare,
  pause and resume. `share all` means "share my sessions"; `pause all` stops every broadcast.
- Masking of secrets on remote streams is on by default. `unmask` turns it off for one session; the table shows it in red.
- The choices live in `broadcast.json`; a running gateway applies a change within a second. If the file can't be written,
  the command exits 1.
- A viewer still needs a grant (see the gateway). Sharing alone grants nothing.

## Milestones

What it is for: a named goal made of tickets plus acceptance checks. A milestone is reached only when every check passes
(M.ORCH-T1684). It reads the workspace's ticket database; with none it says there are no milestones. `<ID>` is `MS-n` or the
milestone's name.

```
orchestrator milestone [list] [--json]
orchestrator milestone forecast [<ID>] [--json]
orchestrator milestone check [<ID>]
orchestrator milestone accept <ID> --by <who> [--json]
orchestrator milestone pending [<ID>] [--json]
orchestrator milestone approve <ID> <ITEM> --by <who>
orchestrator milestone decline <ID> <ITEM> --by <who> [--reason <text>]
orchestrator milestone steward [<ID>] [--dry-run] [--json]
```

| Command | What it does |
|---|---|
| `list` (bare) | The active and accepting milestones: tickets done of total, checks passed of total, the date last projected. |
| `forecast` | Tickets and tokens left, a projected date from tickets closed per day, and an at-risk mark (the date slipped past its first forecast, or scope grows faster than it closes) (M.ORCH-T1688). |
| `check` | Runs the build and exists checks (every active and accepting milestone when no ID) and records each result with its evidence. Exits 1 when a check ran and failed. |
| `accept` | The owner asking for everything: moves an active milestone into acceptance, runs the build and exists checks, records its sign-off checks as passed by `--by`, and marks it reached only when every check passed. Never forces. |
| `pending` | Tickets and epics waiting to join an active or accepting milestone (M.ORCH-T1685). Its scope is locked, so each waits for the owner. |
| `approve` / `decline` | Answers one waiting addition. Approve makes it a member; decline stops it waiting (it never was a member). `--by` and `--reason` are recorded in the milestone's history. |
| `steward` | Files one ticket for each failed build or exists check that no open ticket covers and puts it forward for the milestone; lists closed tickets that came back or cite no evidence. `--dry-run` prints the plan and changes nothing (M.ORCH-T1686). |

Limits:

- Builds run in a worktree under the settings' `WorktreeRoot`, time out at the branch builds' limit
  (`BranchBuildsTimeoutMinutes`), and are held while RAM is low, the disk is under its floor or the heavy-process lease is
  taken. Main lines are fetched first.
- `check` runs only build and exists checks. Other kinds (sign-off) are recorded only by `accept`.
- The daemon also runs the checks and forecasts on its own tick; the inbox shows additions and growth waiting on you.
- The Roadmap (every repo's active milestone, epics, features and stories with progress) lives in Tickets Desktop, which
  owns the plan (M.ORCH-T2525); the dashboard has no Roadmap panel of its own (M.ORCH-T2618). The Dashboard menu's Roadmap item starts
  `MindAttic.Tickets.Desktop.exe --root <workspace> --roadmap`, which opens it where it was left (or hands that to the
  Tickets Desktop already open); `TicketsDesktop.OpenRoadmap(target, options)` opens it at a repo or ticket.

## Branches

What it is for: the remote-host flow, where agents on a host push `work/<ticket>` branches, the host builds them in
isolation, and you test them on your PC before they merge (M.ORCH-T1501, T1634 to T1637, T1661). The builds are off unless
the Vault's `RemoteBranchBuilds` is on. Details of the setup are in [docs/REMOTE_HOST.md](REMOTE_HOST.md).

```
orchestrator branches [--ready] [--returned] [--json]
orchestrator branches pushed <repo> <branch> <head>
orchestrator branches fetch [--show] [--json]
orchestrator branches test [<branch>...] [--repo <name>] [--list] [--timeout <min>] [--json]
orchestrator branches report <repo> <branch> <head> --pass|--fail [--note "<text>"] [--json]
orchestrator branches ff [<repo>...]
```

| Command | Where | What it does |
|---|---|---|
| bare | host | Each `origin/work/*` branch and its state: waiting to build, building, fails to build, built and ready to test, passed or failed its local run. `--ready` lists the built clean at a head not yet tested (the queue); `--returned` those whose run failed. |
| `pushed` | host | The agent's last step. Marks the branch's ticket as awaiting its test: it stays open, is not handed out again, and the host closes it when it merges the branch into main. A failed run, failed build or merge conflict hands it back. |
| `fetch` | PC | Pulls the host's ready queue through its gateway and keeps it here. Runs no test. The Scheduler job runs it every `BranchQueueFetchMinutes` (default 10) while `RemoteBranchBuilds` is on. `--show` prints the last fetch without asking the host. |
| `test` | PC | Runs the full suite of the queued branches (all, or the ones named by branch, `work/<name>` or ticket, or `--repo`), each at the head the host built, in a detached worktree so this checkout stays on main. Reports pass/fail per head back to the host. `--list` only lists. `--timeout` defaults to the main-line suite's limit. |
| `report` | either | Records a run. `<head>` is the full hash or at least 7 characters. A fail sends the branch back to its work unit with the `--note` to iterate on the same branch; no other branch waits on it. |
| `ff` | PC | After the host merged a signed-off branch into main: fast-forwards main in the named repos (every workspace repo when none). A checkout off main, or with local commits or changes in the way, is left as it is and named. |

Limits: `fetch`, `test` and `report` on a PC go through the gateway's `POST /branches`, which accepts only the owner's
interact token. Only the branches verbs are allowed there.

## Named agents

What it is for: giving an agent a stable id, a role, a login and a state, so mail (below) and later roadmap phases can
address it (M.ORCH-T1744, [docs/AGENTIC_ROADMAP.md](AGENTIC_ROADMAP.md) Phase 1). Making one starts no work.

```
orchestrator agents [list] [--all] [--role <role>] [--owner <email>] [--json]
orchestrator agents new <role> [--owner <email>] [--runtime claude] [--unit <ID>] [--id <agt-...>] [--force] [--json]
orchestrator agents pause <id>
orchestrator agents resume <id>
orchestrator agents retire <id>
```

- An id is `agt-` and 16 hex digits. States: idle, running, paused, terminated.
- `new` writes an idle agent. The role must be in the roles table or a file name under
  `MindAttic.Agency\shared\roles` (analyst, architect, build-fixer, copywriter, designer, doc-writer, implementer,
  planner, release, researcher, reviewer); `--force` takes another. With no catalog found, it warns and skips the check.
- `--owner` is the login's account email. Default is this CLI's own login (`CLAUDE_CONFIG_DIR`); on the global login you
  must pass it. `--runtime` defaults to `claude`. `--id` reuses an id a started CLI already carries as `MINDATTIC_AGENT_ID`.
- `pause` works from idle or running; `resume` only from paused (back to idle); `retire` from any live state. A retired row
  is kept so the id still names it, and its unit is cleared. `list` hides retired agents unless `--all`.

The `/agent` skill (M.ORCH-T2065, `MindAttic.Agency\shared\commands\agent.md`) is the same thing from inside a
CLI: `/agent <role> [--owner EMAIL]` runs `agents new`, `/agent list|pause|resume|retire <id>` run the rest, and a bare
`/agent` lists. It never adds `--force` unless you asked for a role outside the catalog.

## Mail

What it is for: durable, addressed handoffs between agents by their ids (M.ORCH-T1745).

```
orchestrator mail [list] [<agent>] [--all] [--everyone] [--limit N] [--json]
orchestrator mail send <agent> "<body>" [--unit <ID>] [--from <who>] [--force] [--json]
```

- `send` refuses an id that is not an agent (`--force` sends anyway). `--from` defaults to this CLI's agent
  (`MINDATTIC_AGENT_ID`), else its login, else `user`.
- `list` shows unread mail for this CLI's own agent, or everyone's when the CLI is not an agent. `--all` adds read mail,
  `--everyone` lists every agent's, `--limit` is 50 by default (newest first); bodies are cut at 80 characters in the table.
- Delivery: every 15 seconds the daemon writes each live agent's unread mail to its CLI, and the prompt hook adds it to the
  agent's next turn, then the messages are marked read. A file the hook dropped unread after 20 minutes is left again. An
  idle agent with mail also gets a wake queued (M.ORCH-T2067).
- Limit: delivery needs a running Claude CLI whose session names the agent. Mail for an agent with no live CLI waits.

## Inbox

What it is for: everything waiting on you, right now, each with the command that answers it (M.ORCH-T1689). Read-only.

```
orchestrator inbox [--json]
```

Item kinds: tickets to approve, tickets parked as waiting on owner, stale tickets, orphaned tickets (their CLI or tab went
dark mid-task), logins to sign in again, consent requests (on a member's PC, from the host), milestone additions and
milestone growth. The table columns are Kind, Item, Repo, Since, What, Do. `--json` writes kind, id, title, repo,
sinceUtc, action, ticketId, milestoneId and milestoneItem. With nothing waiting it prints "Nothing is waiting on you."
The daemon texts you through Psst when a new item appears, once per item.

## Health probes

What it is for: reading the machine, the daemon's links, grading each reading, and publishing a health report
on the app bus. The contract, grades, wire format and reuse choices are in [docs/HEALTH.md](HEALTH.md); this is only the
command line.

```
orchestrator probe machine|links [--once] [--json] [--interval <s>]
```

- `machine`: free RAM, commit charge, kernel handles and each fixed drive's free space.
- `links`: status stream and ticket-database latency, and the daemon's tick time.
- `--once` runs one check and exits with the Nagios code: 0 ok, 1 warn, 2 critical, 3 the probe could not run. Without it
  the probe loops until Ctrl+C. `--interval` is 1 to 86400 seconds, default the health sample setting (30). `--json`
  prints health+json instead of the summary line.
- A probe only reads and reports. Lines for degraded and unhealthy are the `orchestrator settings --health-*` settings.

## Dock, undock and quickload-all

What it is for: managing the dashboard's tabs for hosted CLIs without restarting them.

```
orchestrator undock [<session>]
orchestrator dock [<session>]
orchestrator quickload-all [--wait <seconds>]
```

- `undock` marks a hosted session undocked and asks any running dashboard to drop its tab. The CLI keeps running headless
  under its CliHost (M.ORCH-T1448). `dock` clears the mark and re-announces the session so the dashboard reattaches it
  now; otherwise it would notice within about 45 seconds. Neither kills or relaunches the CLI.
- `<session>` is a hosted session's id or the start of one (`orchestrator broadcast` lists them). With none, the command
  means this CLI's own session, from `MINDATTIC_TERM_ID`; a CLI not started through the Launcher has none and gets an
  error. The `/dock` and `/undock` skills call these with no argument.
- Both are best effort: with no dashboard running nothing happens and nothing is lost.
- `quickload-all` (M.ORCH-T2070, the `/quickload all` skill) asks the running dashboard to run Quick Load All: the newest
  save state restored, closed tabs reopened, and every CLI resumed on its repo's latest quicksave. It waits for the
  dashboard's report (`--wait`, 600 seconds by default) and prints how many CLIs resumed. Exit 1 when no dashboard runs, and
  2 when the report did not arrive in time (the dashboard keeps going).
- Every hosted CLI's tab, this machine's and other mesh machines' alike, is headless (M.ORCH-T3454, M.ORCH-T3466): no
  native terminal window. A `ScreenTerminal` reads the host's frames into a `TermScreen` (ghostty's VT parser), and a
  pure-WPF text view draws its grid about 60 times a second, only while the tab is shown and the screen changed. The view
  takes the keyboard itself (typed text, and Enter, Esc, arrows, Shift+Tab, Ctrl+C and the other keys as win32-input-mode),
  selects and copies across scrollback, pastes bracketed when the CLI asks, sends mouse reports only when the CLI turned a
  mouse mode on, and follows or takes the session's size as the native renderer did. The compose box sits under it. The
  in-process fallback (no CliHost) still uses the native renderer, as do TermViewer windows and the Team wall's tiles.
- With CLI windows on (M.ORCH-T3330), a pane for a CLI on this machine whose CliHost serves several viewers keeps only a
  headless, watch-only tap on the host instead of a terminal: it draws nothing and holds no native window, and still ends
  when the CLI exits and reads Claude's usage figures off its output. Other machines' CLIs and older hosts keep their tabs.
- With CLI windows on (M.ORCH-T3332), choosing a CLI in the tree brings up its own window: focused when one is already
  open, else opened (TermViewer `--own`). A CLI on another mesh machine opens in the remote viewer through its gateway.
  The dashboard keeps that CLI's prompt queue and usage chart where its terminal was. Activating a CLI's window selects
  it in the dashboard. The phone layout turns CLI windows off while it lasts, so every CLI shows as a tab again.
- With the dashboard closed, the daemon publishes each hosted CLI's busy, idle or asking badge itself (M.ORCH-T3336) once
  the dashboard's copy is more than 90 seconds old, and keeps it fresh until a dashboard writes it again. A queued prompt
  is still delivered to an idle CLI, and mesh peers still see its state.
- A queued prompt can carry images (M.ORCH-T3333): each image (at most `PromptImageMaxKB`, 5120 KB by default) syncs
  to every mesh machine with the queue and is written to `%LOCALAPPDATA%\MindAttic\MindAttic.Orchestrator\prompt-images` on the machine that delivers it. Cancelling or delivering the prompt drops the images no other queued prompt uses.
- Delivery types a queued prompt's images as `[Image #N]` chips (M.ORCH-T3334): the text is pasted up to each `[Image #k]`
  it names, then that image's file path is pasted and delivery waits up to `PromptImageChipTimeoutMs` (3000 ms) for the CLI's
  new chip; an image the text never names follows it. A path that gets no chip is taken back out and the image goes through
  the clipboard and Alt+V instead (`PromptImageReplay`, on by default; off leaves the path in the prompt as text). A prompt
  queued anywhere in the mesh starts a delivery pass on the hosting machine at once.

## pace-watch

What it is for: seeing pacing's real effect on tool calls outside the chat. It prints the pace gate's calculated delay and
every hold or refusal as it happens.

```
orchestrator pace-watch [--interval <seconds>]
```

- The delay is `pace_delay_seconds` from `~\.claude\rl-status.json`, the number `pace-gate.py` sleeps for before each tool
  call. It prints when the value changes; "unknown (no daemon yet)" means the file is missing or unreadable.
- Held and refused gate events print with time, tool and account. Only holds of a second or more are logged.
- `--interval` defaults to 1 and is clamped to 1 to 60 seconds. Ctrl+C stops it. It changes nothing.
- The pacing model itself is in [docs/ORCHESTRATION.md](ORCHESTRATION.md).

## CLIs across the mesh

What it is for: running many CLIs on several machines and working them from one SideBar window, each CLI still a real
interactive CLI so pacing and `/allocate` treat it as they treat any other (epic M.ORCH-T3484). The engine parts keep the
Orchestrator's names (Core, the daemon, the gateway, CliHost); SideBar's Electron renderer is the window. The epic was first
built in the WPF dashboard; what is listed here is what SideBar has now, and the WPF-only pieces that were not carried over
are named as such.

```
orchestrator mesh start <machine> <repo> --login <who> [--prompt <text> | --prompt-file <path>]
```

- **Starting a CLI.** New CLI (Dashboard > New CLI, Ctrl+Shift+N, `cmd.cli.new`) starts on this machine only, on a
  signed-in login and a repo, as a terminal or a chat. A CLI runs on the machine whose UI starts it (owner, 2026-12-12,
  M.ORCH-T4891), so SideBar's New CLI has no machine pick, `cmd.cli.new` refuses another machine, and a tab dropped on
  another machine's login stays where it is. WPF's New CLI dialog picked a mesh machine too (M.ORCH-T3489, M.ORCH-T3490);
  that dialog stayed in the archive. Two paths still start a CLI on another machine, both through that machine's gateway
  (`POST /sessions`) on this machine's peer key, with that machine's Core running its own lock, RAM, disk and pace checks
  (M.ORCH-T3512): another machine's login "+ Add" in the sidebar (`PeerAddDialog`, `cmd.mesh.startOnPeer`, Core's
  `PeerCommands`, M.ORCH-T4061), whose answer or refusal shows under that login, and `orchestrator mesh start`
  (M.ORCH-T2715), which prints the session and agent id it started. An opening prompt is bounded by the Vault's
  `Gateway.MaxStartPromptChars`, and the peer's answer is masked before it is shown (M.ORCH-T3536).
- **Another machine's CLI as a tab.** Clicking another machine's CLI row opens it as a tab here (`cmd.mesh.openPeerTab`,
  M.ORCH-T4077, the SideBar form of M.ORCH-T3488), id `gateway/session`, named `<machine>: <repo>`, under the login it runs
  on there. With `MeshMirrorPeerTabs` on, every running peer CLI is mirrored as a tab unasked, and one closed here stays
  closed until it is opened again or ends (M.ORCH-T4181). Such a tab shows on the bridge page over UiHost's /term
  (docs/electron/chathost.md); another machine's chat shows in the sidebar but opens on its own machine (M.ORCH-T4731).
- **What a tab says.** Each CLI tab carries its badge (busy, toward a goal, waiting on you, idle, locked) and blinks while
  its CLI asks, local and peer alike: Core's `TabsFeed` and `SidebarRules` read it from the hook-driven badge here and
  from `GET /sessions` for a peer. Nothing is read off the screen. WPF's one-line status strip over each tab (state,
  machine, time, ticket, model, context, question; M.ORCH-T3497) was not carried into SideBar (won't do, M.ORCH-T4934).
- **What a waiting CLI asks.** The agent gate hook keeps, beside its asking mark, the permission notification's message
  or the AskUserQuestion's first question, masked and cut to one 200-character line (M.ORCH-T3495;
  `ContextCycler.AskingTextOf`). It is published with the badge (`TermActivityEntry.AskingText`) and listed by
  `GET /sessions` as `askingText` (M.ORCH-T3496), and Core carries it on `AgentBoardRow` and a peer's `WallSession`.
  SideBar's renderer does not draw it yet: a tab, the wall and a notice name the CLI, not its question.
- **Waiting finds you.** Core's waiting slice (`NoticesFeed`, `WaitingClis`, M.ORCH-T4055) lists every CLI asking the
  person, this machine's by session id and each online peer's as `gateway/id`, longest wait first. Each CLI that starts
  waiting raises one desktop notification naming its repo and login (one per wait, none for waits already showing when
  the app opens, held back under Do Not Disturb); clicking it opens that CLI, a peer's as a tab (M.ORCH-T3499 in WPF;
  SideBar's `NotificationsStatus`). The prompt compose box takes the focus when a CLI it targets (any, with none chosen)
  starts waiting (M.ORCH-T3735); WPF's focus-on-waiting for the tab itself (M.ORCH-T3498) was not carried over.
- **Ctrl+J.** Ctrl+J, also Dashboard > Jump to the next waiting CLI, shows the CLI after the shown one in the waiting
  list, wrapping, or the longest wait from any other page, a peer's included (M.ORCH-T3500; Electron's `tabNav.ts`
  `nextWaitingRoute`, M.ORCH-T4106). A focused terminal leaves the chord to the window. The waiting slice also carries
  the "N waiting" text and tip (`WaitingClis.Text`, `ToolTip`).
- **The wall.** Dashboard > Team Wall (`panel/wall`, M.ORCH-T3738) is a dashboard view that tiles every CLI of every
  login and every node from the tabs slice, terminal and chat, those waiting on you first, with a count of how many need
  you. Only the tiles on screen are named to `cmd.wall.watch`, so Core's `WallModel` reads no hidden tile's text
  (M.ORCH-T4072); a chat tile shows its last assistant lines from ChatHost (M.ORCH-T4073); a watch ends with the window
  that asked for it (M.ORCH-T4140). Clicking a tile opens its tab. WPF's wall tickets (M.ORCH-T3503 to M.ORCH-T3510)
  were won't do once SideBar's wall replaced them.
- **Held by pace.** A CLI the pace gate holds is published as a fourth activity, `paced`, with its login's reset time
  (M.ORCH-T3515), and `GET /sessions` sends it as `busy` plus `paced` and `pacedUntil`, so an older peer reads busy.
  Core's `WallSession.PacedWord` reads "Held by pace until <local time>". SideBar's tabs and sidebar still show a paced CLI
  as busy; no SideBar view draws the hold's word yet. Pacing and `/allocate` count a CLI started from another machine as a
  local one on the machine that runs it (M.ORCH-T3512).
- Which CLI each window shows is that window's own; every node lists every CLI. The rules are
  docs/MESH_ARCHITECTURE.md section k.
