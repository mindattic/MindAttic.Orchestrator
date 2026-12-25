---
layer: ops
status: living
ticket: M.ORCH-T5771
---
# Recovery: every CLI back after a crash or reboot

## Run this

1. `orchestrator recover` lists each CLI the crash cut off and whether it runs again.
2. `orchestrator recover --resume` reopens the rest, one after another, each on its own conversation, login and tab.
   It stops starting CLIs when memory or disk is short; run it again later, and it skips the ones already running.
3. A CLI whose conversation isn't known is listed with the likely ones. Name it, then resume again:
   `orchestrator recover --session <host>=<session id> --resume`.
4. Check that each CLI picked its work up. Subagents, background commands and builds from before the crash are gone.
   `orchestrator clis` says where `/allocate` is on; a reopened CLI starts without its `/crossrepo`, so type that again.
   A CLI that had finished its turn waits for a prompt: send it one.
5. `orchestrator recover --sign-off` closes the recovery.

**Sign off only when it is done.** Until then no new recovery is written, so a start that half worked, or a second crash,
can't replace the list being worked from.

## The files

In `%APPDATA%\MindAttic\MindAttic.Orchestrator\session-restore`:

| File | What it is |
|---|---|
| `session.json` | The open tabs now, rewritten at every change |
| `session.1.json` to `session.5.json` | The last five runs' tabs. The numbers shift at every start and the sixth is deleted |
| `recovery.N.json` | What crash N cut off. The number never changes and the file is never deleted |

## Before resuming, check

- **Git:** look for an unfinished merge, rebase or cherry-pick in each repo. Report one, never undo it. A zero-byte
  `index.lock` older than the crash isn't the crash's.
- **Detached scripts:** a script a CLI left running (a rename, a deploy) died too, and no CLI will say so. Look in
  `D:\Projects\MindAttic.worktrees\.scratch`. A folder rename has to finish before a CLI is opened in that folder.
- **Memory:** builds the reopened CLIs start take far more than the CLIs. Watch free RAM between starts.

## What went wrong on 2026-12-25, and what fixed it

The machine stopped at about 2:21 PM with ten CLIs and one chat open. The save held every tab, but none came back alone.

| Problem | Workaround that day | Fix |
|---|---|---|
| No saved tab had its session id. It is read from `term-activity.json`, which counts as empty at 90 seconds old, so a stalled writer made the next autosave forget every id | Each CLI matched to its transcript by folder, login (the `[Billing]` line), title and last write time | The autosave keeps the last id it knew, and a reopened CLI has its id before its first turn (M.ORCH-T5768) |
| The saved list moved from `session.1.json` to `session.2.json` during the recovery | Copied aside by hand | `recovery.N.json`, held until sign-off (M.ORCH-T5769) |
| `orchestrator start` has no repo name for the workspace root | The saved tab sent to `engine.cli.start` with `--resume` added | `orchestrator recover --resume` reopens any saved tab (M.ORCH-T5770) |
| `clis` and `clis send-keys` didn't know the reopened CLIs for several minutes | `orchestrator term list` and `term screen <id>`, which ask each CliHost itself | `clis send-keys` takes a CliHost id from `orchestrator term list` too (M.ORCH-T5768) |
| `tickets repos rename` was refused: a mesh node's login may not change the schema | None | Not a bug. The database owner has to run it |

Not established: why the first start after the reboot reopened none of the ten. UiHost started about a minute before the
daemon, which starts every CLI, so its attempts may have had nobody to answer them. The recovery file covers that case,
because it is written before anything is reopened.
