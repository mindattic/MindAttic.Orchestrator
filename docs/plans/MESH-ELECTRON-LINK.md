---
layer: design
status: proposed (waits for the owner's sign-off before any mesh code, rule of 2026-12-02)
ticket: M.ORCH-T5475
---
# SnowCrash and its nodes after the Electron move: the link, rented servers and CliLite

> CliLite was removed on 2026-12-21 (M.ORCH-T5530, owner: "delete all of it including the old CliLite"). Every step below
> that makes CliLite a rented node's workload is void until this plan names another one.

Feature M.ORCH-T5475. The owner, 2026-12-19: "start working on the connection to Omni again to expand the available
resources since its all in Electron now and has sidebar ... with the intention of using [a rental host] to rent out high
RAM/high GPU servers later to offload this work, still having full decentralized control from this computer."

This page does not replace the existing designs; it picks from them, fixes what the Electron split left behind, and adds
the two new things: **headless Linux nodes that are rented by the hour** and **CliLite as their workload**. Read with:

- [MESH_ARCHITECTURE.md](../MESH_ARCHITECTURE.md): the LFAM rules (leases, fencing, one serialised writer). Unchanged.
- [electron/mesh-transport.md](../electron/mesh-transport.md) and [contracts/MESH_TRANSPORT.md](../contracts/MESH_TRANSPORT.md):
  node keys, the mesh CA, QUIC/WSS peer links, typed channels, rendezvous and relay. Built; reused as is.
- Epic **M.ORCH-T5153** (owner decisions 2026-12-15): SnowCrash is the hub, spokes reach data only through its gateway,
  reach is outbound-only, Tailscale stays the fallback until sign-off. This page keeps every one of those decisions.
- [ENGINE-UI-PLAN.md](ENGINE-UI-PLAN.md): choice B (real terminal windows, SideBar is the switcher).
- [electron/cross-platform.md](../electron/cross-platform.md): the Platform seams; Core, Term/CliHost, the hosts and systemd
  already build for Linux (M.ORCH-T3936, T3984, T3995, T3997, T3972, all closed).

## 1. Where the link stands today (diagnosed 2026-12-19, read-only)

Measured from SnowCrash at about 04:20 UTC on 2026-12-20. Nothing was restarted or changed.

| What | Evidence | Verdict |
|---|---|---|
| Omni itself | `mesh_members.last_seen` for omni 2026-12-19 06:27 UTC; its last `mesh_resources` row 06:27 UTC; the last capacity reading over the MindAttic link (`peer-capacity.json`) 05:05 UTC. `tailscale ping omni` no pong; `ping 100.72.13.174` (its HOA LAN address) and TCP 7443 there time out. | **Omni has been silent for ~22 h.** Asleep, off, or off this network. Only a look at the laptop tells which. |
| SnowCrash's Tailscale | `tailscale status`: this machine `offline`, health "Unable to connect to the Tailscale coordination server"; `tailscale ping mindattic-01` no pong too; netcheck shows the public address as a ProtonVPN exit, and the ProtonVPN adapter holds the default route. | **SnowCrash's own overlay is degraded**, independent of Omni: the fallback path is down too. Open as M.ORCH-T5198 (mesh with ProtonVPN always on). |
| MindAttic transport | Gateway up (pid 38172, TCP 7443, UDP 7445, `/health` ok, protocol 2). `/mesh/paths` answers `[]`; `peers.json` empty; `meshRendezvous` setting empty. Roster v3 has SNOWCRASH (issuer, node), OMNI (node) and mindattic-01 (rendezvous). | **No link.** With no rendezvous configured the only path is LAN discovery, which needs Omni awake on the same LAN. The rendezvous deploy (M.ORCH-T5157) is still open. |
| `orchestrator mesh doctor` | ping omni fail, path omni fail ("No both path reaches it"), health omni fail (10 s timeout; "no mesh link to omni"); db, same-instance, DNS, firewall, MTU 1280, clock all ok. | Local side healthy; every path to Omni down. |
| Builds | `mesh_builds`: omni runs `MindAttic.Helm` v163 (2026-12-15) and the legacy `MindAttic.Orchestrator` v1495 (2026-12-13); SnowCrash runs the split Orchestrator v321 and `MindAttic.SideBar` v202. | **Omni is on the pre-split builds.** M.ORCH-T5158 (deploy the newest to Omni) is still open, and now means Orchestrator + SideBar, not Helm. |
| SideBar | `SidebarTree.tsx`: other machines were hidden unless localStorage `orch.peers` = `on` (M.ORCH-T5117). | Fixed since by M.ORCH-T5478: a machine's section shows once its link has come up. |
| Gateway remote | `orchestrator gateway remote list`: omni `https://100.67.140.16:7443`, token "none here". | The Tailscale-URL fallback has no live token minted; it re-mints when Omni answers. |
| Data path | Omni still writes SnowCrash's SQL over 1433 (stopgap M.ORCH-T5175); the hub store API (M.ORCH-T5161 to T5163) is not built. | Works only over Tailscale, and contradicts the hub end state. |
| Side note, RAM | SnowCrash's UiHost working set 1.36 GB. | Not a link fault; it is RAM a rented node will not need (no UiHost there). |

Network fact that matters for the design: SnowCrash's Ethernet is `100.72.14.170/22` on the HOA network, which numbers its
LAN inside 100.64.0.0/10, the same range Tailscale uses. Any rule written as "100.64.0.0/10 means the tailnet" is wrong
here (MAT-T563 already learned this for the SQL firewall). The design below never uses an address range as identity.

**What has to happen before anything in this page is useful:** wake Omni and check it is on the HOA LAN (owner, by hand),
deploy the split builds to it (M.ORCH-T5158), and give SnowCrash a working path (LAN direct or a rendezvous). Tasks 1 to 3
in section 9.

## 2. The decisions

1. **SnowCrash is the only control plane; there is no cloud authority.** Every decision that matters (who is a member, who
   gets which ticket, what runs where, what is rented and when it is destroyed) is taken on SnowCrash and stored in its
   local SQL Server. A rendezvous or relay is a dumb pipe: it sees ciphertext and presence, and losing it loses reach,
   never control or data. Omni and rented boxes are *spokes*: they run work and report; they never hold the store.
   (This is T5153's hub model, kept.)
2. **One transport for every node: MindAttic's own mesh links** (QUIC first, TLS-in-WebSocket second, mutual TLS with mesh
   certificates). Tailscale stays a fallback for SnowCrash and Omni until the owner's existing sign-off step (M.ORCH-T3710);
   **rented boxes never get Tailscale** (no account sign-in on a box we destroy hourly, and it adds a third party's
   control plane). Nothing new is invented on the wire.
3. **The dialler is whoever can dial.** SnowCrash and Omni sit behind the HOA router (no inbound). Rented boxes have public
   addresses. So: SnowCrash and Omni dial out to every rented box directly (direct path, no relay needed); SnowCrash and
   Omni reach each other on the LAN when both are home, and through a rendezvous/relay when Omni is away. **Any node with a
   public address may carry the `rendezvous` role**, so a rented box can be the relay while it exists, and mindattic-01 is
   the standing one. One `meshRendezvous` setting lists them in order.
4. **Secrets never leave SnowCrash; spokes borrow them through brokers.** A rented box holds exactly one secret: its own
   node key, made on the box, never copied. Everything that needs a credential goes back over the mesh link to SnowCrash,
   which adds the credential and makes the call:
   - **LLM broker:** an Anthropic-compatible endpoint on the spoke's loopback (`ANTHROPIC_BASE_URL=http://127.0.0.1:<port>`)
     forwards each Messages API request over an `llm` channel to SnowCrash, which adds the Vault API key and calls
     api.anthropic.com. CliLite on a rented box never sees the key. Side benefit: SnowCrash meters every token from every
     box in one place.
   - **Git broker:** the spoke's repo remotes point at its loopback; a `git` channel carries smart-HTTP to SnowCrash, which
     serves fetches from its own checkouts when they have the commit and forwards to GitHub with its own credential
     otherwise; pushes always go to GitHub through SnowCrash's credential. No deploy keys or tokens on boxes.
   - **Store broker:** tickets, claims, mesh tables and activity go through the hub store API (M.ORCH-T5161 to T5163), never
     SQL. A spoke has no SQL login.
   - **Provider broker:** RunPod, Vast and Hetzner credentials stay in `%APPDATA%\MindAttic\LLM\*.json` / Vault on SnowCrash.
     Only SnowCrash creates or destroys boxes.
   Owner-signed-in Claude logins (claude.exe OAuth) are the one exception that cannot be brokered; see decision 8.
5. **A node is a role set, not a product.** The same Orchestrator build runs in three shapes: **hub** (SnowCrash: store,
   issuer, UI), **desk node** (Omni: Daemon, CliHost, Gateway, SideBar, UiHost; Windows), **headless node** (a rented Linux
   box: Daemon, CliHost, Gateway only; no UiHost, no Electron, no Scheduler jobs, no SQL). The headless node is published
   `linux-x64` self-contained and started by one supervisor command, `orchestrator node run`, which works under systemd on a
   VM and as the foreground process of a container (RunPod and Vast give containers with no systemd).
6. **Remote CLIs open as real terminal windows on SnowCrash.** Choice B says a real CLI beats a drawn one. A remote CLI is
   attached the same way a local one is: `wt -w cli-<machine>-<session> orchestrator attach <machine>:<session>`, streaming
   through SnowCrash's own gateway (`/mesh/peers/{machine}/sessions/{id}/stream`, built in M.ORCH-T3880) over the link.
   SideBar's existing drawn terminal (xterm) stays only for the hover peek and a read-only glance. Clicking a remote CLI in
   the tree does exactly what clicking a local one does. *(This extends ENGINE-UI-PLAN, which kept remote CLIs drawn;
   flagged for the owner in section 10.)*
7. **SideBar shows nodes as machines in the same tree, behind a real health signal.** The `orch.peers` switch goes away;
   a machine section appears when its link is up and greys out (existing lost-peer rules) when it is not. A rented box's
   row also shows its hourly price, time alive, spend so far and an **End** button. The data comes through UiHost from the
   hub's own replica, not by SideBar talking to peers.
8. **CliLite is the rented boxes' workload; claude.exe stays at home.** CliLite (src/MindAttic.CliLite, a Node CLI on the
   Anthropic API key, ~50 MB a session against ~1 GB for a claude.exe tree) runs under CliHost on any node exactly like
   claude.exe does: CliHost owns its pty and scrollback, `orchestrator attach` shows it, `/allocate` hands it tickets. It
   needs no sign-in, so a fresh box can run 50+ sessions within minutes of booting and its key never leaves SnowCrash
   (decision 4). claude.exe sessions keep running on SnowCrash and Omni, where the owner signs logins in by hand
   (MESH_ARCHITECTURE decision 14). No pacing applies to CliLite (owner, 2026-12-19: API tokens are spent at full speed); the
   only brake is a spend ceiling (decision 10).
