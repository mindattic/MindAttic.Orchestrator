---
layer: design
status: living
ticket: M.ORCH-T3874
---
# Flow: the graph, its metrics, health rules and slices

Epic M.ORCH-T3575, feature M.ORCH-T3821 (Flow tab), story M.ORCH-T3836 (Flow on paper). Owner direction 2026-12-07
(M.ORCH-T3807): Flow is the third top-level tab beside Code and Tickets (M.ORCH-T3828), a live health dashboard of data
flow, open CLIs and pipes.

This document fixes what the Flow tab shows (a graph of processes and the links between them), what it measures on each,
when a node or link is degraded or unhealthy, what measuring costs, and which UiHost slices carry it. Everything here is a
**proposal** unless it names code that exists; the counters are built by M.ORCH-T3907. Owner questions this design could
not settle are in section 7.

## 1. The graph

```text
+------------------------------ node (machine) ----------------------------------+
| Electron main ---- renderer x windows                                          |
|      |  /ui /term (relayed)        /chat                                       |
|      v                                v                                        |
| UiHost <------- log.write -------- ChatHost ---- claude x chats (stdio)        |
|   |  TermHost relay (pipe)            ^                                        |
|   v                                   | Gateway /chats                         |
| TermHost x CLIs <--- viewer links     |                                        |
|   ^                                   |                                        |
| Daemon --- app bus --- Gateway -------+                                        |
+----------------------------------------|---------------------------------------+
                                         | mesh link per peer: lan, direct,       
                                         | punched, overlay, relay, relay-ws      
                                         | channels: rpc, ui-sync, roster,        
                                         | capacity, term-stream, chat-session,   
                                         | db-tunnel, file-transfer, deploy       
                                         v                                        
                         +--------- peer node (same shape) ----------------------+
                         +-------------------------------------------------------+
           Rendezvous (rosters, relay) and SQL Server (tickets, UI replica)       
           are nodes too, reached from the Gateway and Core                       
```

(Drawn through the shared aligner, `MindAttic.Helpers.Ascii.Tool`.)

### Nodes

A node is a machine or a process on one. Ids are stable strings so a patch can address them.

| Kind | Id | One per | Exists as |
|---|---|---|---|
| machine | `m:<nodeId>` | mesh node (or this machine outside a mesh) | `host.info.nodeId`; the `sidebar` slice's machines |
| electron-main | `p:<nodeId>:electron` | machine and OS user | `src/MindAttic.Orchestrator.Electron/src/main` |
| renderer | `p:<nodeId>:renderer:<windowId>` | window | Electron child; reported by main |
| uihost | `p:<nodeId>:uihost` | machine and OS user | `src/MindAttic.Orchestrator.UiHost` |
| chathost | `p:<nodeId>:chathost` | machine and OS user | `src/MindAttic.Orchestrator.ChatHost` |
| gateway | `p:<nodeId>:gateway` | machine | `src/MindAttic.Orchestrator.Gateway` (7443) |
| daemon | `p:<nodeId>:daemon` | machine | `src/MindAttic.Orchestrator.Daemon` |
| termhost | `p:<nodeId>:term:<sessionId>` | hosted CLI | `src/MindAttic.Orchestrator.TermHost`; the `sessions` slice |
| claude | `p:<nodeId>:claude:<chatId>` | open chat | started by ChatHost through the Agent SDK |
| rendezvous | `x:rendezvous` | deployment | `src/MindAttic.Orchestrator.Rendezvous` (rosters, relay) |
| sql | `x:sql` | deployment | the SQL Server behind `SqlReplicaSync` and the tickets database |

Processes of a peer node appear only when that peer publishes them (section 5); a node reached only by its mesh link is
drawn as its machine.

### Edges

An edge has a source, a target, a kind and, for a mesh link, its channels. Ids are `<kind>:<from>><to>[:<sub>]`.

