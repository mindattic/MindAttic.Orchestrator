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
| CLIs hosted | 2 (old CliHost, own viewers) + 1 desktop | 0 | the dozen-CLI run is the owner's step 11 |
| UI stalls since v709 | dashboard down | 0 UiStall lines (idle) | "Applying a refresh to the tabs" about 300 ms every refresh on Omni with no CLIs, up to 2.8 s on SnowCrash the night before: M.ORCH-T3443 |

## Deploy and link check, 2026-12-15 (M.ORCH-T5158)

An agent's run from SnowCrash, no input sent to either desktop. SnowCrash on v147 (a16bc294); Omni stayed on v1495
(422b5503), because its tailnet path dropped before the deploy reached it.

| Check | Result | Notes |
| --- | --- | --- |
| SnowCrash `run.ps1 -Redeploy` | ok | v147. UiHost, Daemon and Gateway restarted on the new build; ChatHost unchanged. The window running was a stale `MindAttic.Orchestrator.Electron` (v1505) from the engine folder, which run.ps1 neither stops nor restarts, so it was swapped for `R:\Apps\MindAttic.SideBar\Electron` by hand |
| Omni's shared databases | fixed | Omni still wrote `MindAttic.Mesh` and `MindAttic.Tickets` on mindattic-01 after the move to SnowCrash's SQL, so its heartbeat stopped at 2026-12-14 14:40Z. `orchestrator mesh repoint snowcrash --address 100.64.100.7` was run on Omni (the old files are kept as `database.json.before-repoint-*`), and its `mesh_omni` users, orphaned by the move in `MindAttic.Mesh`, `MindAttic.Tickets` and `MindAttic.Orchestrator.omni`, were remapped. Omni's `mesh doctor` then passed db mesh and db tickets, and its heartbeat came back at 07:41Z (M.ORCH-T5175). SnowCrash's SQL has no tailnet certificate yet, so Omni trusts the server certificate without pinning it |
| Gateway, Omni -> SnowCrash | ok | Omni's peer key accepted and tokens issued (SnowCrash gateway.log 07:41Z); Omni's `mesh doctor` health snowcrash ok |
| Gateway, SnowCrash -> Omni | fail | `gateway remote` shows the omni remote with token "none here", so the sidebar says "Omni's gateway isn't answering: no token". Needs `orchestrator mesh join --again` once both PCs are reachable |
| `mesh deploy --app MindAttic.SideBar` | fail | It fell back to SSH (no link), and SSH to Omni timed out: at 07:41:53Z ProtonVPN came up on SnowCrash and took the default route, Tailscale marked SnowCrash offline and `tailscale ping omni` stopped answering |
| `mesh handshake --here` | fail | dashboard: the check counted only the WPF dashboard's processes, so Electron never passed (fixed in M.ORCH-T5207); mtu: the Tailscale adapter at 1200 under ProtonVPN |
| Sidebar slice | partial | SnowCrash's pane is there with its 6 logins. Omni's pane is there with its logins, but marked offline |
| `mesh mirror-check --both`, peer-tab read-only open | not run | Omni was unreachable |

### Second pass, home LAN with Proton on (08:00Z-08:35Z)

Both PCs on the home LAN. ProtonVPN is always on at SnowCrash, split-tunnelled to leave out 100.64.0.0/10. Tailscale
reaches Omni directly on the LAN (`omni active; direct 100.72.13.174:41641`), with no DERP relay. SnowCrash stayed on v150
(2157ec17). Omni went to ab040e27 (labelled v154), whose only change over SnowCrash's build that matters here is the run.ps1
fix below.