9. **Rent, join, work and destroy is one command each way, run on SnowCrash.**
   `orchestrator node rent <provider> [--size <preset>] [--name <n>] [--sessions <N>] [--hours <max>]` and
   `orchestrator node end <name>`. Details in section 6. Every box has a hard maximum life and an idle timeout, and a
   Scheduler reaper on SnowCrash destroys anything a provider is billing for that the roster does not know.
10. **Money is guarded on SnowCrash, in Vault settings.** `RentMaxHourlyUsd`, `RentMaxBoxes`, `RentMaxHoursPerBox`,
    `RentIdleMinutes`, `LlmBrokerDailyUsdCap` (per box and total). The LLM broker refuses new requests past the cap; the
    reaper ends boxes past their life. Every number is live-dialable (ORCH-LAW-5).

## 3. What carries what

Every node pair has one link (mesh-transport.md section 8); every kind of traffic is a typed channel on it
(section 9 there). New channels are marked **new**.

| Traffic | Channel | Direction | Notes |
|---|---|---|---|
| Control RPC: hello, health, start/stop CLI, capture, join, roster, capacity | `rpc`, `roster`, `capacity` (built) | both | `capacity` gains `gpu` (name, VRAM free/total) and `rentedUsdPerHour` fields; a new method `node.drain` (stop taking claims, finish or hand back) |
| CLI terminal streams | `term-stream` (built) | hub/desk node -> spoke, opened by the viewer | only while someone watches or types; nothing flows for an unwatched CLI. Keyboard-holder rules unchanged. |
| Ticket claims, closes, mesh tables, activity | `rpc` methods of the hub store API (M.ORCH-T5161..T5163) | spoke -> hub | fenced exactly as today; the hub does the SQL. A spoke that loses the hub stops claiming and keeps working (LFAM failure rules). |
| UI state (pins, colours, order) | `ui-sync` (built) | desk nodes only | headless nodes do not take part: they have no UI. |
| Files, builds, deploys | `file-transfer`, `deploy` (built) | hub -> spoke | the node bundle and updates ship this way once the link is up (bootstrap uses SSH, section 6). |
| Git fetch and push | **`git` (new)**: smart-HTTP framed over a channel | spoke -> hub -> GitHub | fetches served from SnowCrash's checkouts when possible (cheaper than GitHub, works offline for GitHub), pushes forwarded with SnowCrash's credential. |
| LLM calls | **`llm` (new)**: one HTTP request/response (streamed SSE) per channel | spoke -> hub -> Anthropic | metered and capped on SnowCrash; adds the key there. |
| Mail between CLIs (`tell`) | `rpc` (`mesh_mail` through the hub) | any | unchanged. |

