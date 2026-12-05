# One app on many PCs: replicating dashboard UI state across the mesh (M.ORCH-T2914)

Status: research and recommended design, 2026-12-04. Nothing here is built. It serves the epic M.ORCH-T2912
("Mesh-wide synchronized UI"); the build steps in section 9 are task-sized and are not yet filed.

**The ask** (the owner, 2026-12-04): the Orchestrator must behave like ONE app running on two or more PCs at once over
Tailscale, in perfect sync, "like a multiplayer game". Every piece of dashboard UI state is shared and pushed live:
expand/collapse of nodes, logins and groups; user and login locks; tab names, colours and order; groups; pins and
filters; settings; banners and badges. The one thing local to each machine is which CLI is selected or open. The goal
behind it: as many CLIs as RAM and tokens allow, spread across PCs, every one shown and controlled from any dashboard.

**The answer in one paragraph.** Treat the shared SQL Server that the mesh already has (`MindAttic.Mesh`) as the
game's dedicated server. Put all shared UI state in one new table of keyed fields, each write stamped with a revision
number that the database hands out from one sequence, so the database alone defines the order of events, as Figma's
server does (Wallace, 2019). A field's value is a last-writer-wins register ordered by that revision, which makes the
whole table a map of registers that converges whatever order updates arrive in (Shapiro et al., 2011). Every write
carries a client-chosen operation id, so retries are harmless (Leach, 2017; Helland, 2012). Each dashboard keeps a
local replica plus a high-water mark; it applies its own edits at once (optimistically), pushes a "rev N" hint to its
peers over the gateway it already runs (first the existing `POST /mesh/poke`, later a WebSocket stream), and any node
catches up by reading `rev > watermark`, or the whole table after a restore. The 30-second poll stays as the floor,
because push is an optimisation over a poll that is always running (research log R3). Target: a local change looks
instant (under 100 ms) and appears on every other dashboard within about a second, p95 under 500 ms on a direct
tailnet path (Nielsen, 1993).

## 1. What the mesh has today (the ground the design stands on)

Read from `docs/MESH.md`, `docs/MESH_ARCHITECTURE.md`, `docs/app-bus.md`, `docs/TAILSCALE.md`, the gateway and
`Core/Mesh`, 2026-12-04.

- **Every machine is an equal peer** with its own daemon, CLIs, gateway and dashboard. They share one SQL Server
  instance holding `MindAttic.Tickets` and `MindAttic.Mesh`, by default on `mindattic-01` (a Linux box), reached by its
  tailnet name over pinned TLS with one SQL login per machine (`mesh_<machine>`, data rights only;
  `MESH_ARCHITECTURE.md` section a). It can be moved onto a node (`tools/mesh-move.ps1`).
- **That store is already a single serialised writer.** Claims are one conditional `UPDATE` on `mesh_claims`, timed by
  the database's own `SYSUTCDATETIME()`, fenced by a generation whose high 32 bits are a restore epoch kept in
  `mesh_meta` (`MeshClaims.cs`). No two machines' clocks are ever compared; `MeshClock.cs` only watches skew.
- **Some state is already shared**: the org tables (`organizations` with `Position`, `org_members`, `members`) live in
  the mesh database (`MeshOrgTables.cs`); `mesh_pins` (work placement, not UI) deliberately has no owner trigger so any
  machine may set any pin. Most other `mesh_*` tables are "publish my own row", guarded by owner triggers
  (`MeshOwners.cs`).
- **Push between machines is a data-less poke.** `MeshPoker.Poke(what)` gathers changes for `MeshPokeDebounceMs`
  (1000 ms), then `POST /mesh/poke {what}` (`members`, `sessions`, `stats`) to every remote with a sealed peer key; the
  receiving gateway drops a `mesh-poke` event on the local app bus and the dashboard calls `RequestMeshRefresh()`. A
  failed poke is only logged; the dashboard re-reads every `MeshDashboardReadSeconds` (30 s) anyway.
- **The gateway** is ASP.NET minimal API over HTTPS on 7443, bound to the 100.x address and loopback. Peers authenticate
  with `POST /auth/token {peerKey}` and get an HMAC-signed bearer token with scope `peer`; the client renews it itself
  (`GatewayClient.MintIfDueAsync`). The only streaming endpoint is the terminal WebSocket `GET /sessions/{id}/stream`.
  There is no SignalR. `GET /sessions` already returns each session's tab name and colour, and
  `PUT /sessions/{id}/tab` (M.ORCH-T2795) writes them into the host's `terms\<id>.pane` file: tab name and colour are
  already replicated, host-authoritative, by pull.
- **On one machine there is already a full-state push channel**: StateBus on the app bus (`Core/Status/StateBus.cs`)
  publishes the whole of `members`, `orgs`, `settings`, `pause`, `reminders` after each write, and the bus replays the
  latest of each kind to a new subscriber. That is snapshot-on-connect plus live stream, but it stops at the machine.