| Check | Result | Notes |
| --- | --- | --- |
| Omni deploy (`mesh deploy --app MindAttic.SideBar`, over SSH) | ok after 3 fixes | (1) Omni had no MindAttic.SideBar checkout: cloned with `clone-repo.ps1`. (2) The first deploy stopped at `npm ci --offline` with ENOTCACHED, because a fresh node's npm cache is empty; warmed with `npm ci --prefer-offline` from the pinned lockfiles (M.ORCH-T5214). (3) The engine installed, then the deploy died from session 0: run.ps1's new `Get-AppProcesses` replaced interactive-session.ps1's (fixed in M.ORCH-T5217, ab040e27). Omni had no CLIs throughout |
| `mesh join --again` | ok after a fix | Omni refused with 403 "couldn't be read ... Try again": its host store's `database.json` still named mindattic-01, because `mesh repoint` doesn't rewrite it (M.ORCH-T5218). Repointed by hand, then "Paired with omni" and the omni remote is "self-renewing" |
| `mesh handshake omni` | ok except builds | daemon, protocol, gateway (over its mesh link), dashboard and doctor are ok. builds fails because Omni's build is recorded dirty: the generated contract files differ only in line endings (M.ORCH-T5219) |
| `mesh mirror-check omni --both` | ok | Echo 16 ms SnowCrash->Omni, 28 ms Omni->SnowCrash; live output 12 and 24 ms |
| Read-only remote attach | ok (probe) | mirror-check's viewer B attaches to the other PC's probe session and reads its live output and replay without typing, both ways. No real CLI ran on Omni, so no peer tab of one was opened |
| SnowCrash's sidebar lists Omni | ok | Omni is online with no problem, with its 6 logins (Ryan and Ultra signed in there) and 0 CLIs |
| Omni's sidebar lists SnowCrash | ok | SnowCrash is online with its 6 logins and its CLIs (Amy 2, Jordan 2, Ryan 1) |
| Tailscale adapter MTU | SnowCrash 1200, Omni 1280 | SnowCrash's `mesh doctor` mtu check still fails, and so does `handshake --here`'s doctor step. The threshold is right: QUIC sends 1200-byte datagrams, plus 28 bytes of IP and UDP headers, from SnowCrash's own Tailscale adapter whatever the path, so a direct LAN path doesn't help. The adapter was at 1280 before ProtonVPN started at 07:41Z. Links from SnowCrash fall back to the gateway's WebSocket until it is back at 1280 |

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

## Outbound-only, hub model: Omni through SnowCrash (M.ORCH-T5199)

The sign-off run for epic M.ORCH-T5153, owner-run on SnowCrash (the hub) and Omni (the spoke). Both machines only dial
out: no router port forward and no UPnP. SnowCrash keeps the databases on its own SQL Server, and Omni reads and writes
shared data only through SnowCrash's Gateway ([contracts/HUB_STORE.md](contracts/HUB_STORE.md)). It replaces steps 1-11
for this topology; don't run their Tailscale steps as part of it. Steps H4-H7 expect the contract's behaviour, so a
difference from it is a failure.

### Before you start

- The hub store, outbound-only link and no-Tailscale setup features have closed: `tickets ticket show` says so for
  M.ORCH-T5161, T5162, T5163, T5167, T5178, T5179 and T5186. Until then, don't start.
- The rendezvous and relay serve on the public host you picked
  ([rendezvous runbook](electron/rendezvous-runbook.md)), and `MeshRendezvous` names it on both machines.
- Both machines run the same vN (`orchestrator mesh versions`).
- You have a test repo with a few small open tickets, and an administrator PowerShell on SnowCrash.
- `<hub>` is SnowCrash's name on the mesh roster and `<spoke>` is Omni's. The `Mesh...` settings named below are Vault
  settings: change them in the Vault app or the dashboard's settings. After changing one, or the transport, restart that
  machine's gateway (`orchestrator gateway off`, then `orchestrator gateway on`).

"Path line" means the `path <machine>` line of `orchestrator mesh doctor`: write down its kind (lan, direct, punched,
relay or tailscale) and round trip.

### Steps

- **H1. Enrol.** On SnowCrash: `orchestrator mesh invite` (add `--found` only if no mesh was ever founded there). On
  Omni, on the HOA LAN: `orchestrator mesh join <code>`, with no `--via` and no Tailscale address. On SnowCrash:
  `orchestrator mesh approve`, then `orchestrator mesh approve <key>`. If both rosters already name both machines, record
  that and skip the join.
  *Pass:* the join completes only after the approval, and both rosters name both machines.
