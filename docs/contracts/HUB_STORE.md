# Contract: the hub store API

M.ORCH-T5164, part of story M.ORCH-T5161, feature M.ORCH-T5160, epic M.ORCH-T5153.

Owner decision 2026-12-15: SnowCrash is the hub. A spoke (Omni now, rented boxes later) reads and writes shared data only
through the hub's Gateway over the mesh link. A spoke never opens SQL port 1433 and never holds a SQL login. The hub keeps
talking to its own local SQL Server directly, as it does today. The decision record is in
[MESH_ARCHITECTURE.md](../MESH_ARCHITECTURE.md), "Hub model (owner, 2026-12-15)". The link it rides is
[MESH_TRANSPORT.md](MESH_TRANSPORT.md).

This page is the wire and the rules. It maps every SQL call a node makes today to one hub operation, with its params, its
answer, its errors and who may call it. A change here is a protocol change. It bumps `store/<n>` in the `store.hello`
answer, and a spoke refuses a hub whose major version differs from its own.

## 1. Decisions

1. **Carrier: rpc methods on the link's existing `rpc` channel kind, named `store.*`.** It is not a new channel kind.
   `PeerRpc.Register` already gives each handler the NodeId the link authenticated (`channel.PeerNodeId`), so the caller
   never says who it is. The Gateway already registers its rpc methods this way (`GatewayPeerRpc.cs`). An rpc channel
   carries one call, so concurrent calls open concurrent channels, capped per link by `MeshChannelsPerLink`. Every
   operation is coarse: one call does one whole unit of work, such as a fenced claim, a keeper's whole publish or a batch
   of activity rows. A chatty per-row protocol would multiply round trips over the relay. The change feeds (`ui.since`,
   `tickets.changes`) are polled calls, not streams. The existing `ui-live` stream stays as the low-latency poke.
2. **Process: the hub's Gateway runs the SQL.** It already owns the link manager and its channels. The daemon is not
   exposed to peers, and adding a hop to it would buy nothing. The Gateway opens a local Windows-auth connection to the hub's
   own SQL Server, as `MeshDbShare.LocalConnection` does, and runs the same Core code a node runs today (`SqlMeshStore`,
   below). So the SQL, the transactions and the database clock are unchanged. Only the machine that issues them changes.
3. **Ownership: a per-NodeId rule enforced by the hub, and still by the database.** The hub maps the link's NodeId to its
   roster machine, and a revoked or unknown NodeId is refused. Every write takes `machine` from that mapping. A `machine` in
   a write's params, or in one of its `rows[]`, that names another node is refused on every path (link, HTTPS, local
   route); a `holder` or `from_machine` is ignored. The owner triggers (M.ORCH-T2600, `MeshOwners.cs`) keep
   working: before it runs a spoke's call, the Gateway sets
   `sp_set_session_context @key=N'mesh.caller', @value=N'mesh_<machine>', @read_only=1` on the connection. Schema
   version 19 makes `dbo.mesh_caller()` answer `SESSION_CONTEXT(N'mesh.caller')` when the login is the administrator, and
   `ORIGINAL_LOGIN()` otherwise (any login may set its own session context, so a node's own is never believed), and makes
   `dbo.mesh_caller_is_admin()` false whenever that key is set. The Gateway's Windows login is the database owner, so
   without this every trigger would wave the hub through. The tables the triggers don't guard today (`mesh_claims`,
   `mesh_pins`, `mesh_state`, `mesh_meta`, the org tables, and DELETE on `mesh_members`) get their rule in the handler,
   listed per operation below.
