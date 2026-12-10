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
