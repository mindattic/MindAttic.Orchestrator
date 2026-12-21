# CliLite: memory against claude.exe, and API cost per ticket (M.ORCH-T5345)

Status: research, measured 2026-12-16 on the owner PC (host `SNOWCRASH`, 31.8 GB RAM, 24 logical cores, Node 24.14). No real
Anthropic API call was made: the Vault API key is never spent automatically, so the lite engine ran against a local stub of the
Messages streaming API.

CliLite is a ChatHost chat on provider `Lite` (`src/MindAttic.SideBar.ChatHost/src/engines/lite.ts` and `liteTools.ts`,
M.ORCH-T5342 to M.ORCH-T5344): an in-process `@anthropic-ai/sdk` loop with its own Read, Write, Edit, Bash, Glob and Grep, run
only on the API key's launch (`MINDATTIC_CLAUDE_BILLING=api` plus `ANTHROPIC_API_KEY`). A Claude chat or a terminal CLI is one
`claude.exe` each.

## Update 2026-12-20: CliLite on member logins (M.ORCH-T5490, M.ORCH-T5500, M.ORCH-T5503)

Since v329 a `Lite` chat on a Team or Ultra login runs Claude Code itself through the Agent SDK on that login's plan
(`engines/cliLite.ts`): no API key and no API credits, the only way a subscription may be used. It is made lean (no MCP
servers, no SDK plugins; the login's hooks kept). Only the API key's login still runs the in-process Messages loop below.

Measured on SnowCrash against the deployed ChatHost (v336 and later). A real turn ran on the Team login (Jordan) and on the
Ultra login. Each chat was opened with `chat.create` (provider `Lite`), and ChatHost plus its descendants were sampled for
private memory:

| Open CliLite chats | Working at once | ChatHost | `claude.exe` (all) | After the turns |
|---:|---:|---:|---:|---:|
| 10 | 0 | 79 MB | none | |
| 10 | 3 | 81 MB | 632 MB (3) | none, 10 s after |
| 30 | 0 | 84 MB | none | |
| 30 | 5 | 86 MB | 1,459 MB (5) | none, 10 s after |

- **An open CliLite chat costs next to nothing**: no `claude.exe` until its first message, and ChatHost's memory does not grow
  measurably per chat.
- **A working one costs about 210 to 290 MB** (its `claude.exe`). That is Claude Code itself, which a plan login must run.
- **It is freed after the turn.** Before M.ORCH-T5503 a used chat kept its `claude.exe` until it closed (still there after 90 s
  idle), so 50 used chats would have held about 10 GB. Now a CliLite chat parks `MINDATTIC_CLILITE_PARK_SECONDS` (default 10;
  0 turns it off) after its turn ends, and its next message resumes the same session with its context (checked: a word given
  before the park was recalled after it). A chat waiting on a permission or question ask is not parked.
- **So memory scales with chats working, not chats open.** How many may work at once is capped from free RAM by
  `MINDATTIC_CLILITE_RESERVE_MB` and `MINDATTIC_CLILITE_SESSION_MB` (M.ORCH-T5494). The plan's usage cutoffs still apply.

The rest of this page is the 2026-12-16 study of the API-key engine.

## The answer

- **Memory.** One more Lite session costs ChatHost about **4 MB** of private memory with a short history and about **15 MB**
  with a long one; ten sessions cost **40 to 150 MB** on the one ChatHost already running. One `claude.exe` costs **about 119 MB**
  private when idle and **360 to 560 MB** when it has been working for hours, so ten cost **1.2 to 5.5 GB**. CliLite is 25 to 100
  times lighter per session.
- **Cost.** CliLite bills the API key in real money. A typical ticket (the median of 115 real subagent ticket runs) is
  **$0.71 on Sonnet 5.5** and **$1.42 on Opus 5.5**; the middle half runs $0.36 to $1.13 (Sonnet) and $0.73 to $2.27 (Opus). A
  `claude.exe` on a member's subscription login costs nothing extra per ticket until that login reaches its cutoff.
- **Where it is worth it:** many concurrent chats on a node that is short of RAM, and work that has to go on while every
  subscription login is at its cutoff (the API key is then the only capacity, and the owner chooses to spend it). It is not
  worth it for routine ticket work while subscription logins have room: the memory saved (a few hundred MB per CLI on a 32 GB
  machine) does not pay for about a dollar a ticket, and CliLite lacks what long tickets lean on (subagents, MCP servers, hooks,
  skills, web tools, compaction).

## Memory: CliLite sessions in one process

**Method.** `docs/research/clilite/harness.ts` imports the lite engine's `liteQuery` exactly as ChatHost does and opens N
sessions in one Node process, each with `permissionMode: bypassPermissions`, `MINDATTIC_CLAUDE_BILLING=api` and a dummy key.
`ANTHROPIC_BASE_URL` points the SDK at `docs/research/clilite/stub.mjs`, a local HTTP server (its own process, so it is not
counted) that streams Messages API SSE events. Every prompt runs four Messages calls: a `Read` of a 24 KB file, a `Grep`, a
`Bash` (`echo hello`, so the shell is a child process and not counted, as with `claude.exe`), then a 2.3 KB text reply. All N
sessions prompt at once; each round waits for all of them. After the rounds the harness forces a GC and reads its own private
bytes and working set (`Get-Process`), plus `process.memoryUsage()`. "Busy" is the highest RSS sampled every 20 ms during the
rounds. Each count ran in a fresh process.

Bundle and run (from `src/MindAttic.SideBar.ChatHost`):

```
npx esbuild ../../docs/research/clilite/harness.ts --bundle --platform=node --target=node22 --format=esm \
  --outfile=<scratch>/harness.mjs --banner:js="import{createRequire}from'module';const require=createRequire(import.meta.url);"
node docs/research/clilite/stub.mjs 47811            # in another shell
ANTHROPIC_BASE_URL=http://127.0.0.1:47811 node --expose-gc <scratch>/harness.mjs <counts> <prompts> <workdir>
```

**Short history: 3 prompts (12 Messages calls) per session, one fresh process per count.**

| Sessions | Private MB, idle | Working set MB, idle | Peak RSS MB, busy | JS heap MB |
|---:|---:|---:|---:|---:|
| 0 (engine loaded) | 32 | 49 | | 6.5 |
| 1 | 76 | 65 | 68 | 11.0 |
| 5 | 89 | 80 | 80 | 12.3 |
| 10 | 113 | 100 | 104 | 13.3 |

**Long history: 10 prompts (40 calls) per session, 1, 5 then 10 in one process.** Each session's saved history was about
570 KB of JSON (5.7 MB for ten).

| Sessions | Private MB, idle | Working set MB, idle | Peak RSS MB, busy | JS heap MB |
|---:|---:|---:|---:|---:|
| 1 | 86 | 73 | 84 | 12.1 |
| 5 | 143 | 90 | 112 | 13.1 |
| 10 | 217 | 104 | 161 | 17.4 |

The first session costs about 45 MB (the SDK's HTTP stack and V8 growing its heap), each one after it about 4 MB (short) to
15 MB (long); most of the long-run growth is memory V8 keeps reserved rather than live objects (the heap is 17 MB). The real
ChatHost (`MindAttic.Orchestrator.ChatHost`, PID 42832, up 12 hours) held **75 MB private, 14 MB working set** at the time, so
CliLite's sessions are an increment on a process that is running anyway.

## Memory: claude.exe

**Method.** No CLI was started for this: the live `claude.exe` processes under `%USERPROFILE%\.local\bin` (Claude Code CLIs and
their subagent-hosting sessions; the Claude desktop app's `claude.exe` under `WindowsApps` is left out) were read with
`Get-Process` twice, 15 s apart, for private bytes, working set and the CPU used in between.

| PID | Up (h) | Private MB | Working set MB | CPU s in 15 s | State |
|---:|---:|---:|---:|---:|---|
| 7264 | 11.7 | 119 | 14 | 0.00 | idle |
| 9148 | 11.8 | 119 | 16 | 0.00 | idle |
| 29152 | 11.5 | 22 | 13 | 0.00 | idle child of 12064 |
| 12064 | 16.4 | 364 | 233 | 0.11 | working |
| 29844 | 24.0 | 413 | 259 | 0.50 | working |
| 30516 | 24.2 | 503 | 338 | 0.63 | working |
| 59400 | 26.8 | 558 | 214 | 0.38 | working |

An idle CLI keeps about 119 MB private (Windows trims its working set to 13 to 16 MB, so it is paged out rather than freed); one
that has been working for hours holds 360 to 560 MB private and 210 to 340 MB resident. Ten CLIs are about 1.2 GB (idle) to
4 to 5.5 GB (working) of commit charge, against 40 to 150 MB for ten CliLite sessions.

## Cost per typical ticket on the API key

**Token use.** `docs/research/clilite/usage.mjs` read every subagent transcript of the last three days in this repo's Claude Code
project folder whose prompt names a ticket: **115 runs** on `claude-sonnet-5-5` and `claude-opus-5-5`. It sums each run's usage
over its distinct assistant messages.

| Per ticket run | p25 | Median | p75 | Max |
|---|---:|---:|---:|---:|
| Messages calls | 17 | 33 | 47 | 80 |
| Input, uncached | 34 | 68 | 98 | 170 |
| Cache writes | 63k | 92k | 138k | 454k |
| Cache reads | 1.01M | 2.66M | 4.77M | 10.2M |
| Output | 8.2k | 17.8k | 26.0k | 60.8k |
| Uncached total (input + writes + output) | 72k | 110k | 172k | 491k |
| **Cost on Sonnet 5.5** | **$0.36** | **$0.71** | **$1.13** | $2.42 |
| **Cost on Opus 5.5** | **$0.73** | **$1.42** | **$2.27** | $4.83 |

**Prices used** (per million tokens; Anthropic first-party API, from the `claude-api` skill's model table and its
prompt-caching reference, cached 2026-11-03; 5-minute cache writes are 1.25 times input):

| Model | Input | Cache write (5 min) | Cache read | Output |
|---|---:|---:|---:|---:|
| Sonnet 5.5 (`claude-sonnet-5-5`, CliLite's default) | $2.00 | $2.50 | $0.10 | $10.00 |
| Opus 5.5 (`claude-opus-5-5`) | $4.00 | $5.00 | $0.20 | $20.00 |

At the median the bill splits roughly evenly between cache reads, cache writes and output. These runs are Claude Code's, whose
system prompt and tool list are far larger than CliLite's six tools and one-paragraph system prompt, and are read from the cache
on every call; CliLite would spend somewhat less on cache reads for the same work (an estimate, not measured: perhaps 10 to 25%
off the total). CliLite caches the same way Claude Code does (a breakpoint on the system prompt and on the last history block),
so writes and output should be about the same. Its per-prompt caps (`MINDATTIC_LITE_MAX_TURNS` 50, `MINDATTIC_LITE_MAX_TOKENS`
1M uncached) cover every run above except the very longest in calls.

## Where CliLite is worth it

1. **RAM-bound nodes and many open chats.** Ten idle chats as `claude.exe` are about 1.2 GB; as CliLite they are about 40 MB more
   on ChatHost. On a small machine, or with dozens of chats open, this is the difference between fitting and paging.
2. **When the subscriptions are spent.** With every login at its cutoff, CliLite keeps work moving on the API key at about $0.70
   (Sonnet) to $1.40 (Opus) per ticket, if the owner chooses to spend it.
3. **Short chats.** Quick questions and small edits use a fraction of a ticket's tokens, and CliLite opens with no process start.

Not worth it as the default for `/allocate` ticket work: subscription logins do that at no extra cost per ticket, and the
memory saved is small next to the machine's 32 GB. A rule that sends work to CliLite on its own would spend the API key
automatically, which the owner's rule forbids; it stays a chat the person opens.
