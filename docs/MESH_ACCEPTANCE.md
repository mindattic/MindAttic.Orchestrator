# Mesh acceptance: the two-machine check

The owner runs this on two PCs (here the rig and a laptop) after a mesh release, and fills in the results table at the
end. It is the owner-run half of `MESH_ARCHITECTURE.md` section h; the NUnit suites (`/test`) cover the rest. Agents
never run it: several steps need a person at each machine.

## Before you start

- Both PCs are on the same tailnet, signed in to Tailscale with the same account.
- The rig is already a mesh node (`Setup-Node.cmd` or the installer ran there, `orchestrator mesh join` says "Nothing to
  pair" or names its peers).
- Pick one repo with several small open tickets for steps 3 and 5, and one Claude login signed in on both PCs for step 4.

## Steps

1. **Join.** Put the laptop in the mesh, either way:
   - **Installer:** run `MindAttic-Orchestrator-Setup-<version>.exe` on the laptop and answer the wizard (folders,
     GitHub, Claude logins, Tailscale), or
   - **From the rig:** on the laptop install Tailscale and run `enable-mesh-install.cmd -FromNode <rig's tailnet name>`
     (one UAC prompt); on the rig run `orchestrator node install <laptop> --check`, then
     `orchestrator node install <laptop> --workspace <folder> --temp <folder> --logins <emails>`; sign the Claude logins
     in on the laptop.

   *Pass:* both dashboards show both machines: one pane named "<Rig>" and one named "<Laptop>", each with a Users and a
   Resources heading.
2. **Control the other machine.** From the rig's sidebar, under the "<Laptop>" pane's Users: **+ Add** a CLI in a repo, open it
   with **Open as a tab here**, type into it, then **Stop** it. Do the same from the laptop to the rig. Type into one CLI
   from both machines at once.
   *Pass:* each start, tab and stop works both ways; only one machine holds the keyboard at a time, and "Take keyboard"
   moves it. Each start and stop shows on the other dashboard within a few seconds (the peer's poke), not after the
   30-second timed read. With "Mirror peers' CLIs as tabs" on, the started CLI also opens as a tab on the other
   dashboard by itself and closes when it is stopped; a mirrored tab you close stays closed until that CLI restarts.
3. **One queue.** Start /allocate on both machines in the same repo.
   *Pass:* every ticket is claimed once (no ticket worked on both), and both machines land commits on main.
4. **Pins.** `orchestrator pin <repo or ticket> --machine <Laptop>` (optionally `--login <email>`), then let /allocate run
   on both.
   *Pass:* the pinned work runs only on the laptop (and only on that login); with the laptop off, `orchestrator pins`
   shows it "blocked" and the rig never takes it. `orchestrator pin --soft` only prefers the laptop.
5. **Pacing.** Run one login on both machines near its 5-hour cutoff.
   *Pass:* the combined spend stops at the cutoff (98% by default; Ultra: the weekly line), not each machine's own.
6. **Lost machine.** Close the laptop lid mid-ticket.
   *Pass:* the rig greys the laptop ("lost", or "cut off" if only its database route is gone), and the ticket is not
   handed out again before `ClaimOrphanGraceMinutes`. Reopen the lid: the laptop renews and finishes it.
7. **Rig down.** Stop the rig's Orchestrator.
   *Pass:* the laptop keeps claiming and working. Restart the rig: it rejoins on its own.
8. **Server route cut.** Take the laptop's route to the shared server away (`tailscale down`).
   *Pass:* the laptop keeps its CLIs, refuses new claims, reads tickets from its local copy, and shows "shared database
   unreachable". `tailscale up`: it renews its claims and resumes; nothing was requeued meanwhile.
9. **Rig alone, and restore.** With the laptop off, the rig works as before, reading and writing tickets on the shared
   server. Then check last night's restore test: `<Temp folder>\Backup\MindAttic\mesh\mesh-backup.log` (on the rig `R:\Backup\...`) has a `RESTORE OK` line for
   both databases (the Scheduler job `Orchestrator.Mesh.RestoreTest`, 04:00), or run `tools\mesh-restore-test.ps1` now.
   *Pass:* both databases restore and their row counts match the live server.
10. **Open a missing repo on the other machine.** On the laptop (say Omni), pick a wip repo whose folder is not in its
    workspace (`orchestrator`'s Open Project shows it as "<repo> (not on this machine yet)"), and one whose checkout is
    behind origin (push a commit to it from the rig first). No CLI of yours should be running in either repo.
   - Dashboard > Open Project: *Pass:* it lists every GitHub repo tagged `wip` (the same list as
     `gh repo list <owner> --topic wip --no-archived`), the missing one marked "not on this machine yet".
   - Open the missing repo: *Pass:* the pane's state line shows "cloning ... into <Workspace>\<repo>", then the repo's CLI
     starts in that new folder beside the others (a failed clone ends the pane with "couldn't clone <repo>: <reason>"
     and starts no CLI).
   - Open the behind repo: *Pass:* the state line shows "fetching origin...", then "pulled the latest" before its CLI
     starts; a dirty or diverged checkout says "left alone (<reason>)" and is not touched.
   - From the rig: `orchestrator mesh start <Laptop> <missing repo>` *Pass:* the same clone happens on the laptop.
   Stop the CLIs you started.
11. **CLIs in their own windows, at scale (M.ORCH-T3410).** Both machines on the same vN (`orchestrator mesh handshake
    <node> --app MindAttic.Orchestrator --commit <sha>` passes for each, including its "dashboard" step), Settings >
    CLI windows on (the default; `orchestrator settings --cli-windows true`). Start about a dozen CLIs across the two
    machines on a Team login and on the Max/Ultra login.
   - Each CLI: *Pass:* it opens in its own top-level window (a TermViewer, not a dashboard tab); the dashboard logs
     "CLI windows on: each CLI shows in its own window".
   - Click each CLI's node in the sidebar tree, with its window behind others and once minimized: *Pass:* that window
     comes to the front, restored.
   - Select a busy CLI, type a prompt in the compose box and Alt+V a screenshot into it, send: *Pass:* both wait queued
     while the CLI works and arrive (text and image) in one turn when it goes idle.
   - Work the dashboard for ten minutes meanwhile (switch persons, scroll the tree, type in the compose box): *Pass:* no
     `UiStall` line of 250 ms or more and no "Applying a refresh to the tabs took" line in the log (MindAttic.Log.db,
     MindAttic.Orchestrator) on either machine.
   - From each machine: `orchestrator mesh mirror-check <other> --both`. *Pass:* every step ok.

## CLI hosting at scale: agent pre-check, 2026-12-06 (M.ORCH-T3410)

Both nodes on v709 (669d437d). What an agent could check from the command line, logs and mesh tools, without touching the
owner's CLIs; the owner-run half of step 11 is still to do.

| Check | SnowCrash | Omni | Notes |
| --- | --- | --- | --- |
| `mesh versions` / `mesh handshake` builds | v709 ok | v709 ok | |
| `mesh handshake` dashboard | fail | ok | SnowCrash's dashboard died at 04:10Z on a deploy restart (DllNotFoundException: the daemon's extraction pruner deleted its unpacked DLLs) and no later deploy restarts a dashboard that was down: fixed in M.ORCH-T3442 |
| `mesh doctor` | ok (2 warn) | ok (1 warn) | ping relayed through DERP; ui-latency p50 646 ms, p95 1591 ms |
| `mesh mirror-check --both` | ok | ok | echo 19 ms (to Omni) and 74 ms (to SnowCrash) |
| CLI windows setting | on (default) | on (default) | Omni logs "CLI windows on: each CLI shows in its own window" |
| CLIs hosted | 2 (old TermHost, own viewers) + 1 desktop | 0 | the dozen-CLI run is the owner's step 11 |
| UI stalls since v709 | dashboard down | 0 UiStall lines (idle) | "Applying a refresh to the tabs" about 300 ms every refresh on Omni with no CLIs, up to 2.8 s on SnowCrash the night before: M.ORCH-T3443 |

## Results

| Date | Build (rig / laptop) | Step | Pass? | Notes |
| --- | --- | --- | --- | --- |
| | | 1 | | |
| | | 2 | | |
| | | 3 | | |
| | | 4 | | |
| | | 5 | | |
| | | 6 | | |
| | | 7 | | |
| | | 8 | | |
| | | 9 | | |
| | | 10 | | |
| | | 11 | | |

A failure becomes a `--type fix` ticket in MindAttic.Orchestrator naming the step.
