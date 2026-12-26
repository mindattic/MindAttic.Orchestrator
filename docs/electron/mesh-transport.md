---
layer: design
status: living
ticket: M.ORCH-T3693
---
# MindAttic mesh transport: design and threat model

Epic M.ORCH-T3575, feature M.ORCH-T3616 (MindAttic mesh transport), story M.ORCH-T3617. Owner-approved plan,
2026-12-07. The wire contract is [contracts/MESH_TRANSPORT.md](../contracts/MESH_TRANSPORT.md). Every transport task
(M.ORCH-T3694 to T3710, T3705, T3760) cites the section of this page it builds.

## 1. What it is and why

Today every node-to-node path rides Tailscale: the Gateway's peer routes (`/sessions`, `/mesh/join`, `/mesh/poke`,
`/mesh/ui/stream`) on the 100.x address, SQL to the shared database on mindattic-01, admission by `tailscale whois`,
setup through `tailscale ssh`, invites through `tailscale file cp` (MESH_ARCHITECTURE.md section b, MESH_OPERATIONS.md).
A node that can't sign in to Tailscale, or a Tailscale outage or policy change, takes the mesh down.

The MindAttic mesh transport gives Orchestrator processes their own authenticated, encrypted links between nodes,
with no third-party service or sign-in:

- every node has its own key pair and a certificate from the mesh's own CA (section 3);
- a node joins with a one-time code approved by a person on an existing node (section 4);
- nodes find each other on the LAN (section 7) or through a small MindAttic rendezvous service, which also relays when
  no direct path works and sees only ciphertext (section 6);
- each pair of nodes keeps one link, QUIC with mutual TLS 1.3, or mutual TLS 1.3 inside a WebSocket where UDP is blocked
  (section 8), carrying typed channels (section 9).

It is an application-level transport, not a VPN: it moves the Orchestrator's own traffic and nothing else. It runs
beside Tailscale until the soak and the security review pass and the owner signs off (section 12).

**Nothing in this design is home-made cryptography.** Key pairs, certificates, TLS 1.3, QUIC, HKDF and HMAC-SHA256 come
from .NET and Windows (CNG, SChannel, MsQuic). What MindAttic designs is who holds which key, what a certificate says,
and the rules for accepting a peer.

## 2. Components

| Component | Where it runs | What it does |
|---|---|---|
| Node identity | every node, in Core (`Mesh/Transport/NodeIdentity`) | the node's key pair, certificate, issuer cert if it is an issuer, roster |
| Link manager | the Gateway process on every node | discovers, dials, accepts and keeps one link per peer; hosts the channel registry |
| Channel handlers | the Gateway (term-stream, chat-session, file-transfer, deploy), the Daemon and dashboard model (ui-sync, rpc) | the same handlers the HTTP routes use today, given the peer's NodeId as identity |
| Rendezvous and relay | `MindAttic.Orchestrator.Rendezvous`, a new small ASP.NET Core service, hosted on mindattic-01 (or Azure) | presence, candidate exchange, reflexive address, punch coordination, relay, roster mirror, join-code mailbox |
| LAN announcer | the link manager | signed multicast announcements and listening |
| `orchestrator mesh` commands | the CLI | join, approve, revoke, rotate-key, doctor, path report |

The Gateway owns the link manager because it already owns peer traffic, survives dashboard restarts, and holds the peer
ACL. Other local processes reach a peer through the Gateway's existing local API, unchanged.

## 3. Identities and the mesh CA (M.ORCH-T3694)

**Keys.** Each node makes one ECDSA P-256 key pair at enrolment (P-256 because SChannel and MsQuic support it for TLS 1.3
client and server auth; Ed25519 certificates are not supported there). The private key is a non-exportable CNG key:
in the TPM (Microsoft Platform Crypto Provider) when the machine has one, otherwise the Microsoft Software Key Storage
Provider, user scope, readable only by the Windows user that runs the Orchestrator. Where a non-exportable CNG key can't
be used, the fallback is a PKCS#8 file sealed with DPAPI, `CurrentUser` scope, in
`%LOCALAPPDATA%\MindAttic\Orchestrator\mesh\node.key.dpapi`, ACL'd to that user. The key never leaves the machine,
never goes into a log, a backup, the shared database or the mesh.

**NodeId.** The lowercase base32 of the first 20 bytes of SHA-256 over the public key's SubjectPublicKeyInfo (32
characters). A NodeId names a key, not a machine; the machine name is an attribute in the roster.

**The CA, three levels.**

| Certificate | Key held by | Lifetime | Signs |
|---|---|---|---|
| Mesh root | offline: a passphrase-encrypted PKCS#8 export (AES-256, PBKDF2-SHA256, 600,000 rounds) the owner keeps off the machines, plus a DPAPI-sealed copy on the first node until the owner moves it off | 10 years | issuer certificates and the first roster |
| Issuer | each node the owner makes an issuer (SnowCrash first, then any other owner node), same storage as a node key | 1 year, renewed by the root | node certificates, rosters, revocations, join approvals |
| Node | each node | `MeshNodeCertDays` (90) | nothing |

There is no authority machine: any issuer can enrol, renew and revoke, so the mesh keeps working with any one node off.
Losing an issuer node is handled by revoking its issuer certificate from another issuer.

**Node certificate profile.** Subject `CN=<machine>`, SAN URI `mindattic-mesh://<meshId>/node/<NodeId>`, EKU server and
client auth, key usage digital signature, basic constraints CA false, serial 16 random bytes. `meshId` is the first 16
hex characters of SHA-256 over the root's SubjectPublicKeyInfo, so two meshes never accept each other's nodes. A member's own
machine (M.ORCH-T5002, MESH_ARCHITECTURE.md l) has a second SAN URI, `mindattic-mesh://<meshId>/keeper/<email>`; a certificate
with none is the owner's own machine, and one whose keeper can't be read is refused.

**Renewal.** A node asks any issuer over an existing link for a new certificate on the same key when two thirds of its
lifetime has passed. A node off longer than its certificate's life re-joins with a code. The key itself does not
expire.

**Validation, every link.** Chain built with `X509ChainTrustMode.CustomRootTrust` to the mesh root only (the Windows
trust store is never consulted), no online revocation check (the roster is the revocation source), the leaf's NodeId
recomputed from its key and equal to its SAN, NodeId present in the current roster and not revoked, issuer not revoked,
and when dialling, the NodeId equal to the one the dialler meant to reach.

## 4. Joining with a code (M.ORCH-T3695)

