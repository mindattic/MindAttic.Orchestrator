# CliLite

CliLite is a Claude Code session you can open by the dozen. Each one costs almost no memory until it is working, and it runs
on a member's Team or Ultra plan with no API key and no API credits.


> **Moved (2026-12-21, M.ORCH-T5529):** CliLite is now its own program, **ClaudeCliLite** (repo `ClaudeCliLite`, installed at
> `R:\Apps\ClaudeCliLite\ClaudeCliLite.exe`). SideBar's Open CliLite starts it with `--repo`, `--login`, `--model` and `--prompt`
> when it is installed; UiHost follows its engine through `%LOCALAPPDATA%\MindAttic\ClaudeCliLite\claudeclilite.json`, so its
> sessions are listed under their login and repo (provider `ClaudeCliLite`), and focus and Arrange find each window by the
> `[chat:<id>]` marker in its title. The API key's CliLite still runs in ChatHost. Its pacing, kickstart and memory work go on in
> that repo (its docs/SPEC.md and docs/ARCHITECTURE.md).

## What it is

A CliLite is a ChatHost chat on provider `Lite`. There is no terminal or CliHost per session. It runs one of two engines,
picked by the login (`src/MindAttic.SideBar.ChatHost/src/engines/cliLite.ts`):

| Login | Engine | Billed to |
|---|---|---|
| A member's Team or Ultra login (everyone but the API key) | Claude Code itself, through the Claude Agent SDK, made lean: no MCP servers, no SDK plugins; the login's hooks, skills and settings kept | that login's plan, under its usual 5-hour and weekly limits |
| `api-key@mindattic.vault` | the in-process Messages API loop (`engines/lite.ts`, `liteTools.ts`) | the Vault's Claude API key, per token |

A plan may only be used through Claude Code itself, so on a member login CliLite is Claude Code with every coding feature.
What CliLite changes is when it runs: Claude Code starts when a message arrives and ends 10 seconds after the answer.

## Opening one

### From SideBar

Every login on this machine has **Open CliLite** (the plain CLI is **Open Claude**). It opens Open Claude's own picker, the
project tree with its filter box (M.ORCH-T5509): tick one or more repos and Add, and one CliLite opens per repo on that login,
each in its own window. General Prompt and New Repo aren't offered, since a CliLite opens in a repo.

As it opens, ChatHost runs the repo's own project SessionStart hooks (`.claude/settings.json` and `settings.local.json`), as
Claude Code runs them when it starts (M.ORCH-T5513). That is what starts Prose's Hub (port 5900) and IdiotProof's Hub (5910)
with the chat, not at its first message. The hooks run again whenever the chat's claude.exe starts (its first message, and the
first after each park).

ChatHost lists its open chats in `%LOCALAPPDATA%\MindAttic\Orchestrator\open-chats.json` (`{ pid, at, chats: [{ chatId, cwd,
provider, login }] }`), rewritten on every open and close. A repo's service reads it to see a CliLite still uses the repo while
its claude.exe is parked: Prose's Hub stays up while a CliLite is open on Prose (PRS-T1714). A file whose `pid` isn't running
any more is left over from a ChatHost that died and counts for nothing.

### The window

A CliLite's window is drawn as Claude Code in Windows Terminal (M.ORCH-T5510). Every look value is a `--orch-cli-*` custom
property in `chat.css`.

- **Title bar.** Draggable (double-click maximises), titled with the repo's folder name, with the window's own buttons. Its
  icon is the chat's state, not a Claude symbol (M.ORCH-T5516). It is the same badge, from the same status, as the chat's
  row in SideBar: a spinner while it works, `?` while it waits on you, zzz when idle.
- **Window title.** The taskbar and Alt+Tab title carries the state too, as a Claude CLI's terminal title does: `◑ Prose`
  working, `? Prose` waiting on you, `○ Prose` idle. Main keeps the `[chat:<id>]` marker after it, which is how SideBar and
  UiHost find the window.
- **Transcript.** Cascadia Mono 14 px on `#0c0c0c`. Your messages are `>` lines on a grey band. Each answer starts with `●`.
  A tool is `● Bash(git status)` with its result's first three lines under `⎿` and `… +N lines (click to expand)`. Edit reads
  as Update and Grep/Glob as Search. A permission ask is a rounded box with `1. Yes`, `2. Yes, and don't ask again`,
  `3. No, and tell Claude what to do differently`, answered with 1, 2, 3.
