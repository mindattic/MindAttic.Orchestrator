# CliLite

CliLite is a Claude Code session you can open by the dozen. Each one costs almost no memory until it is working, and it runs
on a member's Team or Ultra plan with no API key and no API credits.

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

Every login on this machine has **Open CliLite** (the plain CLI is **Open Claude**). It opens the repo picker: tick one or more
repos, or type a folder path, and one CliLite opens per repo on that login. A repo has to be on the roster or given as a full
folder path.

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

`clilite --verify` proves this with real turns (M.ORCH-T5505). It opens one CliLite in a scratch fixture repo and runs nine
checks:

| Check | What it proves |
|---|---|
| tools | the session carries Claude Code's coding tools (read, write, edit, shell, search, subagents, skills, plan mode) |
| commands | the 24 most used slash commands are offered (allocate, pacing, goal, commit, compact, clear, context, model, do, quicksave, quickload, crossrepo, switch, pull, test, release, publish, bughunt, code-review, simplify, loop, listen, qq, init) |
| pacing | /pacing runs, and the Orchestrator's prompt hooks answer it |
| goal | /goal sets a goal the session works to and meets: it must state the sum of two random numbers |
| allocate | /allocate's skill loads and runs (turned off, so no work is dispatched) |
| plan-mode | plan mode plans without changing files (the harness turns the plan down) |
| subagent | the session starts a subagent that reads a file and uses its report |
| read-code | the session examines code and answers correctly which file, function and percentage apply a discount, changing nothing |
| fix-code | the session runs a failing test, finds the off-by-one in the source (not the test), fixes it, and the test then passes |

Results on 2026-12-20, deployed build:

| Login | Result |
|---|---|
| Ultra (`ryandebraal@gmail.com`) | 9 of 9 passed |
| Team, Jordan (`pdftransferjr@mindattic.com`) | 9 of 9 passed (the stronger /goal check) |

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
| `MINDATTIC_LITE_MAX_TURNS`, `MINDATTIC_LITE_MAX_TOKENS`, `MINDATTIC_LITE_MAX_REPLY_TOKENS` | | caps for the API key's Messages engine only |

The client reads `CLILITE_PASTE_MS` (default 30): lines that arrive this close together are sent as one pasted message.

## Billing

A CliLite on a member login uses that login's plan exactly as a CLI does, and counts against its 5-hour and weekly limits.
The `costUsd` on each turn is the SDK's API-price estimate; nothing is billed per token. Only a CliLite on
`api-key@mindattic.vault` bills per token, and it bills the Vault key.

## Limits

- **No MCP servers.** Tools that come from an MCP server (for example the artifacts server) aren't available in a CliLite.
  Each server is a process per session, which is the memory CliLite exists to save.
- **Per-process state resets on a park.** Anything a hook or skill keeps for "this CLI process", such as `/pacing off` or
  `/allocate` being on, belongs to the claude.exe. After a park the next turn runs a fresh one, so that state starts over.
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
| SideBar's Open CliLite | `src/MindAttic.SideBar.Electron/src/renderer/dialogs/NewCliDialog.tsx`, `sidebar/rows/LeafRow.tsx`; start checks in `src/MindAttic.SideBar.Core/Ui/Dashboard/NewCli.cs` |
| Terminal client and `--verify` | `src/MindAttic.CliLite/src/main.ts`, `parity.ts` |
| Unit tests | `src/MindAttic.SideBar.ChatHost/test/CliLite.test.ts`, `LitePark.test.ts`; `src/MindAttic.CliLite/test/parity.test.ts`, `logins.test.ts` |

Tickets: M.ORCH-T5474 (the feature), M.ORCH-T5490, M.ORCH-T5493, M.ORCH-T5494, M.ORCH-T5497, M.ORCH-T5498, M.ORCH-T5500,
M.ORCH-T5503 and M.ORCH-T5505.