1. On an issuer node the person runs `orchestrator mesh invite` (or the dashboard's Add a PC). It makes a join code:
   12 characters of Crockford base32 (60 bits from the CSPRNG) shown as `XXXX-XXXX-XXXX`, plus a 6-character handle
   the rendezvous uses to route. Valid `MeshJoinCodeMinutes` (10), one use, burned after `MeshJoinCodeAttempts` (5)
   failed tries.
2. On the new machine the person runs `orchestrator mesh join <code>` (setup-node.ps1 asks for it). The node makes its
   key pair and a CSR.
3. The joiner reaches the issuer: on the LAN by announcement, else through the rendezvous mailbox by handle. The
   channel is TLS 1.3 with server auth only, because the joiner does not yet know the root.
4. Binding, both ways: `k = HKDF-SHA256(code secret, salt = handle, info = "mindattic-mesh join v1")`. The joiner sends
   its CSR and `HMAC(k, "joiner" || SHA-256(CSR) || SHA-256(issuer's chain as presented))`. The issuer checks it, which
   proves the joiner holds the code and saw the same chain (no one in the middle), and answers with
   `HMAC(k, "issuer" || same hashes)`, which proves to the joiner that this chain belongs to whoever made the code.
5. Approval: the issuer node shows a prompt (dashboard and `orchestrator mesh approve`) naming the joiner's machine name,
   Windows user, OS, source address and the first 8 characters of its NodeId. Nothing is issued until a person
   approves. A prompt not answered in the code's lifetime is refused.
6. On approval the issuer signs the node certificate, adds the node to the roster, and sends back certificate, issuer
   chain, root certificate and the signed roster. Peers learn of the new member from roster gossip (section 5).

The code is never logged, never stored after use, and only its hash is held while it is live. The rendezvous mailbox
holds handle and ciphertext only; it limits each source address to 10 join attempts an hour across all handles.

### 4.1 As built: the gateway and the CLI (M.ORCH-T3780, M.ORCH-T3781)

The joiner reaches the issuer's Gateway directly over HTTPS (`--via <host>`), or the rendezvous's join mailbox
(`--via rendezvous`, below), or, with neither, the issuer's join listener on the LAN (below). The code is 8 words from a fixed list rather than
base32, and the handle is worked out from it rather than shown beside it. Directly, the MACs bind the code to the SHA-256
of the certificate chain the issuer's gateway presents, as in step 4.

| Command | Runs on | What it does |
| --- | --- | --- |
| `orchestrator mesh invite [--found] [--member <who>]` | issuer | With `--member`, the code is for that member's own machine, which joins as kept by them and can never issue codes or be a rendezvous (M.ORCH-T5002); the approval prompt starts with whose machine it is. Makes a one-time code, live `MeshJoinCodeMinutes` and burned after `MeshJoinCodeAttempts` wrong tries, and shows it once. A node holding the mesh root but no issuer certificate makes its issuer first (its key DPAPI-sealed); `--found` founds a mesh here when there is neither. Exit 1 when the node can't issue. |
| `orchestrator mesh join <code> [--via <host>\|rendezvous]` | joiner | Makes or loads the node key, submits its CSR with the joiner MAC, checks the issuer MAC, then asks every few seconds until a person answers. On approval it validates the certificate against the chain and root it was sent and keeps them with the peers. `--via rendezvous`, or no `--via` when `MeshRendezvous` is set, goes through the rendezvous's join mailbox (M.ORCH-T4498). With no `--via` and no `MeshRendezvous`, it finds the issuer on the LAN (M.ORCH-T5183). Exit 0 joined, 1 bad input, 2 refused or the issuer couldn't be trusted, 3 no answer. |
| `orchestrator mesh approve [<key>] [--refuse]` | issuer | With no key, lists the joins waiting: machine, Windows user, OS, source address and key (the first 8 characters of its NodeId). With a key, signs its node certificate for `MeshNodeCertDays` (or refuses it). Exit 1 when the node can't issue, 2 when the join isn't waiting. |

The dashboard shows the same waiting joins as an orange notice in the notifications window ("1 machine is waiting to
join the mesh"), read off the UI thread on each refresh, and each join there has Approve and Refuse buttons that run the
same code as `orchestrator mesh approve` (Core's `EnrolIssuer.Answer`).

The gateway routes, both unauthenticated but throttled like `/mesh/join`, and answering 404 when the gateway has no
enrol step wired:

- `POST /mesh/enrol` with `{ code, machine, user, os, csr, mac }` (CSR and MAC base64). 200 with
  `{ id, issuerMac, expires }` once the code and the MAC over this gateway's chain check out; the join then waits for a
  person. 403 with `{ error }` when refused, 429 when throttled, 400 for a malformed body.
- `POST /mesh/enrol/collect` with `{ id, proof }`, the proof signed with the joiner's key. 202 with `{ state }` while
  the join waits, 200 with `{ state, certificate, chain, root, peers }` once approved (certificates base64 DER), 403
  when refused, lapsed or the proof doesn't match.

The gateway hands each body to the hidden `orchestrator mesh enrol submit|collect` on standard input and never logs
it; the log keeps only the step, the source address and whether it was answered. Neither the code nor any key material
is logged or shown anywhere but the one time `mesh invite` prints the code.

#### Through the rendezvous's join mailbox (M.ORCH-T4493, M.ORCH-T4498, M.ORCH-T4501)

For a joiner that can't reach the issuer, the rendezvous holds the same submit and collect bodies as letters under a
handle and passes them to the issuer, which answers them; it never reads, logs or makes them.

- The handle is `EnrolWire.Handle` of the code's `JoinCodes.Hash`, so the issuer works it out from the hash it keeps and
  the handle says nothing of the code.
- Every body is sealed with AES-256-GCM under a key from HKDF over that hash, salted with the handle (`EnrolWire.Seal` and
  `Open`; the joiner's letters and the issuer's answers are sealed apart). The rendezvous sees neither the code nor the
  answer and can't make one; an answer that doesn't open under the code stops the join as someone in the middle.
- No TLS certificate of the issuer's stands between the two, so the MACs bind the code to `EnrolWire.MailboxChainHash`
  (the handle's) rather than to a chain; the seal keeps the rendezvous out of the middle, and the grant's chain is still
  checked against its root.
- The joiner doesn't check the rendezvous's TLS certificate: it has no root yet. That is safe only because of the seal;
  whoever answers on the rendezvous's address sees the same ciphertext the rendezvous would.

The rendezvous's routes (`JoinMailboxEndpoint`):

- `POST /join/{handle}` and `POST /join/{handle}/collect`, the joiner's, with no client certificate: the sealed
  `/mesh/enrol` and `/mesh/enrol/collect` bodies, at most 16 KiB. Each waits up to `--signal-wait-seconds` for the
  issuer's answer and gives back its status and body; 504 when it hasn't answered (the joiner posts the same bytes again
  for `MeshJoinCodeMinutes`, which is the same letter, not a new attempt), 429 over the attempt limit, 413 empty or
  oversize, 503 full (256 handles, 8 letters a handle).
- `GET /join/pending?handle=` and `POST /join/{handle}/answer` with `{ id, status, body }` (body base64), the issuer's,
  over mutual TLS with its mesh certificate. The first mesh to ask after a handle keeps it, so another mesh's issuer gets
  404; a letter taken and not answered is handed out again after 30 s.

Every other rendezvous route answers 401 before reading a body when the caller has no valid mesh certificate (Kestrel
allows rather than requires one so the joiner gets through; one that is presented must still pass the gate).

Limits, both rendezvous options: a source address gets `--join-attempts` (default 10, 1 to 1000) new submits an hour
across every handle, and a collect is free from an address that submitted on that handle but counts as an attempt
otherwise; letters lapse after `--join-minutes` (default 10, 1 to 60).

The issuer's side is `JoinMailboxIssuer`, one for each host in `MeshRendezvous`, in the Gateway of a node with it set: while a code made there is
live it asks the rendezvous every 3 s for the letters waiting on that code's handle (`JoinCodes.LiveHashes`), opens each
under the code, runs it through the step `POST /mesh/enrol` runs (source `rendezvous`) and posts the answer back sealed
(200, 202 while a person hasn't answered, 403 refused, or a letter that doesn't open). A submit only makes the join wait
for `orchestrator mesh approve`, as directly. A node that never made a code asks nothing. Logs keep the handle's first
characters, the step and the status, never a body or code.

#### On the LAN, with no rendezvous (M.ORCH-T5183)

Under `mesh.transport = mindattic` the Gateway binds loopback, so `--via <host>` doesn't reach it. While a code made on
it is live, an enrolled issuer's Gateway (`LanJoinIssuer`, with `MeshLanDiscovery` on) does two things:

- **Announces the code**, every `MeshLanAnnounceSeconds` on the groups and port of section 7: the code's handle, the QUIC
  port, the SHA-256 of the certificate it will present and its addresses, with an HMAC under a key from HKDF over the code's
  mailbox secret. The joiner has no roster to check a node's signature with, so the code itself proves the announcement.
  It is a packet of its own (magic `MAMJ`), which every node's LAN discovery drops.
- **Listens for joiners** on UDP `MeshQuicPort` beside the peer links, with its own ALPN `mindattic-join/1`, showing the node
  certificate and asking for none. It answers only addresses on the subnets of this machine's own interfaces, at most 8 at
  once, and counts wrong tries per address with the Gateway's `/mesh/enrol` throttle. The Gateway looks at its codes every
  3 s; with none live the listener is closed and that ALPN isn't answered. A used code counts until 2 minutes past its
  expiry, so its join can be collected.

`orchestrator mesh join <code>` listens up to `MeshJoinTimeoutSeconds` for its own code's announcement, dials the addresses
it lists that are on the joiner's subnets, and goes on only with the certificate it names. The bodies are `/mesh/enrol`'s
and `/mesh/enrol/collect`'s, run through the same enrol step, with the MACs bound to that certificate as on the direct path;
a wrong code counts against every live code. The joiner needs inbound UDP 7447 open (setup-node's LAN rule); the issuer's
QUIC rule already covers its port, on Private and Domain networks. A Gateway started before its machine was enrolled takes
no joins until it restarts.

## 5. Roster, revocation and rotation (M.ORCH-T3696)

**Roster.** One JSON document listing every member (NodeId, machine name, roles: `node`, `issuer`, `rendezvous`,
certificate serial, added at, added by) and every revoked NodeId or issuer (with reason and time), with a version
number that only goes up. It is signed by an issuer (detached ECDSA signature over the canonical JSON, RFC 8785).
A node accepts a roster only if the signer is a non-revoked issuer in the roster it already holds (or the root, for the
first one) and the version is higher than its own.

**Gossip.** Every link exchanges roster versions in a `hello` on a `roster` channel (section 9; `RosterGossip`, T3782 and
T3795): the node that dialled the link opens one as the link comes up, both sides say the version they hold, and the side
with the newer roster sends it. A node that keeps a newer roster opens an exchange on every link it holds. The rendezvous keeps a copy and hands it out on registration. A revocation therefore reaches every online
node within seconds and an offline node on its first link.

**Update notices (M.ORCH-T5007).** Each `hello` also carries the signed update notices its sender holds (`updates`, at most one per core
app; a node from before them skips the field). `UpdateNotices` keeps one that the root or an issuer of the roster held signed and that is
newer than its app's, in `updates.json` beside the roster. Every `MeshLinkKeepAliveSeconds` the Gateway looks whether that file changed,
by a `mesh deploy` here or from a peer, and then opens an exchange on every link. A notice names a version and a commit; it carries no
build and installs nothing (MESH_ARCHITECTURE.md section l part 5).

**Revoke.** `orchestrator mesh revoke <node>` on any issuer: new roster with the node revoked. Every peer closes its link
to that NodeId at once and refuses it from then on; the rendezvous drops its registration and relay allocations. An
issuer can revoke another issuer but not itself. Revoking with the root (offline key) overrides any issuer, which is
how the owner recovers if an issuer is stolen and starts revoking others.

**Rotate.** `orchestrator mesh rotate-key` makes a new key pair, asks an issuer over the existing link for a
certificate for it (the request is signed with the old key, which proves continuity), and the issuer publishes a roster
with the new NodeId added and the old one marked `rotated`, valid for `MeshRotateGraceHours` (24) so open links drain,
then revoked. The machine name stays the same; no re-join. Once the grace runs out each node closes a link still up on the
old key and stops dialling its NodeId on its next roster pass, without waiting for a newer roster (M.ORCH-T5469);
`MeshCloseRetiredKeys` off keeps such a link until the roster changes.

Revoking a lost laptop becomes: `orchestrator mesh revoke <laptop>` on any issuer, plus dropping its SQL login as
today. No Tailscale console step.

## 6. Rendezvous and relay (M.ORCH-T3697, T3698)

**Decision: its own small service, not the MindAttic.Mesh coordinator.** The overlay's coordinator (M.ORCH-T3368) is
still a pending build-or-adopt decision (docs/research/MESH_OVERLAY_DECISION.md, NetBird recommended) and would be
third-party server code with its own release cycle. The transport's needs are small and specific. So
`MindAttic.Orchestrator.Rendezvous` is its own process, which may run on the same box (mindattic-01) on its own
ports, and holds a mesh certificate with the `rendezvous` role. Either can be removed without the other.

**Register.** Each node keeps a mutual-TLS QUIC connection (ALPN `mindattic-rdv/1`) to the rendezvous, UDP
`MeshRendezvousPort` (7446), with a WSS fallback on TCP 443. It registers its candidates: LAN addresses and port, any
overlay address (Tailscale or MindAttic.Mesh while they exist), and the public address and port the rendezvous observed
(the reflexive address, the STUN idea without STUN's protocol). Registration refreshes every 25 s, which also keeps NAT
mappings open. The rendezvous checks the roster on every registration and lookup.

**Lookup and punch.** A node that wants a peer asks the rendezvous, which sends both sides each other's candidates and a
shared start time; both then start QUIC handshakes at every candidate at once (section 8 for the order).

**Relay.** If no direct path is up within `MeshPunchTimeoutSeconds` (8), both sides ask the rendezvous for a relay
allocation with the same session id. The relay forwards UDP datagrams between the two (QUIC carrier), or splices two
WebSockets on 443 (WebSocket carrier). The end-to-end mutual TLS handshake runs through it, so the relay sees only
ciphertext, packet sizes and timing. Quotas per node: `MeshRelayMbpsPerNode` (20) and `MeshRelayGbPerDay` (50),
metrics per node (bytes, sessions, drops) in the service's log. The link manager keeps trying a direct path every
`MeshDirectRetrySeconds` (60) and moves off the relay when one comes up.

**Several rendezvous hosts (M.ORCH-T5477).** `MeshRendezvous` takes one host, or several separated by commas and in order
of preference (`rdv1.example.com,rdv2.example.com:7446`). The node uses one at a time (`RendezvousList`):

- It starts with the first. When the host in use doesn't take a registration within `MeshRendezvousAnswerSeconds` (10), the
  others are tried in list order and the first to take it becomes the one in use; punches, signals, the echo, the roster
  mirror and the relay go with it. If none does, all are tried again at the next registration.
- While it is on a later host it tries the earlier ones every `MeshRendezvousReturnSeconds` (300) and goes back to the first
  that answers. Two nodes meet only when they are on the same host, so this is what brings them together again; until then
  two nodes that reach different hosts have only their LAN and overlay paths. List the hosts in the same order everywhere.
- Every host must prove a mesh certificate with the `rendezvous` role, as a single one does. One that fails that check is passed over like one that is
  down, never accepted.
- An issuer asks every host listed for joiners' letters while a join code is live, and a joiner uses the first that answers.
- The DB tunnel stays with the host `MeshDbTunnelHost` names, since the database is on that box.

One host behaves as it did before lists, without the answer limit; empty uses no rendezvous. An entry that isn't a host or
host:port refuses the whole value, as a mistyped single one is refused.

**Name and trust (M.ORCH-T5182).** Each entry is a DNS name or address with an optional port. The name is resolved again on
every request to the rendezvous and every relay dial (`RendezvousDial`: no connection is reused), so a host's new address
is used at the next registration once DNS has it. The host is trusted only by its certificate: it chains to the mesh root,
isn't revoked, and the roster this node holds gives its NodeId the `rendezvous` role. Its name and address are compared
with nothing. So moving the relay to another host is issuing it a certificate (`orchestrator mesh rendezvous issue`) and
changing `MeshRendezvous` on each node. Issue it while the old host still runs or the nodes are linked: a node refuses the new
host until it holds the roster that lists it.

The gateway answers `GET /mesh/rendezvous` on loopback only (404 elsewhere or with no rendezvous) with how the last
registration went: host, registered or why not, round trip, the public address the echo saw, and the roster versions there
and here. `orchestrator mesh doctor`'s `rendezvous` check reads it, when `MeshRendezvous` is set: fail when unregistered, warn
when only the relay works (the echo gave no address, or every open link is relayed).

**What the rendezvous knows.** Which nodes are online, their addresses, who connects to whom and when, and relayed byte
counts. Not the content of any channel, any secret or any key. If it is down, nodes on one LAN and nodes with a link
already up keep working; new remote links wait, then fall back to Tailscale while it is still configured.

## 7. LAN discovery (M.ORCH-T3699)

Every `MeshLanAnnounceSeconds` (5) and on network change, the link manager multicasts to `239.255.77.77:7447` (and the
IPv6 link-local equivalent `ff02::7747`) an announcement: `meshTag` (the 8 bytes of the mesh id),
NodeId, the SHA-256 of its certificate (which the dialled peer must present at TLS), addresses, QUIC port, unix time, and an ECDSA signature over those fields with the node key. A receiver ignores
other `meshTag`s, checks the NodeId is a member, verifies the signature with that member's certificate (cached from
earlier links or fetched from the roster's certificate list), and drops announcements more than 120 s old or not newer
than the last seen from that NodeId. A valid announcement is only a hint: the link is still authenticated by mutual TLS.
On a network that blocks multicast, the rendezvous's LAN candidates do the same job.

## 8. Peer links (M.ORCH-T3700, T3701)

**Decision: QUIC first, WebSocket second, same security in both.**

- **QUIC carrier.** `System.Net.Quic` over MsQuic, UDP `MeshQuicPort` (7445), TLS 1.3 only, ALPN `mindattic-mesh/1`,
  client and server certificates both required and validated as in section 3. 0-RTT is off (no replayable early
  data). Idle timeout 30 s, keep-alive 10 s, connection migration on so a laptop changing networks keeps its link.
- **WebSocket carrier.** For networks that block UDP: a WebSocket to the peer's Gateway on 7443 at `/mesh/link`, or a
  WebSocket spliced by the relay. Inside it, `SslStream` runs TLS 1.3 with the same mesh certificates both ways and the
  same ALPN, and the mux framing (contract section 5) carries the channels. The outer TLS of the Gateway or relay is
  only a carrier; it is not what authenticates the peer.
- **Path order.** The link manager tries candidates in this order and keeps the first that completes: LAN, direct
  public, punched, overlay address (Tailscale or MindAttic.Mesh, while present), relay over QUIC, relay over WebSocket.
  It reports the path (`lan`, `direct`, `punched`, `overlay`, `relay`, `relay-ws`) and the RTT to `orchestrator mesh
  doctor` and the dashboard (M.ORCH-T3707).
- **Hole punching (M.ORCH-T3701).** Every direct candidate is dialled at once and the first to complete is kept (ties by the
  order above); the relay is dialled only after `MeshPunchTimeoutSeconds`. System.Net.Quic can't take over an existing
  socket, so the punch is a hand-over: probes go out from a plain UDP socket on `MeshPunchPort` (7448, the port whose
  public address the node registers through the echo) every `MeshPunchProbeMs` (200), the socket closes once the peer is
  heard, and QUIC binds the same port while the NAT mapping is still open: the lower NodeId dials from it, the other accepts
  one connection on it. One punch runs at a time; a second peer needing one meanwhile takes the relay until the direct retry.
  Code: `Candidates`, `HolePunch`/`PunchPort`, `PathSelector` and `RendezvousClient` in Core/Mesh/Transport.
- **One link per pair.** When both sides dial at once, the link dialled by the lower NodeId is kept and the other is
  closed after the handshake.
- **Links in code.** `IPeerLink` (open and accept streams, close, metrics: RTT, bytes, carrier, path) has two carriers:
  `QuicPeerLink` (with `QuicPeerListener`) and `WssPeerLink`, whose streams are multiplexed over the inner TLS stream by
  frames of stream id, type (open, data, fin, credit) and length, with per-stream credit flow control (section 9).
  `PeerConnectionManager` adopts every link (a roster-refused peer is closed, the one-link-per-pair rule applies), keeps a
  peer's link up with a dial function the caller supplies, and answers the Gateway's `/mesh/link`. Every handshake goes
  through `PeerValidator` built with `RosterStore.Refuses`.
- **Reconnect.** Jittered exponential backoff from `MeshLinkRetryMinMs` (500) to `MeshLinkRetryMaxSeconds` (30) after a link drops; after a
  dial that fails, from `MeshLinkDialRetryMinSeconds` (8) to `MeshLinkDialRetryMaxMinutes` (10), started over when a link to the peer comes up
  (dialled by either side) or a newer roster is applied (M.ORCH-T5025), so a peer that is switched off is dialled ever less often. Channels that can resume (ui-sync, term-stream,
  chat-session, file-transfer) resume from their last acknowledged position on the new link.

**Downgrade.** There is nothing to negotiate down: TLS 1.3 only, one ALPN per major protocol version, and the carrier
choice changes only the path, never the authentication or the cipher suites (TLS 1.3's own downgrade sentinel covers
the version). An attacker who blocks UDP forces the WebSocket carrier or the relay, which costs speed, not security. A
peer whose `hello` reports a protocol version below `MeshTransportMinProtocol` is refused with a message naming both
versions, as `MeshCompat` does today.

## 9. Channels (M.ORCH-T3702 to T3705, T3711)

A channel is one QUIC stream (or one mux stream on the WebSocket carrier). Its first frame is `channel.open` with the
kind and metadata; the receiver checks the peer is allowed that kind and either accepts or closes with a reason.

| Kind | Streams | Carries | Allowed for | Priority |
|---|---|---|---|---|
| `rpc` | one per link, opened first | JSON-RPC 2.0: `hello` (protocol, build vN, roster version, capabilities), roster fetch, ping, health, `/mesh/join` and `/mesh/poke` equivalents, CLI start | every member | highest |
| `ui-sync` | one per link | MeshUiReplica rows and batches exactly as MESH_ARCHITECTURE.md section j (`{scope, k, v, deleted, rev, by, byUser, at, op}`, `{epoch, from, to, rows}`), acks with watermark | every member | high |
| `roster` | one per exchange | the roster `hello` each way, then the signed roster from the side holding the newer one (section 5), as 4-byte length-prefixed JSON of at most 4 MiB on the channel's stream | every member | high |
| `capacity` | one per exchange | a node's capacity (free RAM, CPU load, free subagent slots, admission level, its age when sent, how often it is measured) each way, one channel message of JSON (`CapacityExchange`, T3800) | every member | high |
| `term-stream` | one per watched or driven session | the bytes and control messages `/sessions/{id}/stream` carries today, with the keyboard-holder rules | peer scope: list, watch, interact (as today) | normal |
| `chat-session` | one per remote chat | the `chat.*` subset the Gateway's `/chats` routes proxy to ChatHost | peer scope, same ACL and sharing as `/sessions` | normal |
| `file-transfer` | one per file | 1 MiB chunks, SHA-256 per chunk and for the whole file, resume from the last verified chunk, written to a temp name and renamed | every member, into the receiving node's inbox folder only | low |
| `deploy` | one per deploy | a build manifest (files, sizes, hashes, vN) then its files over file-transfer chunks; applied only through `run.ps1` and its busy gate | issuer nodes only | low |
| `db-tunnel` | one per SQL connection | TCP bytes to SQL Server's loopback port on mindattic-01 | the rendezvous node only accepts it; every member may open it | normal |

"Every member" and "peer scope" above mean the owner's machines. A link with a member's own (kept) machine on either end has scope
`member-node` and carries only `roster`, `rpc`, `term-stream` and `gateway`, each cut down to what `MemberNodeScope` lists;
both ends refuse the rest (M.ORCH-T5004, [GATEWAY_SCOPES.md](../contracts/GATEWAY_SCOPES.md)).

Every handler is the existing Gateway or Core logic with the authenticated NodeId (and its machine name from the roster)
in place of the peer token, so the ACL and sharing rules do not fork. Flow control is per stream (QUIC's own, or the mux's
credit window of 256 KB), so a big file never stalls a keystroke. Non-idempotent rpc calls carry a request id that the
receiver remembers for 10 minutes, so a retried call after a reconnect runs once.

**Channels in code (M.ORCH-T3702).** `ChannelKinds` names each kind with its priority and whether a link carries one at a
time (rpc, ui-sync). `ChannelRegistry` registers a handler per kind with who may open it, opens channels (`OpenAsync`:
the stream, then `channel.open`, then the answer within `MeshChannelOpenSeconds` (10), or `ChannelRefusedException` with
the reason) and serves a link (`ServeAsync`: refuses an unknown or unserved kind, a peer not allowed it, a second rpc or
ui-sync, or more than `MeshChannelsPerLink` (256) open). `ChannelFraming` frames a channel's messages as a 4-byte length
and the bytes, at most `MeshChannelMessageKb` (2048); a `PeerChannel` sends and receives them. On the WebSocket carrier,
`LinkMux` gives each stream a credit window of `MeshChannelWindowKb` (256): the open frame carries the opener's window,
the accepter grants its own, the reader grants back what it consumed once that reaches half a window, and a peer that sends
past its credit closes the link; one writer sends open and credit frames first, then data by the stream's priority. On QUIC
each channel is its own stream with QUIC's own flow control (System.Net.Quic exposes no stream priority).

**Channels on live links (M.ORCH-T3795).** `PeerConnectionManager` owns one `ChannelRegistry` (`Channels`) and starts its
`ServeAsync` on every link it keeps as `Adopt` takes it, before `LinkUp` fires; a link closed by the one-link-per-pair rule
is never served. That registry is the only thing that accepts a link's streams: a kind's handler is registered on
`manager.Channels` and its channels are opened through `manager.Channels.OpenAsync`. Roster gossip is the first user:
`RosterGossip.Attach` registers the `roster` handler, which reads the `hello` and calls `AnswerAsync`, and opens its
exchanges through the registry. A peer that hasn't registered the handler yet refuses the channel; it opens its own
exchange on every link it holds when it attaches, so the roster still crosses. The registry is built from the defaults of
the channel settings with the link's credit window; handing it the node's own `MeshChannelMessageKb`,
`MeshChannelOpenSeconds` and `MeshChannelsPerLink` through the Gateway's `--mesh-*` arguments is a follow-up.

**Files and builds (M.ORCH-T3703).** `FileTransfer` runs one file per `file-transfer` channel: the sender's `offer`
(relative path, size, SHA-256, chunk size), the receiver's `resume` with the first chunk it lacks (or `refused`), then
chunks of `MeshFileChunkKb` (1024, kept inside the channel's largest message), each its index, its SHA-256 and its bytes.
The receiver checks every chunk before appending it to `.partial\<sha256>.part`, so a transfer cut off resumes from the
last verified chunk, checks the whole file's SHA-256 and only then renames it into place (`done`); a failed chunk stops the
transfer with the verified ones kept, a failed whole file is deleted. Files over `MeshFileMaxMb` (4096) and paths rooted or
out of the receiver's folder are refused; a transfer waits `MeshFileStallSeconds` (60) for its next message. The Gateway
(`GatewayDeployChannel`) keeps members' files in `mesh-inbox\<peer>`. A file goes out through `POST /mesh/send`
(`GatewayPeerFile`, M.ORCH-T5189), on loopback only and with the owner's own interact token, never a peer's: `{ machine, file }`
is sent under the file's own name to the machine the roster names (404 with a reason when it names none, 502 with no link or
one lost on the way, else `{ ok, reason, resumedFrom }`). `orchestrator mesh send <machine> <file>` calls it, and
`orchestrator mesh collect <folder>` moves what arrived out of `mesh-inbox` on the other side. `DeployChannel` sends a build's manifest (core app,
commit, vN, every file's path, size and SHA-256; at most `MeshDeployMaxMb`, 4096), then each file as a `FileTransfer` on the
same channel checked against the manifest, into `mesh-deploy\<app>-<commit>`; once all are verified the Gateway writes the
manifest beside that folder as `mesh-deploy\<app>-<commit>.manifest.json` (`app`, `commit`, `version`, and `files` each
with `path`, `size` and `sha256`), drops the empty `.partial` folder, and installs the build from there without building
it (`orchestrator node update --app --commit --staged <folder>` here: update-node-app.ps1 -Staged and run.ps1 -Staged,
which checks every file against the manifest again and keeps the busy gate and CliHost survival, T3799, T3815) and
answers with its exit code within `MeshDeployTimeoutMinutes`. Only members the roster names as issuers may open `deploy`
(`DeployChannel.FromIssuers`). A member's own machine takes no build and no file from anyone (M.ORCH-T5007): both receivers ask
`NodeOwnership.Here()`, whose machine this one's own signed certificate and roster say it is, before anything is written and
again before the build is applied or the file kept. One that can't say refuses too; one with no certificate, or one from
before keepers, is the owner's. A refused build isn't tried again over SSH. `ShipOrFallbackAsync` takes today's path when there is no link or the peer refuses the
channel. The daemon passes these five settings to the Gateway as `--mesh-file-chunk-kb`, `--mesh-file-max-mb`,
`--mesh-file-stall-seconds`, `--mesh-deploy-max-mb` and `--mesh-deploy-timeout-minutes` (T3814); `orchestrator mesh
deploy` choosing the channel needs a route from the CLI to the Gateway's link manager (follow-up).

The folder a sender ships is the layout run.ps1 -Staged installs, with the manifest naming every file in it and nothing
else there (a file the manifest doesn't name, or a missing one, stops the install): for MindAttic.Orchestrator,
`MindAttic.Orchestrator.Wpf.exe` (required), `MindAttic.Orchestrator.Daemon.exe` and `.publish.json` at the top, and the
`Cli`, `CliHost`, `Gateway` and `TermViewer` folders, each installed only when it holds its exe (a build without `Cli`
leaves the installed CLI as it is). The manifest's `commit` is the one `--commit` names. An app whose run.ps1 takes no
-Staged is built from the commit as before.

**Node capacity (M.ORCH-T3800).** The daemon writes each reading it takes for its `mesh_resources` row (every
`MeshResourcePublishSeconds`, 30) to this machine's `CapacityBook` too (`capacity.json` in the node keys folder) before it
publishes the row, so a node whose shared database is out of reach still has one to send. The Gateway's `CapacityExchange`
serves the `capacity` channel and, on each link this node dialled, opens an exchange as the link comes up and again every
interval the reading names: the opener sends its reading, the answerer keeps it and answers with its own, so one exchange
refreshes both sides. Each peer's latest reading is kept with when it arrived (`peer-capacity.json`) and dropped when its
link goes down. `NodeCapacity.PeersFor` (the placement `orchestrator next --claim` runs, T3775) takes a peer's link reading
over its row while the reading's age (its age when sent plus the time since) is within `MeshPaceStaleSeconds` (120); with
no MindAttic link (as under Tailscale) or a stale reading it falls back to the row.

**UI state over peers (T3704).** Stage 1: rows keep their order from the shared database's `mesh_ui_rev`; ui-sync
replaces the `/mesh/poke` hint and the `/mesh/ui/stream` WebSocket as the push path, and the 30 s read of the store stays
as the floor. Stage 2, so the database can become optional: a row written while the store is unreachable carries a
hybrid logical clock `(wallMs, counter, NodeId)`; merge stays last-writer-wins per key, ordered by `rev` when both rows
have one and by the clock otherwise, ties broken by NodeId; the outbox writes it to the store when it is back with
`if-unchanged`, as section j already says. Anything that must happen at most once (claims) stays in the database with
fencing.

**UI sync on a live node (M.ORCH-T3802).** The Gateway hosts `PeerReplicaSync` (T3704) beside its link manager: it builds a
`MeshUiReplica` on this machine's live `JsonStore`, whose `mesh-ui` state row in orchestrator.db is the kept copy the
dashboard, daemon and CLI already share, and attaches it to `MeshLinkHost.Manager` once the node is enrolled. So the Gateway
needs no store of its own and no route to the dashboard: rows those processes take in reach it on the next look at the kept
copy (every `MeshUiPeerSyncMs`, 1000) and go to the peers, and the rows peers send are kept in that same row, where the other
processes' replicas take them in. The daemon passes `MeshUiPeerBatchRows` (500) and `MeshUiPeerSyncMs` as the Gateway's
`--mesh-ui-peer-batch-rows` and `--mesh-ui-peer-sync-ms`. When the replica's restore epoch changes after a link came up, its
digest goes again on every live ui-sync channel marked `ask`, and the peer answers with the rows it lacks and its own
digest, so two nodes that move to a new epoch one after the other (each ignoring the other's digest until it gets there)
still catch up.

**Sending never blocks reading (M.ORCH-T5468).** A session's receive loop only queues what it answers; one writer per
ui-sync channel sends the queue in order, gossip from other threads included. Both carriers grant credit only as the peer
reads, so two nodes answering each other's digest inline with more than a window each unread waited on each other for
good. A row or edit too big for one channel message on its own (`MeshChannelMessageKb`) isn't sent to peers; it is logged
once and still travels through the shared database. A write that fails ends the channel, and the link opens a new one.

**Topics over peers (M.ORCH-T5753).** Each side also sends `topics` messages on the ui-sync channel: its machine's change
notices (`changed` in [app-bus.md](../app-bus.md)), the latest per topic as the channel opens, then those that moved, gathered
for `MeshPokeDebounceMs`. Both sides send, so a link only the spoke can dial carries changes both ways. Only `sessions`,
`usage`, `stats`, `members`, `ticket` and `consents` go, and only the sender's own: nothing is passed on from another peer. The
receiving Gateway files them under the machine the roster names for the link's node, whatever the message says, and puts them on
its daemon's bus. A member's own node has no ui-sync channel, so it sees only its own topics. An older node ignores the message
and still gets the `POST /mesh/poke`; so does every peer with `replica.sync = sql`, where no channel opens. `/mesh/ui/stream`
carries the same as `{"topics":[...]}`: down to a client whose hello says `"topics":true`, and up from any client after its hello.

**Which process runs what (M.ORCH-T4097).** The ui-sync channel and `PeerReplicaSync` run only in the Gateway; UiHost, the WPF
dashboard and the daemon open no mesh link. Each of those three keeps its own `MeshUiReplica` under a `MeshUiFollower`
(UiHost's is `DashboardModel.MeshUi`), which reads the shared database through `SqlReplicaSync` and, in the same process,
keeps a `MeshUiStreamClient` WebSocket to every paired peer's `/mesh/ui/stream`. A peer's `ui` poke arrives at this machine's
Gateway (`POST /mesh/poke`), goes to the daemon's inbox as a `mesh-ui` message and out again on the daemon's status stream to
every subscriber. UiHost follows that stream (`DashboardModel.FollowStatusAsync`) and hands the `mesh-ui` kind to
`MeshUi.Hinted(rev, epoch)` through `DashboardModel.Bus`, as WPF's window does, so a hint naming a revision above the
watermark (or another epoch) reads the store at once; the read every `MeshDashboardReadSeconds` (`MeshFeed`) stays as the
floor. Rows the Gateway took over ui-sync are in the kept `mesh-ui` row, which a follower's replica absorbs only as it next
writes that row; no follower calls `MeshUiReplica.Sync()` on a timer. So with `replica.sync = peer`, where the followers
leave the store alone, UiHost and WPF show a peer's row from a `/mesh/ui/stream` batch or after their replica's next write,
not from the hint.

**Login colours in UiHost (M.ORCH-T4137).** In a mesh a login card's colour is the shared `login/{email}/color` row's when
UiHost's replica holds one (a cleared row gives the email's own colour, `LoginLook.OwnColor`), laid over the login's local
`tabColor` by `LoginCardsFeed`; the cards are worked out again as soon as such a row changes. UiHost doesn't write the peer's
colour into the login folder, as WPF's `ApplySharedColorsAsync` does.

**Tab colours in UiHost (M.ORCH-T4103).** In a mesh `TabsFeed` lays a tab's shared `tab/{gateway|id}/color` row over its
colour in the tabs slice (a cleared row gives its login's again, a null colour), on every pass and again as soon as such a row
changes. `TabActions.Recolor` sets a tab's own colour in `TabsModel` and writes that row (`TabsFeed.ShareColor`), as WPF's
`RecolorCli` does. No command reaches it yet: the contract has none that sets a tab's colour.

**Tab order in UiHost (M.ORCH-T4100).** In a mesh `TabsFeed` lays each login's tabs out by the shared `tab/{gateway|id}/order`
rows (`TabOrder.Arrange`, the rule WPF's strip uses: tabs with a row sort among themselves, the rest keep the slot the order
they started in gives them), on every pass and again as soon as such a row changes. `cmd.tabs.reorder` writes the rows
`TabOrder.Moved` picks (one when the move fits between its neighbours' keys, else a fresh key for each of the login's tabs) and
ticks the follower. A local session's key is `{machine name}/{id}` (`TabsFeed.HereGateway`, `Environment.MachineName` as in
WPF); a peer machine's tab id is its key already. Outside a mesh nothing is read or written.

**Edits without the store (M.ORCH-T3803).** `replica.sync` (`MeshUiReplicaSync`, Settings modal and the Gateway's
`--mesh-ui-sync`) picks how rows travel: `sql` only through the shared database (the Gateway hosts no `PeerReplicaSync`),
`both` (the default, what ran before) through the database and over links, and `peer` the same with every edit going to
the peers at once. An edit the store hasn't answered goes to the peers as a `PeerEdit` `{key, value, baseRev, writer, hlc,
opId, at}` on an `edits` message of the ui-sync channel: with `peer` every one, with `both` once the store can't be reached
(the replica is offline or a send of the edit failed). `hlc` is the writing node's `HlcClock` reading `(wall ms, counter,
NodeId)`: a reading never goes back, and every reading received moves the clock past it. `MeshUiReplica.Apply(PeerEdit)`
keeps, per key, the edit with the higher reading (ties by NodeId), shows it over the store's row while the store holds no
revision above its `baseRev`, keeps it in the `mesh-ui` row beside the rows (`Saved.Peer`) and drops it with them on an epoch
change; the store's row above `baseRev` (this edit's own answer once the outbox gets through, or a newer write) replaces it.
Each side sends the edits it holds after its digest, and an edit the replica takes goes on to the other links, so it reaches
every node. The two paths are `IReplicaSync`s (M.ORCH-T3913): `SqlReplicaSync` sends the outbox to the shared database and reads
above the watermark, as the follower, the CLI and the dashboard's settings flush always did, and `PeerReplicaSync` stamps and
gossips. With `peer` there is no `SqlReplicaSync`: the follower, the CLI and the dashboard leave the database alone, the edits
wait in the kept outbox until the Gateway's `PeerReplicaSync` stamps them, and a stamped edit leaves the outbox (`Settle`) and
stands as the peer edit. Anti-entropy goes by key ranges (M.ORCH-T3915): on (re)connect, an epoch change or `CatchUp` each side
sends `ranges`, its sorted keys split into at most `MeshUiDigestFanout` (16, 2 to 256) ranges `{from, to, count, hash}`, `from`
inclusive and `to` exclusive (null is the end), the hash over each row's key and revision and each peer edit's key and HLC. The
other side skips a range whose count and hash match its own and splits one that differs by its own keys, sending those back;
once either side holds at most `MeshUiDigestLeafKeys` (64, 1 to 5000) entries there it sends a `digest` of just that range
(`from`, `to`) with `ask`, and each side answers with that range's rows and peer edits the other lacks. A digest without
`from`, an older node's, still covers every key, and marks that link's peer as an older node, which ignores `ranges`
(M.ORCH-T4008): the newer side sends it the digest of every key back once, so it answers with the rows the newer one lacks,
and on an epoch change or `CatchUp` sends it that digest with `ask` instead of ranges, so a rolling deploy still converges both
ways. The two settings reach the Gateway as `--mesh-ui-digest-fanout` and `--mesh-ui-digest-leaf-keys`. So a node shows the same whatever order rows and edits reach it (M.ORCH-T3916), a key keeps every
edit the store hasn't passed unless another held one makes it moot (a base as high and an HLC as high) and shows the one with the
highest HLC among them: an edit the store passes no longer hides a lower one made on a later revision. `MeshUiSyncPropertyTests`
runs seeded store rows, HLC edits and dropped and restored links over three nodes in a line (A-B, B-C) and checks every node
ends with the rows of one replica fed every store row through `Apply(Batch)` and every edit through `Apply(PeerEdit)`; an equal
HLC goes to the higher NodeId and an equal revision keeps the held row. Every row the store numbered that a replica takes in
raises `MeshUiReplica.Took`, shown or not, and `PeerReplicaSync` sends it on to the other links from that rather than from
`Changed`, so a row reaching a node under a peer edit it shows still reaches the next node at once, not at the next range
compare (M.ORCH-T4007); the property test converges without `CatchUp`. That includes rows another process kept that a replica
takes in while keeping its own copy after an edit or a pushed row, not only on its periodic `Sync` (M.ORCH-T4018).

**Terminal and chat streams (M.ORCH-T3705).** `TermStreamChannel` and `ChatSessionChannel` (Core/Mesh/Transport/StreamChannels.cs)
carry the session's or chat's id in the `channel.open` metadata (`session` and `mode` = `watch`; `chat`), and the handler answers
once more (`ChannelAdmission`, a `ChannelAnswer`) after its own ACL decides, before anything else crosses; a refusal there is a
`StreamRefusedException`, final, never retried on the other path. A term-stream then carries WebSocket frames (RFC 6455 over the
channel's stream, no upgrade, no keep-alive), one CliHost frame per binary message, exactly as `/sessions/{id}/stream`: the
Gateway serves it with `GatewayTermChannel`, which calls the route's own `GatewayApp.ServeStreamAsync` as a mesh peer (the owner,
peer scope, named by its roster machine), so grants, sharing, masking, pause, consent, audit and the keyboard rules don't fork,
and the stream ends when the roster refuses the node. `TermStreamChannel.ConnectAsync` opens it over the link when the manager
holds one and falls back to the Gateway over the overlay otherwise. A chat-session carries one JSON-RPC 2.0 object per channel
message (the `chat.*` subset, notifications for what a chat streams); the chat relay that serves it is M.ORCH-T3711.

**A peer's session from this machine (M.ORCH-T3880).** The Gateway serves `GET /mesh/peers/{machine}/sessions/{id}/stream`
(`GatewayPeerStream`), a WebSocket on loopback only, with the owner's own interact token as `POST /mesh/deploy` takes
(never a peer's); `?mode=watch` only watches. The machine is resolved to its NodeId through the roster's members that
aren't refused, and `TermStreamChannel.ConnectAsync` opens that peer's term-stream before the upgrade, with no overlay
fallback: a machine the roster doesn't name answers 404, no link (or a channel that can't be had) 502, the peer's ACL
refusal 404. Then the socket is accepted and CliHost frames cross both ways between a `WebSocketFrameStream` on it and
the channel, each as read (a Hello's flags, `ScreenText` among them, kept), except `RefreshToken` frames, which the link
has no credential for and drops. The client side (M.ORCH-T3882) is `GatewayClient.ConnectPeerAsync` on this machine's own
gateway (`GatewayClient.LocalRemote`), with no token refresher; `PeerStreams` tries it first when `mesh.transport` includes
the MindAttic transport and falls back on any failure to the peer's own client over Tailscale (a link refusal is not
final: the link attaches as the peer scope, while the caller's client may hold the owner key). The dashboard's peer tabs,
the Team Wall, the TermViewer pop-out, `clis send-keys` to a peer and `mesh mirror-check` open their streams through it.

**SQL (db-tunnel).** SQL Server on mindattic-01 then listens on loopback only. The node's connection string points at a
local port the Gateway opens, which tunnels to it. SQL keeps its own logins and TLS; the tunnel adds mesh
authentication in front, and removes the need to expose 1433 on any network.

Under option (a) (M.ORCH-T4506) mindattic-01 runs only the rendezvous, so the rendezvous serves the channel there
(M.ORCH-T4647): started with `--db-tunnel-target <port>` (off when unset), it answers `GET /mesh/link` on its HTTPS port
as a Gateway does. The WebSocket needs no client certificate; inside it mutual TLS with the rendezvous's own mesh
certificate proves the member, who must belong to the rendezvous's own mesh (its root among `--root`) and not be refused
by that mesh's roster. Each db-tunnel channel on such a link goes, through Core's `DbTunnel.Register`, to
127.0.0.1:`<port>` and nowhere else. The bytes are never read or logged. Members' Gateways set `MeshDbTunnelHost` to the
rendezvous and `MeshDbTunnelPort` to the local port their connection string names.

The rendezvous is no roster member, so a member's Gateway reaches it on a link of its own (M.ORCH-T4661): when
`MeshDbTunnelHost`, read as a rendezvous address at `MeshRendezvousPort`, is an address `MeshRendezvous` lists, the
Gateway learns the rendezvous's NodeId from the certificate it proves on an ordinary HTTPS handshake, dials its
`/mesh/link` with `WssPeerLink.DialAsync` as that NodeId, and runs `DbTunnel.Listen` on 127.0.0.1:`MeshDbTunnelPort` over
it. The link is not added to the node's peer links; it is redialled with the mesh's backoff (`MeshLinkRetryMinMs` up to
`MeshLinkRetryMaxSeconds`) whenever it drops, and the NodeId is learnt again after a failure. While it is down a SQL
connection to the local port is closed at once.

## 10. Relation to MindAttic.Mesh and IMeshOverlay (M.ORCH-T3706)

- **Different layers.** MindAttic.Mesh (M.ORCH-T3363) is an IP overlay: a VPN that gives each node an address in
  `198.19.128.0/20` and a name under `mesh.internal`, for any program (RDP from the phone included). The transport is
  links between Orchestrator processes and needs no overlay. If an overlay is up, its address is just one more
  candidate, still under mesh mutual TLS.
- **The seam.** `IMeshOverlay` (docs/contracts/OVERLAY.md) gains a third kind, `MindAtticTransport`. Its `Peers()` come
  from the roster joined with link state (`Online` = a link is up), `ResolveAsync(name)` returns the peer's NodeId
  endpoint, `Health` is `Up` when the rendezvous registration or at least one link is up, `Degraded` when only relayed
  links are up, `Down` otherwise, and `SelfAddresses` is empty and `IsOverlayAddress` always false, because a transport
  connection is not an IP address: the Gateway learns it came over the transport from the channel itself, with the
  NodeId already authenticated. A new `IMeshTransport` (open a channel to a NodeId, accept channels by kind) is what the
  Gateway and Core call to reach a peer.
- **The setting.** `mesh.transport` = `tailscale` (default until cut-over), `mindattic` or `both`. With `both`, peer
  traffic tries the transport first and falls back to the Tailscale URL in `mesh_members`; each request logs which one
  it used.
- **As built (M.ORCH-T3706).** The setting is `GatewaySettings.MeshTransport` (Settings modal, Vault Gateway group;
  `orchestrator gateway --transport tailscale|mindattic|both`), read through `Term.MeshTransportChoice`. The overlay is
  `Mesh/Transport/TransportOverlay` (kind `MindAtticTransport`), which `MeshLinkHost` registers with
  `MeshOverlayChoice.Register` when it starts the links. Its peers are named by machine with the NodeId as `DnsName`;
  `ResolveAsync` answers null, since a transport peer has no IP address. `MeshPeers.Routes(transport, machine)` gives
  the ways to reach a machine in the order to try them: the transport before Tailscale under `both`, and an online route
  before an offline one.

## 11. Threat model

Assets: the Claude CLIs a peer can drive (they hold commit rights), the shared database, node keys, issuer keys and the
root key, chat and terminal content, deployed builds. Adversaries: someone on the same LAN or Wi-Fi; someone on the
internet path or the ISP; whoever controls the rendezvous box; a thief with a lost laptop; malware running as another
Windows user on a node. Out of scope: malware running as the Orchestrator's own Windows user (it can already drive the
CLIs directly) and a compromised owner who approves a join.

| Component | Spoofing | Tampering | Repudiation | Information disclosure | Denial of service | Elevation of privilege |
|---|---|---|---|---|---|---|
| Node key store | another user reading the key: non-exportable CNG or DPAPI `CurrentUser`, user-only ACL | swapped key file: NodeId is the key's hash, peers notice the change | n/a | key never logged, backed up or sent | deleted key: node re-joins | admin on the node can take the key: revoke the node |
| Join | guessing a code: 60 bits, 5 tries, 10 minutes, rate limit at the rendezvous; MITM: two-way HMAC binding over the chain | CSR altered in flight: its hash is in the HMAC | approvals logged with approver, machine, NodeId | code shown only on the issuer's screen, never logged | code flooding: per-source limit, codes expire | joining without a person: every join needs an approval prompt |
| Roster and revocation | forged roster: signature by a non-revoked issuer, version must rise | rollback to an older roster: versions only go up | every roster records who signed and why | lists machine names and NodeIds only | a stolen issuer revoking everyone: root override, owner recovers | an issuer can mint nodes: issuers are owner nodes only; revoke a lost one |
| Rendezvous | fake rendezvous: needs a mesh cert with the `rendezvous` role | altered candidates: worst case a failed or relayed link, mTLS still decides | registration and relay logs per NodeId | sees who talks to whom, addresses, sizes and timing; no content | down: LAN and existing links keep working, Tailscale fallback while configured | none: it can't open channels it isn't a party to |
| Relay | n/a (end-to-end mTLS through it) | dropped or altered packets: TLS detects, link reconnects | byte counts per node | ciphertext only | quotas per node; one node can't starve others | none |
| LAN join (section 4.1) | fake issuer: the announcement's HMAC needs the code and names the one certificate taken; a replay leads only to the real issuer's addresses | bodies inside TLS 1.3, CSR and certificate in the MACs | step, address and status logged | reveals that a code is live, its handle and the issuer's addresses | wrong codes burn the live ones, as on the direct path: per-address throttle, 8 connections, on-link addresses only | joining without a person: every join needs an approval |
| LAN discovery | fake announcement: signed by a member key, 120 s window, monotonic per NodeId | n/a | n/a | reveals that a mesh node is on this LAN and its addresses | announcement flood: rate limit per source, ignore non-members | none: only a hint, link still mTLS |
| Peer link | impersonating a peer: mutual TLS 1.3 to the mesh root, NodeId in roster, expected NodeId | TLS record integrity | link open and close logged with NodeId and path | TLS 1.3 encryption; 0-RTT off | UDP blocked: WebSocket carrier; reconnect backoff | old protocol peer: `MeshTransportMinProtocol` |
| Channels | n/a (identity from the link) | replayed rpc: request ids remembered 10 minutes; ui-sync idempotent by `op_id` | the Gateway's existing session and interact logs, now with NodeId | channel access by kind and ACL; file-transfer writes only to the inbox | per-stream flow control and priorities | deploy only from issuer nodes and only through the busy gate; db-tunnel only to the rendezvous node |
| Logs | n/a | n/a | n/a | no keys, codes, tokens or channel payloads logged; NodeIds and machine names are | log growth capped by LogPruner | n/a |

**Security review (M.ORCH-T3709)** checks each row: key storage, certificate validation (including the expected
NodeId on dial), replay, downgrade, join brute force, relay abuse, secrets in logs. Each finding is fixed or filed.

### 11.1 What listens beyond loopback (M.ORCH-T4457)

Every port the own transport opens on an address other than loopback. Nothing else in the transport listens off the
machine: the UiHost, CliHost, Daemon and CLIs stay on loopback or named pipes as before. The firewall rules are the
inbound Windows Firewall rules `setup-node.ps1` adds (M.ORCH-T4478, `Set-MeshTransportFirewall` in setup-common.ps1),
on the Private and Domain profiles only, so a node on a network Windows calls Public takes no inbound transport traffic.

| Process | Port and protocol | Bind address | What authenticates it | When it is open | Firewall rule |
|---|---|---|---|---|---|
| Gateway (`MeshLinkHost`) | UDP `MeshQuicPort` (7445), QUIC | `::` (every interface, IPv4 and IPv6) | mutual TLS 1.3 to the mesh root, NodeId in the roster and not refused (`PeerValidator`); ALPN `mindattic-mesh/1` | while the Gateway runs on a node that is enrolled (has its key, certificate and roster) and MsQuic is present | `MindAttic mesh transport QUIC (UDP 7445)` |
| Gateway (`LanJoinIssuer`) | UDP `MeshQuicPort` (7445), QUIC, shared with the row above | `::`, but only addresses on this machine's own subnets are answered | server TLS 1.3 only, ALPN `mindattic-join/1`; then the join code, both MACs and a person's approval | only while a join code made here is live, or used and still to be collected, on an enrolled node with `MeshLanDiscovery` on | the QUIC rule above |
| Gateway (`LanDiscovery`) | UDP 7447, multicast `239.255.77.77` and `ff02::7747` | `0.0.0.0` and `::`, joined to the groups | nothing at the socket; each announcement is signed with a member's node key and checked against the roster, 120 s window, newer than the last; it is only a hint and the link is still mutual TLS | while the node is enrolled and `MeshLanDiscovery` is on (until M.ORCH-T4475 lands, only when a rendezvous is set too) | `MindAttic mesh transport LAN (UDP 7447)`, remote address LocalSubnet only |
| Gateway (`HolePunch`, then QUIC on the same port) | UDP `MeshPunchPort` (7448) | `0.0.0.0` | nothing at the socket for the probes (they carry the rendezvous's session id only); the QUIC connection that takes the port over is mutual TLS as on 7445 | only during a punch: from the rendezvous's start time until the peer is heard or `MeshPunchTimeoutSeconds` (8) pass, then for the one punched link | `MindAttic mesh transport punch (UDP 7448)` |
| Rendezvous (`MindAttic.Orchestrator.Rendezvous`) | TCP `--port` (7446), HTTPS with the relay's WebSockets; UDP `--echo-port` (7446), the reflexive echo | `--bind` (`0.0.0.0` by default) on its public box | HTTPS: mutual TLS 1.3, a mesh certificate under a root it was given, not refused by that mesh's roster (re-read on every request). With `--db-tunnel-target`, `GET /mesh/link` takes no outer certificate; the link's inner mutual TLS checks the member as on 7445 (M.ORCH-T4647). Echo: answers anyone, up to `--echo-per-minute` a source (M.ORCH-T5193), signed with the rendezvous key so a node can't be fooled about its own address | always, on the public box only: a systemd service on Linux (M.ORCH-T5180), a Windows service, or a Docker container; never on SnowCrash or Omni | the public box's own (see [rendezvous-runbook.md](rendezvous-runbook.md)); not added by setup-node |
| Gateway (Kestrel) | TCP 7443, HTTPS | under `mindattic`: loopback only (`Gateway.Bind` = `localhost`). Today it is what `Gateway.Bind` names, which setup sets to the node's Tailscale address plus loopback | interact token on every request; `/mesh/*` routes check loopback and the owner's own token as section 12.1 says | while the Gateway runs | none: on loopback it needs none, and the Tailscale rule (setup-node's existing one) covers it only while Tailscale is the path |

Gateway HTTPS on 7443 still binds `Gateway.Bind`, the node's Tailscale address plus loopback, whatever
`mesh.transport` says, until M.ORCH-T4441 binds it to loopback only under `mesh.transport = mindattic`; until then the
loopback-only bind in the row above is the target, not what runs.

Under `mindattic` the WebSocket carrier's `/mesh/link` on 7443 is reached only through the relay, since the Gateway is
not bound off loopback. A node behind a NAT whose router has no mapping open from inside takes inbound links only after
a punch or over the relay, firewall rule or not.

## 12. Migration off Tailscale (M.ORCH-T3706 to T3710)

1. **Install, off.** The transport ships with `mesh.transport = tailscale`. Nodes make keys, the first node creates the
   root and becomes an issuer, others join with codes. Links come up and are measured but carry nothing.
2. **Side by side.** `both` on SnowCrash and Omni: peer traffic prefers the transport, Tailscale is the fallback.
   `orchestrator mesh doctor` shows each peer's path on both.
3. **Soak and review.** 24 hours on both nodes (M.ORCH-T3708): replica convergence, stream latency, reconnects across
   sleep and network changes, relay fallback with UDP blocked. Then the security review (T3709).
4. **Owner sign-off, then default.** `mindattic` becomes the default (T3710). setup-node and setup-host stop requiring
   Tailscale: join codes replace whois and the nonce, the deploy and file-transfer channels replace `tailscale ssh` and
   `tailscale file cp` for setup and invites, and db-tunnel replaces SQL over the tailnet.
5. **Tailscale forbidden, then absent.** The migration ends (epic M.ORCH-T4343, SPEC.md E25) with `MeshForbidTailscale`
   on for SnowCrash and Omni, so neither node dials, binds or accepts on a Tailscale address or name nor starts
   tailscale.exe, and with `orchestrator mesh doctor`'s `no-tailscale` check ok on both machines. Tailscale is no
   longer a fallback for mesh traffic; the phone's RDP is outside the mesh and is not covered by this check.
6. **Rollback, per node.** Set `MeshForbidTailscale` off and `mesh.transport` back to `tailscale`; nothing else
   changes, because Tailscale config, peer keys and `mesh_members` URLs stay in place until the owner removes them by hand.

### 12.1 As built: each peer's path in the mesh commands (M.ORCH-T3707)

The CLI owns no links: the gateway's link manager does. The gateway answers `GET /mesh/paths` on loopback only (404
elsewhere, and on a node not enrolled) with one row per link: the peer's NodeId, its machine as the transport overlay
names it (the NodeId when the roster doesn't), the path kind and round trip from the link's metrics, and whether it is
up. A WebSocket relay reports `relay`, a link over the overlay's address `tailscale`. `MeshPaths.For` walks the kinds
`mesh.transport` selects in order (`both`: the transport, then Tailscale) and takes the first that reaches the peer: an
open link for the transport, a `tailscale ping` pong for Tailscale.

The gateway also answers `GET /mesh/flow` (M.ORCH-T4117), on loopback only and only for the owner's own interact token
(never a peer's; 401 without one, 403 for another, 404 on a node not enrolled), as `POST /mesh/deploy` checks. It is
`MeshFlow.Report` over the manager's links: per link the peer's NodeId, path kind, carrier, round trip, whether it is up,
its byte and message totals each way, errors, last activity and the bytes per second of the last sample window, and the
same counters per channel kind opened on it. The links count into the process's one `FlowRegistry`
(`FlowRegistry.Process`, sampled as the machine's `FlowSampleMs` and `FlowHistoryMinutes` settings say), which the gateway
hands to `MeshLinkHost.StartAsync`. Totals and rates only: no token and nothing of what a link carried is returned or logged.

**A peer's gateway over its link (M.ORCH-T4084).** The gateway answers `GET /mesh/peers/{machine}/health` on loopback only
and only for the owner's own interact token (never a peer's), as `GET /mesh/flow` checks. The machine is resolved to its
NodeId through the roster's members that aren't refused, and `PeerRpc.CallAsync` opens the link's `rpc` channel, sends one
JSON-RPC 2.0 `health` request and closes it; the peer's gateway (`GatewayPeerRpc.Register`) answers what its own
`GET /health` does (`ok`, `version`, `protocol`, `dashboard`). A machine the roster doesn't name answers 404, no link, a
peer from before the rpc channel or a failed call 502 with the reason. A link carries one rpc channel at a time, so a second
call while one is open is refused and takes the other path. `MeshDoctor.HealthOver` is the chooser, in `PeerStreams`'
order: the link first (`GatewayClient.PeerHealthAsync` on `GatewayClient.LocalRemote`) when `mesh.transport` includes the
MindAttic transport, then the member's recorded URL when it includes Tailscale too and the link didn't answer; under
`tailscale` only the recorded URL, as before. The answer names which carried it (`Health.Via`, "over its mesh link" in the
detail), and one over the link needs no pin, since the link is mutual TLS. `orchestrator mesh doctor`'s `health <machine>`
check and `orchestrator mesh handshake`'s gateway step (and its dashboard flag) go through it. Still on the recorded URL
only: `mesh compare`'s capture, ui-dump and ui-live, and `mesh join`'s pairing without a code.

`orchestrator mesh doctor` adds a `path <machine>` check per peer: ok over lan, direct, punched or tailscale, warn over
a relay, fail when no selected transport reaches it, with `{ path, latencyMs, transport }` as its figures in `--json`.
The Tailscale-only checks (tailscale, ping, dns, firewall) run only when the setting selects Tailscale, and the gateway
is asked only when it selects the transport. `orchestrator mesh handshake` takes the path check through its doctor step.
The other commands name it too (M.ORCH-T3892), through `MeshPaths.Reader`, which reads the gateway's links once (only when
the setting selects the transport) and pings a peer only when Tailscale is reached: `mesh compare` prints `Path to
<machine>: relay in 42 ms.` after its three files and adds `Path` and `LatencyMs` to `Peer` in `--json`; `mesh versions`
has a Path column per node (`here` for this machine) and `path` and `latencyMs` on each `--json` row; `mesh join` and
`mesh deploy` end each member's or node's line with `(over relay in 42 ms)`, or `(unreachable)` when no selected transport
reaches it. The path is how the peer is reached under the setting when the command ran, not a trace of the bytes a deploy
or a pairing sent.

`mesh compare`'s three reads of the peer go the same way as the health (M.ORCH-T4242). The rpc channel's `capture`,
`ui-dump` and `ui-live` methods answer what the peer's `GET /mesh/capture`, `/mesh/ui-dump` and `/mesh/ui-live` answer a
peer's token: `{ png, sidebar }` with the PNG as base64, or `{ json }` with the CLI's own output, or `{ error }` saying
why not. An answer has to fit one channel message (`MeshChannelMessageKb`); a capture or dump that doesn't answers the
error instead. This machine's gateway serves `GET /mesh/peers/{machine}/capture`, `/ui-dump` and `/ui-live` beside
`/health`, under the same checks, and `GatewayClient.PeerCaptureAsync` and `PeerUiDumpAsync` ask them. `PeerRpc.OverAsync`
chooses per read in `MeshDoctor.HealthOver`'s order: the link under `mindattic`, the link then the peer's Tailscale URL
under `both`, only the URL under `tailscale`. The reads run one after another, since a link carries one rpc channel at a
time. `mesh compare` prints `Read from <machine> over its mesh link.` (or each read's carrier when they differ) after
the path line, and `Via` on `Peer` in `--json` lists them in order.

`mesh join` without a code pairs the same way (M.ORCH-T4243). The rpc channel's `join` method takes `POST /mesh/join`'s
body as its params and answers `{ peerKey }` or `{ error }`. The peer admits only when the link's authenticated NodeId is
the roster member the params name, not refused, which stands for the Tailscale whois check; `orchestrator mesh admit`
still checks and spends the nonce. This machine's gateway serves `POST /mesh/peers/{machine}/join` on loopback for the
owner's own interact token, `GatewayClient.PeerJoinAsync` asks it, and `MeshJoin.Over` chooses between `MeshJoin.Link` and
`MeshJoin.Http` in the same order. Over the link the two peer keys cross only the link and this machine's loopback, and
neither end logs them.

A peer needs no gateway URL (M.ORCH-T5188): `gateway_url` and `gateway_pin` on a `mesh_members` row are optional. Such a
peer is kept by its roster NodeId: the remote's `Link` is `mindattic-mesh://<meshId>/node/<NodeId>` (`GatewayRemote.NodeId`
reads it), with no URL, pin or peer key, and the signed roster stands for the pairing, so no nonce or key is traded.
Under `mindattic`, `mesh join` keeps every roster node this way and needs only this machine's gateway running on loopback,
and the daemon's pairer keeps every live member (a `mesh_members` row on this protocol, seen within
`MeshPeerStaleSeconds`) that the roster names, calling no `/mesh/join`. The pairer leaves a peer already held with a URL
and a peer key as it is, since its calls take the link under `mindattic` anyway and the rollback in section 12 needs
both; `mesh join` replaces it. Under `both`, members with a URL pair as above, which still needs this machine's gateway on
its overlay address, and those without one are kept by NodeId. `mesh admit` keeps a joiner with no URL the same way.
Of two accepted keys with one machine name the one added last is kept. Calls and session streams over the link
(`GatewayClient`, so the Team Wall too, and `PeerStreams`) address the machine the roster names for the remote's NodeId
now (`GatewayRemotes.RosterMachine`, which follows a rotated key), so a renamed node is still reached, and keeping it
again replaces the remote under its old name.

## 13. Settings

Every number here is a Vault setting (ORCH-LAW-5); defaults in brackets: `MeshNodeCertDays` (90),
`MeshJoinCodeMinutes` (10), `MeshJoinCodeAttempts` (5), `MeshRotateGraceHours` (24), `MeshRendezvousPort` (7446),
`MeshRendezvousRegisterSeconds` (25), `MeshRendezvousAnswerSeconds` (10), `MeshRendezvousReturnSeconds` (300),
`MeshQuicPort` (7445), `MeshLinkIdleSeconds` (30), `MeshLinkKeepAliveSeconds` (10), `MeshLinkHandshakeSeconds` (10),
`MeshLinkRetryMinMs` (500), `MeshLinkRetryMaxSeconds` (30), `MeshLinkDialRetryMinSeconds` (8), `MeshLinkDialRetryMaxMinutes` (10), `MeshCloseRetiredKeys` (on), `MeshPunchTimeoutSeconds` (8), `MeshDirectRetrySeconds` (60), `MeshPunchPort` (7448), `MeshPunchProbeMs` (200), `MeshLanAnnounceSeconds` (5), `MeshLanDiscovery` (on),
`MeshRelayMbpsPerNode` (20), `MeshRelayGbPerDay` (50), `MeshTransportMinProtocol` (1), plus `mesh.transport`
(`tailscale`), `replica.sync` (`both`) and the rendezvous addresses (`MeshRendezvous`).

## 14. Open questions for the owner

- Whether the overlay (MindAttic.Mesh, M.ORCH-T3363) is still wanted once this transport carries all Orchestrator
  traffic; it would then serve RDP and non-Orchestrator traffic only.
- Where the root key's offline copy lives (a USB key in a drawer, or the owner's password manager as an attachment).
- Browsers and phone apps that are not nodes (paired devices, not mesh members) are designed in
  [remote-clients.md](remote-clients.md) (M.ORCH-T3883); they reuse sections 4, 5 and 6 and are not part of this transport.
