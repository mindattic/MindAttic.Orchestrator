# Mesh architecture: every machine a peer

Design record for epic **M.ORCH-T2540**, written under M.ORCH-T2543 (2026-12-02) and revised the same day with the
owner's answers (M.ORCH-T2578, see "Owner decisions (2026-12-02)" at the end). The owner signs it off by approving the
code tickets under M.ORCH-T2540. Much of milestone 1 is built: membership, claim leases and fencing, serve and join,
pairing, revocation, cluster-wide pacing, version skew, lost-peer display and the unreachable-database rules (see "Built
so far" for exactly what, and what each still lacks). Milestone 2, the placement scorer (M.ORCH-T2573 to M.ORCH-T2576), is
not built: each machine still claims from the shared database through its own /allocate.

Everything below rides Tailscale today. Its planned replacement, MindAttic's own mesh transport (node keys and a mesh
CA, join codes, a rendezvous and relay, QUIC peer links with typed channels), is designed in
[electron/mesh-transport.md](electron/mesh-transport.md) with its wire in
[contracts/MESH_TRANSPORT.md](contracts/MESH_TRANSPORT.md) (M.ORCH-T3693); it runs beside Tailscale until the owner
signs off the cut-over.

**The hub model (owner, 2026-12-15, epic M.ORCH-T5153)** replaces "every node opens the shared database itself". SnowCrash
is the hub. Only the hub talks SQL. A spoke (Omni, and later rented boxes) reaches the shared tables, the tickets and the
prompt log only through the hub Gateway's store API over the mesh link. The decision is in "Hub model (owner,
2026-12-15)" at the end, and the wire is in [contracts/HUB_STORE.md](contracts/HUB_STORE.md) (M.ORCH-T5164). It is
designed but not yet built. Until it is, Omni still writes SnowCrash's SQL over 1433, the stopgap M.ORCH-T5175.

## The design source: Lease-Fenced Agent Mesh (M.ORCH-T4841)

The mesh is the built form of the dissertation *Lease-Fenced Agent Mesh* (LFAM, repo `Dissertation.LeaseFencedAgentMesh`):
many copies of one application, on the owner's own machines, acting as one by talking to each other all the time over the
mesh (calls, replicated state, presence, mail) around one serialised writer. LFAM states the rules; this document and the
code implement them. The traffic runs both ways:

- **LFAM drives the code.** Each rule below is a requirement. A change that would break one is a design change: it changes
  the dissertation section first, or it isn't made.
- **The code informs LFAM.** A change to how the mesh behaves, and every measured run, updates the section it implements
  (or files a docs ticket against it) in the same piece of work, as M.ORCH-T4840 did for the 2026-12-11 two-machine run.

| LFAM rule (section) | What it requires | Where the code implements it |
|---|---|---|
| Leaves meet leaves ([3.2](../../Dissertation.LeaseFencedAgentMesh/chapters/03-system-model.md)) | Only tasks are placed, only agents hold them | `Mesh/LeafPlacement.cs`, `Mesh/MeshClaims.cs` |
| One live holder ([3.2](../../Dissertation.LeaseFencedAgentMesh/chapters/03-system-model.md), [4](../../Dissertation.LeaseFencedAgentMesh/chapters/04-coordination.md)) | A task has one holder per claim generation; a stale holder's close is refused | `Mesh/MeshClaims.cs`, `Mesh/MeshLeases.cs`, `Mesh/LeaseProgress.cs` |
| Fit and capacity compose ([3.2](../../Dissertation.LeaseFencedAgentMesh/chapters/03-system-model.md)) | A task fits its agent's budget; a node's capacity is its sessions' sum, capped by its memory | `Mesh/NodeCapacity.cs`, `Mesh/Transport/CapacityExchange.cs` |
| Accounts cross the tree ([3.2](../../Dissertation.LeaseFencedAgentMesh/chapters/03-system-model.md), [6](../../Dissertation.LeaseFencedAgentMesh/chapters/06-pacing.md)) | One account's spending, summed over every machine, stays under its limit | `Mesh/MeshBurn.cs`, `Mesh/MeshPace.cs` |
| One source; the plan never names hardware ([3.2](../../Dissertation.LeaseFencedAgentMesh/chapters/03-system-model.md)) | Every node reads the shared store before acting; no ticket names a machine | `Mesh/MeshSchema.cs`, section a below |
| Membership and failure ([5](../../Dissertation.LeaseFencedAgentMesh/chapters/05-membership-and-failure.md)) | Peers are admitted, noticed lost only by an observer not itself cut off, and revoked at their next request | `Mesh/MeshMembers.cs`, `Mesh/MeshPeers.cs`, `Mesh/Transport/RosterGossip.cs`, `Mesh/Transport/RevocationList.cs` |
| Membership of a network is not a credential ([7.1, 7.2](../../Dissertation.LeaseFencedAgentMesh/chapters/07-security.md)) | Mesh certificates, never an address, decide who a peer is | `Mesh/Transport/MeshCa.cs`, `Mesh/Transport/NodeCertificate.cs`, `Mesh/Transport/PeerValidator.cs` |
| The peer transport and its fallback ([7.5](../../Dissertation.LeaseFencedAgentMesh/chapters/07-security.md)) | QUIC first, the gateway's TCP WebSocket when UDP is blocked, back to QUIC when it opens | `Mesh/Transport/MeshLinkHost.cs`, `QuicPeerLink.cs`, `WssPeerLink.cs`, `PeerConnectionManager.cs` |
| One interface on many machines ([10](../../Dissertation.LeaseFencedAgentMesh/chapters/10-interface-state.md)) | Interface state replicated over the single writer, so every node shows the same app | `Mesh/MeshUiState.cs`, `Mesh/MeshUiReplica.cs`, `Mesh/Transport/PeerReplicaSync.cs`, `Mesh/Transport/Hlc.cs` |
| A member's own machine ([5.7](../../Dissertation.LeaseFencedAgentMesh/chapters/05-membership-and-failure.md)) | A kept node joins by code with a keeper, takes only its org's repos (the database enforces it), spends its keeper's plan only while lent, under the keeper's cutoffs, and is typed into only by its keeper's grant | section l below (M.ORCH-T5002 to T5007, not built) |