- **H2. LAN path at home.** On both: `orchestrator gateway on --transport both`. On SnowCrash set `MeshHubMachine` to
  `<hub>`; on Omni set `MeshHubMachine` to `<hub>` and `MeshStoreAccess` to `hub`. Stop Tailscale on both
  (`tailscale down`), with both machines on the HOA LAN.
  *Pass:* each machine's path line says `lan`, and `health <other>` is ok.
- **H3. Omni on another network.** Move Omni to a network that isn't the HOA's (a phone hotspot), Tailscale still stopped.
  *Pass:* within a minute the path lines say `punched`, `direct` or `relay` (never `tailscale`), with no setting changed
  and no inbound port opened. If UDP is available, record whether it left `relay` for a direct path.
- **H4. Hub reads and writes, 1433 closed.** On SnowCrash, as administrator:
  `Disable-NetFirewallRule -Name MindAttic-SQL-Tailnet`. On Omni, still away: `Test-NetConnection <address> -Port 1433`
  for each address of SnowCrash you know (its LAN and Tailscale ones), then `orchestrator pin <test repo> --machine
  <spoke>` and let Omni's /allocate take one ticket to closed. Send a message each way with `orchestrator tell`.
  *Pass:* every 1433 test says `TcpTestSucceeded : False`; Omni claims, renews and closes through the hub; both dashboards
  show the claim, the closed ticket and Omni's machine rows; both messages arrive. `orchestrator mesh doctor` may warn that
  the firewall rule is disabled.
- **H5. Hub down.** While Omni holds a claim, run `orchestrator gateway off` on SnowCrash.
  *Pass:* Omni keeps its CLIs, takes no new claim, stops work on the held ticket before its lease ends, reads tickets from
  its local copy and refuses ticket writes naming the hub. `mesh doctor` on Omni reports `hub unreachable` and the path it
  tried. SnowCrash's own CLIs carry on.
- **H6. Hub back.** `orchestrator gateway on` on SnowCrash.
  *Pass:* Omni reconnects by itself; what it queued arrives once, not twice; no ticket was worked by both machines.
  Then `orchestrator unpin <test repo>`.
- **H7. Tailscale fallback.** `tailscale up` on both, Omni still away. Cut the MindAttic link: clear `MeshRendezvous` on
  Omni (note the value first) and restart its gateway. Repeat one ticket claim and one message.
  *Pass:* both succeed over Tailscale with `MeshStoreAccess` still `hub` and 1433 still closed. Put `MeshRendezvous` back
  and restart the gateway: the path line leaves `tailscale`.
- **H8. Rollback.** Return Omni to direct SQL: set `MeshStoreAccess` to `sql`, run
  `orchestrator gateway on --transport tailscale` on both, and `Enable-NetFirewallRule -Name MindAttic-SQL-Tailnet` on
  SnowCrash.
  *Pass:* `orchestrator mesh doctor` on Omni passes `db mesh` and `db tickets`, and Omni claims and closes a ticket.
- **H9. Leave it as you want it.** To keep the hub model while Tailscale is still the fallback: `--transport both` on both,
  `MeshStoreAccess` `hub` on Omni, and disable the firewall rule again. Keep Omni's SQL login until the cut-over is signed
  off (M.ORCH-T5201), because H8 needs it.
  *Pass:* a last `orchestrator mesh doctor` on each machine matches the state you chose.

### Results, hub model

| Step | Date | Build (SnowCrash / Omni) | Omni's network | Pass? | Path and round trip | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| H1 Enrol | | | | | | |
| H2 LAN path | | | | | | |
| H3 Other network | | | | | | |
| H4 Hub, 1433 closed | | | | | | |
| H5 Hub down | | | | | | |
| H6 Hub back | | | | | | |
| H7 Tailscale fallback | | | | | | |
| H8 Rollback | | | | | | |
| H9 End state | | | | | | |

A failure becomes a `--type fix` ticket under M.ORCH-T5153 naming the step.