- **Where UI state lives now, all per machine:** sidebar expansion of peer logins in `MeshNodeExpansion`, an in-memory
  dictionary keyed `machine|login` whose comment already anticipates "a mesh-wide sync" (`Wpf/ViewModels/MeshSidebar.cs`);
  `SidebarPanelOrder` and `SidebarCollapsedPanels` in local settings; login locks in the local `state` row
  `login-locks` (`LoginLockBook`, `Core/Budget/LoginLock.cs`); tab `CustomName`, `CustomColor`, `TabColor`, `Order`,
  `Alias` in each host's `.pane` files; every other setting in the local `settings` row and the Vault settings file.
- **Durable cross-machine messages exist**: `mesh_mail`, exactly-once, polled every 15 s. Too slow for UI, but proof
  the store can carry a queue.
- **The acceptance tool exists**: `orchestrator mesh compare` captures each node's window over `/mesh/capture` and
  prints the mean pixel difference of the sidebars.

## 2. Findings: how others keep many clients in one state

### 2.1 Authority: dedicated server, peer-to-peer, or CRDT

Multiplayer games separate three strategies. Deterministic lockstep sends only inputs and needs every peer to compute
the same result; snapshot interpolation sends the authoritative state; state synchronisation sends both and tolerates
approximation (Fiedler, 2015a). The common client-server shape is an authoritative server whose state the clients
render, with each client applying its own input at once so it feels instant and accepting correction when the
server's state arrives (practice, not a cited claim; the Source-engine page that documents it was not reachable). A dashboard is the easy case of this: there is no physics to predict, only discrete edits, and almost no
two people edit the same field in the same second.