**Where the code still departs from LFAM** (each is an open ticket, and LFAM's [Chapter 9](../../Dissertation.LeaseFencedAgentMesh/chapters/09-limitations.md) names it):
the placement scorer of milestone 2 is not built (M.ORCH-T2573 to T2576); claim request IDs (M.ORCH-T2637) and marked
transactions across the two databases (M.ORCH-T2642) are open; and the mesh's own transport has carried one two-machine run
(2026-12-11, LFAM 8.2), not the pre-registered acceptance run (M.ORCH-T4848).

## Summary: every decision on one screen

1. **Every machine is a full Orchestrator.** Each runs its own daemon, CLIs, gateway and dashboard, and can always work
   on its own. Joining the mesh adds abilities and takes none away. The rig never gives up anything.
2. **One shared database, no authority machine.** The ticket database moves off the rig to a SQL Server on a Hetzner
   box, reached only over Tailscale and read/write from every machine. The mesh tables (claims, membership, published
   burn) live in it too. That database is the single serialised writer; every machine is a symmetric peer. Everything
   else stays machine-local. Nothing is shared between machines by copying databases.
3. **Claims are leases.** A claim is an atomic conditional UPDATE in the shared database. It grants a ticket to exactly
   one (machine, CLI) with a lease that the claimant's daemon keeps renewing. If the lease lapses, the ticket comes back
   only after a grace period. Every close carries the lease's generation number, so a stale holder can never close or
   re-claim over a newer one.
4. **No failover, because there is no authority to lose.** The rig can be off and the laptop still claims. The new
   single point of failure is the Hetzner box and the internet link to it. When the database is unreachable every peer
   stops new claims, keeps its running work, and reads tickets from a read-only SQLite mirror. Backups and a tested
   restore cover the box itself.
5. **Peers trust each other through a peer key, not the owner key.** Each peer gets its own revocable key. The gateway
   seals it and uses it to mint renewing tokens, the same way `machine connect` handles the owner key today, so the link
   never lapses. This key covers the machine-to-machine gateway (watch, interact, start CLI). Database access is a
   separate SQL login per machine.
6. **Joining is one click.** The new machine runs `setup-node.ps1` (double-click `Setup-Node.cmd`). It makes its own SQL
   login through `tailscale ssh` to the database box, whose browser check is the owner's approval, then trades peer keys
   with every member. Each peer also checks through Tailscale whois that the caller belongs to the owner's Tailscale user
   and that a fresh nonce the joiner wrote with its own login matches. Being on the tailnet is not enough to join.
7. **Interact works everywhere, and one machine holds the keyboard.** Every wall surface (tile, phone card, pop-out)
   can type. Whoever typed last holds the keyboard. Between the owner's own machines the keyboard passes on the first
   keystroke and no key is dropped; a member's viewer takes it once the holder has been idle for a short gap, or at
   once with "Take keyboard". Every viewer sees who is typing. The owner's own machines need no consent prompts.
   Member consent rules are unchanged.
8. **Pacing is per login across the whole cluster.** Each machine publishes each login's burn and running subagents to
   the shared database. Every peer reads all of it and computes the same pace per login and the same split of the
   subagent allowance, by a deterministic rule. A machine that cannot reach the database falls back to a stricter local
   pace. No login passes its 5-hour or weekly cutoff, wherever its CLIs run.
9. **Placement, the end state, scores (machine × signed-in login) pairs.** The score weighs login headroom (unused
   window that would otherwise expire is spent first), the machine's free RAM against one CLI's footprint, and repo
   readiness. Placement works until every login reaches its cutoffs, and never past them. It runs on every peer and
   takes its decision through the same atomic claim. Milestone 1 does not build this: each machine's own /allocate
   claims from the shared database, and pacing caps it.
10. **Git stays the arbiter for code.** Each machine has its own checkouts on main and pushes with fetch, merge, push.
    The commit gate stays per checkout. Exactly-once claims keep two machines off one ticket. The committed
    `data/orchestrator.db` holds only the shared tables, and one machine at a time writes it under a lease held in the
    shared database.
11. **Version skew is guarded.** The mesh protocol carries a version number. A peer on another protocol version can
    still watch and type, but cannot claim or pace until it is updated, and every dashboard says so.
12. **Migration is opt-in and leaves the old roles alone.** Standalone acts as a mesh of one. The host and client roles
    and `machine connect` keep working for the VM case. Mesh peers appear as gateway remotes, so the Team Wall merges
    them without new plumbing.
13. **Milestone 1 is rig plus laptop working completely** (definition in the Build plan). The placement scorer comes in
    milestone 2. The Hetzner database must exist first; its provisioning is an owner-assisted ops task.
14. **Every login on every machine, signed in by hand.** All Team Premium seats and the Ultra login go on each machine.
    The owner signs each one in on each machine the first time. Credentials are never copied between machines.
15. **A session outlives its host node** (i). Peers that mirror a CLI shadow its transcript, output tail and own
    uncommitted paths. When its host is lost, the tab freezes; "Resume here" fences the session to this node with a
    generation bump, hands its claims over, and starts `claude --resume` with the same agent id and scrollback. A new CLI
    starts where it was opened unless "Start on" picks a peer; placement picks once it exists.
16. **The dashboard is one app on every node** (j). Every piece of UI state is a keyed field in `mesh_ui_state`, ordered
    by one database sequence, last writer wins per field, pushed to every node within about a second and caught up from
    the store. Only the selected or open CLI is local to a machine.
17. **A member's own machine is a kept node** (l). It joins with the mesh join code for a named member, who becomes its
    keeper; no Tailscale. Its database role sees only its keeper's org's repos. Its keeper's own Max/Ultra plan takes org
    tickets only while the keeper lends it, under the keeper's cutoffs, their own use first. Only the keeper types into
    its CLIs unless they grant it; personal CLIs never leave it; it takes no pushed deploys or remote starts.

---

## a. Topology and the shared database

**The decision.** The mesh is N symmetric **peers** around one **shared database**. There is no authority machine. Every
machine is a worker (runs CLIs) and a viewer (a dashboard showing every machine's CLIs). The shared database is the
single serialised writer of:

- **the ticket database** (MindAttic.Tickets). It moves off the rig to a SQL Server on a Hetzner box and every machine's
  `tickets` CLI reads and writes it there. This is "back on" a remote server: the Tickets server store already ran
  against a remote Azure SQL database (M.TIX-T342 skips CREATE DATABASE and honours the configured auth and timeouts,
  M.TIX-T344 made the SQLite mirror refresh incremental, M.TIX-T374 added the connect timeout and retry). That code
  path is reused as it is. Azure itself is decommissioned (MAT-T297) and is never used;
- **claims**: today `NamedClaim.Claim` does its check and write as one step under the local assignments lock
  (src/MindAttic.SideBar.Core/Scheduling/NamedClaim.cs:24-28). In the mesh the same step is one atomic conditional
  UPDATE (or one short transaction) on a claims table in the shared database (f gives the statements);
- **membership**: who is in the mesh, their pins and key fingerprints, and each machine's last-seen time;
- **published burn**: each machine's per-login meter reading, tokens per minute and running subagents, which every peer
  reads to pace (d).

**What moves and what stays.** Only what must be shared goes to the Hetzner server:

- *Shared:* the ticket database; the three new mesh tables (`mesh_claims`, `mesh_members`, `mesh_burn`); and the
  organization tables `members`, `organizations` and `org_members`, which are small and must read the same on every
  machine (M.ORCH-T670, M.ORCH-T655; defined at OrchestratorDb.cs:456, :476, :482). The mesh tables sit in their own
  database on the same instance as the tickets, so a ticket close and its claim check can share one transaction (one
  SQL Server instance supports a transaction across its databases; a test proves it, T2565).
- *Local, unchanged:* everything else in the Orchestrator's store of record: `accounts`, `usage_samples`,
  `pace_ledger`, `usage_history`, `ticket_costs`, `settings`, `assignments` (this machine's own dispatch queue), `state`,
  `leases` (process locks, one row naming the holding pid; OrchestratorDb.cs:369, which "mean nothing on another
  machine"), `gate_events`, the subagent tables, session and grant tables, plus the CLIs, CliHost sessions,
  `rl-status.json` per Claude home (src/MindAttic.SideBar.Core/Sessions/AccountDirs.cs:25) and `machine.json`. The
  mesh `mesh_claims` table is new and is not the local `assignments` or `leases` table.

The Orchestrator's store already runs against any SQL Server by connection string (M.ORCH-T716 handles a bad one; the
store ran on Azure SQL under M.ORCH-T1748), but it is all-or-nothing per database today. Splitting it, so the shared
tables use the Hetzner connection and the rest use the local store, is new work (T2563).

**Every peer is symmetric.** Any machine can be off, asleep or lost and the others claim, pace and place as before.
The first `mesh invite` no longer founds an authority. It only starts the membership list.

**The new single point of failure is the Hetzner box and the internet link to it.** If either is down, no machine can
claim a ticket or write the ticket database. f says what each machine still does then, and how the box is backed up.

**Host (decided by the owner, 2026-12-02).** The server is Gadfly's existing Hetzner Cloud **Linux** box in Falkenstein,
shared rather than a second server: "pick the same location that gadfly is running off; share a server". It is reached
by its tailnet name `mindattic-01`. The design below was written for a recommended **SQL Server Express for Linux**: free, no Windows licence, about
$5 to $15 a month at the sizes that fit. The owner rejected a Windows server at about $257 a month as too costly, so
Windows is not proposed. Express caps each database at 10 GB of data (the log is not counted). On 2026-12-02 on the
rig's localhost the data in MindAttic.Tickets is 262 MB used and in MindAttic.Orchestrator 33 MB (read-only query), so
the cap is not a near-term limit; the shared set is smaller than the Tickets figure plus a few small tables. Two
other Express limits are fine here: about 1.4 GB of buffer memory and one socket's worth of cores. The localhost
transaction logs are 3.0 GB and 1.8 GB on disk. The new instance gets a deliberate recovery model and log backups so
its log does not grow like that.

**Reaching it.** SQL Server listens only on the box's Tailscale 100.x address (`mssql-conf` `network.ipaddress`), the
host firewall allows the port only on the `tailscale0` interface, and the Hetzner cloud firewall has no public rule for
it. A Tailscale ACL limits it to the owner's machines. Connections use TLS (a `tailscale cert` certificate for the
box's tailnet name) and **SQL authentication with one login per machine**, each with rights on the shared databases
only. `mesh remove` drops that machine's login. Each machine keeps its connection string in `database.json` under its Windows
user's `%APPDATA%`; the password moves out of it into the DPAPI-sealed `Mesh\sql-login.json` (M.ORCH-T2711, M.TIX-T805),
so the file alone no longer grants access, and the login reaches only the two shared databases, over the tailnet. The box never has a public SQL port.

**Why.** The owner wants the ticket database read/write from every computer, and the rig is not always on. A shared
database gives that without a second protocol: atomicity lives in the database, which already does it correctly, and
the claim check-and-write is already one step. Exactly-once claims follow from one serialised writer, which is the
simplest thing that can be proven correct, and the writer is a database instead of a machine, so no peer has to be
elected. It also reuses a store mode that already ran remotely.

**Rejected alternatives.**
- *Fully peer-to-peer with distributed locks.* Each claim would need consensus across machines that sleep and roam.
  Two-node lock protocols cannot tell "peer asleep" from "network split", so they either block or double-claim. Raft or
  Paxos inside the Orchestrator is a large, permanent cost for a mesh of two to four machines.
- *Each machine claims locally and syncs databases.* Two machines would claim one ticket during the sync gap, and
  merging two SQL stores is a problem class of its own. This is the bug the epic exists to prevent.
- *One machine as the authority (the rig), with peers asking it through the gateway.* This was the first draft. It
  makes the rig a single point of failure that is often off, forces a failover design for two machines (which cannot
  vote), and makes every `tickets` call from a peer a gateway round trip. The owner's choice of a shared database
  replaces it.
- *The whole Orchestrator store on the Hetzner server.* It would put per-machine state (usage samples, process leases,
  this machine's dispatch queue) on the wire for no gain, and make every daemon tick depend on the internet link.
- *A Windows server on Hetzner.* About $257 a month. Rejected by the owner as too costly.
- *Keep host/client.* It turns the second machine into a viewer and stops its daemon
  (src/MindAttic.SideBar.Core/Setup/MachineSetup.cs:56-63, :453), which is the opposite of the goal.

**Moved out of Rejected (2026-12-02): SQL Server opened to the tailnet so peers write it directly.** The first draft
rejected this for three reasons, and the owner's choice answers each:

- *"Peers could claim without the one lock."* The lock is now the database. A claim is one conditional UPDATE, so
  atomicity lives in the DB and no peer can bypass it. There is no second path.
- *"A database port would be exposed."* It is exposed only on the tailnet: bound to the 100.x address, refused on the
  public interface by two firewalls, TLS on, a SQL login per machine, a Tailscale ACL on top. It is never on the
  public internet.
- *"It ties every peer to SQL Server, which blocks a Linux peer (M.ORCH-T2538)."* SQL Server client libraries run on
  Linux (Microsoft.Data.SqlClient is cross-platform, and the Tickets and Orchestrator stores already use it), so a
  future Linux peer connects the same way.

### Where the shared databases live is a choice (M.ORCH-T2714, 2026-12-04)

The owner may move the latest copy of the ticket database (and with it `MindAttic.Mesh`) down from `mindattic-01` to a
node, the rig, and let every other node read and write it there. The design supports both, because every node reaches
the store by connection string and nothing in the mesh code knows which machine serves it. What follows the choice:

- **The two shared databases move together.** The fenced close needs `MindAttic.Tickets` and `MindAttic.Mesh` on one
  instance (one transaction spans both). Tickets moved alone turns fencing off; since M.TIX-T804 the tickets CLI warns
  loudly when that happens, and `mesh doctor` (M.ORCH-T2709) fails it.
- **The single point of failure moves with them.** On a node, the mesh stops taking work whenever that node sleeps,
  reboots or loses its link: the trade-off the rejected "rig as authority" draft above describes. A host node must
  never sleep, and its backups (log backups, the nightly restore test) must run there, which the backup tooling,
  written for the Linux box, does not yet do (plan Wave 4, T26).
- **Tooling that assumes the Linux box** (`setup-node.ps1 -Server mindattic-01`, `Invoke-ServerSql` over `tailscale ssh`
  root, the certificate path under `/var/opt/mssql`) needs a Windows host mode before a move (plan Wave 2, T14-T15).
  Built: `setup-node.ps1 -ServerKind Windows` and `tools/mesh-move.ps1` (M.ORCH-T2719, see Built so far).
- **Moving is a backup-and-restore**, as the first move was: a tail-log backup on the source (which freezes writes and
  keeps a rollback), restore both databases under their real names on the target, remap users to logins, compare row
  counts, then repoint every node's two `database.json` files with the same host spelling (plan Wave 3, T23-T24).
- **Today they are on the machine's own SQL Server, not `mindattic-01` (M.ORCH-T5370).** The shared databases were moved
  back to local SQL Server: on SnowCrash the mesh `database.json` connects to `Data Source=localhost`. A `"Server":
  "mindattic-01"` left in that file is a stale label from the first setup and names nothing; the code ignores it whenever
  the connection names this machine's own SQL Server (localhost, 127.0.0.1, `.`, `(local)` or the machine's name, on port
  1433; the db tunnel's 127.0.0.1 on its own port is another machine's server), and `setup-node.ps1` drops it. The owner
  step then runs on that machine, never on `mindattic-01`: `orchestrator mesh schema --apply` applies the schema to the
  local SQL Server as the signed-in Windows user (its sysadmin), and `setup-node.ps1` does the same with `sqlcmd -S
  localhost -E` (the schema and the node login's data rights) and skips the certificate pin. By hand it is `orchestrator
  mesh schema --print > file` then `sqlcmd -S localhost -E -C -b -d MindAttic.Mesh -i file`. A "shared database is behind"
  message says this. A down local SQL Server fails loudly; nothing falls back to a local store.

### A node's own databases (MAT-T560, M.ORCH-T2708)

Data one machine owns can stay on that machine and be reached as a peer, without moving it to the shared server: the
rig keeps Prose, IdiotProof's history and other application databases in its own SQL Server, and other nodes use them
over the tailnet. The rules:

- **The firewall names the interface, not the range.** The rig's SQL Server admits TCP 1433 only on the Tailscale
  adapter (`enable-sql-tailnet.ps1`). An address range alone is not enough: an ISP using carrier-grade NAT hands out
  100.64.0.0/10 addresses on the ordinary network too (MAT-T563).
- **One login per peer**, data rights on the named databases only, never db_owner of the host's own Orchestrator store
  (that would let a peer's daemon share the host's dispatch queue).
- **Locations are shared, credentials are not.** Which machine hosts which database is mesh state (a `mesh_databases`
  table, plan Wave 2); the login and password for it live in each node's Vault `Databases` bucket (M.VALT-T271), which
  Vault projects as `ConnectionStrings:<Name>` so apps that load Vault files need no code change. Hosts are written as
  tailnet addresses when the entry is made, so a VPN's DNS protection can't break name lookups.
- **The host's certificate should be pinned**, as nodes pin the shared server's (M.ORCH-T2635); until it is, these
  connections trust the certificate they are offered.

### Always-on VPNs (2026-12-04)

A commercial VPN running beside Tailscale (ProtonVPN, a WireGuard tunnel) does not break the mesh: Tailscale installs a
/32 route per peer on its own adapter, which wins over the VPN's default route, and every mesh protocol is TCP, so a
path that falls back to a DERP relay is slower, not broken. `mesh doctor` reports direct vs relayed per peer, resolver
drift, and firewall scope. Details and the rig's verification: `MESH_OPERATIONS.md`.

### Slow-link warning (M.ORCH-T5206)

The dashboard tells the owner when a peer link is slow, and why, without a panel of its own: one line on the machine row in
the slide-in sidebar and one Windows notification per new problem (docs/electron/slide-sidebar.md, "The tree").

- **Measurement.** No new prober. UiHost reads the round trips this machine's gateway already measures on each MindAttic
  transport link (`GET /mesh/paths` on loopback, `PeerLinkMetrics.Rtt`) every `MeshSlowLinkSampleSeconds` (10). Only open
  links with a measured round trip count; a closed or missing link drops its samples, so it is never called slow on old
  numbers. A Tailscale-only mesh has no link round trips to read and shows no slow-link line.
- **Sustained, not a spike.** A peer is slow when its last `MeshSlowLinkSamples` (5) samples are all in and their median is
  over `MeshSlowLinkWarnMs` (300 ms, a slider in the settings cog, 50 to 2000 in steps of 50). With the defaults the link
  has been slow for most of the last 50 seconds; one spike moves the median by at most one sample and never warns. The line
  clears at the first read whose median is back at or under the threshold.
- **ProtonVPN.** Only while a link is slow, the line adds "ProtonVPN is off" when no adapter named like `ProtonVPN` (for
  example "ProtonVPN" or "ProtonVPN TUN") is up on this machine. Proton off with fine links says nothing.
- **Overlay MTU.** A VPN can shrink the Tailscale adapter's IPv4 MTU at connect (ProtonVPN set SnowCrash's to 1200,
  2026-12-15, LFAM R24). Under the 1228 bytes QUIC needs (`MeshDoctor.QuicMinMtu`, the same check `mesh doctor` runs), every
  QUIC packet is refused and links fall back to the gateway's WebSocket. This machine's row then says "VPN lowered the
  network packet size to 1200, so links use the slower fallback" with a copy button for the admin fix
  `netsh interface ipv4 set subinterface Tailscale mtu=1280 store=persistent` (1280 is Tailscale's default).
- **Code.** `MeshLinkWarning` (the pure rules) and `MeshLinkWatch` (the samples) in `src\MindAttic.SideBar.Core\Mesh\MeshLinkWarning.cs`,
  joined into the sidebar slice by `SidebarFeed` (`SidebarMachine.link`, `linkFix`); `LinkNotifier.tsx` and
  `linkWarnings.ts` in the renderer give the notification.

### A peer's section and its link (M.ORCH-T5478)

SideBar shows another machine's section once its gateway has answered a mesh read, and greys it by the lost-peer rules
(M.ORCH-T2567) while it doesn't. That answer comes over the peer's mesh link, or its own URL under Tailscale, but the last read
is kept when the shared database stops answering, so alone it can call a lost peer live. `SidebarFeed` therefore checks it
against the link state `MeshLinkWatch` already polls (`MeshLinkWatch.Answers`, then `SidebarRules.StillReached`):

- A read that landed before the link was lost never counts, even once the link is back: the next read brings the CLIs back.
- While the shared database doesn't answer, a peer counts only while its link is open.
- This machine's gateway not answering `GET /mesh/paths` says nothing about a link, so no peer is lost by it alone.

Both polls run at SideBar's poll interval, so a lost link greys the section within one interval of the gateway closing it.

## b. Identity, trust and auth over Tailscale

**The decision.**
- **A peer key of its own.** At admission each side mints a random peer key for the other. The receiving machine stores
  it sealed for its Windows user, as `GatewayRemote.SealedOwnerKey` is today
  (src/MindAttic.SideBar.Core/Settings/GatewayRemote.cs:34). `GatewayClient.MintIfDueAsync` gains a third key kind
  next to the owner and member keys (src/MindAttic.SideBar.Core/Sessions/GatewayClient.cs:140-160). It mints a
  60-minute interact token whenever fewer than 10 minutes remain, so the link renews itself and never lapses. A peer
  token's subject is the owner, with scope `peer`. That grants list, watch, interact and start-CLI on that machine.
  Claims, pacing, membership and tickets no longer go through the gateway, because they live in the shared database
  (a). It does not grant `/branches`
  (the host model's work-branch queue, GatewayApp.cs:240) or the owner-key-only administration.
- **Admission in one click: Tailscale SSH, then a nonce and whois** (owner-approved revision, 2026-12-02, M.ORCH-T2560;
  it replaces the typed one-time code). The new machine's `setup-node.ps1` makes the machine's own SQL login,
  `mesh_<machine>`, on the database box through `tailscale ssh root@<box>`. Tailscale SSH's browser check is the owner's
  authorization; the box's admin password never leaves the box, and the new login's random password stays only on that
  machine (`%APPDATA%\MindAttic\Mesh\database.json` and `%APPDATA%\MindAttic\MindAttic.Tickets\database.json`). With that
  login the machine writes its own `mesh_members` row: its Tailscale 100.x gateway URL, gateway certificate pin, protocol
  version and last seen, plus a fresh join nonce. It then calls each member's gateway mesh-join endpoint. The member
  accepts only when (a) Tailscale whois says the caller is a node of the same Tailscale user as itself and (b) the nonce
  presented matches the one in the caller's `mesh_members` row, which only that machine's own login could have written.
  The member mints a peer key for the joiner (`TermPeerKeys.Mint`) and the joiner mints one back. Pins come from
  `mesh_members`, each written by its own machine, so neither side trusts on first use. Each side stores the other as a
  gateway remote of kind `peer` with `SealedPeerKey`. Existing members check `mesh_members` periodically and pair with
  new rows on their own, so every Team Wall shows every machine.
  *Row ownership is the database's to enforce* (M.ORCH-T2600): every node login may write every table, so a trigger on
  `mesh_members`, `mesh_burn` and `mesh_logins` fails any insert or update of machine X's row unless `ORIGINAL_LOGIN()`
  is `mesh_X` (or the caller is a sysadmin or the database's owner). The one exception is clearing another machine's
  join nonce, which is how a member spends it: a nonce admits once and a replayed one fails. Because only X's login can
  have written X's nonce, a valid one proves the caller is X, so admission may replace a key X already held (a
  reinstalled machine, or a key the other side replaced). Of two unpaired machines only the one whose name sorts lower
  starts pairing; the other waits `MeshPairYieldSeconds` for it first, so the two never mint keys at each other at once.
  A machine whose peer key a member refuses (401) pairs with that member again on its own, whatever the names, at most
  once per `MeshRepairMinutes` (M.ORCH-T2602).
  *Node logins hold data rights only* (M.ORCH-T2604): `db_datareader`, `db_datawriter` and `EXECUTE`, never `db_owner`,
  so no node can drop the trigger or change the schema. The schema and its triggers are the owner's: setup-node.ps1
  applies them as the server's administrator through Tailscale SSH, with the T-SQL the build prints
  (`orchestrator mesh schema --print`), and records the schema version in `mesh_schema`, which node logins may read but
  not write. A node finding the schema behind its build is refused with the owner step named; it never tries DDL.
- **Gateway exposure.** On a mesh peer the gateway binds to the machine's Tailscale 100.x address (plus loopback), never
  to every network. The default for non-mesh machines stays `127.0.0.1`
  (src/MindAttic.SideBar.Core/Settings/GatewaySettings.cs:14).
- **Revocation.** `orchestrator mesh remove <peer>` on any peer: the peer's `mesh_members` row is deleted, every peer
  revokes its key, and its SQL login is dropped through `tailscale ssh` (or the command says how). A peer token carries
  the peer's name and every request checks it against the revocation list, so a revoked peer is cut off at once, not when
  its last 60-minute token runs out. A lost laptop is cut off without rotating the rig's owner key.
- **Claude logins stay per machine.** They remain DPAPI-sealed per Windows user per machine and signed in with
  `orchestrator login` (docs/REMOTE_HOST.md:165). The mesh never moves credentials. M.ORCH-T2562 confirms this. Every
  Team Premium seat and the Ultra login are signed in on every machine, each by the owner by hand the first time on
  that machine (see the owner decisions at the end).

**Why.** A 60-minute `--token` remote (src/MindAttic.SideBar.Gateway/GatewayOptions.cs:31) would drop every link
within an hour. The self-renewing pattern already exists and is proven for the owner and member keys. A key per peer
makes revocation local and leaves the owner key's power where it is.

**Rejected alternatives.**
- *Share the owner key with peers.* Copies of the owner key would live on every laptop. It unlocks `/tickets`,
  `/branches` and admin on every machine, and revoking one lost machine would mean rotating it everywhere.
- *Tailnet membership alone.* Anything ever added to the tailnet (a phone, a shared node, a compromised device) could
  drive CLIs that hold commit rights. That would be an open door.
- *An invite link or file.* A link has to be carried between machines, usually over channels less private than the
  screen. A code read off one screen and typed into the other covers the same need.
- *Tailscale whois as the only check.* Whois tells who owns a node, not that the owner meant to admit it. Used as a
  second factor it costs nothing.

## c. Interact semantics

**The decision.**
- **Every surface can type.** The inline tile stream and the phone card stop being watch-only
  (src/MindAttic.Orchestrator.Wpf/TeamWallWindow.cs:191 connects with `watch: true`, :427 pops out with
  `interact: false`). Each opens with interact when the gateway lists the session with `access=interact`, which every
  session does for a peer token.
- **One keyboard per CLI.** CliHost tracks a keyboard holder per session. A viewer's keystrokes are delivered when that
  viewer holds the keyboard, or when the holder has been idle for `InputHandoffSeconds` (a Vault setting, default 2).
  The keyboard then passes to the new typist. Keystrokes from a non-holder inside that window are dropped. Every
  viewer's frame shows "Typing: RIG" (the holder's machine name). "Take keyboard" takes it at once, and the previous
  holder sees "Keyboard taken by LAPTOP". Resize follows the keyboard holder.
- **The owner's own viewers never drop a key (M.ORCH-T2804, approved 2026-12-05).** A viewer whose Hello marks it the
  owner (the local dashboard, or a peer-token viewer through the gateway) takes the keyboard on its first keystroke,
  and that keystroke is delivered. The idle gap above applies only when a member's viewer is involved: a member's keys
  inside `InputHandoffSeconds` of another viewer's typing still drop, and a member holding the keyboard keeps it from
  an owner viewer for the same gap. Attribution is unchanged: every viewer still gets the Typing frame naming the
  holder's machine, so a switch between SnowCrash and Omni shows on both screens.
- **No consent between the owner's own peers.** HubPolicy and TermHubPolicy govern org members' CLIs and Windows
  accounts on a host (src/MindAttic.SideBar.Core/Setup/HubPolicy.cs:8, src/MindAttic.SideBar.Term/TermHubPolicy.cs:5).
  A peer token's subject is the owner, so those rules never fire for it. Member grants and consents work unchanged on
  every peer.

**Why.** It is one person on several screens, so the hazard is interleaved keystrokes, not someone else typing.
Last-typist-wins with an idle gap matches how the owner moves between machines, and nobody has to remember a "take
control" step. One person cannot type on two physical keyboards at once, so between the owner's own machines the
interleaving the gap guards against cannot happen, and dropped keys are the only failure the gap could cause. In the
owner's words (2026-12-05): "I should be able to type prompts into a CLI and hit enter and see the same thing on both
interfaces". Members keep the gap because two different people can interleave.

**Rejected alternatives.**
- *Free-for-all (every viewer's input delivered).* Two half-typed lines interleave into one prompt sent to an agent with
  commit rights.
- *A strict lock released by hand.* The owner walks away from the rig and finds the laptop locked out.
- *Watch-only tiles plus pop-out to type.* This is today's behaviour, and the owner asked for the opposite.
- *The idle gap for the owner's own machines too.* It silently drops the first keys typed on the other machine, which
  breaks "it doesn't matter which computer you are typing on" (M.ORCH-T2804).
- *No gap for anyone.* Two people would interleave, as in the free-for-all above.

## d. Cluster-wide pacing

**What is per machine today.** The *level* of a window is already account-wide. `ClaudeMeterProbe` asks Claude's own
usage endpoint, the one `/usage` shows (src/MindAttic.SideBar.Core/Budget/ClaudeMeterProbe.cs, class summary), so
spending on another machine shows up there. Three things are only local:

- the burn rate estimated from this machine's transcripts;
- the subagent allowance computed from this machine's subagent marks (src/MindAttic.SideBar.Core/Budget/AccountPacer.cs:18-22);
- the time between meter readings.

With one login on two machines, each machine grants the full allowance and predicts from half the burn. Their combined
spend can run past the cutoff between readings.

**The decision.**
- Every peer's daemon publishes, for each login it runs, one row in `mesh_burn`: the newest meter reading with its
  timestamp, its tokens per minute and its running subagents. It does this on its existing pace tick, and it is
  M.ORCH-T2570.
- **Every peer computes the same pace** (M.ORCH-T2571). Each tick it reads all `mesh_burn` rows in one query and runs
  the existing math: `Pacer` and, for the Ultra login that has no 5-hour window, `Pacer.WeeklyPace`
  (src/MindAttic.SideBar.Core/Budget/Pacer.cs:518, called at AccountPacer.cs:275). The inputs are the newest meter
  reading from any machine and the **sum** of burn and subagents across machines. A row older than
  `MeshPaceStaleSeconds` (a Vault setting) is ignored, so a machine that went quiet stops counting.
- **The split is deterministic**, so peers agree without talking. It is a pure function of the rows read: machines are
  ordered by machine id, each gets a share of the subagent allowance proportional to its demand using whole numbers,
  and the leftover units go one at a time to the largest remainders, ties broken by machine id. No clock, no random
  value and no peer-specific input enters it. The same rows always give the same shares, on any machine. Peers read at
  slightly different instants, so for one tick two peers may see different rows. They then apply their own share only,
  and the margin below absorbs that skew.
- Each peer writes its own share into that login's `rl-status.json`, so the pace gates and hooks are unchanged.
- Cutoffs stay exactly as configured: 98% of the 5-hour window and 90% of the week by default, per member through
  `/org limit`. They are enforced on the cluster sum.
- **If the shared database is unreachable**, a peer paces each login locally with the allowance divided by the number of
  machines last seen running that login, and stops new work at the cutoff minus a margin derived per login window
  (M.ORCH-T2636, below). It does this until it has read the database again within `MeshPaceStaleSeconds`.
- **The offline margin is derived, not fixed** (M.ORCH-T2636, `MeshPace.Margin`). For each of a login's windows (5-hour
  and weekly):

  `margin% = clamp( sum over the login's machines of peak_m x (MeshPaceStaleSeconds + meter interval) / 60 / window limit x 100,
  MeshOfflinePaceMarginPercent, MeshOfflinePaceMarginMaxPercent )`

  `peak_m` is machine m's highest published tokens per minute in that window (it starts over when the window's reset
  moves); the machines are those last seen running the login, this one at least at its burn now. The meter interval is
  `ClaudeMeterProbe.StaleAfter` (4 minutes), how long a spending login can go between meter readings. The window limit
  is the learned 5-hour block limit (a peak-relative one counts as unknown) or the weekly limit. Basis: a peer that
  can't read the cluster can't see what the others spend, and the others can't see it either; the most the window can
  move before the meter shows it is every machine spending at its worst observed rate for the stale time plus one meter
  interval. This is the bounded-counter / escrow view of a shared quota (distributed rate limiting; bounded counters):
  each machine holds a slice it may spend without coordinating, and the margin is the sum of those unseen slices. The
  floor is the old fixed margin (`MeshOfflinePaceMarginPercent`, default 3, still read under its old name); the cap is
  `MeshOfflinePaceMarginMaxPercent` (default 15), also used when a login spends but its limit isn't known yet. The
  provider's meter remains the authority on what was spent; peers are estimators, and the margin only bounds how far
  their estimate can be behind it.
- The dashboard's usage shows each login's cluster total and every machine's share of it (M.ORCH-T2572), and the derived
  offline margin on each window (M.ORCH-T2636).

**Why.** It reuses the pacer whole and changes only its inputs. Because the meter is already account-wide, the only new
data is burn and subagent counts, which are small and summable. Computing on every peer removes the machine that
would have had to answer. The offline fallback errs toward stopping early, never
toward passing a cutoff.

**Rejected alternatives.**
- *Each machine paces alone with a fixed split (for example 50/50).* That wastes the window whenever one machine is idle.
- *Pin each login to one machine.* That defeats "any CLI on any login on any machine".
- *One peer computes the pace and the others ask it.* That is the authority again, with the failover problem.
- *Each machine reads the meter more often.* It narrows the overshoot but cannot close it. Burn between readings is
  still invisible to the other machine, and the endpoint is not built for hammering.

## e. Placement and scheduling

**The decision (end state).** Placement runs on every peer and picks the best **(machine, login)** pair for each
approved, unclaimed ticket. Because the claim is atomic, two peers choosing the same ticket cannot both win, and the
loser picks the next. (A pair is chosen from the shared `mesh_burn` and `mesh_members` rows, so peers see the same
machines.) Candidate pairs are the logins signed in on that machine. A pair is eligible only when:

- the login's cluster pace (d) allows new work,
- the machine's admission check admits one more (see "Node admission" below),
- the machine is on the current protocol version, and
- the machine has the repo's checkout, or can clone it.

Eligible pairs are scored, most important first:

1. login headroom that expires soonest. Unused 5-hour or weekly headroom that resets sooner is spent first ("use it or
   lose it");
2. machine RAM and CPU headroom;
3. repo readiness, which prefers a machine already working in that repo's checkout.

The placing peer then tells the chosen machine, through that machine's gateway, to start the CLI on that login and
claim the ticket (M.ORCH-T2573 to M.ORCH-T2575). Placement keeps going until every login sits at its cutoffs or no machine has room
(M.ORCH-T2576). Logins and limits disappear from the owner's view. He approves tickets and the cluster spends what it
has, never more.

**Node admission (M.ORCH-T3155, T3156, T3159).** Whether a machine takes one more CLI or subagent is decided by one
check, `NodeAdmission`, that every start asks. It reads free RAM, commit charge and kernel handles together, judges each
against tight, critical and emergency lines, and admits only at Ok with at least one more fitting. How many fit is the
least of the RAM, commit and handle room at a per-subagent cost learned on that machine. Every line is a hard cutoff near
exhaustion, not a throttle, and every line and cost is a Vault setting. [SOAK.md](SOAK.md) lists every setting with its
default and explains how to prove a node holds with `orchestrator soak` and `health --week`.

**Milestone 1 builds none of the scorer.** Each machine runs /allocate as today. Every claim is an atomic update in the
shared database, so it is exactly-once, and cluster pacing caps every login. That already makes the rig and the laptop "code tickets
until thresholds".

**Why.** Placement needs claims, leases, cluster pacing and machine headroom to be right first. Building the scorer on
milestone 1's foundations keeps every rule in one place: the shared database's claim.

**Rejected alternatives.**
- *Work-stealing, where each machine grabs when free.* That is milestone 1's behaviour and it is correct, but it cannot
  prefer an expiring window or keep RAM-poor machines (the 16 GB laptop holds about 6 CLIs) from overcommitting.
- *A login pinned per machine.* See d.

## f. Failure modes

**The decision.**
- **Claim leases.** A claim is a row in `mesh_claims` with machine, CLI, session, login, expiry and a **lease
  generation**. All times are the database's own clock (`SYSUTCDATETIME()`), so machine clocks never matter.
  - Grant: `UPDATE mesh_claims SET holder = @m, generation = generation + 1, expires = now + lease WHERE ticket = @t AND
    (holder IS NULL OR expires + grace < now)`. One row affected means granted. Zero means someone else holds it.
  - Renew: the same UPDATE with `WHERE ticket = @t AND holder = @m AND generation = @g`. Zero rows means the lease was
    lost.
  - Close: the ticket status update and a check of `holder = @m AND generation = @g` run in one transaction, so a stale
    generation cannot close.
  The claimant's daemon renews every `ClaimLeaseMinutes / 3` (`ClaimLeaseMinutes` is a Vault setting, default 10). When
  renewals stop, the claim becomes **orphaned**, and every dashboard shows it as "LAPTOP unreachable since 14:02". The
  ticket returns to the queue only after a further `ClaimOrphanGraceMinutes` (a Vault setting, default 30). A sleeping
  laptop often still holds uncommitted work in its own checkout, and a short grace would double the work.
- **The sleeper returns.** If its lease is still the newest generation, it renews and carries on. If the ticket was
  re-granted meanwhile, its daemon tells that CLI "this ticket moved to RIG; commit or drop your work". Its close is
  refused, because a stale generation is fenced, and it can still push commits. Git sorts out any overlap at merge.
- **A CLI dies mid-ticket.** Same as today (NamedClaim.cs, class summary): the claim is released when the CLI is gone.
  The difference is that the claimant's daemon releases the row in the shared database.
- **Lost peer on every dashboard** (M.ORCH-T2567). Its tiles grey out, they are labelled with the last time it was seen,
  and they come back without a manual refresh.
- **The rig goes down.** Nothing special happens. The rig held no authority, so the other machines keep claiming,
  pacing and placing. Its claims orphan and requeue by the lease rules above, like any lost peer.
- **The Hetzner database is unreachable** (the box is down or the internet link is). This is the one outage that stops
  the mesh, and it is the single point of failure this design accepts. Every peer then:
  - grants **no new claims** and files or closes no tickets (the writes wait or fail clearly; nothing is queued as if
    it had happened);
  - keeps every running CLI, keeps interact among the reachable machines, and keeps committing and pushing code, which
    is git and does not need the database;
  - reads tickets from the local **read-only SQLite mirror** that the Tickets server mode already keeps
    (M.TIX-T344's incremental mirror; `tickets db server` shows each table's rows in both);
  - paces on the offline fallback (d).

  **After the outage.** A peer that finds the database back renews its own claims first, then sets a `recovered_at`
  value in the database. No claim is requeued until `ClaimOrphanGraceMinutes` after `recovered_at`, because during the
  outage no holder could renew and silence then does not mean the holder is dead. This is one rule for T2565 and it has
  its own test.
- **Backups and restore (M.ORCH-T2566).** The Hetzner instance gets a nightly full backup and frequent log backups to
  its own disk, and a copy pulled to the rig over Tailscale, so the box's disk is never the only copy. Hetzner's paid
  server backups are an optional second layer. The existing `tickets db sync` dump (data/Tickets.sql in the Tickets
  repo, committed to git) remains a third copy. A restore is tested once before the cutover and written in a runbook:
  provision a fresh Linux box, install SQL Server Express, restore the latest backup (SQL Server backups restore across
  Windows and Linux), start Tailscale, bind the 100.x address, and update each machine's connection string.
  Automatic failover of the database is not built; with one small box the recovery is a restore, in minutes to hours.
- **Version skew** (M.ORCH-T2568). `/health` already returns the build version (GatewayApp.cs:156). The mesh adds an
  integer protocol version. A peer on a different protocol keeps watch and interact but is refused claims, pacing and
  placement, and every dashboard shows "LAPTOP needs update".
- **Many machines on main** (M.ORCH-T2569). Each machine works in its own checkouts on main, with no branches and no
  worktrees. The commit gate stays per checkout (MindAttic.Agency/shared/hooks/commit-gate.py, header): it
  guards agents sharing one checkout, and no checkout is shared across machines. Across machines, exactly-once claims
  keep two agents off one ticket, and the existing landing rule (fetch, merge, push, retry when rejected) handles
  different tickets in one repo. The gate's "close only from the claim's holder" check asks `mesh_claims` in the shared
  database instead of the local store. **`data/orchestrator.db` commit rule (revised).** Git carries it between machines
  (docs/REMOTE_HOST.md:8-9), and the old rule "only the authority commits it" has no authority to name. Two machines
  committing a binary file would conflict, and most of its tables are per machine (usage, leases) and mean nothing on
  another machine (OrchestratorDb.cs:364-367). The new rule: the committed file and its dump hold the **shared tables
  only** (organization tables and mesh membership). The per-machine tables are no longer committed. One machine at a
  time writes it, by taking a short `dump_commit` lease row in the shared database first (the same conditional UPDATE
  as a claim), then fetch, merge, push as usual. A peer that does not hold the lease never stages the file. `tickets db sync`
  (the Tickets dump) takes the same lease. Dropping the per-machine tables from the commit is a change to the dump,
  so it is a task of its own (T2569).

**Why.** Every failure falls back to doing less, never to doing something twice. The one serialised writer is a
database that is backed up and restorable, instead of a machine that has to be elected.

**Rejected alternatives.**
- *A short lease with immediate requeue.* Every laptop lid-close would start the ticket again on the rig.
- *Automatic or manual failover between machines.* There is no authority machine to fail over, so the problem is gone.
  Failover of the database itself (a second box with replication) is more than one small box's worth of cost and
  complexity for one owner. A tested restore covers it.
- *Peers claim locally while the database is unreachable and reconcile later.* Reconciliation discovers the double
  claim only after both machines have done the work.

## g. Migration

**The decision.**
- **Standalone is a mesh of one.** Nothing changes on a machine until `mesh invite` or `mesh join` runs there. The rig
  keeps its daemon, CLIs and dashboard throughout, so it never loses local capability. The ticket database is the
  exception, and it moves first (next bullet).
- **The ticket database migrates once, from the rig.** After the Hetzner instance exists (the provisioning task),
  `tickets db server migrate --server <the box's tailnet address> --database MindAttic.Tickets` (or `--connection`)
  on the rig copies the rig's current database across, checks every table's row count, and switches the rig to it. Its
  flags are the ones `tickets db server migrate --help` lists today. `tickets db server back` undoes it. Use `--replace`
  only on that first copy.
- **Every other machine points at it without copying.** `migrate` copies data and would overwrite, so a second
  machine does not run it. The tickets CLI picks its server from `MINDATTIC_TICKETS_SQLSERVER` or `database.json` in
  `%APPDATA%\MindAttic\MindAttic.Tickets` (TicketsServer.cs:21, :29, :57-58), so `mesh join` writes the per-machine
  connection string there (the machine's own SQL login, in plain text under that Windows user's profile). Each CLI keeps its local SQLite mirror for reads.
- **The host and client roles stay as they are** (src/MindAttic.SideBar.Core/Setup/MachineRole.cs:7-18,
  MachineTopology.cs:39) for the remote-VM case in docs/REMOTE_HOST.md. A machine in the client role cannot join a mesh,
  because the client role stops its daemon. It must first go back to standalone. `MachineRole.HostRemoteName`
  (MachineRole.cs:32, one host) is untouched. Mesh peers are a separate list.
- **Mesh peers are gateway remotes with kind `peer`.** They are stored in `GatewaySettings.Remotes` with a sealed peer
  key. `TeamWallWindow.RefreshAsync` (TeamWallWindow.cs:209), which merges `LocalSource` (:239) with every remote, shows
  them with no new plumbing. Existing `gateway remote add` remotes keep working (M.ORCH-T936's Team Wall).
- **Membership has two parts.** The shared list (machine names, last seen, protocol version, key fingerprints) is
  `mesh_members` in the shared database. What is private to one machine, its sealed peer keys, certificate pins and SQL
  connection string, lives next to `machine.json` in a per-machine `mesh.json` under `%LOCALAPPDATA%`. Neither is in
  `orchestrator.db` (M.ORCH-T2563).
- **The tickets CLI on every machine talks to the shared server directly** (M.ORCH-T2564 changes: no gateway
  forwarding), so agents keep typing `tickets ...` unchanged. The gateway `/tickets` route and the `machine connect`
  shim stay for the remote-VM case.
- Once milestone 1 is accepted, docs/REMOTE_HOST.md gains a pointer here. The host and client roles are retired only by
  a later ticket, and only if the owner wants it.

**Why.** Nothing existing breaks: every new path is opt-in and additive, and reusing gateway remotes means the wall,
TermViewer and RemoteViewer work unchanged.

**Rejected alternatives.**
- *Build the mesh on `machine connect`.* It forces the client role and hands off the daemon (MachineSetup.cs:88-114).
- *Convert the rig to the host role.* The host role is meant for a remote VM, and it would make the laptop a client.

## h. Verification

Agents never run test suites unasked. The owner runs `/test` on the repo after each feature lands. Each feature adds
NUnit tests:

| Feature | NUnit tests it adds |
| --- | --- |
| Type into a peer's CLI | peer-key minting renews before expiry; inline tile and phone card open with interact when `access=interact`; keyboard holder handoff after `InputHandoffSeconds`, drop of a non-holder's keys, "Take keyboard" |
| Join with one command | invite code single use and expiry; whois owner mismatch refused; pin and key exchange both ways; remove revokes on every peer |
| One shared database | claim on two peers at once (a race test against SQL Server) grants exactly one; lease renewal, orphaning, grace requeue; stale generation close refused; no requeue until the grace after `recovered_at`; ticket close and claim check in one cross-database transaction; protocol skew refuses claims but allows interact; shared tables only in the committed dump, one `dump_commit` holder at a time |
| Cluster-wide pacing | sum of two machines' burn gates at 98% / 90%; the same rows give the same split on any machine, with remainder ties broken by machine id; stale rows ignored; offline fallback margin when the database is unreachable; Ultra weekly-only path |
| Placement | eligibility (RAM floor, pace, version, checkout); score order, with an expiring window first; stop at thresholds |

**Two-machine acceptance** (M.ORCH-T2577), run by the owner on the rig and the laptop:

1. Fresh laptop with Tailscale: `mesh invite` on the rig, `mesh join` on the laptop. Both walls show both machines'
   CLIs.
2. Type into a laptop CLI from the rig, and a rig CLI from the laptop. Typing on both at once shows a single holder.
3. Start /allocate on both machines in one repo. Every ticket is claimed once, and both machines land commits on main.
4. Run one login on both machines near its 5-hour cutoff. The combined spend stops at 98% (Ultra: the weekly line).
5. Close the laptop lid mid-ticket. The rig shows it as orphaned, and the ticket is not re-granted before the grace
   period ends. Reopen the lid: the laptop renews and finishes.
6. Stop the rig's Orchestrator. The laptop keeps claiming and working. Restart the rig and it rejoins.
7. Cut the laptop's route to the Hetzner box (Tailscale down). The laptop keeps its CLIs, refuses new claims, and reads
   tickets from its mirror. Restore the route: it renews its claims and resumes, and nothing was requeued meanwhile.
8. The rig alone (laptop off) works as before, with tickets read and written on the Hetzner database.
9. Restore drill: restore the latest backup to a scratch instance and compare row counts with the live database.

## i. Session continuity

Written under M.ORCH-T2811 (2026-12-04) for feature M.ORCH-T2810, "A session outlives its host node", in epic M.ORCH-T2776.
Today each CLI has exactly one host node: its CliHost, ConPTY and Claude process live there, and every other dashboard
is a viewer through that node's gateway (M.ORCH-T2694 mirrors it as a tab). That stays the model for live I/O. This
section decides what happens when the host goes away.

**The decision.**
- **What viewers see.** A mirrored tab whose host is lost stays open at its last frame and scrollback, greyed, labelled
  "SNOWCRASH unreachable since 14:02" (the same lost-peer rule as M.ORCH-T2567). Keys typed into it follow PendingInput
  (M.ORCH-T2807): held up to its byte bound and delivered on reattach, discarded past it, and always discarded when the
  session is resumed elsewhere, so they never reach a different copy of the agent. If the host
  comes back (a lid reopened, a link restored) before anyone resumes the session, the tab goes live again by itself and
  nothing was lost, because the process never stopped. Once the host has been lost for `SessionResumeAfterMinutes`
  (a Vault setting, default 10) and this machine holds a shadow of the session, the tab offers **Resume here**.
- **Resume is a new process on the same conversation, not a moved process.** Claude's state is its transcript, so a
  session resumes as `claude --resume <session>` on another node, the same mechanism as Move to account and restart
  (AccountMove.cs, class summary). Nothing tries to carry a live ConPTY or process across machines.
- **The transcript is shadowed while the host is alive.** A host that is asleep or off cannot hand anything over, so
  every peer that mirrors a session pulls its transcript tail through the host's gateway every `SessionShadowSeconds`
  (Vault, default 30) on the peer token: `GET /sessions/{id}/shadow?offset=N` returns the JSONL bytes after N (whole
  lines only) and the tail of the CliHost output (the `ReplayBudget` bytes a newly attached viewer gets). The peer keeps
  them under `%LOCALAPPDATA%\MindAttic\Orchestrator\shadows\<machine>\<session>\`. At most the last shadow interval is
  missing at resume; the scrollback still shows it. Nothing goes into the shared database.
- **Uncommitted work is shadowed too, but only the session's own.** Checkouts are shared by several agents, so the
  whole working tree is never copied. The shadow carries a binary `git diff` plus untracked files limited to the paths
  the commit gate records as this session's uncommitted changes (commit-gate.py's per-session record), with the HEAD it
  applies to, capped at `SessionShadowPatchMaxKb` (Vault, default 2048). At resume the node merges origin/main into its
  own checkout and applies the patch with `git apply --3way`; any path that does not apply cleanly, or that another live
  agent here has dirty, is saved to the ticket's scratch folder and named in the resumed CLI's opening prompt.
- **One host per session, fenced like a claim.** A new shared table `mesh_session_hosts` (session id, machine, agent id,
  generation, renewed, moved_from; schema v8, an expand only) holds which node runs each session. The host's daemon
  renews its rows every `ClaimLeaseMinutes / 3` on the database clock. Resume is one conditional UPDATE that moves the row
  to this machine and adds one to the generation, and succeeds only when `renewed + SessionResumeAfterMinutes < now`.
  Two peers resuming at once cannot both win; the loser's tab simply follows the winner.
- **Claims hand over with a generation bump.** Every `mesh_claims` row the session held moves to the resuming machine in
  one conditional UPDATE (`holder = @from AND generation = @g`, `generation + 1`). This is allowed before
  `ClaimOrphanGraceMinutes` only because the session host was taken over: the grace exists to avoid doing a ticket
  twice, and a resume continues the same work. The resumed session's commit gate records the new generation as its own,
  so the old host's close and its `Mesh-Claim` pushes are fenced as stale (M.ORCH-T2632).
- **The same session, the same agent, the same tab.** The resumed CLI keeps the Claude session id (the tab's key), runs
  on the same login when it is signed in on this node (`mesh_logins`), otherwise on another signed-in login as Move to
  account does, and keeps the `agt-` id: the Launcher starts it with that id and this node's `agents` row is filled from
  `mesh_agents`. Its replay is seeded from the shadow's output tail plus a divider, "resumed on OMNI 14:20 (was
  SNOWCRASH)", so scrollback carries across. Every other dashboard reattaches the same tab to the new host, by session
  key. Pacing gates the resume like any start.
- **The old host returns.** Its renew affects no row, so its daemon interrupts that CLI, ends it, keeps its tab
  read-only as "continued on OMNI at 14:20", and sends mesh mail (M.ORCH-T2716) to the resumed session listing the
  session's uncommitted paths still in its checkout and their ticket. Nothing there is reverted; the resumed agent or the
  owner decides.
- **Resume is manual by default.** `SessionAutoResume` (Vault, off) lets a peer resume by itself once the host is lost
  past `ClaimOrphanGraceMinutes`, the takeover UPDATE picking exactly one peer. It is off because a closed lid would
  otherwise fork every session it held.
- **Where a CLI opened from either dashboard starts.** Before placement exists, on the machine whose dashboard was
  clicked, unless the new-CLI menu's **Start on** picks a peer (each online peer listed with its free RAM and whether the
  login is signed in there; started through `POST /sessions` on the peer token, M.ORCH-T2616). Either way it shows on both
  dashboards at once through the mirror, so where it runs is a chip, not a difference. Once the placement scorer exists
  (M.ORCH-T2573 to M.ORCH-T2576), **Start on: Best** uses it for interactive CLIs too, with the opening machine as the last
  tiebreak (the person is typing there), and a resume with no node picked uses the same scorer minus the lost host.

**Why.** Claude already keeps a conversation in a file and resumes it, so continuity is a file-copy problem, not a
process-migration one. The file has to leave the host before the host goes away, so peers that already mirror the tab
also pull its transcript. Fencing the session like a claim reuses the one rule the mesh trusts, the conditional UPDATE on
the database clock with a generation, so a host that wakes late can never carry on beside its successor.

**Rejected alternatives.**
- *Migrate the live process (checkpoint and restore).* Windows has no such facility for a ConPTY and its child tree,
  and Claude's real state is the transcript anyway.
- *Run every session on both nodes at once.* Two agents doing the same work, double the spend and conflicting edits.
- *Keep transcripts or terminal output in the shared database.* It holds directory and state only (epic M.ORCH-T2776's
  note); transcripts run to megabytes, and the database is the mesh's single point of failure.
- *Fetch the transcript only at resume time.* The host is asleep or off by then.
- *Copy the whole working tree, or push WIP commits to main or a branch.* Checkouts are shared, so the tree holds other
  agents' work; WIP on main breaks one commit per ticket, and branches are never used.
- *Resume automatically as soon as the host is lost.* A lid close would fork the session and both copies would work.

**Tasks** (filed proposed under M.ORCH-T2810): M.ORCH-T2861 session host lease, M.ORCH-T2862 session shadow,
M.ORCH-T2863 shadow of the session's uncommitted work, M.ORCH-T2864 lost-host tab, M.ORCH-T2865 Resume here,
M.ORCH-T2866 claim hand-over, M.ORCH-T2867 the old host returns, M.ORCH-T2868 Start on, M.ORCH-T2869 auto-resume,
M.ORCH-T2871 acceptance steps.

## j. Shared UI state

Adopted under M.ORCH-T2925 (2026-12-04) for epic M.ORCH-T2912, "Mesh-wide synchronized UI", from the research and design
in docs/research/MESH_UI_SYNC.md (M.ORCH-T2914). This section is the authoritative contract; the research note keeps the
reasoning and sources. The owner's rule: the dashboard is one app across every node, every piece of UI state is shared
and pushed live, and **the selected or open CLI is the only UI state local to a machine**.

**1. The store.** The shared mesh database is the dedicated server. Schema version 10 (`MeshSchema.Has(key, 10)`, applied
by the owner through setup-node like every version) adds:
- `mesh_ui_rev`, a `bigint` sequence: the one clock that orders UI writes.
- `mesh_ui_state (scope, k, v, deleted, rev, op_id, set_by, set_by_ui, set_at)`, primary key `(scope, k)`: one row per
  field holding its latest value as JSON (`v`), a tombstone when `deleted = 1`. `scope` is `owner` today (an org id
  later, as the interest filter for hub-and-spoke). `op_id` is the writer's GUID idempotency key (unique), `rev` is
  indexed for catch-up, `set_at` is the database's time for display and latency metrics only.
- `mesh_ui_ops_seen (op_id, rev, at)`: recent op ids, so a retried write that has since been superseded is still
  recognised; pruned after `MeshUiOpsSeenDays` (default 7).
- Each machine's kept copy of these rows (the `mesh-ui` state row) is written only when its content differs, and leaves
  out `banner/` tombstones older than `MeshUiTombstoneDays` (default 7); what peers are compared against is unchanged.
- A trigger that stamps `set_by` with `ORIGINAL_LOGIN()` so it can't be forged. No owner trigger: like `mesh_pins`, any
  machine may set any shared field.
- The procedure `mesh_ui_set(@scope, @k, @v, @deleted, @op_id, @base_rev, @mode)`, below.

**2. The push path and its fallback read.** Stage 1 (hint): after a write, the writer sends the existing
`POST /mesh/poke` with `what = "ui"`, `rev` and `epoch` to every remote with a sealed peer key, in parallel, coalesced
for at most `MeshUiPokeCoalesceMs` (default 50) and never behind the 1000 ms `MeshPokeDebounceMs`. The receiving gateway
raises `mesh-ui` on the local app bus; the dashboard and daemon read `rev > watermark` from the store. Stage 2 (rows):
`GET /mesh/ui/stream`, a WebSocket on 7443 with the same peer-token auth as `/sessions/{id}/stream`, carries the rows
themselves; on connect the client sends `{epoch, watermark}` and gets a catch-up batch first; Ping/Pong every 15 s,
30 s timeout, jittered exponential redial, hints and the poll while it is down (`TermGateway.MeshProtocol = 2`). Always,
as the floor: `MeshTick` reads `rev > watermark` every `MeshDashboardReadSeconds` (30). Push makes sync fast; the poll
makes it certain. A failed push is logged and dropped, never buffered: the store is the replay buffer.

**3. Clock and conflict rule.** Order is `mesh_ui_rev`, taken inside the write's transaction: a Lamport clock with one
process. No two machines' wall clocks are compared. Each key is a last-writer-wins register by `rev`; the table is a
state-based CRDT map whose merge is "keep the higher `rev`", so every replica that has seen the same rows holds the same
state whatever order, path or number of times they arrived. `mesh_ui_set` in one transaction: (1) an `op_id` already in
`mesh_ui_state` or `mesh_ui_ops_seen` returns its revision (idempotent retry); (2) takes the next `rev`; (3) mode `lww`,
the default for live edits, writes unconditionally, "later" meaning later in the database's serial order; mode
`if-unchanged`, for replayed offline edits, writes only if the row's current `rev <= @base_rev` and otherwise returns
`conflict` with the current row; (4) records the op in `mesh_ui_ops_seen`. Edits to different keys never conflict; list
order is a fractional index string per item, ties broken by key. This table never protects work: anything that must
happen at most once stays in `mesh_claims` with fencing. A login lock here is a policy setting, and LWW is right for it.

**4. Catch-up on reconnect.** Each dashboard and daemon keeps a replica (rows, `epoch`, `watermark`, and the outbox of
unacknowledged ops) in memory and in the local `orchestrator.db` `state` row `mesh-ui`, so a restart starts from the
last known state. A row on the wire is `{scope, k, v, deleted, rev, by, byUser, at, op}`; a batch is
`{epoch, from, to, rows}`, a snapshot the same with `from = 0`. Apply rule: an `epoch` other than the replica's (the
restore epoch in `mesh_meta`, bumped by a restore or `mesh-move`) discards the replica and takes a snapshot; otherwise
each row is kept only if its `rev` is higher than the replica's for that key, then the watermark moves to `to`. Delta and
snapshot are one query with different watermarks, because the table is a compacted log. A local edit applies to the
replica and the UI at once, marked pending with its `op_id`, goes out through the outbox with jittered backoff, and while
pending hides incoming rows for that key below its eventual ack, so the value doesn't flicker back. After an outage or a
restore the outbox replays `if-unchanged`; a field another node changed meanwhile keeps the newer online value, and the
user is told ("not applied: changed on laptop at 21:14"). Tombstones are pruned after 30 days unless a replica's
watermark is older; a replica older than the prune horizon takes a snapshot.

**5. Shared and machine-local keys.** Keys are paths, one field per row:

| Key | Value |
|---|---|
| `sidebar/expand/{machine}\|{login}`, `sidebar/expand-node/{machine}` | `true`/`false` |
| `sidebar/panel/{panel}/collapsed`, `sidebar/panel/{panel}/order` | bool; fractional index |
| `sidebar/login-order/{machine}\|{login}` | where a login sits in its machine's group, a fractional index (M.ORCH-T2947); the `sidebar/family/` keys were retired (M.ORCH-T3352) |
| `login/{email}/lock` | `LoginLock` JSON |
| `login/{email}/unlocked-week` | the weekly reset its last unlock was in (UTC), so no node's weekly cutoff re-locks it that week (M.ORCH-T2940) |
| `tab/{sessionId}/name`, `/color`, `/tabcolor`, `/alias`, `/order` | string; order a fractional index |
| `group/{groupId}/name`, `/color`, `/order`, `/collapsed`, `/members/{x}` | per field |
| `setting/{Name}` | the setting's JSON, for every setting not marked `[MachineLocal]` |
| `banner/{id}`, `badge/{target}/{kind}` | JSON |
| `presence/{machine}` | `{focused, open, at}`: the CLI (`gateway/id`) that machine's dashboard shows, written only by it (M.ORCH-T2959) |
| `queue/{sessionId}/{itemId}` | `{id, text, order, by, at, state}`: one prompt waiting in that CLI's queue, `order` a fractional index, `state` `queued` or `sending`; cancelled or delivered, the row is a tombstone (`PromptQueue`, M.ORCH-T3132) |

Local to each machine, never in the table: **which CLI is selected or open** (open tabs in this window, the active
one, "open here"); ephemeral view state (scroll, hover, focus, half-typed text, a drag in progress, window size,
position, monitor and DPI, the phone layout over RDP); machine facts and secrets (paths, ports, keys, the SQL login,
resource thresholds: settings marked `[MachineLocal]`). Presence ("open on rig") is shared but not state: each dashboard's own
`presence/{machine}` row, renewed within `PresenceExpirySeconds` (60) and cleared when it shows no CLI, is idle past
`PresenceIdleMinutes`, exits or is removed from the mesh; readers drop a stale or non-member row, and it is never applied as
anyone's selection (M.ORCH-T2959). The registry of key families and the
`[MachineLocal]` list is M.ORCH-T2930's work (M.ORCH-T3027); a key outside the registry is refused.

**Tab name and colour through the host (M.ORCH-T2794, M.ORCH-T2796).** Today the host's `terms\<id>.pane` file is the
authority and `PUT /sessions/{id}/tab` (M.ORCH-T2795) writes it; mirrors pick it up from `GET /sessions` (`tabName`,
`tabColor`) on each read or poke. Under this design the shared keys become the authority and the `.pane` file a cache:
- `TabRequest.Name` maps to `tab/{sessionId}/name` (the pane's `CustomName`) and `TabRequest.Color` to
  `tab/{sessionId}/color` (`CustomColor`, `#RRGGBB`); the pane's `TabColor`, `Alias` and `Order` map to `/tabcolor`,
  `/alias` and `/order`. An empty string, which clears the field today, writes a tombstone. `{sessionId}` is the hosted
  session's id as the host's gateway lists it, the same on every node, so a mirror and its host share one key.
- Any node renames or recolours by writing the key through its replica (optimistic, LWW); it does not need the host.
  The host's daemon applies the key's value to its `.pane` file whenever its replica changes, so a CLI running without
  the mesh, and the CliHost's own title, keep the name.
- `PUT /sessions/{id}/tab` stays, with its access check (interact, else 403/404). On a host at schema 10 it writes the
  keys as well as the pane, so an old peer's write-through still reaches everyone. A peer that can't reach the store
  falls back to it: the host is then the writer.
- A mirror shows the key's value when the key exists and the listed `tabName`/`tabColor` otherwise, so M.ORCH-T2796's
  write-through is the correct path until step 8 below lands and remains the fallback after it.
- The first run seeds the keys from each host's `.pane` values with `if-unchanged` at `base_rev = 0`, so an existing
  shared value is never overwritten.
- Which mirrored tabs are open and which one is focused stay local, as the owner's rule says.

**A machine's own tab order and colours in UiHost (M.ORCH-T4227).** In a mesh or not, a tab of this machine keeps its place
and colour in its session's `terms\<id>.pane` file (`TermPaneFile`), the store WPF's strip uses: `cmd.tabs.reorder` stamps
`PaneRequest.Order` on each of the login's tabs in their new order (`TabsFeed.KeepOrder`, as WPF's `Restamp`) and
`TabActions.Recolor` sets `PaneRequest.CustomColor`. Every `TabsFeed` pass lays a login's tabs out by `Order` (one with none
after those, in the order they started) and paints each in its `CustomColor` (`TabsFeed.Kept`) before the shared
`tab/{gateway|id}/order` and `/color` rows are laid over them. So a reorder or recolour holds across passes and a UiHost
restart with no mesh, where no shared row is read or written, and WPF and UiHost list the tabs alike.

**6. Latency budget.** A local edit shows within 100 ms (optimistic apply, no network on the path). Every other
dashboard applies it within about one second: p50 under 250 ms and p95 under 500 ms on a direct tailnet path, under 1 s
when DERP-relayed, never worse than the 30 s poll. Each applied row logs `now - set_at` (corrected by `MeshClock`'s
offset) and the path it came by (push, hint, poll); `mesh doctor` reports p50/p95 per peer (M.ORCH-T3022). Acceptance:
set a key on node A, assert it on node B's replica within 1 s, and `orchestrator mesh compare` reads identical sidebars.

**The hint for what arrives over ui-sync (M.ORCH-T4209).** Rows and edits a peer sends on the ui-sync channel land in the
Gateway's replica and its kept copy with no `POST /mesh/poke`, and with `replica.sync = peer` nothing else pokes at all. So
`PeerReplicaSync` raises `Absorbed` for each `rows` or `edits` message of a peer's that changed what the replica holds (the
highest revision taken, none for edits, and the restore epoch), and the Gateway answers it as it answers a peer's `ui` poke:
it has the UI stream's feed read at once and puts a `mesh-ui` hint on the daemon's inbox, which relays it to the dashboards
and UiHost, whose `MeshUiFollower`s then read the kept copy without waiting for their timed pass. An edit made on this
machine, or a message that changes nothing, raises none. The hint carries no key, value or credential.

**Failure rules.** A node that can't reach the store keeps working on its replica and queues edits, with a "shared UI
offline" badge. A peer gateway that is down misses pushes and catches up from the store on wake. A node on a build
without schema 10 or protocol 2 ignores `mesh-ui` and keeps its UI state local; `mesh handshake` reports it. No HLC:
add one beside `rev` only if a second writable store ever exists.

**Rejected:** a CRDT library (no maintained .NET implementation; the state is not text; the store is almost always
there), one dashboard as authoritative host (needs leader election between peers), an append-only event log (per-key LWW
is its compacted form), SignalR or gRPC (new dependencies; the store already replays), and SQL Server change
notification (ties the design to server features and still needs a channel to every dashboard).

**Tasks**, in build order (features under M.ORCH-T2923): M.ORCH-T2926 one replicated store (M.ORCH-T3018 schema v10,
M.ORCH-T3019 `MeshUiState` core store, M.ORCH-T3020 local replica); M.ORCH-T2927 pushed within a second (M.ORCH-T3021
hint push, M.ORCH-T3022 latency metric); M.ORCH-T2928 a returning node catches up (M.ORCH-T3023 outbox and optimistic
apply, M.ORCH-T3024 offline replay and notices); M.ORCH-T2929 concurrent edits settle the same (M.ORCH-T3025
fractional order index, M.ORCH-T3026 lost-edit notice); M.ORCH-T2930 machine-local state is declared (M.ORCH-T3027 UI key
registry). The fields then move over one family per task, in the research note's section 9 order: sidebar expansion,
sidebar panels, login locks, tabs, groups, banners and badges, settings, then the row stream, presence and acceptance.

## k. CLIs opened across nodes (M.ORCH-T3484)

Epic M.ORCH-T3484, "Code-tab CLIs across the mesh": twelve or more interactive CLIs across the nodes, worked from any
window, each still a real `claude` CLI under CliHost so pacing and `/allocate` hold. This section is what SideBar runs now.

**1. Where a CLI runs.** A CLI runs on the machine whose UI starts it (owner, 2026-12-12, M.ORCH-T4891). SideBar's New CLI
(`cmd.cli.new`, Core's `NewCli`) starts on this machine only and refuses another machine; `cmd.tab.move` refuses a peer
`toNode`. Each node bears its own UI's CLIs, and every node sees every other node's.

**2. The start path to another machine.** A CLI starts from that machine's own UI: another machine's login "+ Add" in
the sidebar is off and says so, and SideBar no longer sends `cmd.mesh.startOnPeer` (M.ORCH-T5010 removed the remote Add
dialog; the command and Core's `PeerCommands.StartAsync`, M.ORCH-T4061, are still there). One caller still starts a CLI on
a peer, on purpose and by name: `orchestrator mesh start <machine> <repo> --login <who> [--prompt]` (M.ORCH-T2715). It goes:
1. `GatewayClient.StartOnPeerAsync(repo, login, prompt)` on this machine's peer key, pinned TLS, to the peer's gateway
   (over the mesh link when the MindAttic transport is on);
2. the peer's `POST /sessions { repo, login, prompt }`: a peer's start names its login (400 without one) and runs as
   `TermLaunchPlan.Host`, as the machine owner's does; `TermHubPolicy.PlanLaunch` decides only a hub member's start. A
   prompt past `GatewayOptions.MaxStartPromptChars` is 413;
3. the peer's own `orchestrator start <repo> --account <login> --peer <machine>`, which runs the gates a local start naming
   its login runs: the login signed in there as itself and the repo's pins (`PeerRefusal`), its login lock, RAM and disk,
   its hooks, `/allocate` claims and ticket gates (M.ORCH-T3512, traced in M.ORCH-T3514), the trust prompt answered
   (M.ORCH-T3534) and the subscription, not the API key, billed (M.ORCH-T3550). A start naming its login runs no pace
   check (only the Auto login's pick weighs headroom) and a peer's skips the CLIs-per-login limit (M.ORCH-T3525): the pace
   gate holds the CLI afterwards, listed `paced` (M.ORCH-T3515). Past the gates it doesn't start the CliHost itself: it
   asks the peer's daemon to (`engine.cli.start` with the tab request, M.ORCH-T5105), waiting up to
   `EngineCliStartWaitSeconds`. The daemon carries the start on alone, so a start cut off after that ask (the wait run
   out, the `orchestrator` process or the gateway request ended) still starts the CLI: the answer may say it didn't, and
   the CLI lists on the next mesh read anyway (found in M.ORCH-T5328);
4. the answer, `PeerStart`, names the session and agent started or the peer's refusal, masked before it is shown
   (M.ORCH-T3536), and a mesh read follows so the CLI lists.
Opening it here is `cmd.mesh.openPeerTab` (M.ORCH-T4077, the SideBar form of M.ORCH-T3488): a tab with id `gateway/session`
in `TabsModel.Peers` while that gateway lists the CLI, attached over UiHost's /term and the peer stream
(`GatewayClient.ConnectPeerAsync`, M.ORCH-T3882). `MeshMirrorPeerTabs` opens every peer CLI so unasked (M.ORCH-T4181).
`orchestrator attach <machine>:<session>` (M.ORCH-T5479, `PeerAttach`) makes a console window that CLI's terminal over the
same peer stream, holding a viewer slot of its own here (`machine:session`); its token goes only in the request's header.
With `--supervised` a lost link leaves the window waiting, still holding its viewer slot, and it attaches again once the machine
answers. The waits double up to `PeerAttachReattachMaxSeconds`; it stops, saying why, after `PeerAttachGiveUpMinutes` or once
either roster no longer names or refuses the other machine (M.ORCH-T5572).
`cmd.cli.focus` and a click on the CLI's sidebar row open it so (M.ORCH-T5480): a Windows Terminal window of its own,
`wt -w cli-<machine>-<session> orchestrator attach <machine>:<session> --supervised`. Closing that window only detaches; the CLI
runs on there. Its hover preview, Yes/No and quick reply (`cmd.cli.peek`, `cmd.cli.answer`, `cmd.cli.reply`) go through this
machine's `POST /mesh/peers/{machine}/cli/{call}` (loopback, the owner's own token) to the peer's rpc methods `cli.peek`,
`cli.answer` and `cli.reply` (`GatewayPeerCli`). The peer answers only for a session it shares, masked, paused and fenced after a pause as its stream
is. An answer names the question it is for (`askingId` in `GET /sessions`, sent back as `promptId`) and a reply the state it was
written for (`state`: idle or asking); the peer reads the CLI's state, its screen and what a person has typed again right before
typing and refuses when any of them changed, shows unsent text or can't be told (`CliAnswer`, M.ORCH-T5571). A question also
takes no keys once a person has typed in the CLI since it was marked, or when its screen shows another prompt (another of a known
tool's dialogs, or a question it wasn't asked with; `ShownPrompt`, M.ORCH-T5573). Each question takes one
answer, kept just before its keys are written and for `AnsweredQuestionKeepDays` days; an AskUserQuestion with several takes one
for each question its screen shows, then one for the submit (M.ORCH-T5574). `withinMs` carries the one time limit: past it nothing is typed, and an outcome that isn't known is said to be. Either side
being older means no answer is typed, and the sidebar says so.

**3. What `GET /sessions` lists per CLI.** Only sessions the owner shares with the caller (a paired peer sees every one
not unshared, M.ORCH-T3547), each as `GatewaySession`, never its command line, folder, config dir, pipe or host pid:
`id`, `title` (masked), `login`, `repo`, `cols`, `rows`, `state`, `exitCode`, `startedUtc`, `protocol`, `access` (watch
or interact), `paused`, `isMenu`; with the hub on, `owner` and `consent`; the badge, left out while unknown, paused, a
menu or exited: `activity` (`busy`, `idle` or `asking`, M.ORCH-T2816), `subagents`, `agent`, `cliPid`, `model`, `ticket`
(masked), `contextPercent` (M.ORCH-T2833); `tabName` (masked) and `tabColor` (M.ORCH-T2795); `provider`
(M.ORCH-T3551); and, from this epic:
- `askingText` (M.ORCH-T3496): only while `activity` is `asking`, what the CLI asks, from the hook's own data
  (M.ORCH-T3495: the permission notification's message or the AskUserQuestion's first question, one line of at most 200
  characters), masked by `ListedText` as the title is. Never read off the screen.
- `paced` and `pacedUntil` (M.ORCH-T3515): while the pace gate holds it, `activity` is sent as `busy` with `paced: true`
  and its login's reset (UTC), so an older peer reads busy. `TermActivity.Paced` is the fourth activity on the node
  itself.
An older gateway lists neither and nothing breaks: `GatewayClient` and `WallSession` read them as absent.

**4. What uses them.** Core's `NoticesFeed` (M.ORCH-T4055) counts this machine's asking badges and every online peer's
asking sessions (`gateway/id`) into the waiting slice, longest wait first (`WaitingClis`, M.ORCH-T3500), which drives
SideBar's waiting notices and Ctrl+J. `TabsFeed` and `SidebarRules` turn `asking` into a tab's Waiting on you and read
`paced` as busy. `WallSession` keeps `AskingText` and `PacedWord` ("Held by pace until <local time>"), which reach the
renderer as a CLI's `askingText` and `heldText` (M.ORCH-T5008, M.ORCH-T5009): the sidebar's `LeafRow` shows the asking
text as its Reply label and both in its tooltip, with a held mark (`CliStateMarks`); `LoginTabs` adds both to a tab's
tooltip; a `WallTile` that needs you shows what it asks; and `toastBridge` puts the asking text in the waiting toast.

**5. What stays machine-local.** Which CLI a window shows, its open modal, and which peer tabs it opened or closed
(`PeerTabSet`) are that window's own (section j). The CLI's process, CliHost, scrollback, hooks, session state file and
pace gate stay on the machine that runs it; other nodes see only what `GET /sessions` lists and the frames of a stream
they were granted. The asking text stays masked when it leaves the machine. Notices are raised per window from the
shared waiting list, so two windows don't double a shared toast row.

## l. Member-owned nodes (M.ORCH-T4993)

Story M.ORCH-T4965 asks for "a member's own machine on their own Max/Ultra plan" to have a decided place in the mesh.
Everything above assumes every node is the owner's: b admits a joiner only when Tailscale whois puts it under the owner's
own Tailscale user, a peer token's subject is the owner, and the owner's own peers skip consent. A member's PC is none of
those. This section admits it as a **kept node**: a full node (it claims through the shared database, pace d holds it,
UI state j replicates to it) whose rights are narrowed by the person who keeps it. LFAM states it in
[5.7](../../Dissertation.LeaseFencedAgentMesh/chapters/05-membership-and-failure.md). Each choice below was settled by the
Legion panel between named options (2026-12-14); the owner signs it off by approving the tasks at the end.

**1. Joining: the mesh join code, with a keeper.**
- The issuer runs `orchestrator mesh invite --member <who>` (or Add a PC with a member picked). `<who>` resolves as
  `/org` resolves a member. The code is the transport's one-time code ([electron/mesh-transport.md](electron/mesh-transport.md)
  section 4); the approval prompt names the member beside machine, Windows user and NodeId, and nothing is issued until
  a person approves.
- The signed roster entry (`RosterMember`) gains `Keeper`, the member's email; the node certificate carries the same.
  No keeper means the owner's own machine, so every existing row reads as before.
- No Tailscale is needed: the member has no account on the owner's tailnet and gets none. The Tailscale whois path in b
  stays, owner-only; it never admits a kept node.
- A kept node never takes the issuer or rendezvous role, so it cannot invite a further machine. `mesh remove` works from
  any owner node or from the kept node itself (its keeper leaving).
- *Rejected:* Tailscale node sharing with whois accepted for a listed member's Tailscale user. It ties membership to an
  address-level product the mesh is moving off, and it makes the member hold a Tailscale account for the owner's sake.
- *Built (M.ORCH-T5002).* The code carries the keeper from `mesh invite --member` to the approval prompt, the certificate (a
  second SAN URI, `mindattic-mesh://<meshId>/keeper/<email>`) and the roster; nothing the joiner sends can say it. A code or
  join that says neither "the owner's own" nor a member is refused. Every node refuses a roster whose `Keeper` isn't the one in
  that member's signed certificate, or that gives a kept node another role, so an issuer from before keepers can't drop it. A
  machine name or key already in the mesh keeps its keeper until it is revoked. No peer key is traded with a
  kept node; what a link to or from one carries is part 4's `member-node` scope.

**2. Which work it takes: its org's repos, enforced by the database.**
- The kept node's SQL login `mesh_<machine>` goes in role `mesh_member_node`, not the data-rights role of b. A new schema
  version adds a row-level security predicate on the ticket tables and `mesh_claims` that filters and blocks every row
  whose repo is not mapped to the keeper's org. The repo-to-org map (`RepoOrgs`, M.ORCH-T753, a Vault setting today)
  moves into a shared `repo_orgs` table so the predicate can read it; the keeper's org is the `org_members` row of the
  keeper's login.
- The role denies the admin tables, other orgs' `mesh_ui_state` rows and writes to `organizations` and `org_members`.
  Row ownership (M.ORCH-T2600) still applies to its own per-machine rows.
- Dispatch still runs `OrgRouting.MayTake` on the node, so a refused row never reaches a CLI; the predicate is what holds
  when the node's own code doesn't.
- *Rejected:* the same data-rights login with the org scope only in dispatch code (it trusts the node it is meant to
  bound); no SQL login, claiming through an owner node's peer RPC (an authority again: that node's loss stops the kept
  node, the failover problem a avoids).

**3. Whose pacing and cutoffs: the keeper's, and only while lent.**
- The plan is the member's. Its login takes org tickets only while its keeper has turned lending on (`MemberLending`,
  per login, off by default), and the switch is set only on the kept node itself, never from another node.
- Cutoffs are the keeper's own, by default the same 98% of the 5-hour window and 90% of the week. The org limit
  (`/org limit`) may lower them, never raise them.
- While lent, the login publishes `mesh_burn` and is paced cluster-wide by d like any login. The keeper's own interactive
  CLIs on it count first: the lent share is what is left under the cutoff after their burn, so lent work stops before the
  member's own use is cut ("a person's own Claude use always wins").
- Placement (e) treats a lent login as one more candidate pair on that machine; an unlent one is never a candidate. The
  owner's Team seats and the Ultra login are never signed in on a kept node (decision 14 covers the owner's machines only).
