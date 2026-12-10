---
layer: design
status: living
ticket: M.ORCH-T3883
---
# Remote clients: a browser or phone app that is not a mesh node

Epic M.ORCH-T3575, feature M.ORCH-T3820 (Remote clients reach the backend), story M.ORCH-T3851. Owner direction
2026-12-07 (M.ORCH-T3807).

## 0. Read this first

**Nothing in this page is built yet except the pieces named "exists today".** No Gateway route serves a browser, no
device can pair, no device key is recorded and no `remote` caller role exists. The feature is parked
([architecture.md](architecture.md) sections 8 and 10). Each section marks what exists and what is design.

**Phone access today is Tailscale plus RDP** into the person's own node, where the app shows its phone layout
(M.ORCH-T3597). That stays the documented way until the web app's live check passes. The mesh itself is being moved off
Tailscale by epic M.ORCH-T4343; this page does not design that and only says where it matters (section 5).

The remote client has two parts that stay apart:

- the **web app** a browser loads (M.ORCH-T3826) or a phone app wraps (M.ORCH-T3827, design in M.ORCH-T3998);
- the **device**, a paired phone or browser profile that holds a key the node knows.

A remote client is not a mesh node. It has no node certificate, no peer key, no SQL login and no rights beyond the
list in section 6.

## 1. What exists today

| Piece | State | Where |
| --- | --- | --- |
| Gateway, HTTPS, default port 7443, default bind `127.0.0.1` | exists | `src\MindAttic.Orchestrator.Gateway\GatewayOptions.cs` (`--bind`, `--port`) |
| Gateway TLS certificate: `--cert-thumbprint`, `--cert-path`, else a self-signed `dev-cert.pfx` that clients pin by SHA-256 | exists | `GatewayCertificates.cs` |
| Bearer tokens `v1.<payload>.<signature>`, HMAC-SHA256 under `signing.key`, scopes `watch`, `interact`, `peer` | exists | `GatewayTokens.cs` |
| `POST /auth/token` with an owner key, a member key or a peer key; throttled per address (per key for a peer) | exists | `GatewayApp.cs` |
| Session routes `/sessions`, `/sessions/{id}/stream` (WebSocket, `?mode=watch` for read-only), grants and ACL | exists | `GatewayApp.cs`, `GatewayGrants.cs` |
| Mesh join with a one-time code: `POST /mesh/enrol`, `/mesh/enrol/collect`, `orchestrator mesh invite\|join\|approve` | exists, for nodes only | mesh-transport.md section 4.1 |
| Roster, revocation, rotation | exists, for nodes only | mesh-transport.md section 5 |
| Rendezvous service and its WebSocket link carrier (`GET /mesh/link`) | exists, node to node only | mesh-transport.md sections 6 and 8, [rendezvous-runbook.md](rendezvous-runbook.md) |
| UiHost caller roles `electron`, `tauri`, `maui`, `chathost`, `test` and the 1006 Forbidden answer (M.ORCH-T3801) | exists | `src\MindAttic.Orchestrator.UiHost\CallerRoles.cs`, [protocol.md](protocol.md) section 2 |
| UiHost and ChatHost sockets: loopback only, a per-start token in a user-only file in `%LOCALAPPDATA%\MindAttic\Orchestrator` (`uihost.token`, `chathost.token`), discovery files `uihost.json` and `chathost.json` | exists | [architecture.md](architecture.md) section 8 |

What does **not** exist: a Gateway `/app/*` route, a browser-facing sign-in, `orchestrator mesh client ...`, device
records in the roster, a `remote` caller role, a `RemoteClientsEnabled` setting, a web build, or any path from a
non-node through the rendezvous. Section 12 maps each to its ticket.

## 2. The rule that decides everything

UiHost and ChatHost never listen beyond loopback and a remote client never holds their token. A remote client reaches
them only through the Gateway, which checks the device on every request and forwards under a role that has no more rights
than section 6 lists. This keeps the line the existing docs draw: "Remote access is never through these sockets"
([architecture.md](architecture.md) section 8).

The path is: the paired device, the Gateway's `/app/*` routes (they check the device, the session, the origin and the
rate limit), then UiHost's `/ui` socket and ChatHost's socket on loopback under the role `remote`.

## 3. Pairing (design; Core part is M.ORCH-T3912)

The aim is the same shape as joining a node (mesh-transport.md section 4), with a client role and no node rights.

1. A person on the node, in the desktop app or with `orchestrator mesh client pair`, asks for a pairing code. It is
   shown once, as text and as a QR code, and valid `ClientPairCodeMinutes` (default 10), one use, burned after
   `ClientPairCodeAttempts` (default 5) wrong tries. The code comes from the CSPRNG; only its hash is held while it is live;
   it is never logged.
