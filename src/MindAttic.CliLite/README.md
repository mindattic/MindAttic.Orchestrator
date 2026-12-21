# clilite

A terminal client for CliLite (M.ORCH-T5498): work a ChatHost chat on provider `Lite` in Windows Terminal instead of
SideBar's chat page. It is a thin client: the session lives in ChatHost, so detaching leaves it running, and any number
of clilite windows and SideBar pages can watch the same chat.

## Build

```
npm install
npm run build
```

This writes one file, `dist/clilite.cjs` (Node 22.5 or later; no runtime dependencies). `clilite.cmd` runs it.

## Use

```
clilite <repo-or-folder> [--login <email|name>] [--model <id>]   open a new CliLite chat and attach
clilite --attach <chatId>                                       attach to an open chat (shows its recent transcript)
clilite --list                                                  list the open chats: id, login, provider, state, title
clilite --verify [--login <email|name>] [--only <a,b>] [--keep]  prove a CliLite does what Claude Code does
```

- The folder is a path, or a repo's name found beside the current folder (or a folder above it).
- `--login` takes an email or the part before its @. Without it the chat runs on the login this terminal's Claude uses
  (`CLAUDE_CONFIG_DIR` in `~\.claude-accounts`), else the first signed-in member login. On a Team or Ultra login CliLite
  runs Claude Code on that login's plan; on `api-key@mindattic.vault` it bills the API key.
- Attached: assistant text streams in, tool calls show as `● Tool(arg)` and their results as `⎿ …`. Lines that arrive
  within 30 ms of each other (a paste) are sent as one message (`CLILITE_PASTE_MS` changes it).
- Permission asks take `y`, `n` or `a` (always); questions take an option's number (several, comma-separated, for a
  multi-select one) or typed text.
- Esc or Ctrl+C interrupts a running turn. Ctrl+C twice when idle, Ctrl+D or `/exit` detaches; `/close` closes the chat.

It connects to ChatHost's socket as a local caller with the per-launch token from `chathost.token`, found beside
`chathost.json` in `%LOCALAPPDATA%\MindAttic\Orchestrator`. When ChatHost is not running it says so and exits; it never
starts one.

## Verify

`clilite --verify` opens one CliLite in a scratch fixture repo and runs nine checks with real turns: its tools, its slash
commands, /pacing (hooks), /goal, /allocate, plan mode, a subagent, reading code and fixing a failing test. It prints PASS or
FAIL per check and exits 1 when any fails. `--only plan-mode,fix-code` runs only those checks, and `--keep` leaves the chat
open to attach to. What each check proves, and the latest results, are in [docs/CLILITE.md](../../docs/CLILITE.md).

## Tests

`npm test` runs the unit tests (`test/`): the fixture, the checks' judges, the report, and login picking. The owner runs
suites with /test.