- *Rejected:* lending on by default with the owner's org limit as its cutoffs, as for a Team seat. The member pays for
  the plan and uses it; the owner may not spend it unasked.

**4. Who may watch or type.**
- A link to or from a kept node mints scope `member-node` with the keeper as subject, never `peer`. The owner's subject
  rules of b and c (no consent, the owner's keyboard never drops a key) therefore never reach it.
- The keeper always watches and types into the kept node's CLIs, from the node or from any owner node they are signed in on.
- Its CLIs working org tickets are listed to the org as any member's sessions are (`term_grants`, M.ORCH-T934: same-org
  members may watch). Anyone else, the owner included, types only under the keeper's time-limited interact grant, and the
  member-viewer keyboard gap of c applies.
- CLIs on repos outside the org are the keeper's personal ones: never written to the shared store (`mesh_ui_state`,
  presence, agents, term activity) and never sent on a peer link. Only lent logins appear in its `mesh_logins` rows.
- *Built (M.ORCH-T5006).* `KeptNode` is the one filter, asked on the node before anything reaches the shared store, the hub or a
  link: agents, logins, account readings, burn, presence, chats and every shared UI edit. A CLI goes out only when its folder is a
  repo `RepoOrgs` maps to the keeper's org, the default org named like any other (`orgs repo <repo> <default org>`); an unmapped
  repo, unreadable orgs or an unreadable certificate let nothing out. Its agent row leaves out a login that isn't lent. What stays
  shows on the node itself (`MeshUiReplica.Saved.Own`), and so do its notices and any setting that isn't a number or a yes or no.
  No login is lent until M.ORCH-T5005, which plugs into `KeptNode.Lent` and `KeptNode.Lending`. Every node's sidebar lists a kept
  machine with its keeper, from the signed roster, and whether lending is on.
