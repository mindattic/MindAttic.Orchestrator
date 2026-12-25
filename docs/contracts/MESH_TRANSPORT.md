# Contract: the MindAttic mesh transport wire

M.ORCH-T3693, part of story M.ORCH-T3617, feature M.ORCH-T3616, epic M.ORCH-T3575.

The design, its reasons and its threat model are in [docs/electron/mesh-transport.md](../electron/mesh-transport.md);
section numbers below (§n) refer to it. This page is the wire: what goes in each message and on each port. A change here
is a protocol change and bumps `mindattic-mesh/<n>`.

## 1. Ports and ALPN

| Endpoint | Transport | ALPN | Default |
|---|---|---|---|
| Peer link, QUIC carrier | UDP | `mindattic-mesh/1` | `MeshQuicPort` 7445 |
| Peer link, WebSocket carrier | TCP, the Gateway's `wss://<node>:7443/mesh/link` | inner TLS: `mindattic-mesh/1` | Gateway port |
| Rendezvous | UDP (QUIC) | `mindattic-rdv/1` | `MeshRendezvousPort` 7446 |
| Rendezvous and relay, WebSocket fallback | TCP `wss://<rendezvous>:443/rdv` | inner TLS: `mindattic-rdv/1` | 443 |
| Join listener, only while a join code is live | UDP (QUIC), on-link addresses only | `mindattic-join/1` | `MeshQuicPort` 7445 |
| LAN announcements, join announcements | UDP multicast | none | `239.255.77.77:7447`, `[ff02::7747]:7447` |

TLS 1.3 only, both certificates required, validated as in §3, except on the join listener, where only the issuer presents
one (§4.1). QUIC 0-RTT off.

## 2. Identifiers

- `meshId`: first 16 lowercase hex characters of SHA-256(root SubjectPublicKeyInfo DER).
- `NodeId`: lowercase RFC 4648 base32 without padding of the first 20 bytes of SHA-256(node SubjectPublicKeyInfo DER),
  32 characters.
- Node certificate SAN URI: `mindattic-mesh://<meshId>/node/<NodeId>`. Issuer: `.../issuer/<NodeId>`. Rendezvous:
  `.../rendezvous/<NodeId>`.

## 3. Roster

Canonical JSON (RFC 8785), UTF-8:

```json
{ "meshId": "…", "meshTag": "<16 hex>", "version": 42, "issuedAt": "2026-12-07T21:00:00Z", "issuedBy": "<NodeId>",
  "members": [ { "nodeId": "…", "machine": "omni", "roles": ["node"], "certSerial": "<hex>",
                 "cert": "<base64 DER>", "addedAt": "…", "addedBy": "<NodeId>" } ],
  "revoked": [ { "nodeId": "…", "reason": "lost|rotated|issuer-revoked|removed", "at": "…", "by": "<NodeId>",
                 "until": "… (rotated only: end of grace)" } ] }
```

Sent as `{ "roster": <the object>, "sig": "<base64 ECDSA P-256 SHA-256 signature over the canonical bytes>",
"signerChain": ["<base64 DER issuer>", "<base64 DER root>"] }`. Accept rule in §5.

## 4. Join messages

Over TLS 1.3 server-auth to the issuer, JSON lines:

1. joiner → issuer `{ "t": "join.request", "handle": "…", "csr": "<base64 PKCS#10>", "machine", "user", "os",
   "mac": "<base64 HMAC(k, 'joiner' || SHA-256(csr) || SHA-256(chain))>" }`
2. issuer → joiner `{ "t": "join.pending", "mac": "<base64 HMAC(k, 'issuer' || same)>" }` (the joiner checks it, then
   waits)
3. issuer → joiner `{ "t": "join.granted", "cert", "chain": [...], "roster": {...} }` or
   `{ "t": "join.refused", "reason": "expired|attempts|denied|bad-mac" }`