Collaborative software splits the same way. Operational transformation (Ellis & Gibbs, 1989) transforms concurrent
operations against each other so that replicas converge; it suits ordered text and is notoriously hard to get right for
anything else. CRDTs (Shapiro, Preguica, Baquero & Zawirski, 2011) define data types whose replicas converge without
coordination: state-based types merge by a join, operation-based types need causal delivery, and both give strong
eventual consistency. Automerge and Yjs are the production libraries: both are transport-agnostic (Automerge: it "does
not care about what kind of network you use"; Yjs: documents converge once all updates arrive, in any order), and both
are JavaScript or Rust first, with no maintained .NET implementation found. Automerge resolves concurrent writes to one
map key by a deterministic last-writer-wins on its internal operation id (counter plus actor) and keeps the losing
values available as conflicts. The local-first essay (Kleppmann, Wiggins, van Hardenberg & McGranaghan, 2019) argues
for CRDTs because they keep the primary copy on the device and work offline; it notes that the residual conflicts are
concurrent changes to the same property of the same object.

The most directly relevant engineering account is Figma's (Wallace, 2019). Figma rejected OT ("Since Figma isn't a text
editor, we didn't need the power of OTs") and took inspiration from CRDTs without being one: because it has a central
server, "the server can define the order of events", so no timestamps are needed. Its state is a map of objects to
properties, conflicts are resolved per property by last writer wins at the server, edits to different properties never
conflict, list order uses fractional indexing, clients apply their own edits at once and ignore server updates to a
property that still has an unacknowledged local edit (to stop flicker), and a client that was offline downloads a fresh
copy on reconnect and re-applies its offline edits on top.

**Finding A.** For a small, discrete, rarely contended UI state with an always-present central store, a
server-ordered per-field LWW map (the Figma model) gives CRDT-like convergence with none of the CRDT machinery. A CRDT
library earns its cost only where peers must edit while partitioned from every server and merge later, or where
values are text that two people type into at once. Neither is true of a dashboard whose shared store is already the
mesh's single writer.

### 2.2 Ordering and clocks

Lamport (1978) showed that a logical counter, advanced on every event and every received message, orders events
consistently with causality without synchronised clocks. Vector clocks (Fidge, 1988; Mattern, 1989) detect concurrency
exactly at the cost of one entry per process. Hybrid logical clocks (Kulkarni, Demirbas, Madappa, Avva & Leone, 2014)
pair the largest physical time seen with a small counter: they respect causality like a Lamport clock, stay within the
clock uncertainty of physical time, and fit a 64-bit timestamp (48 bits of time, 16 of counter), which makes them a
practical timestamp for stores that accept writes in more than one place.

All three exist to order writes made at different places without a common arbiter. The mesh has a common arbiter: the
database. A `SEQUENCE` read inside the write transaction gives a total order that is consistent with commit order, and
the restore epoch in `mesh_meta` already distinguishes "before" and "after" a restore.

**Finding B.** Use the database's sequence as the clock (a Lamport clock with one process). Wall-clock time
(`SYSUTCDATETIME()`) is stored for people and latency metrics only, never compared to decide a winner. HLCs become
necessary only if UI writes ever have to be accepted by more than one store (a multi-primary future), and the field to
add then is an HLC beside the revision, not a replacement for it.

### 2.3 Snapshot plus delta, acknowledgement and catch-up

Game netcode encodes each snapshot as a delta against a baseline the receiver has acknowledged; in steady state the
baseline is about one round trip old, and before any ack the sender encodes against a state both sides know (Fiedler,
2015b). State synchronisation tags every packet with a sequence number so loss, duplication and reordering are visible,
and a priority accumulator spends limited bandwidth on what matters most first (Fiedler, 2015a). Event sourcing keeps
every change as an ordered event so that state can be rebuilt, queried at a past time and replayed, with snapshots to
avoid replaying from the beginning (Fowler, 2005). SignalR's stateful reconnect (.NET 8 and later) is the same idea in
a transport: both ends buffer (100,000 bytes by default) and acknowledge messages, and replay what was sent while the
connection was down (Microsoft, n.d.).

**Finding C.** The replica's high-water mark is the acknowledged baseline. Catch-up after any gap is "rows with
`rev > watermark`"; a restore epoch change, or a watermark the store no longer knows, forces a full snapshot. Because
the table holds one row per key (the latest value, tombstones for deletes), it is a compacted log: snapshot and delta
are the same query with different watermarks.

### 2.4 Idempotency, sequence numbers and acks

An operation that may be retried must be safe to apply twice. Helland (2012) treats idempotence as the property that
makes at-least-once messaging tolerable; Stripe's API makes it concrete with a client-generated key sent with each
request, so that a retry after a lost reply returns the first result instead of acting again, and with exponential
backoff plus jitter so retrying clients do not stampede a recovering server (Leach, 2017).

**Finding D.** Every UI write carries an `op_id` (a GUID made by the writer) with a unique index; a replayed write
returns the revision it already got. Applying a received row is idempotent by construction: a replica keeps a key's
row only if its `rev` is higher than the one it has. That rule makes delivery order, duplicates and the path a row
arrived by (push, poke-then-read, poll) irrelevant to the result.

### 2.5 Push transports over a WireGuard tailnet

- **WebSocket** (Fette & Melnikov, 2011, RFC 6455) gives a full-duplex channel over one TCP connection, ordered within
  the connection, with Ping/Pong control frames usable as keepalives. It says nothing about what happens across a
  reconnect: replay and catch-up are the application's job.
- **SignalR** layers hubs, keepalive (15 s ping, 30 s timeout by default), automatic reconnect and, optionally,
  stateful reconnect with acknowledged replay on top of WebSockets (Microsoft, n.d.). It would be a new dependency in
  a gateway that today uses plain minimal-API routes and one raw WebSocket.
- **gRPC streaming** guarantees order within one call; in a bidirectional stream each direction keeps its own order
  (gRPC Authors, n.d.). It needs HTTP/2 and protobuf contracts the gateway does not have.
- **Tailscale** gives every device a WireGuard tunnel to every other (Donenfeld, 2017) and a stable name under MagicDNS
  (`machine.tailnet.ts.net`; Tailscale, n.d.-b). Most connections are direct after NAT traversal; when hard NAT or a
  firewall prevents it, traffic goes through a peer relay or, failing that, a DERP relay chosen for low latency, still
  end-to-end encrypted (Anderson, 2020; Tailscale, n.d.-a). A relayed path adds latency, not failure, and every mesh
  protocol is TCP (research log M3: the laptop sat behind a relay while a commercial VPN was on).

**Finding E.** The tailnet already gives encryption and identity at the network layer, and the gateway already gives
per-peer tokens. The cheapest correct push is a hint (`rev N`) over the existing poke route, with the data read from
the store; the low-latency push is a gateway WebSocket that carries the row itself. Either way the payload rides the
existing peer token on 7443. SignalR's stateful reconnect is unnecessary because the store, not the socket, is the
replay buffer.

### 2.6 Interest management and presence

Massively multiplayer games send each client only the updates relevant to it; Boulanger, Kienzle and Verbrugge (2006)
compared interest-management algorithms in a real game and found cheap tile-based filtering close to ideal visibility
filtering, with obstacle-aware filtering cutting update messages by up to a factor of six. The dashboard's whole shared
state is a few hundred rows, so every node can subscribe to all of it; interest management matters only when org
members on other people's machines (the hub-and-spoke work, `docs/research/hub-and-spoke.md`) must not see one
another's rows, and then it is a filter on the key's scope. Presence (who is looking at what) is ephemeral state;
the design below keeps it out of the replicated store and lets it expire with the connection. Here, which CLI a dashboard has open
stays local by the owner's rule; showing *that* another dashboard has it open is presence, and must never be confused
with the selection itself.

### 2.7 Latency budget

The classic limits are 0.1 s for a response to feel instantaneous, 1 s for the user's flow of thought to stay
uninterrupted, and 10 s for attention (Nielsen, 1993, after Miller, 1968 and Card et al., 1991). A dashboard edit must
therefore be shown locally within 0.1 s (optimistic apply), and arrive on a second dashboard well inside 1 s, which is
the epic's acceptance figure. Over a tailnet the propagation path is: a write to the store (one round trip on a pooled
connection), then a push to each peer (one round trip on a direct path, more through DERP), then, with a hint-only
poke, a read from the store (another round trip). With today's 1000 ms poke debounce, the debounce alone would spend
the budget; UI pushes must not wait behind it.