- On owner nodes a `member-node` caller gets what `term_grants` gives its keeper, and is refused start-CLI, deploy and
  file transfer.
- *Built (M.ORCH-T5004).* [GATEWAY_SCOPES.md](contracts/GATEWAY_SCOPES.md) has every channel, route and method's answer.
  `MemberNodeScope` lists what such a link carries, and both ends refuse the rest. `MemberNodes` works out the keeper from the
  certificate and the signed roster on every call and at every check of an open stream, and refuses when it can't; a peer key or token
  is refused to and from a kept node whenever it was made. A CLI shows only when it is shared and `KeptNode`'s rule puts it in the
  keeper's org. The keeper types into the kept node from the node itself. From one of the owner's machines they need a grant like
  anyone else, since a link proves the machine and not who sits at it: `orchestrator gateway grant node:<machine> interact --for 1h`,
  run on the kept node. The hub's calls that list every machine's CLIs or write any shared UI key are refused to a kept node, so its
  shared UI state doesn't reach the hub until M.ORCH-T5708.
- *Rejected:* the owner watching and typing into every CLI on it as on his own machines. It is someone else's computer.

**5. Updates and remote control: by the keeper's consent.**
- A kept node accepts no deploy push, no remote CLI start (`POST /sessions` from a peer) and no file transfer from any
  node. Deploy fan-out skips it and reports it as waiting for its keeper.