`k = HKDF-SHA256(ikm = 60-bit code secret as 8 bytes big-endian, salt = UTF-8 handle, info = "mindattic-mesh join v1",
L = 32)`. `chain` is the DER concatenation of the issuer certificates as presented in the TLS handshake.

### 4.1 On the LAN (M.ORCH-T5183)

Join announcement, multicast to the LAN announcement groups while a code is live, under 1200 bytes, integers big-endian:
`"MAMJ" | version 1 (1 byte) | handle length (1) | handle (ASCII) | port (2) | SHA-256 of the issuer's certificate (32) |
address count (1) | per address: length 4 or 16 (1), address | HMAC-SHA256 over all of it so far (32)`. The HMAC key is
`HKDF-SHA256(ikm = the code's mailbox secret, salt = handle, info = "mindattic-mesh join lan v1", L = 32)`.

Join listener: one bidirectional stream per request, one at a time. The request is a step byte (1 submit, 2 collect), then
the JSON body of `POST /mesh/enrol` or `/mesh/enrol/collect` on one line, at most 16 KiB, then the end of the stream. The
answer is the HTTP status that route would give (2 bytes), then its JSON, then the end of the stream; 429 when throttled,
400 for a malformed request.

## 5. Rendezvous messages

JSON-RPC 2.0 over one QUIC stream (or the WebSocket fallback) after mutual TLS:

- `rdv.register { candidates: [{ kind: "lan"|"overlay"|"public", addr, port }], rosterVersion }` →
  `{ reflexive: { addr, port }, rosterVersion }`, every 25 s.
- `rdv.lookup { nodeId }` → `{ online, candidates }`; also pushes `rdv.punch { nodeId, candidates, startAt, sessionId }`
  to both sides.
- `rdv.relay.open { sessionId, carrier: "udp"|"ws" }` → `{ addr, port, token }`; the relay pairs the two sides by
  `sessionId` and forwards. UDP relay datagrams are `sessionId (16 bytes) || payload`.
- `rdv.roster.get {}` → signed roster. `rdv.join.mailbox.put|get` for join messages by handle.

## 6. LAN announcement

CBOR map: `{ 1: meshTag (8 bytes), 2: NodeId (text), 3: [addr text…], 4: quicPort, 5: unixSeconds, 6: signature }`,
signature = ECDSA P-256 SHA-256 by the node key over the CBOR encoding of keys 1 to 5. Under 1200 bytes.

## 7. Channels

`channel.open`, the first frame of every stream, length-prefixed JSON:
`{ "kind": "rpc|ui-sync|term-stream|chat-session|file-transfer|deploy|db-tunnel", "id": "<uuid>", "meta": { … },
"resumeFrom": <optional position> }`. Answer: `{ "ok": true }` or `{ "ok": false, "code", "reason" }` then close.

| Close code | Meaning |
|---|---|
| 1 | kind not allowed for this peer |
| 2 | target not found (session, chat, file) |
| 3 | busy (deploy under the busy gate, quota) |
| 4 | protocol version too old |
| 5 | peer revoked |

Payloads by kind are in §9: rpc is JSON-RPC 2.0, one message per length-prefixed frame; ui-sync uses section j's row and
batch shapes; term-stream the existing `/sessions/{id}/stream` frames; chat-session the `chat.*` subset of
docs/electron/protocol.md; file-transfer `{ name, size, sha256, chunk: 1048576 }` then chunks `{ index, sha256 }` +
bytes; deploy a manifest `{ vN, files: [{ path, size, sha256 }] }` then file-transfer streams; db-tunnel raw bytes.

## 8. WebSocket carrier mux

Inside the inner TLS stream, frames: `streamId (varint) | flags (1 byte: 1 open, 2 data, 4 fin, 8 reset, 16 credit) |
length (varint) | payload`. Each stream starts with 256 KB of credit; a `credit` frame's payload is a varint of bytes
added. Odd stream ids are opened by the dialler, even by the listener. Max frame payload 64 KB.