## 3. The recommended design

### 3.1 Shape: the store is the dedicated server

Shared UI state is **server-authoritative in the mesh database**, ordered by the database, delivered by push hints,
read and caught up from the store. No dashboard is the host; no election is needed (two-node election is the consensus
problem the mesh already avoids, `MESH_ARCHITECTURE.md` section a). A dashboard that cannot reach the store keeps
working on its replica and queues its edits (section 6).

### 3.2 The shared state model

One table in `MindAttic.Mesh` (schema version 10, gated by `MeshSchema.Has("ui_state", 10)`, applied by the owner as
today):

```sql
CREATE SEQUENCE mesh_ui_rev AS bigint START WITH 1 INCREMENT BY 1 CACHE 50;

CREATE TABLE mesh_ui_state (
    scope      nvarchar(32)   NOT NULL,  -- 'owner' today; an org id for hub-and-spoke later (interest filter)
    k          nvarchar(400)  NOT NULL,  -- the field's path, see below
    v          nvarchar(max)  NULL,      -- JSON value; NULL with deleted=1 is a tombstone
    deleted    bit            NOT NULL DEFAULT 0,
    rev        bigint         NOT NULL,  -- NEXT VALUE FOR mesh_ui_rev, taken in the write's transaction
    op_id      uniqueidentifier NOT NULL,-- writer's idempotency key
    set_by     nvarchar(64)   NOT NULL,  -- machine (ORIGINAL_LOGIN()) and, in v, nothing else implied
    set_by_ui  nvarchar(128)  NULL,      -- login/email of the person, for "changed by" tooltips
    set_at     datetime2(3)   NOT NULL DEFAULT SYSUTCDATETIME(), -- display and latency metrics only
    CONSTRAINT pk_mesh_ui_state PRIMARY KEY (scope, k)
);
CREATE UNIQUE INDEX ux_mesh_ui_state_op  ON mesh_ui_state(op_id);
CREATE INDEX        ix_mesh_ui_state_rev ON mesh_ui_state(rev) INCLUDE (scope, k);
```

No owner trigger: like `mesh_pins`, any machine may set any shared UI field. `set_by` is checked against
`ORIGINAL_LOGIN()` by a trigger so it cannot be forged. `op_id` uniqueness covers the latest write per key; a small
`mesh_ui_ops_seen(op_id, rev, at)` table, pruned after 7 days, records recent op ids so a retried write that was
already superseded is still recognised.

