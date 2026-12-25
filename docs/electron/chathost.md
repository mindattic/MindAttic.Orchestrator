# ChatHost: credentials, hooks and billing

`src\MindAttic.SideBar.ChatHost` runs each chat as one Claude Agent SDK `query()` (M.ORCH-T3653). A chat's claude.exe
obeys the same rules as a dashboard Claude pane on the same login (story M.ORCH-T3587); this page says how.

## Credentials

ChatHost never works out credentials itself. Before a chat's query starts it calls UiHost's `chat.launchEnv { login, cwd, provider }`
(ChatHost only, protocol.md section 5), which answers what Core's `ClaudeLaunchEnv.For` (M.ORCH-T3652) builds for a WPF pane:

- `CLAUDE_CONFIG_DIR`: the login's folder under `~/.claude-accounts`.
- On a subscription login, the login's long-lived token as `CLAUDE_CODE_OAUTH_TOKEN` when one is kept and opens; every
  variable that outranks a Claude login (`ANTHROPIC_API_KEY`, `ANTHROPIC_AUTH_TOKEN`) removed.
- The Vault's Claude key only when that billing was chosen or the login is the API key's person, never otherwise.
- `MINDATTIC_CLAUDE_BILLING`: `token`, `login` or `api`, what it started on.
- On a Codex chat, the Vault's OpenAI key as `OPENAI_API_KEY` when there is one (`ProviderCredentials.EnvironmentFor`, the
  same as a Codex pane; M.ORCH-T5618). A Claude chat never gets it. Codex 0.153.4's `codex exec` doesn't sign in with that
  variable (it reads `CODEX_API_KEY`, which is never set here), so a Codex signed in to a ChatGPT plan keeps billing the plan.

ChatHost puts those on top of its own environment (a null value removes one) and holds them in memory for that query only; it
never writes or logs them.

## Folder trust

`chat.launchEnv` records Claude Code's folder trust before it answers (M.ORCH-T3662): `ClaudeFolderTrust.BeforeStart` marks the
chat's folder `hasTrustDialogAccepted` in the login's `.claude.json` (the one in its `CLAUDE_CONFIG_DIR`), exactly as a pane
launch does (M.ORCH-T3534). A folder outside the MindAttic workspace is left alone; a missing `.claude.json` is not created.
ChatHost asks for the launch each time a query starts, so a resumed or restarted chat is checked again.

## Settings and hooks

The query reads the `user`, `project` and `local` setting sources (`ClaudeLaunchEnv.SettingSources`, also ChatHost's fallback),
so the chat loads CLAUDE.md and the hooks `AgentGate` installs: the context gate at SessionStart, the pace hook and the
PreToolUse gates. The hooks find their CLI as they do for a pane: `MINDATTIC_CLI_PID`, else the claude.exe they run under.

Two variables say the claude.exe is a chat (M.ORCH-T3662), set by ChatHost on top of the launch:

| Variable | Value |
|---|---|
| `MINDATTIC_CHAT_ID` | the chat's `chatId` |
| `MINDATTIC_SESSION_KIND` | `chat` |

A hook that wants to treat a chat differently from a pane, or name it by its chat id, reads these; none does yet.

## Billing line

The context gate's SessionStart `[Billing]` line reads `MINDATTIC_CLAUDE_BILLING` when `CLAUDECODE=1` (which Claude Code sets
for its hooks, an SDK-started one included), so a chat on a login with a long-lived token should show
`Claude Max: <email> (long-lived token)` like a pane, and the pace hook should stop it at the login's cutoff the same way.
This follows from the code; it has not yet been checked on a live chat.

## CLIs as chats

A Claude CLI is a chat, not a terminal (story M.ORCH-T4853): ChatHost runs it headless, every window shows its turns
formatted, and the person answers in the composer with text, pasted or dropped images, and files from anywhere on disk.

