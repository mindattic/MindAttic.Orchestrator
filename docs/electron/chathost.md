# ChatHost: credentials, hooks and billing

`src\MindAttic.Orchestrator.ChatHost` runs each chat as one Claude Agent SDK `query()` (M.ORCH-T3653). A chat's claude.exe
obeys the same rules as a dashboard Claude pane on the same login (story M.ORCH-T3587); this page says how.

## Credentials

ChatHost never works out credentials itself. Before a chat's query starts it calls UiHost's `chat.launchEnv { login, cwd }`
(ChatHost only, protocol.md section 5), which answers what Core's `ClaudeLaunchEnv.For` (M.ORCH-T3652) builds for a WPF pane:

- `CLAUDE_CONFIG_DIR`: the login's folder under `~/.claude-accounts`.
- On a subscription login, the login's long-lived token as `CLAUDE_CODE_OAUTH_TOKEN` when one is kept and opens; every
  variable that outranks a Claude login (`ANTHROPIC_API_KEY`, `ANTHROPIC_AUTH_TOKEN`) removed.
- The Vault's Claude key only when that billing was chosen or the login is the API key's person, never otherwise.
- `MINDATTIC_CLAUDE_BILLING`: `token`, `login` or `api`, what it started on.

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
| New CLI dialog, `cmd.cli.new` with no kind | Core `NewCli.KindOf` (M.ORCH-T4853) | another provider, a raw command line, elevated, no ChatHost link |
| Quick Load | `TermHostOpenClis.ReopenChat`, resuming the saved session (M.ORCH-T4859) | the same |
| Queue Start | `Dispatcher.OpenChat` set by `QueueCommands` (M.ORCH-T4860) | the API key's login, or the chat failing to open |
| Daemon dispatch (orphans, org reach, assigned branches) | `Dispatcher.OpenChat` through `ChatHostDirect` (M.ORCH-T4858) | ChatHost down or refusing |
| `orchestrator start` | `ChatHostDirect` (M.ORCH-T4864) | a start from another mesh machine, elevated, ChatHost down |

`ChatHostDirect` is one local connection to ChatHost from a process with no standing link (the daemon, the CLI): `session.hello`
(with a `capabilities` list, which the kit requires, M.ORCH-T4866), then `chat.create` and `chat.send`.

A dispatched ticket's chat is titled for the ticket and created with the claim's `agentId`, which ChatHost keeps in its index and
sets as `MINDATTIC_AGENT_ID` on the chat's claude.exe (M.ORCH-T4861), so the hooks record its session under the claim. ChatHost
ends a chat's query only on close, a switch to `bypassPermissions`, or Claude Code exiting; a chat restored after a ChatHost restart
has no claude.exe until its next message. The orphan watch therefore counts an open chat in ChatHost's `chats/chats.json` (its
folder, its title naming the ticket) as hosted, never its pid alone.

An open terminal CLI becomes a chat with **Open as chat** on its page (`cmd.cli.toChat`, M.ORCH-T4857) or Dashboard >
**Open every CLI as a chat** (`cmd.cli.allToChat`, M.ORCH-T4865): an idle Claude CLI's TermHost is closed and its Claude session
reopened in ChatHost (`chat.create`'s `resume`, M.ORCH-T4855) on the same login and folder. The chat opens with the session's
earlier turns, read from its Claude JSONL under the login's config folder (the latest 4000 lines, subagent and meta lines left out,
M.ORCH-T4856). Each `turn.start` carries its message's text, so every window shows what was asked.

Attachments: an image goes to Claude as an image block; a file is an `@path` mention, relative inside the chat's folder and
its full path outside it (M.ORCH-T4854). `orchestrator clis send-keys` reaches a chat by its id, its folder or the matched CLI's
folder (M.ORCH-T4863). Quick Save All and the autosave keep open chats as tabs (M.ORCH-T4862).

Checked live on v1453: a chat sent a PNG and a text file from outside its folder answered with the image's colour and the file's
contents, using no tools, and its `turn.start` carried the message's text.