2. On the device the app or browser makes a key pair that cannot be exported: WebCrypto `extractable: false` in a
   browser (kept in IndexedDB), Android Keystore, iOS Keychain or Secure Enclave. It sends its public key, a device
   name and the code to the node's Gateway.
3. Binding, as for a node: both sides derive a key from the code and MAC the device's public key and the SHA-256 of the
   TLS certificate the device saw, so a person in the middle who presents another certificate fails. For a browser that
   cannot read the certificate, section 5 decides what is bound.
4. Approval: the node shows a prompt with the device name, user agent, source address and the first 8 characters of the
   device id. Nothing is recorded until a person approves, as for a join.
5. On approval the node records the device in the signed roster as a **client**: id (the base32 of the first 20 bytes of
   SHA-256 over its public key, like a NodeId), name, public key, added, added by, last seen, revoked. A client entry has
   no certificate, no issuer right and no link; peers do not dial it. Gossip carries it to every node, so a device paired
   on one node may sign in at another only if the owner allows it (open question 3).
6. Revocation is mesh-transport.md section 5: `orchestrator mesh client revoke <device>` on any issuer publishes a roster
   with the device revoked, and each node drops that device's sessions at once.

`orchestrator mesh client list` shows the devices with last seen. The pairing code never appears in `list`.

## 4. Sessions (design)

1. The device asks `POST /app/auth/challenge` with its device id. The Gateway answers a random nonce, good for
   `ClientChallengeSeconds` (default 30), one use.
2. The device signs the nonce, the Gateway's name and the time with its device key and posts the signature to
   `POST /app/auth/session`. The Gateway checks the roster entry, the signature, that the device is not revoked and the
   per-device and per-address rate limit.
3. The answer is a short session token in the same `v1.` format as today's tokens, with a new scope (`remote`) and the
   device id as its subject. It lives `ClientSessionMinutes` (default 15, capped) and is renewed by signing a new
   challenge, never by a refresh secret that sits in storage. It has an idle timeout, `ClientIdleMinutes` (default 30):
   a session with no call for that long ends.
4. A browser keeps the session token in memory only, never in `localStorage` or a cookie. A phone app keeps it in memory
   and the device key in secure storage.
5. Replacing `signing.key` ends every session at once, as it does for every token today. Revoking the device ends its
   sessions at once.

Every number is a setting (ORCH-LAW-5), shown in Settings and `orchestrator settings`; none is final until
M.ORCH-T3912 builds it.

## 5. Reach (design)

**On the LAN.** The device opens the Gateway's `/app/*` routes and the WebSocket behind them over HTTPS to the node's
address. Today the Gateway binds loopback unless `--bind` names addresses, so serving a LAN is a deliberate bind (a
comma-separated list is accepted) and `RemoteClientsEnabled` (design, default off) is what turns the `/app/*` routes on.
With it off the routes answer 404 and the Gateway behaves as today.

**From outside.** The device cannot assume the node is reachable. The design follows mesh-transport.md section 6: the
device opens a WebSocket on port 443 to the rendezvous, asks for a node by id, and the rendezvous splices it to that
node's Gateway, which treats it like a LAN session (M.ORCH-T3975). The rendezvous sees an encrypted stream and
the device and node ids, never content. This depends on the rendezvous being a public service; it is the same box epic
M.ORCH-T4343 brings up for the mesh, and this page does not design that epic.

**The browser's trust problem.** The Gateway's certificate is self-signed and clients pin it
(`GatewayCertificates.cs`). A browser cannot pin; it shows a warning and a phone app's web view refuses outright. The
options:

| Option | What it takes | Cost |
| --- | --- | --- |
| A. A public name and a public certificate on the rendezvous host, which terminates TLS for the browser | a domain, an ACME certificate | the rendezvous then sees plaintext of the app's traffic; it must be trusted as much as a node |
| B. Public certificates on each node | a name and certificate per node, port forwarding or a tunnel per node | each node is on the internet; the owner runs certificates on every machine |
| C. The browser reaches the rendezvous with a public certificate, and inside that WebSocket the app runs its own encrypted channel to the node, keyed by the device key and the node's roster certificate | an in-page implementation of the channel (WebCrypto and a small protocol) | most work; the rendezvous stays ciphertext only |

**Recommendation: C for outside, with a public certificate on the rendezvous host only for the outer WebSocket.** It keeps
the mesh's promise that the relay sees ciphertext (mesh-transport.md section 6) and puts no node on the internet. A is
cheaper but makes the rendezvous able to read every chat, which the mesh design refuses. On the LAN, A and C are not
needed: the app pins the node as a native app does, and a browser uses C's channel over plain HTTP-on-LAN or the owner's
accepted certificate warning. The owner decides (open question 1). A native phone app can pin the node's certificate
directly and needs no public certificate.