- **Input.** A `>` prompt between two rules, with no buttons. While a turn runs, `✻ Working… (12s · esc to interrupt)` sits
  over it in Claude's orange.
- **Highlighting.** Answers follow Claude Code's rules (M.ORCH-T5524): inline code lavender, `#` headings bold italic
  underlined and the rest bold, quotes dim italic behind `▎`, links underlined, and fenced code coloured by cli-highlight's
  default theme (keywords blue, strings red, numbers and comments green, functions yellow) in Windows Terminal's colours.
- **The box.** The `>` and the text share one line box, centred exactly between the two rules (M.ORCH-T5522).
- **One footer line** (M.ORCH-T5523): MODEL | MODE | REPO | CONTEXT [User]. The mode (default, plan, accept edits, bypass,
  auto) is put in after the model's segment of the login's own line; nothing is shown under it.
- **Status line.** Under the box, the login's own `statusLine` command's output with its colours, as Claude Code prints it
  (M.ORCH-T5514). ChatHost runs the command picked as Claude Code picks it (the project's `settings.local.json`, then its
  `settings.json`, then the login's `settings.json`), with Claude Code's status JSON on stdin (`session_id`,
  `transcript_path`, `cwd`, `model`, `workspace`, `cost`, and `context_window` (M.ORCH-T5517: the tokens of the last
  reply over the model's window, so a `ctx %` segment shows)…), at its `refreshInterval` (never under 5 s) and after each turn.
  A hidden or minimised window runs nothing until it is shown again. Without a command it shows the model and the repo.
  Under that, the mode as Claude Code words it (`⏸ plan mode on (shift+tab to cycle)`). There are no pickers and no usage
  chart; the sidebar shows usage.
- **Welcome.** An empty CliLite opens with a box naming CliLite and its folder, as Claude Code opens with its own.
- **Todos and thinking.** TodoWrite's list reads `☐`/`☒`, the item in progress bold; thinking is dim italic.
- **Bash mode.** A line starting with `!` runs as a shell command in the chat's folder, on its login's env, through Git
  Bash as Claude Code's Bash does (`chat.shell`, M.ORCH-T5515). No model turn runs. The window shows it under a pink `!`
  prompt, and the next message carries it to Claude as `<bash-input>`/`<bash-stdout>`/`<bash-stderr>`, as Claude Code
  records bash mode.
- **Its own window, always.** Every CliLite gets its window as it starts, whoever started it: Open CliLite,
  `orchestrator org start`, `/research` or any other `cmd.cli.new`. That matches every Claude CLI getting its terminal
  window. Chats already open when SideBar starts, or brought back by a ChatHost restart, don't pop up.

| Key or command | What it does |
|---|---|
| Enter / Shift+Enter | send / new line (a message sent while a turn runs is queued) |
| Esc | interrupt the running turn |
| Esc Esc (empty box) | rewind: pick an earlier message (↑↓, Enter); the conversation goes back to just before it and its text returns to the box. The next message resumes the session up to there as a fork (Claude Code's `resumeSessionAt` + `forkSession`); the old session stays on disk (M.ORCH-T5519) |
| Ctrl+O | detailed transcript: every tool's whole output, unfolded; Ctrl+O again folds them (M.ORCH-T5521) |
| Ctrl+R | search earlier prompts: the newest containing the box's text; Ctrl+R again for older; Esc puts the text back (M.ORCH-T5518) |
| Ctrl+C | clear a non-empty box (with text selected, copy) |
| Up (empty box) | bring back the last message |
| Shift+Tab | step the permission mode |
| Alt+V (or Ctrl+V) | paste the clipboard's image; it goes with the next message (M.ORCH-T5511) |
| `@` / `/` at the start | file search / the session's commands |
| `/model` | print the model in use and the ones offered; `/model <id>` switches |
| `/plan`, `/plan off` | plan mode on / back to the default mode |
| `/exit`, `/quit` | end the chat and close its window |
| `!command` | bash mode: run it in the repo, no model turn; it goes with the next message |
| `/goal …` and every other command | sent to Claude Code, which runs it. `/compact` and `/context` were checked live; a local command's output (`/context`'s table) shows as the answer, not as an error |

SideBar's **Arrange** lays CliLite windows out with the CLI windows: it opens each chat's window first, then tiles them all
in the grid beside the sidebar (`CliWindows.Tile`, which finds a chat's window by its marker).

### From a terminal

```
src\MindAttic.CliLite\clilite.cmd <repo-or-folder> [--login <email|name>] [--model <id>]
clilite --attach <chatId>     attach to an open CliLite (SideBar's or another terminal's)
clilite --list                list the open chats
clilite --verify [--login <email|name>] [--only a,b] [--keep]
```

`clilite` is a thin client of about 30 MB. The session lives in ChatHost, so detaching leaves it running, and SideBar and any
number of terminals can watch it. See [src/MindAttic.CliLite/README.md](../src/MindAttic.CliLite/README.md) for the keys.

## The parity goal

**CliLite is how the last six months of development keep going unchanged, on fewer resources.** A CliLite on a Claude Team or
Ultra member login does everything a Claude Code CLI in Windows Terminal does in this workspace, in the same way, so the owner
can move all day-to-day work onto CliLites without changing a single habit:

1. **Same work.** It picks up a ticket, plans it (plan mode, planner agents, the Nested Hierarchy Abstraction ticket tree),
   writes and fixes code, runs subagents and Workflows, commits with the ticket ID, lands on main and closes the ticket.
   `/allocate`, `/goal`, `/pacing`, `/crossrepo`, `/do`, `/commit`, `/release`, `/test` and every other workspace command work
   as they do in Claude Code, because they *are* Claude Code's: the same skills, hooks, MCP servers and settings load.
2. **Same rules.** The Orchestrator's pace gate, context gate, memory guard, per-CLI marks and AllocateWaker treat a CliLite
   exactly as a CLI, across parks (the marks carry to the next claude.exe).
3. **Same look and keys.** The window is indistinguishable from Claude Code in Windows Terminal except for the icon in its
   title bar: Cascadia Mono on black, `>` prompts, `●` and `⎿` lines, the box between two rules, the working line, the status
   line; Enter, Shift+Enter, Esc, Up, Shift+Tab, Alt+V (images), `@` files and `/` commands. The model changes with `/model`,
   the mode with `/plan` (or Shift+Tab); there are no pickers and no chart (usage is on the sidebar).
4. **Same place.** Opened from SideBar (Open CliLite, the same project picker as Open Claude), titled with its repo, laid out
   by SideBar's Arrange like any CLI, its repo's services (Prose Hub, IdiotProof Hub) started as it opens and kept up while it
   is open.
5. **Fewer resources.** Idle costs nothing: a chat's claude.exe is ended 10 s after each answer and resumed by the next
   message, with no terminal, conpty or shell process per chat. Memory is spent only while a turn runs, and the RAM gate caps
   how many run at once. So hundreds of CliLites can be *open* on one desktop; how many *work at the same time* is set by free
   RAM (about 250-450 MB each while working).

**Done means:** `clilite --verify` passes every check on a Team and an Ultra login; every item above has a unit test or a
recorded live check; this document says how each works.

## What it can do (parity with Claude Code)

On a member login a CliLite reports the same 33 tools and the same slash commands as a Claude Code CLI on this machine. That
covers Read, Write, Edit, Bash and PowerShell, Glob and Grep, Task (subagents), Skill, plan mode, AskUserQuestion, WebSearch,
Workflow, Monitor, worktrees and scheduling, plus every user skill: /allocate, /pacing, /goal, /commit, /quicksave,
/crossrepo, /bughunt, /release and the rest. Hooks run as well: the Orchestrator's prompt hooks answer /pacing.

`clilite --verify` proves this with real turns (M.ORCH-T5505). It opens one CliLite in a scratch fixture repo and runs eleven
checks:

| Check | What it proves |
|---|---|
| tools | the session carries Claude Code's coding tools (read, write, edit, shell, search, subagents, skills, plan mode) |
| commands | the 24 most used slash commands are offered (allocate, pacing, goal, commit, compact, clear, context, model, do, quicksave, quickload, crossrepo, switch, pull, test, release, publish, bughunt, code-review, simplify, loop, listen, qq, init) |
| mcp | MCP servers' tools load (the session keeps them, M.ORCH-T5507) |
| pacing | /pacing runs, and the Orchestrator's prompt hooks answer it |
| goal | /goal sets a goal the session works to and meets: it must state the sum of two random numbers |
| allocate | /allocate's skill loads and runs (turned off, so no work is dispatched) |
| carry | `/pacing off` survives a park: after the claude.exe is ended, the next one has the mark too (M.ORCH-T5506) |
| plan-mode | plan mode plans without changing files (the harness turns the plan down) |
| subagent | the session starts a subagent that reads a file and uses its report |
| read-code | the session examines code and answers correctly which file, function and percentage apply a discount, changing nothing |
| fix-code | the session runs a failing test, finds the off-by-one in the source (not the test), fixes it, and the test then passes |

Results on 2026-12-20, deployed build:

| Login | Result |
|---|---|
| Ultra (`ryandebraal@gmail.com`) | 9 of 9 passed (before mcp and carry were added) |
| Team, Jordan (`pdftransferjr@mindattic.com`) | 11 of 11 passed: 58 tools, 133 commands, 25 MCP tools; `/pacing off` carried from pid 23816 to 17392 |

Image input, checked live on the Team login: a CliLite sent a red PNG as an attachment answered "Red".

**Subagents need no extra CliLites.** Task (subagents) and Workflow run inside the chat's own claude.exe, as in Claude Code;
the subagent check above proves it. `/allocate`'s subagents work the same way.

The run allows permission asks and takes the first option of any question, as a person saying yes would. Plan mode's
ExitPlanMode is always turned down. The fixture is left in the temp folder, named in the run's first line.

## Memory

Measured on SnowCrash, 2026-12-20 ([research/clilite.md](research/clilite.md)):

- An open CliLite that isn't working costs no claude.exe. ChatHost held 80 to 87 MB in all for 10 or 30 open chats.
- A working one runs one claude.exe of about 210 to 290 MB.
- That claude.exe ends `MINDATTIC_CLILITE_PARK_SECONDS` after the turn (default 10). The next message resumes the same session,
  with its context.
- How many may work at once is capped from free RAM, so a burst of prompts waits (the chat shows `memory.waiting`) instead
  of running the PC out of memory.

## Settings

Environment settings read by ChatHost:

| Setting | Default | What it does |
|---|---|---|
| `MINDATTIC_CLILITE_PARK_SECONDS` | 10 | idle seconds after a turn before the session's claude.exe ends; 0 leaves it to UiHost's idle-park minutes |
| `MINDATTIC_CLILITE_RESERVE_MB` | 2048 | free RAM kept back when deciding how many CliLite turns may run |
| `MINDATTIC_CLILITE_SESSION_MB` | 450 | RAM one working session is counted as |
| `MINDATTIC_CLILITE_RECHECK_MS` | 2000 | how often waiting turns recheck free RAM |
| `MINDATTIC_CLILITE_MCP` | on | `0`, `off`, `false` or `no` drops MCP servers from CliLite sessions |
| `MINDATTIC_CLILITE_SHELL_TIMEOUT_SECONDS` | 120 | how long a `!` command may run before it is stopped |
| `MINDATTIC_CLILITE_HOOK_TIMEOUT_SECONDS` | 120 | how long ChatHost waits for each repo SessionStart hook as a CliLite opens (a hook still running is left to finish) |
| `MINDATTIC_LITE_MAX_TURNS`, `MINDATTIC_LITE_MAX_TOKENS`, `MINDATTIC_LITE_MAX_REPLY_TOKENS` | | caps for the API key's Messages engine only |

The client reads `CLILITE_PASTE_MS` (default 30): lines that arrive this close together are sent as one pasted message.

## Billing

A CliLite on a member login uses that login's plan exactly as a CLI does, and counts against its 5-hour and weekly limits.
The `costUsd` on each turn is the SDK's API-price estimate; nothing is billed per token. Only a CliLite on
`api-key@mindattic.vault` bills per token, and it bills the Vault key.

## Limits

- **MCP servers start with each claude.exe.** A CliLite keeps the user's MCP servers (M.ORCH-T5507), so each working
  session also runs them; set `MINDATTIC_CLILITE_MCP=0` to drop them and save that memory.
- **Per-process marks are carried across a park.** `/pacing off`, `/allocate`, `/noallocate` and `/crossrepo` belong to a
  claude.exe. The Orchestrator's gate saves them per chat (`~/.claude/session-context/chat-carry-<chatId>.json`) and gives
  them to the chat's next claude.exe (M.ORCH-T5506). State a skill keeps by any other means still starts over.
- **A working session is still Claude Code.** Under plan billing, 210 to 290 MB while working is the floor. An open CliLite is
  cheap; a working one is not.
- **A turn waiting on a question or permission ask isn't parked.** It keeps its claude.exe until the ask is answered.

## Where the code is

| Part | Path |
|---|---|
| Engine choice, lean options | `src/MindAttic.SideBar.ChatHost/src/engines/cliLite.ts` |
| API key's Messages engine | `src/MindAttic.SideBar.ChatHost/src/engines/lite.ts`, `liteTools.ts` |
| After-turn parking | `src/MindAttic.SideBar.ChatHost/src/sessions/ChatSession.ts` (`parkAfterTurnMs`), `LiteGate.ts` (`cliLiteParkMs`) |
| RAM cap | `src/MindAttic.SideBar.ChatHost/src/sessions/LiteGate.ts` |
| SideBar's Open CliLite | `src/MindAttic.SideBar.Electron/src/renderer/dialogs/OpenProjectDialog.tsx` (`openCliLiteProjectDialog`), `openProject.ts` (`cliLiteCalls`), `sidebar/SidebarTree.tsx`; start checks in `src/MindAttic.SideBar.Core/Ui/Dashboard/NewCli.cs` |
| The window's Claude Code look | `src/MindAttic.SideBar.Electron/src/renderer/chat/SoloChat.tsx`, `CliChrome.tsx`, `cliMode.ts`, `cliContext.ts`, `chat.css` (`.orch-cli`, `.orch-chat--cli`); tools in `tools/ToolCard.tsx`, asks in `asks/PermissionCard.tsx` |
| Alt+V, Ctrl+C | `src/MindAttic.SideBar.Electron/src/renderer/chat/composer/keys.ts` (`pasteImage`, `clearDraft`), `attachments.ts` (`clipboardImageFiles`) |
| Status line | `src/MindAttic.SideBar.ChatHost/src/sessions/StatusLine.ts` (`chat.statusLine`, `contextTokensOf`, `contextWindowOf`); `CliChrome.tsx` (`useStatusLine`, `CliStatusLine`) |
| Ctrl+R, rewind | `cliMode.ts` (`historyMatch`); `composer/keys.ts` (`searchHistory`, `rewind`); `ChatHost/src/sessions/Rewind.ts` (`rewindPoint`), `ChatSession.rewound`, `chat.rewind`; `model/transcript.ts` (`transcript.rewound`) |
| Bash mode | `src/MindAttic.SideBar.ChatHost/src/sessions/ShellMode.ts` (`chat.shell`); `cliMode.ts` (`withBashContext`), `composer/Composer.tsx` |
| A window per CliLite | `src/MindAttic.SideBar.Electron/src/renderer/sidebar/liteWindows.ts`, watched in `dialogs/OpenProjectDialog.tsx` |
| Repo hooks and open chats | `src/MindAttic.SideBar.ChatHost/src/sessions/RepoHooks.ts`, wired in `SessionManager.ts`; Prose's reader in Prose `src/Prose.Hub/HubIdleShutdown.cs` |
| Marks across a park | `src/MindAttic.SideBar.Core/Setup/AgentGate.cs` (`chat_carry_*`) |
| Arrange | `src/MindAttic.SideBar.Core/Ui/Dashboard/CliWindows.cs` (`Tile`), `CliWindows.Chats.cs` (`ChatWindow`) |
| Terminal client and `--verify` | `src/MindAttic.CliLite/src/main.ts`, `parity.ts` |
| Unit tests | `src/MindAttic.SideBar.ChatHost/test/CliLite.test.ts`, `LitePark.test.ts`, `RepoHooks.test.ts`, `StatusLine.test.ts`, `ShellMode.test.ts`; `src/MindAttic.SideBar.Electron/test/chatCliMode.test.ts`,
`chatComposerKeys.test.ts` (Alt+V, Ctrl+C), `liteWindows.test.ts`; `src/MindAttic.CliLite/test/parity.test.ts`, `logins.test.ts`; Prose `src/Prose.UnitTests/HubIdleShutdownTests.cs` |

Tickets: M.ORCH-T5474 (the feature), M.ORCH-T5490, M.ORCH-T5493, M.ORCH-T5494, M.ORCH-T5497, M.ORCH-T5498, M.ORCH-T5500,
M.ORCH-T5503, M.ORCH-T5505, M.ORCH-T5506, M.ORCH-T5507, M.ORCH-T5508, M.ORCH-T5509, M.ORCH-T5510, M.ORCH-T5511,
M.ORCH-T5512, M.ORCH-T5513, M.ORCH-T5514 and M.ORCH-T5515; Prose PRS-T1714; IdiotProof IP-T805.