- It shows its keeper an update prompt, or applies the update under its own `MemberAutoUpdate` setting. Until it updates,
  version skew (summary 11) leaves it watching but not claiming.
- *Built (M.ORCH-T5007), refusals.* `NodeOwnership` says whose machine this is, from its own certificate and roster; one that can't say
  refuses like a kept one, and one with no certificate or no keeper in it is the owner's. A kept node's deploy and file receivers, its
  gateway's routes that start something (`GatewayApp.StartingRoutes`) and `update-node-app.ps1` over SSH refuse whoever asks. `mesh deploy`
  lists it as skipped, waiting for its keeper.
- *Built (M.ORCH-T5007), updates.* `mesh deploy` on an issuer signs a notice of each version (`UpdateNotice`: app, version, full
  commit), and the roster channel's `hello` carries it from node to node, so a kept link needs no channel more. The kept node checks the
  signature, and that the signer is still an issuer, when it takes the notice, when it shows it, when the keeper accepts it and once more
  in the process that installs it (`MemberUpdates`, `node update --accepted`). What is installed is that commit, built there once
  `update-node-app.ps1` has found it on origin/main. A newer notice makes an older yes void; a no lasts until the next version; a
  notice of a build this machine already has or is past is not shown. `MemberAutoUpdate` (off, machine-local) has the daemon accept
  each new version once.