| Kind | From > to | Exists as |
|---|---|---|
| `ui` | renderer > uihost (through main's relay), one per connection | `/ui` (`UiHostOptions.SocketPath`), JSON-RPC 2.0; counted by the kit host per session (`HostSession.BytesSent`, `BytesReceived`, `MessagesSent`, `MessagesReceived`: whole text messages and their payload bytes, Electron.Host 5.0.0) and taken by `UiHost/UiSessionFlow.cs` once per `FlowSampleMs` as `ui:p:<nodeId>:renderer>p:<nodeId>:uihost:<sessionId>`, added when `HostSessions.SessionsChanged` reports the session open and removed when it reports it closed; sent is what UiHost wrote, received what it read. Every client of `/ui` (a window through main's relay, ChatHost, a browser session) is such an edge |
| `term` | renderer > uihost, one per terminal page | `/term` (`TermSocket.Path`), binary |
| `chat` | renderer > chathost | `/chat`, JSON-RPC 2.0 |
| `log` | chathost or electron-main > uihost | `log.write` on `/ui` |
| `term-pipe` | uihost > termhost, one per attached session | the TermHost relay (`UiHost/Term/TermAttach.cs`). For another mesh machine's CLI opened as a tab here the far end is that machine's termhost, `p:<peer>:term:<its session id there>`, the peer named as its gateway remote is here (as the `mesh` edge over Tailscale names it), since the stream goes through its gateway (M.ORCH-T4248) |
| `viewer` | a viewer (TermViewer, the WPF TerminalView, a peer's term-stream) > termhost | TermHost's viewer links; counted by the host for all its viewers together and reported on its `term-session` messages (`Core/Flow/TermFlow.cs`: `viewer:p:<nodeId>:viewers>p:<nodeId>:term:<sessionId>`) |
| `cli` | termhost > its CLI, one per hosted session | the CLI's own pipe (its ConPTY), counted by the host and reported the same way (`cli:p:<nodeId>:term:<sessionId>>p:<nodeId>:term:<sessionId>:cli`); a host that reports no totals has neither edge: unknown, not zero |
| `bus` | daemon, gateway, uihost > the app bus | `Core/Status/AppBus.cs` |
| `mesh` | gateway > a peer's gateway, one per peer | `IPeerLink`; its path is one of `PeerPaths` (`lan`, `direct`, `punched`, `overlay`, `relay`, `relay-ws`) |
| `mesh` with sub `tailscale` | daemon or gateway > a peer's gateway by HTTP, one per peer | the Tailscale path, where no `IPeerLink` carries the traffic: `GatewayClient`'s calls with this machine's peer key (`MeshPoker`, the mirror probe, repo-pushed events), counted on the wire, TLS and headers included, by `Core/Flow/MeshHttpFlow.cs` as `mesh:<nodeId>><peer's remote name>:tailscale`; the time a connection took to open is the edge's round trip (`FlowCounter.RoundTrip`). Its WebSocket streams are not counted yet |
| `mesh-channel` | inside a `mesh` edge, one per open channel | `ChannelKinds.All`: `rpc`, `ui-sync`, `roster`, `capacity`, `term-stream`, `chat-session`, `db-tunnel`, `file-transfer`, `deploy` |
| `rendezvous` | gateway > rendezvous | `RendezvousClient`, `RelayClient` |
| `sql` | uihost or daemon > sql | `SqlReplicaSync`, the tickets database (`LinkProbe`'s `probe->tickets-db`) |

The ticket's channel list (term-stream, chat-session, ui-sync, rpc, file-transfer, deploy) is a subset: the code also has
`roster`, `capacity` and `db-tunnel`, and Flow shows every kind `ChannelKinds.All` lists.

## 2. Metrics

### Per edge

| Metric | Unit | Each way | Source today | Missing |
|---|---|---|---|---|
| bytes per second | B/s | yes | mesh: `PeerLink.Metrics` (`BytesSent`, `BytesReceived`, totals) | per channel; `/ui`, `/term`, `/chat`, term pipes, bus |
| messages per second | 1/s | yes | ui-sync: `PeerReplicaSync` rows and keys sent | every other edge |
| queue depth | messages or bytes | sender side | none (the kit Host caps each connection's send queue, architecture.md section 8, but does not report it) | every edge |
| last activity | UTC time | either way | none | every edge |
| errors | count since start and per minute | n/a | `RelayHub` drops; `ChannelRefusedException`; socket close codes | every edge |
| round trip | ms | n/a | mesh: `PeerLink.Metrics.Rtt`; a peer reached by HTTP: its connection's open; `LinkProbe` (`probe->daemon`, `probe->tickets-db`), whose readings go to `FlowCounter.RoundTrip` of the daemon's `bus` edge and its `sql` edge (`LinkProbe.TicketDbEdge`) when the probe is given a registry (`LinkProbe.ForHub`, which the daemon runs every `HealthSampleSeconds`, `daemon->tickets-db` there) | `/ui` and `/chat` ping, term pipes |
| path | text | n/a | mesh: `PeerLinkMetrics.Path`, `Carrier` | none |

Rates are computed by the sampler (section 4) from monotonically rising totals, never kept as rates in the counters.

### Per node

| Metric | Source today |
|---|---|
| RAM free, RAM used percent | `hostStats` (`ramFreeGb`, `ramUsedPercent`) for this machine; `hostStats` nodes for peers |
| CPU percent | `hostStats` nodes (`cpuPercent`, from `NodeCapacity.CpuPercent`) |
| memory guard level | `hostStats.memory.level` (`ok`, `tight`, `critical`, `emergency`; `MemoryGuard`) |
| admission | `NodeAdmission.Judge` (`NodeVerdict.Admits`, `Fits`); `hostStats.allocatePaused` and `diskHold` |
| per process RAM and CPU | missing: each host reports its own working set and CPU time (M.ORCH-T3907) |
| up since | `host.info.uptimeSeconds` for UiHost; missing for the others |

### Per login

| Metric | Source today |
|---|---|
| 5-hour used percent and reset | `logins` slice: `fiveHour.used`, `fiveHour.resetAt`, `fiveHour.band` |
| weekly used percent and reset | `logins` slice: `weekly.used`, `weekly.resetAt`, `weekly.band` |
| against its cutoffs | the member's limits (98% of 5 hours, 90% of the week by default, `/org limit`); Flow draws the cutoff on the bar |

## 3. Health rules

Every threshold is a setting (ORCH-LAW-5), shown in Settings and `orchestrator settings`, and grading reuses Core/Health:
a `HealthLine(Degraded, Unhealthy, LowerIsWorse)` per check, `HealthGrade` for the result, `HealthAlerts.Take` with
`HealthFailureThreshold` and `HealthSuccessThreshold` so one bad sample does not flap a node red, and `HealthLearning` for
lines that learn per machine within the person's bounds.

| Check | Applies to | Grade from | Settings (existing or **proposed**) |
|---|---|---|---|
| RAM free | machine | `HealthThresholds.RamFreeGb` | `HealthRamDegradedGb`, `HealthRamUnhealthyGb` (existing) |
| commit charge | machine | `HealthThresholds.CommitPercent` | `HealthCommitDegradedPercent`, `HealthCommitUnhealthyPercent` (existing) |
| disk free | machine | `HealthThresholds.DiskFreeGb` | `HealthDiskFreeDegradedGb`, `HealthDiskFreeUnhealthyGb` (existing) |
| link latency | `mesh`, `sql`, `rendezvous` edges | `HealthThresholds.LinkLatencyMs` | `HealthLinkLatencyDegradedMs`, `HealthLinkLatencyUnhealthyMs` (existing) |
| daemon tick | daemon | `HealthThresholds.TickSeconds` | `HealthTickDegradedSeconds`, `HealthTickUnhealthySeconds` (existing) |
| memory guard | machine | `tight` is degraded, `critical` and `emergency` unhealthy | the guard's own lines (`MemoryLines` in `hostStats`) |
| queue depth | every edge | a new `HealthLine` | **`FlowQueueDegraded`, `FlowQueueUnhealthy`** |
| stalled edge | an edge with queued data and no send for a while | a new `HealthLine` in seconds | **`FlowStallDegradedSeconds`, `FlowStallUnhealthySeconds`** |
| error rate | every edge | a new `HealthLine` in errors per minute | **`FlowErrorsDegradedPerMinute`, `FlowErrorsUnhealthyPerMinute`** |
| relayed path | `mesh` edges on `relay` or `relay-ws` | degraded while relayed (a direct path failed) | none: a fact, not a threshold |
| process down | a host the shell or Daemon expects | unhealthy | none: its discovery file's pid is gone or hello fails (architecture.md section 3) |
| login near cutoff | login | degraded at a margin under the cutoff, unhealthy at the cutoff | the member's cutoffs, plus **`FlowLoginMarginPercent`** |

An idle edge (no data, nothing queued) is healthy: quiet is not a fault. A node's grade is the worst of its own checks;
an edge's grade never colours its nodes.

## 4. Cost

- **Counters are always on.** Each edge's owner keeps totals with `Interlocked` adds, as `PeerLink` does today: bytes and
  messages each way, errors, last-activity ticks, current queue depth. No allocation, no lock, no timer per message.
- **Sampling only while watched.** UiHost samples counters into rates every **`FlowSampleMs`** (proposed setting,
  default 1000) only while at least one client is subscribed to `flow.metrics`; with no subscriber the sampler is
  stopped and nothing is computed. Totals keep counting either way, so the first sample after a subscribe is right.
- **Health does not need a Flow tab.** UiHost's `FlowHealthModel` grades `flow.health` when the topology or metrics
  change and on its own timer every `RateWindow` (M.ORCH-T4715), so grades keep up with no Flow tab open.
- **Patches stay small.** `flow.metrics` changes every sample; it is published as a patch of only the rows that changed,
  batched by the kit Host's patch publisher like every slice. `flow.topology` changes only when a node or edge comes or goes.

## 5. Slices

Three new slices on `/ui`, declared in the contract (`src/MindAttic.Orchestrator.Contract/src/contract.ts`) by the task
that publishes each:

| Slice | Contents | Changes when |
|---|---|---|
| `flow.topology` | nodes (`id`, `kind`, `machine`, `label`, parent machine) and edges (`id`, `kind`, `from`, `to`, `path` for mesh links, `channels` for a mesh link) | a process starts or exits, a window opens, a chat or CLI opens or closes, a peer link opens, changes path or closes |
| `flow.metrics` | by edge id: B/s and msg/s each way, queue depth, last activity, errors per minute, round trip; by node id: per-process RAM and CPU | every sample, only while subscribed |
| `flow.health` | by node id and edge id: grade (`healthy`, `degraded`, `unhealthy`, as `FlowHealth.ToWire`) and the reason text; by login email too | a grade changes |

Built so far (M.ORCH-T3948): `flow.topology` and `flow.metrics` are in the contract and UiHost publishes both
(`Core/Ui/Dashboard/Flow/FlowTopologyModel.cs`, `FlowMetricsModel.cs`, `UiHost/FlowMetricsSampler.cs`) from its own
`FlowRegistry`: its `ui`, `term`, `term-pipe` and `bus` edges and the nodes at their ends, an edge's end that is a bare node
id (a `mesh` edge's) standing for that machine, `m:<nodeId>`. The topology is published again only when the registry gains
or drops an edge. The sampler's timer ticks every `FlowSampleMs` but samples only while a `/ui` session is subscribed to
`flow.metrics`; with none the slice keeps its last value. A metrics row has no per-minute error rate (it carries the
errors since the edge was first counted) and its `queue` is null, since no edge's owner reports one. Nodes carry no RAM or
CPU. `flow.health` is declared in the contract (M.ORCH-T4702: `status`, and `nodes`, `edges` and `logins` of `{ grade, reason }`) and the Flow graph colours by it. UiHost publishes it (M.ORCH-T4715, `Core/Ui/Dashboard/Flow/FlowHealthModel.cs`): `FlowHealth.Grade` of the current `flow.topology` and `flow.metrics`, this machine's memory guard level, each login's 5-hour and weekly use against its cutoffs (the `logins` and `charts` slices), ChatHost's running turns, the stale peers and this UiHost and its ChatHost as expected hosts, on the `Flow*` settings' lines; graded again on each topology or metrics change and once per `FlowSampleMs`, since a restart, a stall and a silent chat grade by time, and published only when a grade or a reason changes.

The processes UiHost counts no edge to are in the topology too (M.ORCH-T4428, `Core/Ui/Dashboard/Flow/FlowProcesses.cs`):
`uihost` and `chathost` when the pid in their discovery file runs, `gateway` when the pid in `gateway.json` runs, `daemon`
while its mutex is held, `electron` when an Electron process no other Electron process started is in the process tree (main
writes no file; a dev run under `electron.exe` is not seen), and for each session `TermSessions` lists its `termhost` node,
its CLI and the `cli` edge between them, so a CLI just started is there with no terminal page open. That edge has no
metrics row until someone counts it. The model reads these once per `FlowSampleMs` on its own timer, watched or not, and
publishes only when a node or an edge came or went.

The Gateway's edges are in both slices (M.ORCH-T4430, `Core/Ui/Dashboard/Flow/GatewayFlow.cs`): each sample, so only while
`flow.metrics` is subscribed, UiHost asks this machine's Gateway `GET /mesh/flow` on loopback with its owner key
(`GatewayClient.MeshFlowAsync`), which has one `FlowSampleMs` to answer, and takes a `mesh` edge per link
(`mesh:<nodeId>><peer>`, its `path` the link's path kind, its round trip the link's while it is open) and a `mesh-channel`
edge per channel kind on it. Byte rates are the Gateway's own, over the time since it was last asked; message rates are
worked out in UiHost from its totals, so the first sample's are 0. The topology is published again when a link or channel
came or went or a link changed path; with no subscriber it keeps the Gateway's last answer, and a sample the Gateway does
not answer drops its edges. The daemon's edges (`bus`, `sql`, `cli` and `viewer` from `TermFlow`, `mesh` over Tailscale)
come over the app bus (M.ORCH-T4487, `Core/Ui/Dashboard/Flow/DaemonFlow.cs`): each sample writes a `flow-ask` to the
daemon's inbox, the hub samples its registry and answers with a `flow-report` on the status stream (every edge's id parts
and metrics, not kept), which UiHost's dashboard model hands to `DaemonFlow`; the last answer is added to both slices, an
edge counted twice keeping UiHost's own row, and dropped after three samples with no answer. Both pipes are the current
user's own, so no listener was added.

Reused, not repeated: Flow reads these slices as they are and never copies their fields into the `flow.*` slices.

| Slice | Flow uses |
|---|---|
| `host.info` | this machine's node id, version and uptime |
| `hostStats` | machine RAM, CPU, drives, memory guard level, admission (`allocatePaused`, `diskHold`), connected members, every mesh node's RAM and CPU |
| `logins` | per-login 5-hour and weekly usage for the login panel |
| `activity` | what each running session is doing, shown on its TermHost node |
| `sessions` | the CLIs that become `termhost` nodes |
| `sidebar` | the machines of the mesh and whether each is online |

The ticket names a `capacity` slice; there is none in the contract. Peer capacity (`NodeCapacity`: RAM free, CPU, free
slots, admission level) already reaches the renderer through `hostStats`, so Flow uses that and no `capacity` slice is
added.

A peer's processes reach this node by the mesh: each node publishes its own `flow.topology` and `flow.health` rows into
the mesh-replicated UI state (`MeshUiReplica`), so every node's Flow tab draws the whole mesh; `flow.metrics` stays local
to the node that measures it and is fetched over the `rpc` channel only while a Flow tab on another node has that peer
expanded.

## 6. Work

The counters, the sampler and the three slices are M.ORCH-T3907 (Flow counters), which requires this design. The page
itself is a renderer task under feature M.ORCH-T3821 and follows the renderer rule in
[frontends.md](frontends.md) section 5.

## 7. Open questions

These need the owner; the design above takes the marked default until answered (noted on M.ORCH-T3874).

1. **Peer processes.** Should every node draw every peer's processes (section 5: replicated topology and health), or only
   the peer's machine and mesh link, with its processes on expand? Default here: replicated, metrics on expand.
2. **Per-channel counters.** `PeerLink` counts per link today. Counting per mesh channel means a counter in each channel
   stream. Wanted for every channel, or only for `term-stream`, `chat-session` and `file-transfer`? Default: every channel.
3. **History.** Is Flow live only, or should it keep a short history (sparklines, for example the last 10 minutes per
   edge)? A history is a ring buffer per edge and a setting for its length. Default: live only.
4. **Renderer edges.** Electron main relays every window's frames; should each renderer be its own node, or one
   "Electron" node with a window count? Default: one node per window.
5. **Alerts.** Should Flow's new checks (queue, stall, error rate) raise the same health alerts as RAM and disk do
   (`HealthAlerts`, text and email through the existing path), or only colour the tab? Default: colour only.