## 6. Rights (role built in M.ORCH-T4761; relay is M.ORCH-T3960)

For every local role `host.info` and every `cmd.*` method are open, and only the ChatHost-only methods
(`chat.launchEnv`, `log.write`) check the role with `RequireChatHost`. A remote client therefore could not simply be
given a new role string: the default for an unnamed role is "allowed". The `remote` role inverts that for itself: **an
allow-list of methods**, and everything not on it, a method added later included, answers 1006 Forbidden with
`data: { role, allowed }` and one log line naming the session and the method. Both hosts have it now; the role table and
the exact lists are in [protocol.md](protocol.md) section 2:

- **UiHost** (`CallerRoles.RemoteAllowed`, `src/MindAttic.Orchestrator.UiHost/CallerRoles.cs`): `cmd.tickets.expand`,
  `cmd.tickets.collapse`, `cmd.tickets.reveal`, `cmd.sidebar.setExpanded`, `cmd.sessions.page`, `cmd.notices.dismiss`,
  `cmd.notifications.markRead`, `cmd.wall.watch`. The role comes from the kit's hello. The kit's own `host.shutdown` and
  `state.*` are outside UiHost's check, so the relay must not declare the shutdown capability until M.COMP-T666 lets the
  kit refuse it by role.
- **ChatHost** (`remoteAllowed`, `src/MindAttic.Orchestrator.ChatHost/src/roles.ts`): `chat.list`, `chat.subscribe`,
  `chat.unsubscribe`, `chat.history`, `chat.send`, `chat.permission.respond`, `chat.respond`, `chat.question.respond`.
  The Node bridge does not pass hello's role to a method, so a session is remote only when whatever accepts the remote
  connection calls `CallerRoles.markRemote(sessionId)` (and `forget(sessionId)` on close). Nothing does yet; the
  Gateway relay (M.ORCH-T3960) will.

The design below is what the relay and the Gateway add around those lists.

Role `remote` may, once the relay is built:

- read the slices the phone layout shows (sessions, chats, tickets read-only, pacing, guard), as the Gateway
  forwards them;
- list, open, read and send to chats and watch terminals of the node it is paired with, under the grants and ACL the
  Gateway already applies to a member's token (`watch` by default; `interact` only when the owner allows it per device);
- answer permission prompts in a chat it owns.

Role `remote` is refused:

| Refused | Why |
| --- | --- |
| `chat.launchEnv`, `log.write` | already ChatHost-only; the launch environment holds a login's token |
| any setting that holds a secret, the Vault, the owner key, `signing.key`, member and peer keys | a remote device must never read or write a secret |
| roster, key and certificate commands: invite, approve, revoke, rotate, `mesh client ...`, `mesh enrol` | a stolen phone must not enrol or revoke anyone |
| installer, deploy and update commands (`/mesh/deploy`, setup) | they run code on the machine |
| starting a CLI with a chosen launch environment, `/allocate` set, memory guard thresholds, pacing cutoffs | they spend the owner's quota or change safety numbers |
| every `/mesh/*` peer route | the peer scope belongs to nodes |

Checks on every `/app/*` request, in this order: the session token and its scope, the device is not revoked, the
`Origin` header is the app's own origin (a WebSocket upgrade with a foreign `Origin` is refused, which stops a web page
on another site from using a signed-in browser), the method is on the allow-list, and a per-device rate limit
(`ClientRequestsPerMinute`, default to be set by M.ORCH-T3914). One audit line per session start and end and per refused
method, through the Gateway's existing audit (`GatewayAudit.cs`): device id, name, source address, method, outcome. No
token, nonce, code or message text.

## 7. Settings (design)

Off by default: `RemoteClientsEnabled` (false). Others, each a setting with the default in brackets:
`ClientPairCodeMinutes` (10), `ClientPairCodeAttempts` (5), `ClientChallengeSeconds` (30), `ClientSessionMinutes` (15),
`ClientIdleMinutes` (30), `ClientRequestsPerMinute`. They exist only on this page until a ticket builds them.

## 8. Threat model

Assets: the Claude CLIs a client can drive (they hold commit rights), chat and terminal content, pacing and quota, node
and issuer keys, the roster. Adversaries: someone on the LAN or Wi-Fi; someone on the internet path; whoever controls
the rendezvous box; a thief with an unlocked or locked phone; a malicious web page open in the same browser; malware on
the phone. Out of scope: malware running as the Orchestrator's own Windows user, and an owner who approves a pairing for an
attacker.