- This narrows "CLI runs where its UI is" (M.ORCH-T4891) to the strict case: on a kept node nothing starts but what its
  own window starts.

**What this does not answer.** LFAM 7.1 calls the mesh's static per-scope policy proportionate only while every node is
the owner's. Scope by keeper and a database-enforced org boundary answer part of that; policy is still not evaluated per
request against the kept machine's state, and a compromised kept node can act on its org's tickets up to its role.

**Tasks**, in build order (level:task under M.ORCH-T4965, each requiring the first): M.ORCH-T5002 keeper in roster and
certificate, `mesh invite --member`, no-Tailscale join; M.ORCH-T5003 `mesh_member_node` role, shared `repo_orgs`,
row-level security; M.ORCH-T5004 `member-node` peer scope on gateway and CliHost; M.ORCH-T5005 lending, the keeper's
cutoffs, personal use first (also requires T5003); M.ORCH-T5006 publish org work only, keeper and lending in the
Machines panel; M.ORCH-T5007 updates by consent, no deploy push or remote start.

## Build plan

**Milestone 1, "rig and laptop work completely":** both machines remain standalone-capable, each types into the other's
CLIs, claims are exactly-once with leases, pacing is correct across both, a lost peer shows on every dashboard, skew is
guarded and both commit to main safely. Tickets and claims live in the shared Hetzner database, so the provisioning
and migration come first. There is no authority machine and no failover to build, and no scorer.