| Start | Where | Falls back to a terminal when |
|---|---|---|
| New CLI dialog, `cmd.cli.new` (any kind asked for, M.ORCH-T4880) | Core `NewCli.KindOf` (M.ORCH-T4853) | a raw command line, an elevated start of another provider, no ChatHost link |
| Quick Load | `CliHostOpenClis.ReopenChat`, resuming the saved session (M.ORCH-T4859) | the same |
| Queue Start | `Dispatcher.OpenChat` set by `QueueCommands` (M.ORCH-T4860) | the chat failing to open |
| Daemon dispatch (orphans, org reach, assigned branches) | `Dispatcher.OpenChat` through `ChatHostDirect` (M.ORCH-T4858) | ChatHost down or refusing |
| `orchestrator start` | `ChatHostDirect` (M.ORCH-T4864) | a start from another mesh machine, elevated, ChatHost down |

No CLI runs inside a UI app (feature M.ORCH-T4879). The API key's login opens as a chat on its own login, whose `chat.launchEnv`
bills the Vault key, never on the global login (M.ORCH-T4880). A terminal fallback runs headless under CliHost, never in a
frontend, and becomes a chat once a frontend links ChatHost (M.ORCH-T4881).

`ChatHostDirect` is one local connection to ChatHost from a process with no standing link (the daemon, the CLI): `session.hello`
(with a `capabilities` list, which the kit requires, M.ORCH-T4866), then `chat.create` and `chat.send`.

A dispatched ticket's chat is titled for the ticket and created with the claim's `agentId`, which ChatHost keeps in its index and
sets as `MINDATTIC_AGENT_ID` on the chat's claude.exe (M.ORCH-T4861), so the hooks record its session under the claim. ChatHost
ends a chat's query only on close, a switch to `bypassPermissions`, or Claude Code exiting; a chat restored after a ChatHost restart
has no claude.exe until its next message. The orphan watch therefore counts an open chat in ChatHost's `chats/chats.json` (its
folder, its title naming the ticket) as hosted, never its pid alone.

UiHost turns every local terminal CLI into a chat by itself while ChatHost is linked (`CliToChat.KeepAsChats`, M.ORCH-T4881): an
idle one at once, a working or asking one as soon as it's idle, checked whenever the tabs change and tried afresh on each new link.
Another provider's terminal and a raw command line stay until their chat engines. The chat keeps the terminal's agent id.

An open terminal CLI also becomes a chat with **Open as chat** on its page (`cmd.cli.toChat`, M.ORCH-T4857) or Dashboard >
**Open every CLI as a chat** (`cmd.cli.allToChat`, M.ORCH-T4865): an idle Claude CLI's CliHost is closed and its Claude session
reopened in ChatHost (`chat.create`'s `resume`, M.ORCH-T4855) on the same login and folder. The chat opens with the session's
earlier turns, read from its Claude JSONL under the login's config folder (the latest 4000 lines, subagent and meta lines left out,
M.ORCH-T4856). Each `turn.start` carries its message's text, so every window shows what was asked.

Attachments: an image goes to Claude as an image block; a file is an `@path` mention, relative inside the chat's folder and
its full path outside it (M.ORCH-T4854). `orchestrator clis send-keys` reaches a chat by its id, its folder or the matched CLI's
folder (M.ORCH-T4863). Quick Save All and the autosave keep open chats as tabs (M.ORCH-T4862).

Checked live on v1453: a chat sent a PNG and a text file from outside its folder answered with the image's colour and the file's
contents, using no tools, and its `turn.start` carried the message's text.

## Codex chats