| Component | Spoofing | Tampering | Repudiation | Information disclosure | Denial of service | Elevation of privilege |
| --- | --- | --- | --- | --- | --- | --- |
| Pairing code | guessing: 60 bits or more, 5 tries, 10 minutes, rate limit per address | altered public key in flight: bound into the MAC | pairings logged with approver, device name, id | shown once on the node's screen, never logged or listed | code flooding: per-address limit, codes expire | pairing without a person: every pairing needs an approval prompt |
| Device key | stealing the key: non-exportable in WebCrypto, Keystore, Keychain | n/a | session lines carry the device id | key never leaves the device | wiped device re-pairs | a cloned browser profile still cannot export the key; revoke on loss |
| Session | replayed signature: one-use nonce, 30 s, bound to this Gateway | token altered: HMAC signature | audit line per session | token only in memory; never in a URL, cookie or log | per-device and per-address rate limit; idle timeout | scope `remote` is not `interact` or `peer`; allow-list denies the rest |
| Browser origin | another site drives a signed-in browser: `Origin` check, no cookie auth, no CORS wildcard | n/a | refusals audited | n/a | n/a | a page script can reach only what the session token allows |
| Gateway `/app/*` | fake node: the device pins the node or uses channel C's keyed handshake | TLS or the channel's integrity | per-request audit of refusals | forwards only allowed slices; no secret in any answer | off by default; 404 when disabled; limits | method allow-list, role `remote` in UiHost and ChatHost |
| Rendezvous path | a fake rendezvous cannot read content under C | dropped or altered frames: the channel detects | relay logs ids and byte counts | sees device id, node id, address, sizes, timing; plaintext only under option A | quotas per device and per node | none: it opens no channel it is not party to |
| Roster entry | forged client: signed by a non-revoked issuer | rollback: versions only rise | roster records who signed | lists device names and ids only | n/a | a client entry grants no node rights |
| Lost phone | someone else uses it: lock screen and, when set, a per-session biometric | n/a | last seen shows use | a sign-in session in memory only | n/a | `orchestrator mesh client revoke` ends it at once |

Residual risk worth saying plainly: a remote client that may send to a chat can make a CLI that holds commit rights
write code. The allow-list limits what, not whether. That is why `interact` is a per-device choice and `RemoteClientsEnabled`
is off.

## 9. Relation to epic M.ORCH-T4343

Nothing here depends on how the mesh is carried. Pairing, sessions and rights are the same whether nodes link over
Tailscale, QUIC or the WebSocket relay. Reach from outside (section 5) is the one part that needs the rendezvous that
epic brings up; until it does, outside access is Tailscale plus RDP.

## 10. Code a later ticket must read

- `src\MindAttic.Orchestrator.Gateway\GatewayApp.cs`: `/auth/token`, the throttle, scopes.
- `src\MindAttic.Orchestrator.Gateway\GatewayTokens.cs`: the token format a `remote` scope would reuse.
- `src\MindAttic.Orchestrator.UiHost\CallerRoles.cs` and protocol.md section 2: roles and 1006.
- `src\MindAttic.Orchestrator.ChatHost\src\paths.ts` and `main.ts`: the discovery file and the loopback listener.
- mesh-transport.md sections 4, 5, 6 and 11; [MESH_OPERATIONS.md](../MESH_OPERATIONS.md) for the operator's view of the
  mesh.

## 11. Open questions for the owner

1. Which certificate option for a browser from outside (section 5): A (public certificate on the rendezvous, which then
   reads the traffic), B (a certificate per node) or C (an encrypted channel inside the relayed WebSocket, recommended)?
2. Is a browser client wanted at all, or only the native phone app that can pin the node? Pinning removes the certificate
   problem and most of option C's work.
3. May a device paired on one node sign in at every node, or only the one it paired with?
4. Should a device ever get `interact` (type into a CLI), or `watch` and chat-send only?
5. Do remote clients appear in the roster that nodes gossip, or in a separate list kept by issuers, so a node that is not
   an issuer never learns device public keys?
6. Does `RemoteClientsEnabled` apply per node or to the whole mesh?

## 12. Tickets

| Ticket | Builds |
| --- | --- |
| M.ORCH-T3912 | Core: pairing codes, device records in the roster, `orchestrator mesh client pair\|list\|revoke` |
| M.ORCH-T3914 | the `remote` role and its method allow-list in UiHost and ChatHost |
| M.ORCH-T3975 | the rendezvous splice of a device's WebSocket to a node's Gateway |
| M.ORCH-T3998 | the mobile shell and how its app stores the device key |
| M.ORCH-T3988 | security.md checks each threat above against the built code |
| M.ORCH-T4343 | the mesh without Tailscale (not designed here) |