| Decision | Feature / story | Tasks | Milestone |
| --- | --- | --- | --- |
| c, b (link) | Type into a peer's CLI M.ORCH-T2544 (under M.ORCH-T2539) | T2556 self-renewing peer link, T2557 interact from every wall surface, T2558 input ownership | 1 |
| b | Plug a machine into the mesh M.ORCH-T2546 (under M.ORCH-T2545) | T2559 serve this machine, T2560 join both ways, T2561 find peers, T2562 confirm per-machine logins | 1 |
| a | Provision the shared database (owner-assisted ops, new ticket, see below) | Hetzner Cloud Linux (Gadfly's existing box in Falkenstein, shared), SQL Server, Tailscale-only bind and firewalls, per-machine SQL logins, backups | 1, first |
| a | Exactly-once claims M.ORCH-T2548 (under M.ORCH-T2547) | T2563 membership record and split store (shared tables on the Hetzner server, rest local), T2564 tickets CLI on every machine points at the shared server, T2565 claim leases as atomic conditional UPDATEs, with the post-outage rule | 1 |
| f | The mesh survives a lost machine M.ORCH-T2549 | T2567 lost peer, T2568 version skew, T2569 many machines on main (and the revised `data/orchestrator.db` rule) | 1 |
| f | (same story) | T2566 database unreachable and backup/restore | 1 (reduced) |
| d | No login over its limits M.ORCH-T2551 (under M.ORCH-T2550) | T2570 publish login burn, T2571 pace on cluster burn, T2572 show cluster usage | 1 |
| e | Tickets go to the best machine and login M.ORCH-T2553 (under M.ORCH-T2552) | T2573 machine headroom, T2574 scorer, T2575 dispatch, T2576 work until thresholds | **2** |
| h | Rig and laptop work as one M.ORCH-T2555 (under M.ORCH-T2554) | T2577 acceptance checklist | 1 (checklist steps 1-9), extended in 2 |
| i | A session outlives its host node M.ORCH-T2810 (under M.ORCH-T2776) | T2861 session host lease, T2862 session shadow, T2863 work shadow, T2864 lost-host tab, T2865 Resume here, T2866 claim hand-over, T2867 old host returns, T2868 Start on, T2869 auto-resume, T2871 acceptance | after 1; Best in 2 |

**Tickets this design changes.**
- **New: provision the shared ticket database.** Owner-assisted ops item: Hetzner Cloud Linux server (Gadfly's existing box in Falkenstein, shared; owner decision 2026-12-02),
  SQL Server Express for Linux, Tailscale, `mssql-conf` bound to the 100.x address, firewalls, TLS, a SQL login per
  machine, nightly and log backups with a copy pulled to the rig, a documented restore. The owner confirms the host
  size and location and pays; an agent cannot do it alone. Everything else in milestone 1 waits on it.
- **M.ORCH-T2563.** Gains the split store (which tables use the shared connection) next to the membership record.
- **M.ORCH-T2564.** Was "tickets CLI forwards to the coordinator through the gateway". Now: the tickets CLI on every
  machine points at the shared server (`MINDATTIC_TICKETS_SQLSERVER` or `database.json`), plus the one-time
  `tickets db server migrate` on the rig. No gateway forwarding.
- **M.ORCH-T2565.** Claims are atomic conditional UPDATEs on the database clock, plus the `recovered_at` rule.
- **M.ORCH-T2566 Authority failover.** Shrinks to: behaviour when the Hetzner database is unreachable (no new claims,
  running work continues, read-only SQLite mirror) and database backups and restore. No `mesh take-authority`, no
  epochs. It stays in milestone 1 in reduced form.
- **M.ORCH-T2569.** Also carries the revised `data/orchestrator.db` commit rule (shared tables only, one holder).
- **M.ORCH-T2570 and M.ORCH-T2571.** Publish to and read from `mesh_burn`; every peer computes the same deterministic
  pace and split.
- **M.ORCH-T2573 to M.ORCH-T2576.** Milestone 2. Milestone 1 relies on per-machine /allocate claiming from the shared
  database.
- **MAT-T530 "Add the laptop as a gateway remote"** (Agency). Superseded by M.ORCH-T2560, which does the same with a
  renewing peer key. Its status is unchanged by this revision.

## Built so far

- **Membership record (M.ORCH-T2563, part).** `Mesh/MeshConfig.cs` reads this machine's mesh connection and name from
  `%APPDATA%\MindAttic\Mesh\database.json` (`SqlServer`, `Machine`; `MINDATTIC_MESH_SQLSERVER` overrides the connection).
  No file means a mesh of one: every claim path behaves exactly as before. `mesh_members` gets one row per machine (protocol,
  build, last seen) from the daemon's lease tick. Not yet done: moving the organization tables (`members`, `organizations`,
  `org_members`) to the shared connection, which needs the Orchestrator store to open those three tables on a second
  connection.
- **Claim leases (M.ORCH-T2565).** `Mesh/MeshClaims.cs` creates `mesh_claims`, `mesh_members` and `mesh_state` in the
  MindAttic.Mesh database and grants, renews, releases and fences claims with the statements in f, on the database clock.
  `orchestrator next --claim` and `orchestrator claim` record the local claim first (under the assignments lock, which
  settles CLIs on one machine), then ask the mesh; refused there, or with the database unreachable, the local claim is
  undone and the ticket isn't handed out. The daemon (`MeshLeases.Keeper`) renews every `ClaimLeaseMinutes / 3`, releases
  rows no local claim stands behind, claims local claims made on paths that don't ask the mesh, and sets `recovered_at`
  after an outage once its own claims are renewed. `MeshClaims.MayClose` is the fenced close check. The Tickets CLI's close
  makes the same check in one cross-database transaction (M.ORCH-T2584, MindAttic.Tickets 9fda60d).
- **Commit gate asks the mesh (M.ORCH-T2585).** `commit-gate.py`'s close check (MindAttic.Agency, wired by
  `install-hooks.ps1`), when this machine has a mesh config, runs `orchestrator may-close <ID> --session <sid>`
  (`MeshClaims.CloseRefusal`): exit 2 refuses the close while another machine, or another CLI here (a different
  session), holds the ticket's `mesh_claims` row. A mesh of one never calls it.
- **Fencing beyond the close (M.ORCH-T2632).** On exit 0 `may-close` also prints the claim's `generation <n> holder <machine>`
  (or `released`). The gate records the first generation a session sees as that session's own claim (`mesh-gen-<sid>.json`
  in its state dir; `orchestrator claim <ID>` or `next --claim` from the session drops it so a fresh claim is learned
  anew). The git `commit-msg` half asks the same for an open ticket: another machine holding it, or a generation
  that moved on from the session's record, refuses the commit; otherwise `Mesh-Claim: <ID> gen <n>` goes into the
  commit's trailers. A `git push` reads the `Mesh-Claim` trailers of the commits it would send and refuses when one names an
  open ticket another machine now holds or whose generation changed. The close compares the session's own recorded
  generation, never the current one. When the check times out (`MINDATTIC_MESH_CHECK_SECS`, default 15) or the shared
  database is unreachable, a mesh-claimed ticket (the session recorded a generation, the ticket database holds a claim on
  it, or a pushed commit carries its trailer) is refused: the gate fails closed, and `MINDATTIC_MESH_OVERRIDE=1` in front
  of the command lets the owner through. Other tickets, and an `orchestrator` that can't run, keep failing open with a
  warning in `mesh-close.log`. An optional `epoch <e>` in the output (the restore epoch) is recorded and compared too.
- **Off the tick, and the moved-ticket message (M.ORCH-T2581, part).** The daemon's lease pass runs on a background task:
  the tick only starts a pass when one is due and none is running, and logs what finished passes left, so an unreachable
  shared database never stalls the tick. Every mesh connection waits at most `MeshConnectTimeoutSeconds` (a Vault setting,
  default 5) to connect. When a local claim's ticket is held by another machine, the claiming CLI is told in its session,
  once per grant, through the same nudge file the other daemon messages use (`nudge-<pid>-mesh-moved.txt`): "this ticket
  moved to LAPTOP; commit or drop your work".
- **Pull before work (M.ORCH-T2569, part).** Every ticket handed out by `next --claim` or `claim` has its checkout brought
  up to date first (`MeshLeases.SyncCheckout`): fetch, fast-forward, or on a clean tree with local commits a merge
  (aborted on conflict). Uncommitted work is never touched. In a mesh the daemon's `data/orchestrator.db` sync takes the
  repo's `dump_commit` lease first (`MeshLeases.TakeDumpCommit`, a `mesh_claims` row keyed `DUMP_COMMIT:<repo>` that the
  lease pass leaves alone) and releases it after the push; refused or unreachable, it stages nothing and tries again
  next interval. Not yet done: the committed file and dump holding the shared tables only, and `tickets db sync` taking
  the same lease.

- **One-click node setup (M.ORCH-T2559, part).** `setup-node.ps1` (double-click `Setup-Node.cmd`, or the
  `irm .../setup-node.ps1 | iex` line in docs/REMOTE_HOST.md) checks Tailscale, installs the tools, maps D: and R:
  (`setup-common.ps1`, shared with `setup-host.ps1`), clones the workspace root and MindAttic.Agency, then the repos through its `clone-repo.ps1`, makes the machine's
  SQL login through `tailscale ssh`, deploys Tickets, Orchestrator and Launcher, installs the hooks, starts the dashboard,
  then runs `orchestrator mesh serve` (or, on an older build, `gateway on --bind <100.x>`) and `orchestrator mesh join`.
- **Serve and join (M.ORCH-T2588, T2589, T2590).** `Mesh/MeshMembers.cs` adds `gateway_url`, `gateway_pin`, `join_nonce`
  and `join_nonce_at` to `mesh_members` (`MeshClaims.cs` is untouched). `orchestrator mesh serve` adds the MagicDNS name and
  100.x address to the dev certificate, turns the gateway on bound to the Tailscale address, waits up to
  `MeshServeWaitSeconds` for the daemon to start it, and writes its `https://100.x:port` URL and pin on its own row
  (`Term/TermTailscale.cs` asks the local tailscaled through its CLI). `orchestrator mesh join [--again]` refreshes that
  row, writes a fresh nonce on it, and for every other member with a gateway mints it a peer key and calls its
  `POST /mesh/join` (`GatewayMesh.cs`), TLS-pinned with the pin from that member's own row, within `MeshJoinTimeoutSeconds`.
  The member checks `tailscale whois` puts the caller under its own Tailscale user, then runs the hidden
  `orchestrator mesh admit` (the gateway has no database connection), which checks the nonce against the caller's row
  within `MeshJoinNonceMinutes`, mints a key back and keeps the caller as a peer remote; the joiner keeps the member the
  same way. Members already kept as peers are skipped unless `--again`; a refused join revokes the fresh key.
- **Remove and immediate revocation (M.ORCH-T2591).** `orchestrator mesh remove <machine>` deletes its row, calls
  `POST /mesh/remove` on every peer remote (owner or peer token only; that gateway revokes the key and drops the remote),
  does the same here, and drops `mesh_<machine>` through `tailscale ssh root@<Server>` or prints the T-SQL. A peer token
  carries its peer's name (`TermGatewayTokenPayload.Peer`), and every request and open stream checks that peer still has a
  live key, so a removed machine is cut off on its next request.