4. **Request ids.** Every write operation takes a `requestId` (a GUID the caller makes once and reuses on retry). The hub
   keeps `mesh_hub_requests(request_id PK, node_id, op, answer, at)`. A repeated id from the same NodeId gets the stored
   answer back and does no work. The same id from a different NodeId, or for another op, is refused with `conflict`.
   The Gateway keeps every answer in memory, and those of a durable operation (tickets `new`, `note` and `close`, `store.org.write`, and pins `set` and `clear`) in the
   table too, so they outlive its restart. Rows older than
   `MeshHubRequestKeepMinutes` are pruned. Claims also pass the id as today's `request_id`. Mail uses it as the message
   id, so a retried insert lands once, and refuses a repeated id whose params differ with `conflict`
   (`HubStoreOp.SameParams`). Tickets `new` and `close` use the table. Upserts that are already idempotent (the
   keepers' publishes, `ui.set` by `op_id`) still take an id, but the hub need not store their answers.
5. **Caps and rate limits** are Vault settings. Each node checks them on its own side (ORCH-LAW-5):

   | Setting | Default | Range | What it limits |
   |---|---|---|---|
   | `MeshStoreAccess` | `sql` | `sql`, `hub` | this node's data path; `hub` makes it a spoke |
   | `MeshHubMachine` | empty | roster machine name | the hub's roster machine; the node it names keeps `sql` whatever `MeshStoreAccess` says |
   | `MeshHubMaxRequestKb` | 256 | 16 to `MeshChannelMessageKb` | one call's params; bigger is refused with `too-large` before any SQL |
   | `MeshHubMaxBatchRows` | 500 | 1 to 5000 | rows in one batch (publishes, `activity.append`, `ui.flush`) |
   | `MeshHubCallsPerMinute` | 600 | 10 to 10000 | calls per caller NodeId per minute; over it the call gets `busy` with a retry-after |
   | `MeshHubCallTimeoutSeconds` | 15 | 2 to 120 | the spoke's wait for one answer, and the hub's SQL command timeout for it |
   | `MeshHubRequestKeepMinutes` | 60 | 5 to 1440 | how long a request id's answer is kept |

   The node picks its path from these settings, that is, from its role and config. It never picks it from an IP range or an
   address.
6. **HTTPS fallback while Tailscale is kept** (M.ORCH-T5167). The same handlers are served at `POST /mesh/hub/{op}` on the
   hub Gateway's HTTPS (`GatewayHubHttp`), for a peer-scope token only. `{op}` is the method without its `store.`:
   `store.members.read` is `POST /mesh/hub/members.read`. The body is the params object. The roster node of the token's
   machine stands in for the link NodeId, and the call then runs through the same `GatewayHubStore.CallAsync`, so every
   check and the audit line are the same. A machine the roster names no node or several for is `refused` before that,
   with no audit line. A member's own machine has no peer-scope token ([GATEWAY_SCOPES.md](GATEWAY_SCOPES.md), M.ORCH-T5004), so it
   reaches the hub over its mesh link only.

   The answer is 200 with the method's result, or `{ code, error, retryAfterMs }`: 403 `refused`, 413 `too-large`,
   429 `busy`, 503 `unavailable`, 409 for the rest. These have no `code`: 401 with no valid token, 403 for a token that
   isn't a peer's, 400 for a body that isn't a JSON object, 404 for an unknown op or a node with no mesh links, and 500.
   The spoke reads an answer with no `code` as `unavailable`.

   On the spoke, `HubUrlFallback` wraps the link call that `HubMeshStore` makes. It tries the link first. Only under
   `mesh.transport=both`, when there is no link or it drops, does it post to the hub's recorded Tailscale URL, with the
   same request id. An answer or refusal the hub gave over the link is never asked again there. Under `both` the spoke's
   Gateway logs one line per call, never its params: `hub store call: <method> over the mesh link`, or
   `hub store call: <method> over the hub's URL, since its link didn't carry it`. The route and the fallback are removed
   when the owner signs off the cut-over.
7. **Hub down.** The constraint is accepted: a spoke works only while the hub is up. While it can't reach the hub, a spoke
   does what an unreachable database does today (M.ORCH-T2566):
   - It takes no new claims.
   - A held claim is kept only to the end of its lease. A holder that can't renew stops before the lease ends, so it can't
     act on a lease another node may take.
   - `may-close` refuses.
   - The keepers skip their publish and retry on their next pass.
   - UI writes stay in their local replica and flush later by `op_id`.
   - Mail has no outbox. It is sent again under its id `MeshClaimRetries` times, then `orchestrator tell` says "Not sent", or "Not
     confirmed" when the hub was asked and never answered. Receipts wait for the relay's next pass.
   - The tickets CLI reads from its SQLite mirror and refuses writes, naming the hub.
   - The prompt log spools to `spool.jsonl` and drains on the next call that reaches the hub.
   - `mesh doctor` reports `hub unreachable` with the path it tried.

## 2. Envelope

A call is JSON-RPC 2.0 on the `rpc` channel, method `store.<op>`. Params are a JSON object. Each node checks the size
against `MeshHubMaxRequestKb` on its side of the link.

Errors come in `error.data.code`, with the JSON-RPC code -32000:

| code | meaning | what the spoke does |
|---|---|---|
| `refused` | the caller may not do this (revoked, not on the roster, another node's row, an admin op) | stops; doesn't retry |
| `fenced` | a stale generation or someone else's claim | treats it as losing the lease |
| `conflict` | a request id already used by another node | makes a new id; this is a bug |
| `too-large` | over the request or batch cap | splits the batch, or drops it with one log line |
| `busy` | over the call rate; `retryAfterMs` given | waits, then retries with the same id |
| `schema` | the hub's schema version isn't this build's | stops writes; doctor names both versions |
| `unavailable` | the hub's SQL is down | as hub down (decision 7) |

The hub writes one audit line per write call: time, NodeId, machine, op, request id, and outcome. It never writes payloads,
ticket text, mail bodies or prompt content to the audit.

## 3. Operations

"Caller" is the roster machine of the link's NodeId. "Own" means the rows whose machine column is the caller.

### Session and schema

| op | params | answer | who | replaces |
|---|---|---|---|---|
| `store.hello` | `{ build, store }` | `{ store, schema, hubMachine, dbNow }` | any member | first `Open()`; `MeshSchema.Read` |
| `store.schema` | `{}` | `{ version, current }` | any member | `MeshSchema.Read`. A spoke never calls `MeshSchema.Ensure`: the hub runs Ensure once at Gateway start, so no DDL ever runs on a spoke's behalf. |
| `store.now` | `{}` | `{ dbNow }` | any member | `MeshMembers.DbNow` |

### Claims and leases (M.ORCH-T5168)

All of these run `MeshClaims` on the hub, unchanged: the database clock `SYSUTCDATETIME()`, `generation` with the
restore-epoch floor, and the grace rule. `holder` is always the caller.

| op | params | answer | who | replaces |
|---|---|---|---|---|
| `store.claim` | `{ requestId, ticket, repo, cli, session, login, protocol }` | `Grant` | any member; a kept node only for its org's repos | `MeshClaims.Claim`, `MeshLeases.Claim`, `MeshLeases.TakeDumpCommit` |
| `store.renew` | `{ requestId, ticket, generation }` | `{ ok }` | the holder | `MeshClaims.Renew` |
| `store.release` | `{ requestId, ticket, generation }` | `{ ok }` | the holder | `MeshClaims.Release`, `MeshLeases.ReleaseDumpCommit` |
| `store.mayClose` | `{ ticket, generation }` | `{ ok }` | the holder | `MeshClaims.MayClose` |
| `store.closeRefusal` | `{ ticket, session }` | `{ refusal, unlessCliGone?, granted? }` | any member | `MeshClaims.CloseRefusal` |
| `store.claims.read` | `{ what: epoch \| heldHere \| holder \| newestProtocol, ticket?, freshSec? }` | the same answers as today | any member; `heldHere` is the caller's own rows | `Epoch`, `HeldHere`, `Holder`, `NewestProtocol` |
| `store.heartbeat` | `{ requestId, version, protocol, displayName?, runtimeId? }`, the caller's own facts | `{}` | own row | `MeshClaims.Heartbeat`, the keeper's `Pass` |
| `store.recovered` | `{ requestId }` | `{}` | own node only | `MeshClaims.MarkRecovered` |

`protocol` is the caller's own mesh protocol: the skew guard judges the spoke, not the hub. The lease and the grace are the hub's
settings. The hub can't see a spoke's processes, so a `refusal` with `unlessCliGone` (a pid on the caller's machine) counts only
while that CLI still runs there, which the spoke judges against `granted`. `claims.read` answers `{ epoch, changed }`, `{ held[] }`,
`{ holder }` (null when never claimed) or `{ protocol }`. An answer missing its field is `unavailable` to the spoke, never a grant.
`IMeshStore.Claims` holds these operations (M.ORCH-T5660, `GatewayHubClaims`); `MeshLeases.For`
gives the daemon's keeper, the held-claim release, the `dump_commit` lease, `orchestrator claim`, `next --claim` and `may-close` this
node's claims (`INodeClaims`, M.ORCH-T5649): `HubClaims` on a spoke, `MeshClaims` on SQL elsewhere. Only `unavailable` is an outage to
the keeper, which later sets `recovered_at`. `may-close` exits 3 on any hub error, which the commit gate fails closed on.

`BumpEpoch` is not served: it belongs to the hub's restore runbook and runs on the hub's CLI. The Tickets
`MeshDumpLease` grants at generation 0, while `MeshClaims` uses the epoch floor. In hub mode it goes through `store.claim`
with the dump key, so the floor applies; the Tickets side is M.TIX-T1045.

### Node rows (M.ORCH-T5169)

Each publish replaces the caller's own rows in one transaction, as today. A read returns every node's rows.

| op | params | answer | who | replaces |
|---|---|---|---|---|
| `store.members.serve` | `{ requestId, url, pin }` | `{}` | own row | `MeshMembers.Serve` |
| `store.members.nonce` | `{ requestId }` | `{ nonce }` | own row | `MeshMembers.NewJoinNonce`. The nonce is returned to the caller and never logged. |
| `store.members.nonceMatches` | `{ machine, nonce, windowSec }` | `{ ok }` | any member | `NonceMatches` |
| `store.members.spendNonce` | `{ requestId, machine, nonce, windowSec }` | `{ ok }` | any member; clears only the nonce | `SpendNonce` |
| `store.members.read` | `{ machine? }` | rows | any member | `Find`, `List` |
| `store.agents.publish` | `{ requestId, upsert[], delete[] }` | `{ sessions }`: the caller's session ids after it, null under schema 5 | own rows | `MeshAgents.Publish`, `Keeper.Pass` |
| `store.agents.read` | `{ by: all \| agent \| folder \| session, key?, machine? }` | rows | any member | `List`, `ByAgent`, `ByFolder`, `BySession` |
| `store.accounts.publish` / `.read` | `{ requestId, rows[] }` / `{}` | `{ ok }` / rows | own rows / any member | `MeshAccounts.Publish`, `Read` |
| `store.builds.report` / `.read` | `{ requestId, app, commit, label, dirty, at }` / `{}` | `{ ok }` / rows | own row / any member | `MeshBuilds.Report`, `List` |
| `store.burn.publishAndRead` | `{ requestId, rows[], protocol }` | snapshot with `dbNow` | own rows | `MeshBurn.PublishAndRead`, `Keeper.Pass` |
| `store.burn.read` | `{ protocol }` | rows with `dbNow` | any member | `MeshBurn.Read` |
| `store.logins.publish` | `{ requestId, rows[], rosterSeconds }` | `{}` | own rows | `MeshLogins.Publish`, `Keeper.Pass` |
| `store.logins.usage` | `{ requestId, rows[] }` | `{ ok }` | own rows | `MeshLogins.PublishUsage` |
| `store.logins.read` | `{}` | rows | any member | `MeshLogins.Read` |
| `store.stats.publish` / `.read` | `{ requestId, drives[], ramUsed, ramTotal }` / `{}` | `{ ok }` / rows | own row / any member | `MeshStats` |
| `store.resources.publish` / `.read` | `{ requestId, reading }` / `{}` | `{ ok }` / rows | own row / any member | `MeshResources` and its `PeersFor` |
| `store.peers.read` | `{}` | `MeshPeers` snapshot | any member | `MeshPeers.Read`: one call for the combined read |

The accounts, builds and burn rows are served by `GatewayHubNodeRows` (M.ORCH-T5604). Burn's `protocol` is the caller's own mesh
protocol: machines on another one are left out of its answer, judged for the spoke and not the hub.

It serves the logins, agents, resources and stats rows too (M.ORCH-T5605). `rosterSeconds` is the caller's `MeshPeerStaleSeconds`: a
login its dashboard published usage for within it stays as a signed-out roster row. The agents keeper makes one call a pass: it
deletes the sessions of the last answer that no CLI runs any more, so the first pass after a daemon start deletes none.

The members' gateway columns and nonces, `store.now` and `store.peers.read` are served by `GatewayHubMembers` (M.ORCH-T5606).
`spendNonce` is the one write whose `machine` may be another node's: the owner trigger lets it clear that row's nonce and nothing
else. A repeated `nonce` request id gets the first nonce, kept in the hub Gateway's memory only. The hub builds the
`store.peers.read` snapshot with the caller as `self`, by the hub's own `MeshPeerStaleSeconds` and `ClaimOrphanGraceMinutes`, since
it is the hub that frees a claim.

`MeshMembers.Remove` is not served to spokes. Removing a member is the owner's act on the hub (`orchestrator mesh remove`
there); on a spoke the command says so and changes nothing. This closes the gap where any login could delete any member row.

### Mail, pins, pushes (M.ORCH-T5170)

| op | params | answer | who | replaces |
|---|---|---|---|---|
| `store.mail.send` | `{ requestId, to, toAgent?, toSession?, toFolder?, fromAgent, fromSession?, unit?, body }` | `{ id = requestId }` | sender = caller | `MeshMail.Send`. The id is the message's primary key, so a retry lands once, after a Gateway restart too. |
| `store.mail.undelivered` | `{ max, after?: { createdUtc, id } }` | `{ messages, more }`, the caller's own, oldest first | recipient | `Undelivered`, `MeshMailRelay.Pass`'s reads |
| `store.mail.find` | `{ id }` | `{ message }`, null when there is none or the caller is neither end | its sender or recipient | `Find` |
| `store.mail.delivered` / `.read` | `{ requestId, id, to }` / `{ requestId, id }` | `{ ok }`, false when it isn't the caller's or is already set | the recipient; only while unset | `MarkDelivered`, `MarkRead` |
| `store.pins.set` / `.clear` | `{ requestId, target, machine, login, hard, forMin }` / `{ requestId, target }` | Pin / `{ ok }`, false when it had none | any of the owner's own nodes, for any pin; a kept node none | `MeshPins.Set`, `Clear` |
| `store.pins.read` | `{ what: all \| present }` | `{ pins }` / `{ machines, signedIn }` | any member; a kept node only its org's repos' pins | `All`, `Present`, and `PinOf` and `ElsewhereFor`, which the spoke works out from them |
| `store.pushes.record` | `{ requestId, event }`, the event as [REPO_PUSHED.md](REPO_PUSHED.md) has it | `{ ok }`, false on a schema without the table | the owner's own nodes, own rows; idempotent on `event_id`. A kept node none | `MeshRepoPushes.Record` |
| `store.pushes.latest` | `{ after?: { repo, branch } }` | `{ events, more }`, the newest of each repo and branch, by repo and branch | any member; a kept node only its org's repos' | `MeshRepoPushes.Latest` |

**Mail** is served by `GatewayHubMail` (M.ORCH-T5711):

- The same id with other content, or another sender's id, is `conflict`.
- `to` is one machine the signed roster names as the owner's own. There is no send to every machine, and any other name is
  `refused`.
- A kept node is refused every `store.mail.*` op, and so is mail to one: a message names an agent, a session or a folder, and
  nothing ties those to a keeper's org. When the hub can't tell whose the caller is, the call is `unavailable`. The node refuses
  itself too (`NodeOwnership`).
- One `undelivered` answer holds at most `MeshHubMaxBatchRows` messages and half of `MeshHubMaxRequestKb`, one message at least. The
  spoke asks on from the last one while `more`. A body holds 8000 characters.

**Pins** are served by `GatewayHubPins` (M.ORCH-T5712), which holds their rule, since `mesh_pins` has no owner trigger:

- A kept node sets and clears no pins, its org's repos' included. A pin keeps every other machine and login off a repo and
  clearing one lets them back, so either would steer the owner's own. `MemberNodeScope` doesn't list the two ops, and the hub and the
  node itself refuse them too.
- A kept node reads the pins of the repos someone mapped to its keeper's org (`RepoOrgs`), a ticket's pin by the repo the ticket is
  in. A repo no one mapped is left out, unlike for the tickets below, and so is everything else, without saying so. `present` names
  only the machines and logins that could work those pins. When the keeper is in no org the read is `refused`, and when the hub can't
  read the roster, the orgs, the settings or the tickets it is `unavailable`.
- `set_by` is the caller. `machine` in a set is who the work goes to, so it may name any machine.
- Set and clear keep their answer in `mesh_hub_requests` in the same transaction as the change. So a retry, after a Gateway crash too,
  gets the first answer and never clears a newer pin or brings back a cleared one. Of two different requests the later one to run wins.
- An answer over `MeshHubMaxRequestKb` is `too-large`, never cut short: a pin left out would read as work open to anyone.
- While the hub can't answer, a spoke's selection takes no pins into account, as with a database it can't reach; the claim checks them on
  the hub.

**Repo pushes** are served by `GatewayHubPushes` (M.ORCH-T5713):

- A kept node records none, its org's repos' included. Every node whose checkout is behind a recorded push pulls that repo or marks the
  checkout stale, and only a branch's newest is read, so a forged one would send the owner's machines pulling or hide the real pushes.
  `MemberNodeScope` doesn't list the op, and the hub and the node itself refuse it too.
- A kept node reads the pushes of the repos someone mapped to its keeper's org, everything else left out without saying so. The map has
  only a repo's name, so a name recorded under two owners is left out too. The refusals are the pins' own.
- The newest is by `pushedAt`, not by when the row landed, so a late or retried record never passes a newer push. A `pushedAt` ahead of
  the hub's clock is taken as now, and one over 30 days old is `refused`.
- One `latest` answer holds at most `MeshHubMaxBatchRows` events and half of `MeshHubMaxRequestKb`, one at least. The spoke asks on from
  the last one while `more`.
- No `git push` waits on this: only GitHub's webhook pushes are recorded, by the daemon, after GitHub has its answer and the peers were
  told. While the hub can't take one, `RepoPushRecorder` warns in the log, keeps each branch's newest and tries it each data sync pass.
  They are in memory, so a daemon that stops first logs the ones the hub never got.

### UI state, org tables, databases (M.ORCH-T5171)

**Choice:** `SqlReplicaSync` goes through the store, `IMeshStore.Ui*`. It does not force `replica.sync=peer` on a spoke,
so the replica code has one path and peer sync stays the low-latency extra it is today. `mesh_ui_set` and its `op_id`
dedup run on the hub unchanged, and the `set_by` trigger stamps the caller through the session context.

| op | params | answer | who | replaces |
|---|---|---|---|---|
| `store.ui.flush` | `{ rows[] }`, each `{ key, value, mode: lww \| ifUnchanged, rev?, opId }` | `Result` per row | any member; `set_by` = caller | `MeshUiState.Set`, `Delete`, `SetIfUnchanged`, `SqlReplicaSync.Flush` |
| `store.ui.since` | `{ epoch, rev }` | changes, `epoch`, `snapshot?` | any member | `Epoch`, `Snapshot`, `Since`, `SqlReplicaSync.CatchUp` |
| `store.org.snapshot` | `{}` | `{ schema, members, organizations, org_members, agents, mesh_members }`, each table its rows as the database has them, columns by name. `agents` is null under schema 11; `mesh_members` has the dump's columns only. Over `MeshHubMaxRequestKb` it is `too-large`, never cut short. | any member | the reads behind `MeshOrgTables.Open`, and the dump's. The read seeds nothing. On a spoke `MemberRoster.Load`, `OrgStore.LoadOrgs`, `AgentBook.Find` and `All` and `OrchestratorDb.WriteSharedDump` read it (`OrchestratorDb.SharedSnapshot`, M.ORCH-T5667); with `agents` null the agents are the machine's own store's. |
| `store.org.write` | `{ requestId, verb, row }`, the verbs below | `{ ok, changed, row }`: whether anything changed, and the row as it is now, null once removed | the owner's own nodes only; a kept node is refused | the org writes under `MeshOrgTables.Lock`, which the hub takes (`MeshOrgWrites`, M.ORCH-T5651) |
| `store.databases.read` | `{ requireSchema }` | rows | any member | `MeshDatabases.List` |
| `store.databases.upsert` | `{ requestId, name, db, kind, host }` | `{}` | own host, or a paired node's `remote` row, as the trigger says | `MeshDatabases.Upsert` |

`store.org.write`'s verbs, each one transaction under the lock with its checks made there, by the code the hub's own commands use:

| verb | `row` | refused when | replaces |
|---|---|---|---|
| `member.add` | `{ email, name?, alias?, role, tier, status? }` | already a member, or its name, initials, email or alias is another's | `MemberRoster.Add` |
| `member.set` | `{ email, name?, alias?, role?, tier?, status?, seat?, unique? }`; one left out stays, an empty `name` or `alias` is cleared | not a member, or with `unique` a new name or alias that is another's | `MemberRoster.Set`, `Sync`, `MigrateDisabled` |
| `member.remove` | `{ email }` | | `MemberRoster.Remove` |
| `org.set` | `{ id, name, position }`, added or replaced | no id or name | `OrgStore.SaveOrg` |
| `org.remove` | `{ id }`; its logins go back to the default org | the default org | `OrgStore.RemoveOrg` |
| `orgMember.set` | `{ orgId, person, login, provider? }` | no such org, or no person | `OrgStore.SetMember` |
| `orgMember.remove` | `{ provider?, login }` | | `OrgStore.RemoveMember` |
| `agent.set` | `{ role, owner, runtime?, unit?, id? }` adds one; `{ id, state }` moves one | the id is taken; no such agent, or its state can't move there | `AgentBook.New`, `SetState` |

- On a spoke `MemberRoster`, `OrgStore` and `AgentBook` send these through `OrchestratorDb.HubWrite` (M.ORCH-T5652), each once: what the
  hub refuses or can't answer is said, never retried, and `WriteShared` and `WriteAgentsIf` are refused there before any SQL. `Sync` asks
  only for a change the snapshot shows is due. The spoke then rewrites its own dump from the snapshot.
- `refused` carries the words the same command says on the hub. A column the verb doesn't take is `refused`, before any SQL. The
  times in a row are the hub's. Removing what isn't there is `changed: false`.
- Its answers are kept in `mesh_hub_requests`, since a retried `agent.set` with no `id` would add a second agent.
- `busy` when the lock stays taken past its timeout; `schema` for `agent.set` under schema 11, where each machine keeps its own agents,
  and for a `seat` of false under schema 18.
- A kept node is told by its roster entry's `Keeper`. While the hub can't read its roster the write is `unavailable`, never taken as the
  owner's. A **rented** node has no mark on the roster yet, so it isn't told from the owner's own and is not refused: M.ORCH-T5673.

### Tickets (M.ORCH-T5173, Tickets side M.TIX-T1045)

The hub's Gateway runs the Tickets library against its own `MindAttic.Tickets` database (`GatewayHubTickets`, M.ORCH-T5598).
The tickets CLI on a spoke is a separate process with no link, so it calls them through `POST /mesh/hub-call`.

| op | params | answer | who |
|---|---|---|---|
| `store.tickets.list` | `{ repo?, status?, type?, since?, label?, query?, skip?, limit? }` | `{ tickets, next }` | any member; a kept node only for its org's repos (below) |
| `store.tickets.queue` | `{ repo?, agent?, skip?, limit? }` | `{ tickets, next }` | as above |
| `store.tickets.show` | `{ id }` | the ticket with its notes and history | as above |
| `store.tickets.new` | `{ requestId, repo, type, summary, ref?, name?, description?, parent?, level?, approved?, labels[]? }` | the ticket | as above |
| `store.tickets.note` | `{ requestId, id, markdown, author? }`, the author the caller's machine unless given | the ticket | as above |
| `store.tickets.link` | `{ requestId, id, kind, to, note?, remove? }` | the ticket | as above |
| `store.tickets.level`, `.priority` | `{ requestId, id, level }`, `{ requestId, id, priority, cascade? }` | the ticket | as above |
| `store.tickets.label`, `.describe` | `{ requestId, id, add[]?, remove[]? }`, `{ requestId, id, text \| clear }` | the ticket | as above |
| `store.tickets.close` | `{ requestId, id, ref, session }` | the ticket | as above. The hub runs the close and `MeshFence.CheckSql` in one transaction across the two databases on one instance, so a close is always fenced on the hub. Today a spoke on a different instance only warns. |
| `store.tickets.changes` | `{ since, mark?, after?, limit? }` | `{ version, next, tickets }`, for the spoke's SQLite mirror | as above |

An operation refuses any param it doesn't name, so none of the CLI's options (`--root` among them) can be passed; a value is
only data. A ticket in `list` and `queue` has the fields of the CLI's `--json`. `next` is the `skip` of the next page, null on
the last. A page holds at most `MeshHubMaxBatchRows` tickets and stays under `MeshHubMaxRequestKb`. A ticket too big for that
loses its oldest history, then its oldest notes, and has `truncated: true`.

A **kept node** (its roster entry names a `Keeper`; docs/MESH_ARCHITECTURE.md section l) is answered as though only its keeper's
org's repos existed (`GatewayHubTicketScope`, M.ORCH-T5661), by the rule dispatch uses (`OrgRouting`): a repo no org names, and a
keeper no org names, are the default org's.
- Another org's ticket is in no list, queue or feed, nor in a ticket's `requires`, `links`, `parent`, `epic` or `history`. The queue's
  `weight`, `why` and order count only the node's own tickets. A milestone spans repos, so a kept node never sees one. Text people
  wrote (a summary, description, ref or note) is given as written, even where it names another org's ticket.
- An `id`, `parent`, `to`, `repo` or "blocked by" in a new summary that is another org's is `refused` in the same words as one that
  doesn't exist. A `cascade` passes over other orgs' tickets.
- While the hub can't read its roster, orgs or settings, the call is `unavailable`, never answered unfiltered.

No roster entry has a `Keeper` until a member's machine can join (M.ORCH-T5002), so every node is the owner's own today.

A `changes` version is SQL Server's change-tracking version, so a note alone is a change too (M.ORCH-T5662). Each ticket comes
with its notes and history. A `since` of 0, or one that change tracking no longer goes back to, gets every ticket. While `next`
isn't null, the spoke asks again with the same `since`, `mark` set to the first answer's `version` and `after` to `next`; it keeps
`version` once the last page is in. `next` is the feed's own cursor, only ever sent back as it came. A page ends early once it has
taken half of `MeshHubCallTimeoutSeconds`, so it can be short or empty while `next` still isn't null. On a store kept in SQLite
alone the version is the newest `ticket_events` number, and a note, which records no event, isn't shown.

A spoke never runs Tickets DDL, test-database drops or `CREATE DATABASE`.

### Activity (M.ORCH-T5174, Agency side MAT-T685)

| op | params | answer | who |
|---|---|---|---|
| `store.activity.append` | `{ requestId, rows[] }`, each `{ rowId, receivedAtUtc, project, cwd, sessionId, content }` | `{ accepted }` | any member; rows are stamped with the caller's machine |

The hub inserts into `ClaudeActivity.dbo.UserInputLog` through its own Vault Databases entry `ClaudeActivity`. The first
append adds the table's nullable `Machine` and `RowId` columns and their index. It skips a `rowId` it already holds from that
machine, which makes the spool's at-least-once drain exactly-once. `log-user-input.ps1` posts to the
loopback route `POST /mesh/hub/activity` when `MeshStoreAccess=hub`, and spools as today when the post fails. Content never
appears in the audit line.

The route takes `{ requestId?, rows[] }` as `application/json`, from loopback only and with no token. It answers
`{ accepted }`, which counts rows already held too, or `{ code, error, retryAfterMs }`: 403 `refused`, 413 `too-large`,
429 `busy`, 503 `unavailable`, 409 for the rest; 404 on a node with no mesh links. A row that can't be stored (no GUID
`rowId`, no time, empty `content`, `project` over 200, `cwd` over 500 or `sessionId` over 100 characters, another `machine`)
refuses the whole batch with an error starting `row <n>:`, counted from 0, so the spool can set that row aside.

### Not served to a spoke: admin and per-machine operations

These run only on the machine whose server they touch. In hub mode a spoke prints that they don't apply there
(M.ORCH-T5172, M.ORCH-T5176):

- `MeshSchema.Ensure` (DDL), `MeshClaims.BumpEpoch` and `MeshMembers.Remove`.
- `MeshDbShare.Grant`, `GrantsSql` and `DatabaseExists`: logins on the hub's own server.
- `DbLoginsAudit.Read`, `Audit` and `Probe`. On a spoke, `db logins` flags any remote database entry instead.
- `MeshRepoint`, `MeshSqlLogin` and `MeshTls`. They edit connection files a spoke no longer has.
- `orchestrator db provision` handing a login to a spoke. It is refused.
- `MeshDoctor`'s `db` checks. They become `hub` checks: the hub is reachable over the link (or names the fallback URL), the
  round trip, `store.schema` against this build, and `MeshStoreAccess`.

## 4. The seam in code (M.ORCH-T5165)

Core gets `IMeshStore`, with one method per operation above. It has two implementations:

- `SqlMeshStore` wraps today's classes unchanged. The hub uses it, and so does every node under `MeshStoreAccess=sql`.
- `HubMeshStore` calls `store.*` over `PeerConnectionManager.Link(hubNodeId)`, with a `MeshHubCallTimeoutSeconds` timeout.
  `MeshConfig.HubCall` holds that call: the Gateway sets it once its links are up. A process without a link (the daemon,
  UiHost, the CLI) goes through `POST /mesh/hub-call` below, and gets `unavailable` when its gateway can't be asked. Under `mesh.transport=both` it falls back to the HTTPS route. It turns the error codes into the hub-down behaviour of
  decision 7.

**The local route, `POST /mesh/hub-call`** (M.ORCH-T5603, `GatewayHubCall`, client `HubGatewayCall`). Every enrolled node's
Gateway serves it to that machine's own processes. The body is `{ method, params }` as `application/json`, for `store.*`
methods only. The Gateway forwards the call over its link, or on the hub runs the handler itself. The caller the hub sees is
always this node. It answers the method's result, or `{ code, error, retryAfterMs }` with the activity route's statuses, which
the client throws as the same `MeshStoreException`; 404 on a node with no mesh links. Since it can write, loopback alone is
not enough: it takes only the owner's own interact token, never a peer's, as `POST /mesh/send` does. It is the one route for
every `store.*` operation, so a new operation needs no route of its own. The activity route stays because the prompt hook
holds no token.

`MeshConfig.Store(settings)` picks between them. `MeshStoreAccess=hub` with no `MeshHubMachine` is `unavailable`, not SQL.
`MeshStoreAccess` and `MeshHubMachine` are local to each machine, since a spoke needs them before it can read anything
shared; the caps are shared settings. The daemon passes all seven to the Gateway as `--mesh-store-access` and `--mesh-hub-*`.
`MeshPeers.Read`'s members are the first read on the seam.

The Gateway's `GatewayHubStore` (M.ORCH-T5166) registers the `store.*` handlers on every node with links; one that
`MeshHubMachine` doesn't name, by its own roster entry, answers `refused`. It serves `store.members.read`,
`store.heartbeat` and `store.activity.append` (`GatewayHubActivity`); the other operations join it with their tickets. The call rate is M.ORCH-T5194's. Each handler resolves the caller, checks revocation, sets the session context, applies the caps and the
request-id table, calls `SqlMeshStore`, and writes the audit line.