Bandwidth check, the HOA uplink being the tightest pipe: an LLM call is a few to a few hundred KB up and less down; 50
CliLite sessions at one call per ~20 s is well under 2 Mbit/s even with large contexts. Prompt caching happens at Anthropic,
so repeated context costs tokens, not extra hub bandwidth beyond the request body. Git fetches are the heavy item.
**Decision:** public repos are cloned by the box straight from GitHub (no credential needed, the box's fast link);
only private repos are fetched through the git broker, served from SnowCrash's own checkouts when they hold the commit;
pushes always go via SnowCrash. A first clone of a large private repo costs home upload once per box; later fetches are
small.

## 4. Auth between nodes

- **Identity is the mesh certificate, never an address** (mesh-transport section 3; LFAM 7.1). This matters doubly here:
  the HOA LAN lives in 100.64.0.0/10, and rented boxes' addresses are recycled by providers.
- **A rented box enrols without a join code.** SnowCrash makes the box (section 6), so it already knows the box: over the
  bootstrap SSH session the box generates its key pair (PKCS#8 file, mode 0600, owned by the node's service account: the
  Linux form `RendezvousKeyFile` already uses), sends back only a CSR, and SnowCrash's issuer signs a node certificate with
  a **short life equal to the box's maximum life** (`RentMaxHoursPerBox`, default 72 h) and the role `node` plus a new
  attribute `rented`. The key never leaves the box; when the box is destroyed the key dies with it, and the short
  certificate makes revocation a formality.
- **What a `rented` node may do** is narrower than Omni: run CLIs and CliLite sessions it is given, claim tickets through
  the hub, use the llm/git brokers within caps. It may not be an issuer, may not open term-streams *to* other nodes, may
  not start CLIs elsewhere, may not take `deploy` pushes from anyone but an issuer, and sees no ui-sync. Enforced in the
  channel admission check (`ChannelAdmission`) from the certificate's attribute.
- **Desk nodes (Omni)** keep the existing join-code enrolment, 90-day certificates and peer keys.
- **Revocation** is the existing roster revoke; `node end` revokes first, then destroys.

## 5. NAT and reach

| Pair | Path | Why |
|---|---|---|
| SnowCrash <-> Omni, both home | LAN direct (signed multicast announce, then QUIC on the LAN address) | 5 ms; needs ProtonVPN to let LAN traffic through on SnowCrash (M.ORCH-T5198's split tunnel) and the HOA network not to isolate clients (to be checked with Omni awake, task 2). |
| SnowCrash <-> Omni, Omni away | punched UDP via the rendezvous, else relay | the HOA router allows no inbound; mindattic-01 (Frankfurt, ~110 ms each way) is the standing relay; a US relay only if Omni away from home becomes normal. |
| SnowCrash or Omni -> rented box | direct to the box's public address: QUIC on UDP 7445 when the provider maps UDP, else WSS on the mapped TCP port | SnowCrash dials out, so its NAT does not matter. Hetzner gives a full public IPv4; RunPod and Vast map chosen TCP ports (UDP rarely), so WSS is normal there. |
| Rented box -> SnowCrash | never dialled directly; it uses the link SnowCrash opened | the box answers on the existing link. If it drops, SnowCrash re-dials (the existing backoff); the box waits. |
| Rented box <-> rented box | not needed | boxes talk only to the hub (and to Omni for term-streams if the owner watches from Omni). |

Rented boxes' firewalls (provider firewall plus nftables in the bundle) admit only 7445/udp, the WSS port and SSH. SSH is
needed only for bootstrap: the bundle closes it once the mesh link is up (`RentKeepSsh` setting, off by default), so after
that a box's only door is mutual TLS.

## 6. A rented box's life, one command each way

`orchestrator node rent hetzner --size ram64 --sessions 50 --hours 12` on SnowCrash:

1. **Quote and guard.** Read the provider's price for the preset; refuse if it breaks `RentMaxHourlyUsd`, `RentMaxBoxes`
   or the LLM cap headroom. Print the price per hour and the hard end time.
2. **Create.** Through the provider adapter (`IRentProvider`: `Quote`, `Create`, `Status`, `List`, `Destroy`), with
   cloud-init / container env that only does three things: add SnowCrash's provisioning SSH public key, install the
   **SSH host key SnowCrash just generated for this box** (so SnowCrash knows it in advance: no trust-on-first-use), and
   open the firewall ports. Nothing secret is in user-data except that host key, which only identifies the box.
   Presets map to provider types in a table in Vault (`ram64` = a Hetzner CCX/CPX with 64 GB; `gpu24` = a RunPod/Vast
   24 GB GPU), so no code names a machine type.
3. **Bootstrap over SSH** (the existing `orchestrator node install` path, generalised from tailnet names to a host and a
   pinned host key): copy the `linux-x64` node bundle (self-contained .NET publish of Daemon, CliHost, Gateway, the
   `orchestrator` CLI, plus Node and CliLite), run `orchestrator node enroll` there, which makes the key and CSR, sign it on
   SnowCrash, copy the certificate and root back, start `orchestrator node run`.
4. **Link and register.** SnowCrash dials the box; `hello` and `capacity` arrive; the box appears in `mesh_members` as
   `rented`, with provider, instance id, price, created and hard-end times in a new `mesh_rentals` table on the hub.
5. **Prepare repos.** The hub tells the box which repos its first tickets need; the box clones them (public from GitHub,
   private through the git broker) into its workspace.
6. **Work.** `--sessions 50` starts 50 CliLite sessions under CliHost, each in `/allocate` mode on the hub's queue (or on
   an explicit ticket list with `--tickets`). The daemon's placement treats the box like any node: its capacity (RAM, free
   slots) bounds what it takes.