- **Pairing on its own (M.ORCH-T2592).** The daemon's `MeshLeases.Pairer`, every `MeshPairCheckSeconds` (a Vault setting,
  default 300) on a background task, reads `mesh_members`, logs each member quiet past `MeshPeerStaleSeconds` ("LAPTOP
  unreachable since 14:02") and its return, and, once this machine's own row carries its gateway URL, runs the same
  `MeshJoin.PairAsync` as `orchestrator mesh join` for every live member not yet kept as a peer remote. A refusal is logged
  once per distinct problem; the next look tries again.
  When `mesh.transport` includes the MindAttic transport, live members with no gateway URL (under `mindattic`, every live
  member) are kept by their roster NodeId instead, with no `/mesh/join` call (M.ORCH-T5188, mesh-transport.md 12.1).
- **Row ownership and single-use nonces (M.ORCH-T2600).** `Mesh/MeshOwners.cs` adds `dbo.mesh_caller()`
  (`ORIGINAL_LOGIN()`, or since schema version 19 the node a hub's Gateway runs a call for, M.ORCH-T5166), `dbo.mesh_caller_is_admin()` (sysadmin or database owner) and the triggers `mesh_members_owner`,
  `mesh_burn_owner` and `mesh_logins_owner`, each made only when missing and run with every schema check. Another login
  may only set `join_nonce` and `join_nonce_at` to null on a row. `MeshMembers.SpendNonce` checks the nonce in constant time
  and clears it with a conditional update; `MeshJoin.Admit` spends it last, after every other check, and may then replace
  the caller's key. `PairAsync` writes a fresh nonce for each peer. The pairer pairs on its own only with members whose
  name sorts above this machine's, or that stayed unpaired `MeshPairYieldSeconds` (a Vault setting, default 900). The
  rig login `mesh_snowcrash` keeps writing the `snowcrash` rows. Tests (`MeshOwnersTests`) run as one SQL login that owns
  its throwaway database, so they swap the two caller functions for a session value to stand in for other machines.
- **Least-privilege node logins (M.ORCH-T2604).** `Mesh/MeshSchema.cs` holds the mesh database's whole schema as one
  idempotent script (claims, members, burn, logins, the shared organization tables, `MeshOwners`' functions and triggers,
  then the `mesh_schema` version row, `MeshSchema.Version`). Every mesh class opens through `MeshSchema.Ensure`, which
  asks one question per process (the version, and whether this login may change the schema) and runs the script only
  when the database is behind and the login is its owner (a test's throwaway `MindAttic.Mesh.Test.<guid>`, whose maker
  owns it through `dbcreator`, so tests are unaffected); a login with data rights only gets a `MeshSchemaException`
  naming setup-node. The hidden `orchestrator mesh schema --print` writes the script; `--check` exits 2 when the schema
  is behind or this machine's login is still `db_owner`. setup-node.ps1's `Ensure-MeshSchema`, after the apps are
  installed, runs `--check` and, when due, sends `USE [MindAttic.Mesh]` + the script + the login's rights through the
  same Tailscale SSH and owner-only temp-file path as `Ensure-NodeLogin` (no password on any command line), and drops
  `db_owner` from a login made before. In `MindAttic.Tickets` node logins get the same data rights plus `VIEW
  DEFINITION` (the tickets CLI's one-question schema check must see every table, index and trigger) and `VIEW CHANGE
  TRACKING` on `dbo` (its incremental copy). The tickets CLI does no DDL on open while its schema is current; a Tickets
  schema upgrade, a repo rename and an ID reassignment (they lift foreign-key checks and a guard trigger) need the
  owner's connection, filed in MindAttic.Tickets for the same `--print` owner step.
- **Self-healing re-pair (M.ORCH-T2602).** The Team Wall's `GatewayClient` runs in the dashboard, not the daemon, so when
  a peer answers 401 to this machine's peer key at `/auth/token` it records the peer (once per refusal in a row) in the
  machine-local state row `mesh-refused-peers` (`MeshJoin.NoteRefused`, volatile, never in the dump). The daemon's
  `Pairer` reads it on each pass, drops each refused peer from the remotes it hands `PairAsync` so a fresh single-use
  nonce goes out, and starts that pairing itself whatever the names sort as (only the refused side knows its key is
  dead). It re-pairs one peer at most once per `MeshRepairMinutes` (a Vault setting, default 30), and clears the peer
  from the row once paired; the peer's `Admit` replaces the key it held on the valid nonce.
- **Settings saves keep peer remotes (M.ORCH-T2603).** `JsonStore.UpdateSettings` changes the settings as they read inside
  one write transaction, as `MeshJoin.Keep` does. The dashboard's theme, sidebar layout and workspace folder, `orchestrator
  gateway`, `gateway remote add|remove`, `mesh serve`, `mesh remove`, `orchestrator settings`, the budget options, the API
  credit and `MachineSetup`'s connect and host steps all go through it, changing only their own fields, so none saves a
  copy read earlier over a peer remote the pairer or `mesh admit` kept meanwhile.
- **Lost peer on every dashboard (M.ORCH-T2567).** `Mesh/MeshPeers.cs` reads members, lapsed claims and `recovered_at` in one
  go on the database clock. The Team Wall reads it off the UI thread on each refresh: an unreachable gateway keeps the tiles
  it had, greyed and paused, labelled "LAPTOP unreachable since 14:02" (its mesh heartbeat, or when the wall first lost it),
  and they go live again on the first look that reaches it. The header lists lost members no gateway here shows, and each
  orphaned claim with when it requeues (the later of expiry and `recovered_at`, plus `ClaimOrphanGraceMinutes`).
- **Version skew (M.ORCH-T2568).** `TermGateway.MeshProtocol` (1) is in `/health` and on `mesh_members`; `Mesh/MeshCompat.cs`
  takes the mesh's protocol as the newest a member seen within `MeshPeerStaleSeconds` speaks. A machine behind it gets no
  claims (`MeshClaims.Claim` refuses with "LAPTOP needs update", before any row is touched); `/mesh/join` admits and
  `PairAsync` pairs only on one protocol; `MeshBurn.Read` leaves out rows of machines on another protocol, so pacing never
  sums across a skew. Watch and interact are untouched. Every Team Wall shows "LAPTOP needs update" on that machine's chip.

- **Cluster-wide pacing (M.ORCH-T2570, M.ORCH-T2571, M.ORCH-T2572).** `Mesh/MeshBurn.cs` creates `mesh_burn` and, on a
  background pass started from the pace tick, publishes this machine's row per login (newest meter reading, tokens per
  minute, running subagents, demand = subagents plus active CLIs) and reads every machine's rows on the database clock.
  `Mesh/MeshPace.cs` is the pure math: rows older than `MeshPaceStaleSeconds` (default 120) are ignored, the newest
  reading from any machine is merged into the login's reading, `Pacer` runs on the summed subagents, and the allowance is
  split by demand with largest remainders, ties by machine id. Each peer writes its own share to `rl-status.json`. With
  this machine's read older than `MeshPaceStaleSeconds` it paces alone: allowance divided by the machines last seen on the
  login, stopped short of each cutoff (only the weekly one for Ultra) by the margin `MeshPace.Margin` derives per window
  from each machine's peak burn (M.ORCH-T2636; the keeper tracks the peaks, floor `MeshOfflinePaceMarginPercent` 3, cap
  `MeshOfflinePaceMarginMaxPercent` 15). The usage report's notes carry each login's cluster total, every machine's share
  and the derived margins. No mesh config: nothing changes.

- **Logins per machine (M.ORCH-T2593).** `Mesh/MeshLogins.cs` creates `mesh_logins` (machine, login, signed_in, published)
  and the daemon (`MeshLogins.Keeper`, every `ClaimLeaseMinutes / 3` on a background task) replaces this machine's rows with
  every `~/.claude-accounts` login's email and whether its own member is signed in there. Only the email and the flag leave
  the machine; a test checks nothing else from the Claude home is sent. The dashboard's accounts panel reads every
  `MeshDashboardReadSeconds` (default 30) off the UI thread and shows the machine x login grid: "Signed in", a Sign in button
  for a login missing on this machine, and for one missing on another machine the command to run there. Each dashboard also
  writes its logins' names, usage and status onto its own rows (`PublishUsage`), and from schema v17 (M.ORCH-T5329) the plan
  each login's sign-in names (`plan_name`, "Team · Max"), so another node's Resources can list that machine's accounts by kind
  (Team seat, Max, Ultra, API key) beside its RAM and admission fits from `mesh_resources`.
- **Push and poll (M.ORCH-T2693).** The timed read above is the floor; peers also push. `Mesh/MeshPoker.cs` sends
  `POST /mesh/poke` `{ what: members|sessions|stats }` to every peer remote (one holding a sealed peer key) with this
  machine's peer token, fire-and-forget off the caller's thread: changes within `MeshPokeDebounceMs` gather into one poke,
  each peer gets `MeshPokeTimeoutSeconds`, and a failure is only logged. It is sent by the daemon when the app bus sees a
  hosted CLI start or end (`AppBusHub.TermSessionChanged`), by `orchestrator mesh join`/`remove` (which also tell this
  machine's own dashboards), and by whatever changes `broadcast.json` (`orchestrator broadcast`, the dashboard). The
  receiving gateway takes only a peer-scoped token, and puts a `mesh-poke` message (`Term/MeshPokeBus.cs`) on the daemon's
  inbox, which relays it like any other kind; each dashboard then calls `RequestMeshRefresh()` and reads at once. Nothing
  is kept: a poke is a hint to read, never the data, so a missed one costs only the wait for the next timed read.
- **Peers' CLIs as tabs (M.ORCH-T2694).** After each mesh read lands (timed or poked), the root dashboard's
  `MirrorPeerTabs` opens every running, non-menu CLI listed by an online mesh peer's gateway as a tab through
  `OpenPeerTab` (the "Open as a tab here" path, `TerminalsViewModel.OpenRemote` with `show: false`), gated by the Vault
  setting `MeshMirrorPeerTabs` (on). It closes the tabs it opened whose peer answers without the CLI, is lost, or left
  the mesh, and replaces a mirrored tab whose stream ended while the CLI still runs. A tab the person closes is kept
  shut by session key until the CLI is gone from its peer's list. Tabs opened by hand are never closed by the mirror.
- **Shared database unreachable (M.ORCH-T2566, reduced).** Claims are refused everywhere while it's down (`MeshLeases.Claim`
  and the lease pass), running work carries on, the daemon logs the outage once, and on recovery each machine renews its own
  claims and sets `recovered_at`, which the claim statement honours (no lapsed claim requeued before `ClaimOrphanGraceMinutes`
  after it). On a spoke in hub mode the same holds for an unreachable hub (M.ORCH-T5649). The dashboard's menu bar shows "Shared database unreachable since HH:MM - no new tickets" from its own
  background read. Backups: `tools/mesh-backup-pull.ps1` pulls both databases nightly, verified, kept `MeshBackupKeepDays`
  (default 14; M.ORCH-T2594). Not yet done: the Tickets CLI serving reads from its `data/Tickets.db` copy while the server
  is down (today it reads the copy only while it is known current, M.TIX-T734).
- **Agent directory, mesh mail and database registry tables (M.ORCH-T2716).** Schema version 5, an expand only (three new
  tables, each with its owner trigger; no older build writes them, so the triggers break nothing). `mesh_agents` (machine,
  session_id, agent_id, pid, product, folder, login, started_at, last_seen; key machine + session) is this machine's live
  CLIs as `MailTargets.Live` knows them: `Mesh/MeshAgents.cs`'s daemon keeper upserts them every `MeshAgentPublishSeconds`
  (Vault, default 30) and deletes its rows of CLIs that ended; `MeshAgents.List`, `ByAgent`, `ByFolder` and `BySession`
  read them. `mesh_mail` (id, from machine/agent/session, to machine and agent, session or folder, unit, body, created_at,
  delivered_at, delivered_to, read_at) is in `Mesh/MeshMail.cs`: the sender inserts as itself, only the recipient machine
  sets the receipts, and `MarkDelivered` changes a row only while `delivered_at` is null, so of two relays one wins.
  `mesh_databases` (name, host_machine, database_name, kind, updated_by, updated_at) is in `Mesh/MeshDatabases.cs`; a machine
  sets only the rows it hosts. All of it is inert until the owner applies the schema: below version 5 the keeper logs
  "mesh: agent directory waits for schema v5" once and writes nothing. Not yet done: the mail relay, `--machine` addressing
  and the `mail` poke kind (Wave 3), and `orchestrator db host`/`grant` (Wave 2 F3b).
- **Build table (M.ORCH-T2736, part of M.ORCH-T2735).** Schema version 6, an expand only: `mesh_builds` (machine, app,
  commit_sha, version_label, dirty, published_at, reported_at; key machine + app) with an owner trigger, so a machine
  writes only its own rows. `Mesh/MeshBuilds.cs` has `Report` (upsert this machine's row for an app), `List`, and the one
  shared rule: `Targets` picks each app's non-dirty build with the newest `published_at` (a dirty build is never a
  target), and `Behind` names the rows whose commit differs from it; a machine with no row for an app isn't behind on
  it. The commit is what "same build" means; the label is display only. Below version 6 nothing is reported or read.
- **Resources table (M.ORCH-T2771).** Schema version 7, an expand only: `mesh_resources` (machine, measured_at, ram_total,
  ram_free, cpu_percent, volumes JSON; key machine) with an owner trigger. Each node's daemon measures itself every
  `MeshResourcePublishSeconds` (Vault, default 30) and writes only its own row; `measured_at` is the database's clock.
  `Activity/DiskVolumes.cs` reads volumes: a letter whose DOS device target is `\??\<path>` (setup's legacy D: and R:,
  `subst`, a DefineDosDevice mapping) is an alias of the volume it lives on, never a drive, and letters with the same volume
  ID are one volume. `DiskWatch.LocalRoots` (the menu bar's drives and the v2 `mesh_machine_stats` row) uses the same fold.
  `mesh_machine_stats` stays until every node publishes `mesh_resources` (the contract step).
- **Account readings table (M.ORCH-T2812, M.ORCH-T2877).** Schema version 9, an expand only: `mesh_accounts` (machine,
  account, email, five_hour_percent, five_hour_reset, week_percent, week_reset, read_at, published; key machine + account)
  with an owner trigger, so a machine writes only its own readings. `Mesh/MeshAccounts.cs` has `Publish` (this machine's own
  local roster, never a merged one; a row only moves forward to a newer `read_at`) and `Read` (every node's rows). Each
  dashboard mesh read publishes and reads them, and the accounts panel loads `AccountRoster.Load(db, current, shared)`, whose
  `Merge` takes the newest reading of each account any node has, so a login's bars agree on every node. Below version 9
  nothing is published or read; outside a mesh the roster is the local one.
- **Shared databases on a Linux box or a Windows node, and moving them (M.ORCH-T2719).** `setup-node.ps1 -ServerKind
  Windows` (default `Linux`, unchanged): on the host node it runs the schema and login T-SQL locally as the SQL Server's
  sysadmin, opens TCP 1433 on the Tailscale adapter only (`enable-sql-tailnet.ps1`) and sets a ten-year self-signed RSA
  certificate for its tailnet name, both through one printed elevated command, and exports the public half; other nodes
  print a `-AddLogin mesh_<machine>=<salted hash>` command for the host (the password never leaves the node) and pin the
  exported certificate, received through Taildrop or `-ServerCertFile`. `tools/mesh-move.ps1 -From -To [-FromKind]
  [-ToKind] [-ReplaceExisting] [-WhatIf]` moves both databases together: preflight, source `READ_ONLY`, `COPY_ONLY`
  backups over the tailnet, restore, logins carried with their hashes and SIDs, per-table row counts compared before
  anything is repointed, this node repointed, restore epoch bumped through `orchestrator mesh restore-epoch --bump` (so
  `MarkRecovered` runs too, M.ORCH-T2720), the command for every other node and rollback notes printed.
  `orchestrator mesh repoint <server> [--address] [--cert]` (`Mesh/MeshRepoint.cs`) rewrites only the address in both
  `database.json` files and re-pins; the Orchestrator's own goes along when it names `MindAttic.Orchestrator.<machine>` on
  the mesh's server, unless the new server won't open that database (M.ORCH-T5218; `mesh-move.ps1` doesn't move it). Runbook: MESH_OPERATIONS.md "Moving the shared databases".
- **Backups of a Windows host (M.ORCH-T2720).** `tools/mesh-backup-log.ps1`, run on every node by the Scheduler jobs
  `Orchestrator.Mesh.BackupLog` (every 5 minutes) and `Orchestrator.Mesh.BackupFull` (nightly, `-Full`), does nothing
  unless `database.json` points at this node; there it keeps FULL recovery, backs the logs up every
  `meshLogBackupMinutes` and takes a nightly `COPY_ONLY` full, with Windows authentication, bounded command timeouts and
  `MeshBackupKeepDays` retention, into the Vault setting `MeshHostBackupFolder` (warned when on the data files' disk),
  writes per-table row counts after each log backup, and sends every new file to the other mesh members with
  `orchestrator mesh send` over the mesh link (M.ORCH-T5189; Taildrop only while `mesh.transport` is `tailscale`).
  `mesh-backup-pull.ps1` collects them with `orchestrator mesh collect` (or `tailscale file get`) when the source is a Windows node (`-SourceKind`), and
  `mesh-restore-test.ps1` compares against the host's counts file instead of the forced command. Runbook:
  MESH_OPERATIONS.md "When the shared databases are on a Windows node".
- **CLIs opened across nodes (M.ORCH-T3484).** `GET /sessions` lists each CLI's `askingText` while it asks (M.ORCH-T3496,
  from the hook's own data, M.ORCH-T3495) and `paced` with `pacedUntil` while the pace gate holds it (M.ORCH-T3515), both
  masked or left out as section k says. A CLI started through a peer's gateway passes the gates a local start
  naming its login does, its pace held afterwards rather than checked (M.ORCH-T3512, M.ORCH-T3514, M.ORCH-T3534,
  M.ORCH-T3550), and its answer is masked (M.ORCH-T3536). SideBar opens a peer's
  CLI in its own Windows Terminal window (`cmd.cli.focus`, M.ORCH-T5480; its tab, `cmd.mesh.openPeerTab`, M.ORCH-T4077, mirrored
  unasked, M.ORCH-T4181), leaves a peer's login "+ Add" off
  (a CLI starts from its machine's own UI, M.ORCH-T5010), lists waiting CLIs here and on every peer longest first
  (M.ORCH-T4055, M.ORCH-T3500) for its notices and Ctrl+J, and tiles every node's CLIs on the Team Wall (M.ORCH-T3738,
  M.ORCH-T4072). New CLI starts on this machine only (M.ORCH-T4891). The sidebar, tabs, wall and toasts draw the asking text,
  and the sidebar and tabs Held by pace (M.ORCH-T5008, M.ORCH-T5009). The WPF status strip and WPF wall (M.ORCH-T3497, M.ORCH-T3503 to M.ORCH-T3510) were won't do.

## Owner decisions (2026-12-02)

1. **The ticket database goes back on Hetzner, read/write from every computer.** In the owner's words: "Will need to put
   Tickets db back on Hetzner so it's read/write from every computer." Recorded as a shared SQL Server on a Hetzner box,
   reached only over Tailscale (the 100.x address, never the public internet). Consequences are worked through in a, d,
   f and g: the shared database, not the rig, is the single serialised writer for tickets and the mesh tables; there is
   no authority machine; pacing is computed identically on every peer; the Hetzner box and the link to it are the new
   single point of failure, covered by "database unreachable" behaviour and by backups with a tested restore. The
   owner rejected a Windows server at about $257 a month, so the recommended host is a Linux Cloud server with SQL
   Server Express (a, "Recommended host"). The owner then decided the host: Gadfly's existing Falkenstein box, shared (see the open questions below).
2. **Logins: every login on every machine.** All Team Premium seats and the Ultra login go on each machine. The owner
   signs each one in by hand on each machine the first time (`orchestrator login`). Credentials are never copied
   between machines, because copying Claude OAuth files risks refresh-token rotation signing the other machine out.
   **The org member list comes along by itself once the organization tables are in the shared set.** It is stored in
   the Orchestrator database, not in a file: the `members` table (M.ORCH-T670: email, name, role, tier, status), plus
   `organizations` and `org_members` (M.ORCH-T655), at OrchestratorDb.cs:456, :476 and :482. They are in the shared
   set (a), so a member added on any machine shows on every machine. A member whose login is not signed in on a
   machine still gets a Sign in tab there, as M.ORCH-T670 already does. The sign-in itself is per machine (the
   `accounts` table is local).
3. **Defaults kept as starting values, tuned once it runs.** Claim lease 10 minutes (`ClaimLeaseMinutes`), orphan
   grace 30 minutes (`ClaimOrphanGraceMinutes`), keyboard handoff 2 seconds (`InputHandoffSeconds`), offline pace
   margin 3 points (`MeshOfflinePaceMarginPercent`; since M.ORCH-T2636 the floor of a derived margin). All are Vault settings.
   **Changed 2026-12-05 (M.ORCH-T2804, approved by the owner):** the keyboard handoff gap now applies only when a
   member's viewer is involved; between the owner's own machines the keyboard passes on the first keystroke (c).

### New open questions

1. **Hetzner host: answered 2026-12-02.** The owner chose Gadfly's existing Falkenstein box and shares it ("pick the same
   location that gadfly is running off; share a server"). It is `mindattic-01`; see docs/MESH_OPERATIONS.md.
2. **Backup destination.** Is a nightly copy pulled to the rig over Tailscale enough, or should a second off-site copy
   (for example an owner-held cloud drive) be added? Hetzner's paid server backups are optional on top.
3. **Outage tolerance.** The design stops new claims everywhere when the box is unreachable. Is that acceptable for an
   outage of an hour or more, or does the owner want a warm second box? Not planned, because it costs a second server
   and replication.

## Hub model (owner, 2026-12-15)

Epic M.ORCH-T5153, recorded under M.ORCH-T5164. In the owner's terms: SnowCrash is the hub. A spoke (Omni now, rented
Linux boxes later) reads and writes shared data only through SnowCrash's Gateway API over the mesh link. It never uses SQL
port 1433 and never holds a SQL login of its own. Reach is outbound-only from both machines: the rendezvous and relay sit
on a public host the owner picks, and LAN direct discovery is the fast path when both are home. Tailscale stays the
fallback until the owner signs off.

- **The shared database stays the single serialised writer. It now sits behind the hub.** LFAM's "one serialised writer"
  and its fencing rules are unchanged. The hub's Gateway runs the same SQL, with the same database clock, generations and
  restore-epoch floor, on behalf of the spoke. The owner triggers keep enforcing own rows through the caller set in the
  connection's session context. This changes who connects, not what is serialised or fenced, so no LFAM rule changes. The
  LFAM topology text that has every node opening the store gains the hub as the only client. That is noted on the epic's
  LFAM docs task, and it is updated when the code lands.
- **Accepted constraint: Omni works only while SnowCrash is up.** While the hub is down, a spoke behaves as an
  unreachable database does today (M.ORCH-T2566). It takes no new claims, and it stops a held claim before its lease
  ends. The tickets CLI reads from its mirror. The prompt log spools.
- **The path is chosen by role and config, never by address.** The Vault settings are `MeshStoreAccess` (`sql`|`hub`,
  default `sql`) and `MeshHubMachine`. The hub itself always keeps its local SQL path.
- **The wire and every call site** are in [contracts/HUB_STORE.md](contracts/HUB_STORE.md). They are carried as `store.*` rpc
  methods on the link, with request ids, caps and the HTTPS fallback.