**Keys are paths, one field per row**, so that edits to different fields never conflict (Figma's per-property rule):

| Key pattern | Value | Replaces |
|---|---|---|
| `sidebar/expand/{machine}\|{login}` | `true`/`false` | `MeshNodeExpansion` (in memory) |
| `sidebar/expand-node/{machine}` | `true`/`false` | per-peer pane expansion (cf. M.ORCH-T2908) |
| `sidebar/panel/{panel}/collapsed` | `true`/`false` | `SidebarCollapsedPanels` |
| `sidebar/panel/{panel}/order` | fractional index string | `SidebarPanelOrder` |
| `login/{email}/lock` | lock object (`LoginLock` JSON) | `state` row `login-locks` |
| `tab/{sessionId}/name`, `/color`, `/tabcolor`, `/alias`, `/order` | string; order is a fractional index | `.pane` `CustomName` etc. |
| `group/{groupId}/name`, `/color`, `/order`, `/collapsed`, `/members/{x}` | per field | local groups |
| `setting/{Name}` | JSON of the setting | shared rows of `OrchestratorSettings` |
| `banner/{id}`, `badge/{target}/{kind}` | JSON | locally computed/dismissed banners and badges |

**Ordering** of tabs, groups and panels uses fractional indexing (Wallace, 2019): an item's `order` is a string that
sorts between its neighbours, so moving one item writes one row, and two concurrent moves of different items never
conflict. Concurrent moves of the same item resolve by LWW like any field. Ties between equal order strings (two items
inserted at the same spot at once) break by key.

**What is not in this table** (section 5): selection and anything ephemeral.

### 3.3 Write path and conflict rule

One stored procedure, `mesh_ui_set(@scope, @k, @v, @deleted, @op_id, @base_rev, @mode)`, in one transaction:

1. If `@op_id` is already in `mesh_ui_state` or `mesh_ui_ops_seen`, return that revision (idempotent retry).
2. Take `@rev = NEXT VALUE FOR mesh_ui_rev`.
3. `@mode = 'lww'` (the default, for live edits): `MERGE` the row unconditionally. The later commit wins; the database
   is the arbiter, so "later" means later in the database's serial order, not by anybody's wall clock.
4. `@mode = 'if-unchanged'` (for replayed offline edits, section 6): write only if the row's current `rev <=
   @base_rev` (nobody changed it since this writer last saw it); otherwise return `conflict` with the current row.
5. Insert into `mesh_ui_ops_seen`; return `@rev`.

This is a last-writer-wins register per key with a server-assigned timestamp, so the table is a state-based CRDT map
(Shapiro et al., 2011) in which the "merge" is "keep the higher `rev`": every replica that has seen the same set of
rows holds the same state, regardless of the order or number of times rows arrived. Automerge's choice (deterministic
LWW, losers kept) is matched by keeping the loser in `mesh_ui_ops_seen` for a "changed by laptop a moment ago" toast.

Login locks deserve one note: a lock here is a UI and policy setting ("do not dispatch to this login"), and LWW is right
for it. Anything that must happen at most once (a claim, a close, a commit lease) stays in `mesh_claims` with fencing;
this table never protects work.

### 3.4 Delta format on the wire

A row travels as one JSON object, the same shape whether it is pushed, read or snapshotted:

```json
{ "scope":"owner", "k":"sidebar/expand/laptop|ryan@example", "v":true, "deleted":false,
  "rev":18342, "by":"rig", "byUser":"ryan@...", "at":"2026-12-04T21:14:03.120Z", "op":"9b0c...e1" }
```

A batch is `{ "epoch": <mesh_meta restore epoch>, "from": <watermark>, "to": <max rev>, "rows": [ ... ] }`. A full
snapshot is the same with `"from": 0`. The replica's apply rule: if `epoch` differs from the replica's, discard the
replica and take a snapshot; otherwise for each row keep it if `rev > replica[k].rev`; then set the watermark to `to`.

### 3.5 Transport: the existing gateway and peer keys

**Stage 1 (hint push, no new endpoint).** After a successful `mesh_ui_set`, the writer calls the existing
`POST /mesh/poke` with `what = "ui"` and the new revision (`{what:"ui", rev:18342, epoch:E}`), over the existing peer
token, to every remote with a sealed peer key. UI pokes **skip the 1000 ms debounce** (they coalesce for at most 50 ms,
a new setting `MeshUiPokeCoalesceMs`) and are sent in parallel. The receiving gateway forwards the hint onto the local
app bus as a new kind `mesh-ui` (kept: the bus replays the latest to late subscribers), and the dashboard reads
`rev > watermark` from the store. Cost: three round trips (write, poke, read), comfortably inside a second on direct
paths.

**Stage 2 (row push).** A new gateway endpoint `GET /mesh/ui/stream` (WebSocket upgrade, peer-token auth exactly like
`/sessions/{id}/stream`) on 7443. Each node's gateway keeps one inbound subscription per peer dashboard and sends, for
every UI write made on that node, the row itself; the subscriber applies it at once by the rule of section 3.4. This
removes the read round trip (two round trips: write, push). On connect the client sends its `{epoch, watermark}` and
the server answers with a batch from the store before streaming, so connect and reconnect are the same code path as
catch-up. WebSocket Ping/Pong every 15 s with a 30 s timeout (the SignalR defaults, Microsoft, n.d.) detects a dead
peer; on loss the client falls back to stage 1 hints and the poll, and redials with jittered exponential backoff
(Leach, 2017).

**Always: the floor.** `MeshTick` already reads the store every 30 s; it also reads `rev > watermark` (a single indexed
range query, usually empty). Push makes sync fast; the poll makes it certain.

The local machine uses the same path: the dashboard and daemon on one machine see each other's UI writes through
StateBus-style publication on the app bus, so a write made by the CLI (`orchestrator ui set ...`) shows up too.

### 3.6 The local replica and optimistic apply

Each dashboard holds the replica in memory and persists it (rows, `epoch`, `watermark`, and an outbox of unacknowledged
ops) in the local `orchestrator.db` `state` row `mesh-ui`, so a restart starts from the last known state, then catches
up. A local edit:

1. updates the replica and the UI at once, marked pending with its `op_id`;
2. is appended to the outbox and sent through `mesh_ui_set`;
3. on success, the pending mark clears and the row's `rev` is recorded;
4. while a key has a pending local op, incoming rows for that key with a lower `rev` than the eventual ack are not
   shown, so the value does not flicker back (Wallace, 2019); if the ack never comes, the outbox retries with backoff.

The daemon reads the same replica for the fields it acts on (login locks, settings), so dispatch on every node follows
the shared lock without a dashboard open.

## 4. Clocks and conflict rules, summarised

- **Order:** `mesh_ui_rev`, a database sequence; one process, so a Lamport clock with no merge step. Wall time is for
  display and metrics.
- **Conflict:** per-field LWW by `rev`. Different fields never conflict. List order by fractional index, so moves of
  different items never conflict.
- **Offline edits:** replayed `if-unchanged` against the `rev` the writer last saw; if another node changed the field
  meanwhile, the newer online value stands and the user is told ("not applied: changed on laptop at 21:14").
- **Restore or move of the store:** the sequence may rewind; the restore epoch in `mesh_meta` (already bumped by restore
  and by `mesh-move`, `MeshClaims.cs`, M.ORCH-T2719) changes, and every replica takes a full snapshot. The outbox's
  pending ops are then replayed `if-unchanged`.
- **No HLC now.** Add one beside `rev` only if a second writable store ever exists.

## 5. What stays local to each machine

- **The selected or open CLI** (the owner's rule), including which tabs are open in this window and the active one, and
  "open here" choices. A peer CLI mirrored as a local tab (`MeshMirrorPeerTabs`) shares its *name, colour and order*
  with every node (they are `tab/{sessionId}/...` keys), but whether it is open and focused is local.
- **Ephemeral view state:** scroll positions, hover, keyboard focus, half-typed text in a box, drag in progress, the
  window's size, position, monitor and DPI, and the phone layout the dashboard pivots to over RDP
  (`project_phone_access_is_rdp`).
- **Machine facts and secrets:** paths, ports, the gateway signing key, sealed peer keys, the SQL login, Vault keys,
  per-machine resource thresholds. These settings are marked with a `[MachineLocal]` attribute; every other setting is
  shared by default (a setting the owner changes on one PC should change on all of them).
- **Presence** is shared but not state: each dashboard publishes `{machine, openSessionIds, focusedSessionId}` over the
  stream (stage 2) or a `mesh_presence` row with a 60 s expiry (stage 1), so other dashboards can mark "open on rig".
  It is never persisted as anyone's selection and expires with the connection.

## 6. Failure modes

| Failure | What happens | Recovery |
|---|---|---|
| Store unreachable from one node | Its edits apply locally and wait in the outbox; it shows a "shared UI offline" badge; others are unaffected | On reconnect: catch up (`rev > watermark`), then replay the outbox `if-unchanged` |
| Store down for everyone | Every dashboard keeps its replica and its own edits; nodes diverge visibly but do not lose edits | As above, per node; LWW by replay order where untouched, newer online value where changed |
| Store restored from backup / moved | Revisions rewind; epoch changes | Full snapshot on epoch change; outbox replay |
| Peer gateway down or asleep (laptop lid) | Pushes to it fail and are dropped (logged, like pokes today) | It catches up on wake from the store; nothing is buffered for it |
| Push lost or reordered | Irrelevant to the result (max-`rev` rule) | Next push, read or poll fills the gap |
| Duplicate write (lost reply, retry) | `op_id` returns the first revision | None needed |
| DERP-relayed path | Higher latency, same correctness | Shows in the latency metric; `mesh doctor` can flag a node that is relayed |
| Clock skew between PCs | No effect on order (database sequence) | `MeshClock` still warns past 5 s for other uses |
| Version skew (one node not yet upgraded) | Old dashboards ignore `mesh-ui`; their local state is not shared | Gate the UI on schema 10 plus `TermGateway.MeshProtocol` 2; `mesh handshake` checks both |
| Hot key fight (two people toggle at once) | Last commit wins on all nodes within a second; the loser sees a toast | By design |
| Table growth | One row per key; tombstones pruned after 30 days if no replica's watermark is older | Snapshot on a replica older than the prune horizon |

## 7. Latency target and how to measure it

- **Local edit visible:** under 100 ms (optimistic apply; no network on the path).
- **Seen on every other dashboard:** p50 under 250 ms, p95 under 500 ms on a direct tailnet path, under 1 s on a
  DERP-relayed path; never worse than 30 s (the poll).
- **Instrument it:** each applied row logs `now - set_at` (both read from the store's clock at write and the local
  clock at apply, corrected by `MeshClock`'s measured offset), plus the path it came by (push, hint, poll). `mesh doctor`
  reports p50/p95 per peer. The epic's acceptance (`orchestrator mesh compare` reads identical sidebars, a change shows
  within a second) becomes a scripted check: set a key on node A, poll node B's replica, assert within 1 s, then
  compare captures.

## 8. Alternatives considered

- **A CRDT library (Automerge or Yjs) carried over the gateway.** Rejected for now: no maintained .NET implementation
  was found, the state is not text, and the mesh is never without a central store for long. It is the right move only
  if dashboards must edit shared UI fully offline from the store and merge later without the `if-unchanged` rule.
- **One dashboard as the authoritative host.** Rejected: needs leader election between peers, which with two nodes
  cannot tell a sleeping laptop from a partition (the reason the mesh has a database at all).
- **Event log table (append every op, fold on read).** Not needed: per-key LWW with one row per key is the compacted
  form of that log. An append-only audit table can be added later for "history of this tab's name" without changing the
  protocol.
- **SignalR or gRPC.** Rejected for now: new dependencies and contracts for something a WebSocket route plus the store
  already does; SignalR's stateful reconnect duplicates the store's replay.
- **MindAttic.Relay (NATS + JetStream, planned, not built).** A durable stream with replay would serve as the push and
  catch-up channel in one. If Relay is built, the row format of section 3.4 can be published on a subject unchanged; the
  store stays the authority.
- **Database change notification (query notifications or change tracking).** Not pursued: it would tie the design to
  SQL Server features on a Linux Express instance and still need a channel to every dashboard; the push hint is simpler.

## 9. Incremental migration plan (task-sized steps, in order)

Each step is one level:task ticket under M.ORCH-T2912, lands on its own, and leaves the app working.

1. **Schema v10.** `mesh_ui_rev`, `mesh_ui_state`, `mesh_ui_ops_seen`, the `set_by` trigger and `mesh_ui_set`
   procedure in `MeshSchema.cs`; `MeshSchema.Version = 10`; owner applies via setup-node. No callers yet.
2. **Core store.** `Core/Mesh/MeshUiState.cs`: `Set`, `SetIfUnchanged`, `Since(epoch, rev)`, `Snapshot()`, the row
   type and the max-`rev` apply rule, with unit tests that shuffle, duplicate and drop rows and assert convergence.
3. **Local replica and outbox.** `MeshUiReplica` persisted in the `state` row `mesh-ui`; optimistic apply with pending
   marks; outbox retry with jittered backoff; epoch-change snapshot. `orchestrator ui get|set|list` CLI for testing.
4. **Hint push.** `POST /mesh/poke` accepts `what="ui"` with `rev` and `epoch`; `MeshPoker` sends UI pokes without the
   1000 ms debounce (`MeshUiPokeCoalesceMs`, default 50); gateway raises `mesh-ui` on the app bus; dashboard and daemon
   catch up on it; `MeshTick` also reads `rev > watermark`.
5. **First field: sidebar expansion.** `MeshNodeExpansion` reads and writes `sidebar/expand/...` and
   `sidebar/expand-node/...` through the replica (the hook its comment anticipates). Fold in M.ORCH-T2908.
6. **Sidebar panels.** `SidebarPanelOrder` (as fractional indexes) and `SidebarCollapsedPanels` move to
   `sidebar/panel/...`; local settings keep a migrated copy for one release, then drop it.
7. **Login and user locks.** `LoginLockBook` becomes a view over `login/{email}/lock`; the daemon's dispatch reads the
   replica; first run seeds the table from each machine's local book (union, later lock wins).
8. **Tabs.** `tab/{sessionId}/name|color|tabcolor|alias|order` become shared keys; `PUT /sessions/{id}/tab` writes them;
   the host keeps writing the `.pane` file as a cache so a CLI without the mesh still has its name; order by fractional
   index across all PCs' tabs.
9. **Groups, banners, badges.** Each UI collection that a person can change moves to its key family, one ticket per
   collection.
10. **Settings.** Add `[MachineLocal]` to the machine-only settings; the settings modal and `orchestrator settings set`
    write shared ones to `setting/{Name}`; the local `settings` row becomes the cache for those. Audit the list with the
    owner before turning it on.
11. **Row push stream.** `GET /mesh/ui/stream` WebSocket with connect-time catch-up, Ping/Pong, backoff and fallback to
    hints; `TermGateway.MeshProtocol = 2`; `mesh handshake` checks it.
12. **Presence.** "Open on {machine}" markers from the stream (or `mesh_presence` with expiry); never stored as a
    selection.
13. **Measure and accept.** Latency logging and `mesh doctor` p50/p95; a scripted `mesh compare` acceptance (set on A,
    assert on B within 1 s, identical sidebar captures); update `docs/MESH.md` and `docs/MESH_ARCHITECTURE.md`.

## References

Each entry says how it was read for this note: **text** (the page itself was read), **summary** (read through a
fetching tool's summary of the page), or **record** (bibliographic record checked on Crossref; the paper was not
opened). Paper PDFs could not be text-extracted in this pass.

- Anderson, D. (2020, August 21). *How NAT traversal works.* Tailscale. https://tailscale.com/blog/how-nat-traversal-works (cited as in the dissertation's ledger; not re-read).
- Boulanger, J.-S., Kienzle, J., & Verbrugge, C. (2006). Comparing interest management algorithms for massively multiplayer games. *NetGames '06*. https://doi.org/10.1145/1230040.1230069 (record and search abstract).
- Card, S. K., Robertson, G. G., & Mackinlay, J. D. (1991), and Miller, R. B. (1968): cited through Nielsen (1993), not read.
- Donenfeld, J. A. (2017). WireGuard: Next generation kernel network tunnel. *NDSS 2017.* https://doi.org/10.14722/ndss.2017.23160 (as in the dissertation's ledger).
- Ellis, C. A., & Gibbs, S. J. (1989). Concurrency control in groupware systems. *SIGMOD '89*, 399-407. https://doi.org/10.1145/67544.66963 (record).
- Fette, I., & Melnikov, A. (2011). *The WebSocket Protocol* (RFC 6455). https://www.rfc-editor.org/rfc/rfc6455 (summary).
- Fidge, C. J. (1988). Timestamps in message-passing systems that preserve the partial ordering. *11th Australian Computer Science Conference*, 56-66 (not retrieved; standard attribution).
- Fiedler, G. (2015a, January 5). *State synchronization.* Gaffer On Games. https://gafferongames.com/post/state_synchronization/ (summary).
- Fiedler, G. (2015b, January 4). *Snapshot compression.* Gaffer On Games. https://gafferongames.com/post/snapshot_compression/ (summary).
- Fowler, M. (2005, December 12). *Event sourcing.* https://martinfowler.com/eaaDev/EventSourcing.html (summary).
- gRPC Authors. (n.d.). *Core concepts, architecture and lifecycle.* https://grpc.io/docs/what-is-grpc/core-concepts/ (summary).
- Helland, P. (2012). Idempotence is not a medical condition. *ACM Queue, 10*(4), 30-46. https://doi.org/10.1145/2181796.2187821 (record).
- Kleppmann, M., Wiggins, A., van Hardenberg, P., & McGranaghan, M. (2019). Local-first software: You own your data, in spite of the cloud. *Onward! 2019*, 154-178. https://doi.org/10.1145/3359591.3359737 (summary of the web version).
- Kulkarni, S. S., Demirbas, M., Madappa, D., Avva, B., & Leone, M. (2014). Logical physical clocks. *OPODIS 2014*, LNCS, 17-32. https://doi.org/10.1007/978-3-319-14472-6_2 (record; claims from Demirbas's summary, https://muratbuffalo.blogspot.com/2014/07/hybrid-logical-clocks.html).
- Lamport, L. (1978). Time, clocks, and the ordering of events in a distributed system. *CACM, 21*(7), 558-565. https://doi.org/10.1145/359545.359563 (record).
- Leach, B. (2017, February 22). *Designing robust and predictable APIs with idempotency.* Stripe. https://stripe.com/blog/idempotency (summary).
- Mattern, F. (1989). Virtual time and global states of distributed systems. In *Parallel and Distributed Algorithms*, 215-226. North-Holland (not retrieved; standard attribution).
- Microsoft. (n.d.). *ASP.NET Core SignalR configuration.* Microsoft Learn. https://learn.microsoft.com/en-us/aspnet/core/signalr/configuration (text).
- Automerge. (n.d.). *Welcome to Automerge* and *Conflicts.* https://automerge.org/docs/hello/, https://automerge.org/docs/reference/documents/conflicts/ (summary).
- Nielsen, J. (1993). *Response times: The 3 important limits.* Nielsen Norman Group. https://www.nngroup.com/articles/response-times-3-important-limits/ (summary).
- Shapiro, M., Preguica, N., Baquero, C., & Zawirski, M. (2011). Conflict-free replicated data types. *SSS 2011*, LNCS 6976, 386-400. https://doi.org/10.1007/978-3-642-24550-3_29 (record; the publisher and HAL pages refused automated reading).
- Tailscale. (n.d.-a). *DERP servers.* https://tailscale.com/kb/1232/derp-servers (summary).
- Tailscale. (n.d.-b). *MagicDNS.* https://tailscale.com/kb/1081/magicdns (summary).
- Wallace, E. (2019, October 16). *How Figma's multiplayer technology works.* Figma. https://www.figma.com/blog/how-figmas-multiplayer-technology-works/ (summary).
- Yjs. (n.d.). *Introduction.* https://docs.yjs.dev/ (summary).

Not reached: Valve's *Source Multiplayer Networking* page refused automated access (HTTP 403), so Source-engine tick
and interpolation figures are not cited.