7. **Watch.** The box is a machine section in SideBar; its CLIs open as real windows on SnowCrash on click.

`orchestrator node end <name>` (also SideBar's **End**, the idle timeout and the hard end time):

1. `node.drain`: stop new claims; give running sessions `RentDrainMinutes` (10) to reach a commit; then each session's
   claim is released with a handoff note (the existing quicksave text) so another node resumes it.
2. Check every workspace checkout is pushed (`git status`/`git log @{u}..`); push what isn't through the broker; refuse to
   destroy while a commit would be lost unless `--force`.
3. Revoke the node in the roster; close the link.
4. `Destroy` through the provider; then `List` again and confirm the instance is gone (Hetzner bills stopped servers, so
   only destroy counts). Write the final cost to `mesh_rentals`.

**The reaper** (Scheduler job, pinned to SnowCrash, every `RentReapMinutes` = 15): every provider's `List` against
`mesh_rentals`. An instance with no row, past its hard end, idle past `RentIdleMinutes` (no claim and no session output),
or unreachable for `RentLostMinutes` (30) is ended (unreachable ones destroyed straight away; their claims expire by lease).
The reaper is the dead-man switch, and it lives on SnowCrash because the provider keys do. If SnowCrash is off, boxes run
to their hard end time and then the box's own supervisor powers the machine off; the reaper destroys it when SnowCrash
returns. The owner accepts paying up to the hard end in that case (section 10).

## 7. How SideBar shows and drives remote CLIs

- **Data:** UiHost already builds the sidebar slice from the daemon's `engine.cli.list` and the mesh replica. Each remote
  machine's CLI list comes from its gateway over the link (`/sessions` via rpc), cached in UiHost and pushed as the same
  `SidebarMachine` rows Omni used before the split. SideBar (renderer) never talks to a peer.
- **Click a remote CLI:** `cmd.cli.focus` with a `machine` field. The engine's `FallbackViewers` opens
  `wt -w cli-<machine>-<session> orchestrator attach <machine>:<session> --supervised` when no window is open, else brings it
  front. `orchestrator attach` learns the `<machine>:` prefix: it connects to the local gateway's
  `/mesh/peers/{machine}/sessions/{id}/stream` with the owner's interact token instead of the local CliHost pipe. Everything
  after the socket (frames, keys, resize, viewer slot) is the code `attach` already has.
- **Tile, solo, peek, answer, reply** work on remote windows as on local ones, because they act on windows (tile, solo) or
  go through the gateway (peek, answer, reply: `cmd.cli.peek` reads the last screen lines over `rpc`).
- **+ Add on a machine** runs `mesh start <machine> <repo> --login <who>` (built, M.ORCH-T2715); for a rented box the
  dialog offers CliLite only and a session count.
- **Rent** is a menu item on the sidebar's Resources heading: preset, sessions, max hours, the live price, then it runs
  `node rent`. Each rented machine's row shows `$/h`, alive time, spend so far (box + LLM broker) and **End**.

## 8. Reuse versus rewrite

| Part | Fate | Why |
|---|---|---|
| Mesh transport (keys, CA, roster, QUIC/WSS links, channels, PeerValidator, PeerConnectionManager) | **Reuse as is** | built and soaked once (LFAM 8.2); nothing Electron-specific in it |
| Gateway (`src/MindAttic.SideBar.Gateway`): peer routes, GatewayPeerStream, GatewayPeerRpc, deploy and file channels | **Reuse; extend** | add the `llm` and `git` channel handlers, the `rented` admission rules, `node.drain` |
| Rendezvous (`src/MindAttic.SideBar.Rendezvous`) | **Reuse; deploy** | finish M.ORCH-T5157/T5178; it already runs on Linux |
| Hub store API (M.ORCH-T5161..T5163) | **Build as planned** | the spoke data path for Omni and boxes alike |
| `node install` / `node exec` / `node update` (SSH bootstrap) | **Generalise** | from tailnet names to any host + pinned host key; Linux targets |
| Platform seams, Linux pty, systemd installer | **Reuse** | built (T3936..T3972); add a container (no systemd) supervisor mode |
| UiHost sidebar slice for peers (`SidebarMachine`, lost-peer greying) | **Reused** (M.ORCH-T5478) | the `orch.peers` switch is gone; `linked` and `online` follow the mesh link |
| SideBar's drawn terminal (`renderer/terminal`) for peers | **Demote** to peek/read-only | real windows via `attach <machine>:` instead |
| Old WPF/Helm peer tabs, Team Wall plumbing | **Retire** with Stage B of ENGINE-UI-PLAN | no new work on them |
| Tailscale paths (`tailscale ssh`, `file cp`, whois join) | **Keep as fallback for SnowCrash/Omni only**; never on rented boxes | owner sign-off step unchanged |
| Provider adapters, `mesh_rentals`, rent/end/reaper, LLM and git brokers, `attach <machine>:`, the node bundle | **New** | the new scope of this feature |

## 9. Tasks, in order (each about a day or less)

Existing tickets this plan relies on are named, not re-filed. New tasks are filed under M.ORCH-T5475, proposed.

**Stage 1: Omni back on the split builds (existing tickets plus two new)**
1. *(owner, by hand)* Wake Omni, confirm it is on the HOA LAN, run the split builds' installer or let `node install` do it.
   Then existing **M.ORCH-T5158** (deploy newest to Omni, verify link; now Orchestrator + SideBar, not Helm).
2. **New: LAN path check SnowCrash<->Omni.** With Omni awake: ProtonVPN LAN allowance, HOA client isolation, multicast
   announce seen both ways, QUIC on the LAN address; result in MESH_OPERATIONS.md. Feeds M.ORCH-T5198.
3. **New: `meshRendezvous` takes an ordered list and is set on SnowCrash.** The list is built (M.ORCH-T5477,
   docs/electron/mesh-transport.md section 6); setting it waits. After M.ORCH-T5157 (rendezvous on mindattic-01,
   Hetzner firewall rules) lands, point both nodes at it so the link survives Omni leaving home.
4. Existing **M.ORCH-T5161, T5162, T5163**: the hub store API; Omni stops using SQL 1433 (undoes stopgap T5175).
5. **Done, M.ORCH-T5478: SideBar shows peer machines from link health.** The `orch.peers` switch is gone; a machine shows once
   its link is up, greyed when lost.

**Stage 2: remote CLIs as real windows**
6. **New: `orchestrator attach <machine>:<session>`** over the local gateway's peer stream.
7. **New: `cmd.cli.focus` and the tree open remote CLIs** through that attach (window alias `cli-<machine>-<session>`); peek,
   answer and reply go over `rpc`.

**Stage 3: a headless Linux node**
8. **New: `linux-x64` node bundle.** Self-contained publish of Daemon, CliHost, Gateway and the CLI, plus Node and CliLite;
   one tarball with a manifest; built by run.ps1 on SnowCrash.
9. **New: `orchestrator node run` supervisor**, headless role set (no UiHost, Electron, Scheduler or SQL); systemd mode and
   container (foreground) mode.
10. **New: `rented` node role** in the certificate and roster, short certificate life, and the channel admission limits of
    section 4.
11. **New: `node install` to any host with a pinned SSH host key**, Linux target, and `node enroll` (key + CSR on the box,
    signed on SnowCrash).

**Stage 4: brokers**
12. **New: LLM broker** (`llm` channel; loopback Anthropic-compatible endpoint on the spoke; key added on SnowCrash; SSE
    streaming; metering per node into `mesh_rentals`/burn; `LlmBrokerDailyUsdCap`).
13. **New: git broker** (`git` channel; loopback smart-HTTP on the spoke; fetch from SnowCrash checkouts or GitHub with its
    credential; push via SnowCrash).
14. **New: CliLite under CliHost on Linux**: launch contract entry (CLI_LAUNCH.md), `ANTHROPIC_BASE_URL` to the broker,
    `/allocate` mode; depends on the CliLite work in src/MindAttic.CliLite.

**Stage 5: renting**
15. **New: `IRentProvider` and the Hetzner adapter** (Quote/Create/Status/List/Destroy; presets in Vault; cloud-init with
    the pre-made host key).
16. **New: `mesh_rentals` table and `orchestrator node rent`** (guards, create, bootstrap, enrol, link, start N sessions).
17. **New: `orchestrator node end` and drain** (handoffs, push check, revoke, destroy, confirm gone, final cost).
18. **New: rental reaper** Scheduler job pinned to SnowCrash (orphans, hard end, idle, lost) and the box-side power-off at
    hard end.
19. **New: SideBar Rent dialog and rented machine rows** (price, alive, spend, End).
20. **New: RunPod and Vast adapters** (containers: no systemd, mapped TCP ports, WSS carrier); GPU fields in `capacity`.

**Stage 6: proof**
21. **New: acceptance run**: one Hetzner box rented from SnowCrash, 50 CliLite sessions working real tickets for an hour,
    watched from SideBar, ended by command; peak RAM per session, LLM spend, bytes through the hub, every instance gone
    afterwards; results appended to MESH_ACCEPTANCE.md and LFAM. (Owner-run, since it spends money.)

## 10. Open questions for the owner

1. **Sign-off on this design** (the 2026-12-02 rule), especially decision 4 (all secrets stay on SnowCrash, boxes borrow
   them through brokers) and decision 6 (remote CLIs as real windows, which changes ENGINE-UI-PLAN's "remote CLIs drawn").
2. **First provider.** Recommended: Hetzner Cloud for high-RAM CPU boxes (hourly billing, public IPv4, cloud-init, cheapest
   GB of RAM; CliLite needs no GPU). RunPod/Vast credentials exist (`%APPDATA%\MindAttic\LLM\runpod.json`, `vast.json`) and
   come second, for GPU work. Is there a Hetzner API token for a project of its own (not mindattic-01's), and is renting
   from a second provider wanted at all before GPU work exists?
3. **Spend limits** to start with: suggested `RentMaxHourlyUsd` 2, `RentMaxBoxes` 2, `RentMaxHoursPerBox` 72,
   `RentIdleMinutes` 30, `LlmBrokerDailyUsdCap` 100. And: is paying a box up to its hard end acceptable when SnowCrash is
   off (section 6, the reaper lives on SnowCrash)?
4. **What GPU boxes are for.** Nothing in today's workload needs a GPU (CliLite and claude.exe call hosted models). If it is
   local models or image work later, that is its own feature; this page only advertises GPUs in `capacity`.
5. **The standing relay.** mindattic-01 is in Frankfurt (~110 ms each way from the HOA). Keep it, or rent a small US box as
   the relay when Omni is away from home? (Rented boxes can relay for themselves while alive.)
6. **Claude logins on rented boxes.** Default is never (CliLite only). Say so if some claude.exe sessions should run there
   too; that means signing a login in on a box by hand each time, which defeats one-command renting.