A Codex CLI is a chat too (M.ORCH-T4883): `chat.create` takes `provider` (`Claude` when absent, or `Codex`), kept in
`chats.json`, and ChatHost runs a Codex chat on its Codex engine (`src/engines/codex.ts`) instead of the Agent SDK. Each message is
one `codex exec --json` turn in the chat's folder; the first starts a Codex thread and every later one resumes it (`codex exec
resume <thread>`), so the chat is one conversation that also survives a ChatHost restart. Codex's JSONL events become the SDK's
message shapes, so the same normaliser and the same page render it: replies as text, reasoning as thinking, commands as `Bash`
cards, file changes as `Edit` cards, MCP calls and web searches as their tools, its plan as the todo list, Codex's own notices as
quoted lines, and `turn.completed`'s tokens as the turn's usage (cost 0: Codex bills its own plan). Images go by `--image`; files
are `@path` mentions in the text. Codex asks nothing in exec mode, so the permission mode picks its sandbox: plan is read-only,
bypassPermissions runs unsandboxed, the rest write inside the workspace. A Claude login's credentials from `chat.launchEnv` are
removed from its environment. `MINDATTIC_CODEX_EXE` names the exe, else `codex` on PATH.

The model picker lists Codex's own models, read from `models_cache.json` under `CODEX_HOME`, else `~/.codex`, so it offers
what this sign-in can use; New CLI and Settings read the same file (M.ORCH-T5614, T5615). The header shows the picked model, else
the one Codex's `config.toml` runs. With no model picked no `-m` is passed, and the placeholder `codex` is never saved as a
model. A turn's input tokens leave out the cached ones, which OpenAI counts inside input (M.ORCH-T5617). The sidebar row and
the chat header name the engine (M.ORCH-T5620).

A ticket dispatched to Codex opens as a Codex chat (M.ORCH-T5629), unsandboxed, with its brief and already claimed as Codex's,
since Codex's CLI has no claim hooks. It runs under a login here that isn't locked and is in the ticket's org, and a ticket
assigned to a person, or sent to a sandboxed Codex chat, is refused. The chat answers to Codex's 5-hour and weekly limits
alone ([SERVICES.md](../SERVICES.md) section 1c).

## Asking Codex from a Claude chat

Every Claude chat has a tool that puts a question to Codex (M.ORCH-T5641): `mcp__orchestrator__ask_codex`, input
`{ question }`, on an in-process MCP server named `orchestrator` that `ChatSession` sets as the query's `mcpServers`
(`src/engines/askCodex.ts`). Codex, Antigravity and Kimi chats don't get it. Each call runs `codex exec -s read-only
-c approval_policy=never --skip-git-repo-check --output-last-message <temp file> -` in the chat's folder with the question on stdin,
and the tool's result is the text of that file: Codex's last message, cut at 40,000 characters (`askCodexAnswerChars`). The run is
read-only, so Codex reads and searches the folder but changes nothing; Codex's plugins, its apps and the MCP servers in its
`config.toml` run outside its sandbox, so each is turned off for the run. It has no thread, so it knows only the question; the
tool's description tells Claude to put the context in it.

Three questions run at once over all of ChatHost's chats (`askCodexAtOnce`), and the ones after wait. A question gets 10 minutes
(`askCodexTimeoutMs`) from when it starts; at the timeout, an interrupt of the turn, or the end of the chat's query (closed,
parked, ChatHost stopping), Codex's process tree is ended. A timeout, a non-zero exit (with the end of Codex's stderr, secrets
masked) or an empty answer comes back as the tool's error result.

Codex gets the Vault's `OPENAI_API_KEY` in its environment, from a `chat.launchEnv` for provider `Codex` made for each question; the
key is masked in the answer, and with no key in the Vault Codex uses its own sign-in. The Claude login's credentials are removed
from its environment and `MINDATTIC_CODEX_EXE` names the exe, as for a Codex chat. The tool is marked read-only, and is asked for
like any other: `canUseTool` sends it to the chat's permission prompt, and a chat in bypassPermissions runs it unasked.

## Asking Claude from a Codex chat

The first message of a Codex thread carries a short note after it (`askClaudeNote` in `src/engines/codex.ts`, M.ORCH-T5642):
`orchestrator ask claude "<question>"` puts a question to Claude, headless and in plan mode, in the chat's folder (M.ORCH-T5639).
The thread keeps the note, so later turns and a resumed thread don't repeat it, and the chat shows only what the person typed. A
Codex chat has no Claude login of its own, so the question runs on the signed-in login with the most room. The command needs the
network, which Codex's sandbox can block; the note tells Codex to carry on without an answer then.

## Antigravity and Kimi chats

The Gemini provider (which runs Google Antigravity, `agy`) and Kimi are chats too (M.ORCH-T4887, M.ORCH-T4888), on one engine for
any CLI that speaks the Agent Client Protocol (`src/engines/acp.ts`): one `agy acp` or `kimi acp` process per query, JSON-RPC on
stdio. It sends `initialize`, then `session/load` of the chat's session (its replayed history ignored; ChatHost has it) or
`session/new`, then one `session/prompt` per message, its text and images as prompt blocks. Each `session/update` becomes an SDK
message: text and thoughts streamed as partial messages, a tool call as a tool card (execute as `Bash`, edit as `Edit`, read as
`Read`, search as `Grep`, fetch as `WebFetch`) and its finish as the tool's result, a plan as the todo list. The prompt's
`usage` is the turn's. A `session/request_permission` goes through the chat's own `canUseTool`, so the person allows or denies it
on the page as for Claude; bypassPermissions allows every one. The chat's permission mode picks the agent's like mode where it
has one, its models and slash commands are the session's own, interrupt sends `session/cancel`. `MINDATTIC_AGY_EXE` and
`MINDATTIC_KIMI_EXE` name the exes. Kimi's Vault key is synced into its `config.toml` before its chat opens, as for a terminal.

Checked live on Antigravity 1.5.2: a turn ran `echo hi` through a permission request, streamed its answer and reported its tokens.

New CLI, the dispatcher and `ChatHostDirect` open every provider in `NewCli.ChatProviders` (Claude, Codex, Gemini, Kimi) as a
chat. A CLI always runs on the machine whose UI starts it (owner, 2026-12-12, M.ORCH-T4891): each mesh node running the
Orchestrator bears its own UI's CLIs, so New CLI has no machine pick, `cmd.cli.new` refuses another machine, and a tab dropped on
another machine's login stays where it is (`cmd.tab.move` refuses a peer `toNode`). Another node's chats are still seen here.

## The two-lane bridge

No frontend draws a terminal any more (M.ORCH-T4890). Whatever still runs under CliHost (a shell, M.ORCH-T4889; another
machine's CLI seen here; one opened while ChatHost was down; a Codex, Antigravity or Kimi terminal from before their chat engines) shows
on the renderer's `BridgePage`, which attaches to the session over UiHost's /term as the terminal page did and has two lanes:

- **Out**: the session's output goes to an xterm that is never drawn, so cursor moves and redraws land where the CLI put them,
  and its scrollback and screen show as plain selectable text that follows the end while scrolled there. It takes another
  viewer's size when the host reports one. Only the CLI's content shows (M.ORCH-T4899): a TUI's own input box at the foot of
  its screen and everything under it (hints, status lines) are cut, the box found as the second-last rule or box edge among
  the last 15 lines (`chromeStart`), so a rule in the content above stays. A shell keeps everything, its prompt included.
- **In**: one input line. Enter sends it with a carriage return; with the line empty, the arrows (application cursor mode when
  the CLI asked), Esc, Tab, Shift+Tab, Enter, Backspace, Delete, Home, End and Page Up/Down go to the CLI as bytes
  (`passthroughKey`), so its menus and history answer; Up and Down recall sent lines while the line has text; Ctrl+C with
  nothing selected and the Interrupt button send Ctrl+C. A paste of several lines goes as one paste (`pastePayload`, bracketed
  or confirmed), dropped files type their paths, and the phone layout's touch keys and say row reach it (`registerShownTerminal`).
  A pasted image, or a dropped one with no file behind it, goes to UiHost (`cmd.term.pasteImage`, M.ORCH-T4900), which saves
  it under the temp folder's `MindAttic\Pasted` (png, jpeg, gif or webp, any size; a day's worth kept) and answers its path,
  and the page types that path on the line, which a terminal CLI such as Claude Code reads as an image.

Core's tabs slice gives a shell's tab the provider `Shell` (read once from its pane file, `TabsFeed.ShellProvider`), and its
page leaves out Open as chat, Restart session and the usage strip.

## Elevated chats

An elevated Claude start is a chat too (M.ORCH-T4886): `chat.create` takes `elevated`, kept in `chats.json`, and the chat's
query starts claude.exe through `spawnClaudeCodeProcess` (`src/sessions/Elevated.ts`) instead of the SDK's own spawn. Windows
gives an elevated process's standard streams to no unelevated parent, so ChatHost listens on three named pipes
(`mindattic-chat-elevated-<uuid>-ctl`, `-in` and `-out`, each taking its first connection only) and starts a Windows PowerShell
relay with `Start-Process -Verb RunAs`, its script base64 on the command line. The relay connects back, reads the command, its
pre-quoted arguments, folder and environment from the control pipe, so no credential is ever on a command line, starts claude.exe
elevated, writes each read of `-in` to its stdin and flushes it, and copies its stdout to `-out`. It reports `exit <code>` on the
control pipe, and kills the process tree (`taskkill /T`) on `kill` or when ChatHost goes away. The UAC prompt shows when the
chat's first message starts its query; a declined prompt or no relay within two minutes ends the turn with the reason. Only a
Claude chat runs elevated: `chat.create` refuses `elevated` with another provider.

Checked live: the relay round-tripped two messages, stdin's end and exit code 7, and a kill; and a real Agent SDK query ran a turn
through `ElevatedProcess` (with `-Verb RunAs` taken out, so no prompt showed).

## Life rafts

CLIs run as their own processes so no frontend's threads ever bound them, and headless so the UI shows only their text
(owner, 2026-12-12). If the Orchestrator itself crashes, they surface as life rafts (M.ORCH-T4893): UiHost keeps
`uihost.alive` (its pid, beside `uihost.json`) while it runs and removes it on every clean exit (idle exit, `host.shutdown`, a
redeploy). A marker left naming a process that is no longer a UiHost is a crash, and while it lasts (and no old WPF dashboard is
up) the daemon's fallback viewers (`FallbackViewers`, M.ORCH-T960) open each hosted CLI in its own TermViewer window, until a
UiHost runs again and writes its own pid. A frontend closed on purpose opens none. The watch wakes on a UiHost's exit as it does
on the old dashboard's.

A chat has no console, so it rafts by becoming a hosted CLI first (M.ORCH-T4894, `ChatRafts`): once the crash is counted, each
open Claude chat with a session (not elevated) is closed in ChatHost, or, with ChatHost gone too, marked closed in its
`chats.json`, and its Claude session resumes in a CliHost on the same login and folder, which the same pass gives a window. Once a
UI is back, `CliToChat.KeepAsChats` turns it into a chat again. Codex, Antigravity and Kimi chats stay as they are.

That turn never makes a second chat over one Claude session (M.ORCH-T5151). Before the terminal closes, UiHost reads ChatHost's
open chats afresh (`chat.list`). If an open chat already resumes the same session, it is closed and reopened (`chat.close`,
`chat.reopen`), so its next message resumes the session as the terminal left it, and any other idle twin is closed. A running or
asking twin is never closed: the terminal stays a terminal until it's idle. When the list can't be read nothing is closed or
opened. A twin that won't reopen (its transcript unreadable) stays closed, and only then a new chat opens. The stale chat sweep
(M.ORCH-T5146) and the idle chat close (M.ORCH-T5215) stay as the safety net for a twin made any other way.

A CLI can also be shown by hand (M.ORCH-T4895): the bridge page's **Show CLI** (`cmd.cli.visible`) opens the headless CLI itself
in its own TermViewer window on its session (`FallbackViewers.OpenOwn`, which holds the session's viewer slot), and **Hide CLI**
closes the window it opened; the CLI runs on headless either way. Another machine's CLI has none here (its own UI shows it), and a
chat has no console to show.
