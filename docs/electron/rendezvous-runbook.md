# Rendezvous runbook (M.ORCH-T3697)

`MindAttic.Orchestrator.Rendezvous` is the mesh's rendezvous (design: [mesh-transport.md](mesh-transport.md) section 6). It
is its own small process, not the MindAttic.Mesh coordinator: the coordinator is still a build-or-adopt decision, and either
can be removed without the other. It serves presence, lookup, punch signalling, the observed-address echo and the relay
(M.ORCH-T3698); the roster mirror (M.ORCH-T3696) and the join-code mailbox (M.ORCH-T3695) are later tickets.

## What it serves

Every HTTPS request needs a mesh node certificate (mutual TLS 1.3). The handshake runs `RendezvousGate`: the certificate's
SAN names a mesh this rendezvous serves (`--root`), and `PeerValidator` accepts it for that mesh's root. The caller's NodeId
and mesh come from the certificate, never the request body, and every answer is scoped to the caller's mesh.

| Endpoint | Body or query | Answer |
|---|---|---|
| `POST /presence` | `{nodeId, candidates: [{kind: lan\|public\|relay, addr: "host:port"}], natHint}` | the registration kept, the address the TLS connection came from (`observed`) and `expiresInSeconds`. A `nodeId` other than the certificate's is refused (403). Refresh every 25 s. |
| `GET /peers` | | every live registration in the caller's mesh but its own |
| `POST /punch` | `{peerNodeId}` | the signal for the caller (session id, the peer's candidates, NAT hint, shared `startAt`); the peer gets the matching signal. 404 when the peer isn't registered. |
| `GET /signals?waitSeconds=n` | | punch signals waiting for the caller, held open up to `--signal-wait-seconds` until one arrives |
| `GET /relay/{session}?peer=<NodeId>` (WebSocket) | | the relay (M.ORCH-T3698): paired with the peer's mirror-image request in the same mesh within `--relay-pair-seconds` (15), then binary frames are copied both ways until either side closes. A third node naming the session spoils it for both. |

**Relay.** `RelayHub` (Core) pairs the two sides; `RelayClient.SecureAsync` then runs the nodes' own mutual TLS 1.3 (ALPN
`mindattic-mesh/1`, lower NodeId as client) through it, so the relay carries only ciphertext and never parses or logs it.
Bytes are charged to the node that sent them: `--relay-mbps` (20) is a one-second token bucket per node across its sessions,
`--relay-gb-per-day` (50) cuts the node's sessions off for the rest of the UTC day, and `--relay-sessions` (8) caps its live or
waiting sessions. Every `--relay-metrics-seconds` (60) the log gets each changed node's bytes in and out, sessions, active
sessions and drops (refused, unpaired, busy or over quota), by NodeId.

**Observed-address echo, UDP `--echo-port`.** A node sends a 128-byte `ReflexiveEcho.Request` (magic and a 16-byte nonce,
zero padded). The answer is the source address and port, the nonce and the time, signed with the rendezvous certificate's
key (ECDSA P-256, SHA-256, P1363); the node checks it with `ReflexiveEcho.ReadAnswer` against the key it saw in the TLS
handshake. Answers are never larger than requests, so the port can't be used to amplify a spoofed flood; anything malformed
gets no answer.

State is in memory. A registration lapses `--presence-seconds` (75) after its last refresh, taking its waiting signals with
it. `--snapshot <file>` writes live registrations every 30 s and on stop and reads them back at start.

## Its certificate and key

The rendezvous is a mesh node like any other: an issuer issues it a node certificate (`NodeCertificate.Issue`) for a key made
on the rendezvous box (`NodeKeys`), and the roster carries it with the `rendezvous` role, not `node`, so no node keeps a link
to it. Two commands do it (M.ORCH-T4484):

1. On the rendezvous box:
   `MindAttic.Orchestrator.Rendezvous keygen --key C:\ProgramData\MindAttic\Rendezvous\rendezvous.key.dpapi --csr rendezvous.csr [--key-scope user|machine]`
   makes its key, seals it with DPAPI (machine scope by default, for a service; user scope when it runs as a user) and writes
   a PEM certificate request signed by that key. It refuses to overwrite a key file that exists. The sealed file is limited to
   the account that ran keygen; when that isn't the service's account, grant it read (`icacls <key> /grant SYSTEM:R` for
   LocalSystem).
2. Copy the `.csr` (public) to an issuer node and run
   `orchestrator mesh rendezvous issue rendezvous.csr --name <host> --out rendezvous.cer`. It checks the request's signature,
   signs a certificate for `MeshNodeCertDays`, publishes the next roster with it as a `rendezvous` member and writes the certificate, then the issuer's, as PEM to `--out`.
   Exit 1 when the machine isn't an issuer, 2 when the request or roster is refused.

The rendezvous sends the issuer certificate from that file with its own, so nodes chain it to the root; a `--cert` holding the
DER certificate alone still loads. The key never leaves the box and is never logged; the process loads it into memory only.

Copy to the box: each mesh root it serves (`root.cer`, public) and the `.cer` that issue wrote; the sealed key is already there.

## Running

```
MindAttic.Orchestrator.Rendezvous --root C:\ProgramData\MindAttic\Rendezvous\root.cer ^
  --cert C:\ProgramData\MindAttic\Rendezvous\rendezvous.cer --key C:\ProgramData\MindAttic\Rendezvous\rendezvous.key.dpapi ^
  --port 7446 --echo-port 7446 --snapshot C:\ProgramData\MindAttic\Rendezvous\presence.json
```

`--help` lists every option. Ports: TCP 7446 (HTTPS) and UDP 7446 (echo) by default, `MeshRendezvousPort` in the design.

### mindattic-01 (Windows service)

1. `dotnet publish src\MindAttic.Orchestrator.Rendezvous -c Release -o R:\Apps\MindAttic.Orchestrator.Rendezvous` and copy the
   folder to the box.
2. Put the root, certificate and machine-sealed key under `C:\ProgramData\MindAttic\Rendezvous` (ACL: SYSTEM and
   Administrators only).
3. `sc.exe create MindAttic.Orchestrator.Rendezvous binPath= "<folder>\MindAttic.Orchestrator.Rendezvous.exe --root ... --cert ... --key ... --snapshot ..." start= auto`
   (it runs as LocalSystem, matching the machine-scope key), then `sc.exe start MindAttic.Orchestrator.Rendezvous`.
4. Open the firewall: `New-NetFirewallRule -DisplayName "MindAttic Rendezvous" -Direction Inbound -Protocol TCP -LocalPort 7446 -Action Allow`
   and the same for `-Protocol UDP`. Forward both on the router if the box is behind NAT.
5. It runs beside the MindAttic.Mesh coordinator on its own ports; neither depends on the other.

### Azure

A small Windows VM set up exactly as for mindattic-01 (the project targets `net10.0-windows` because Core does). App Service
does not fit: it terminates TLS itself (no end-to-end client certificates) and has no inbound UDP. A Windows container on
Azure Container Instances runs it too, but DPAPI keys don't move between machines and a container's machine changes with each
restart, so the VM is the supported route until keys can come from a vault. Make the key on the VM itself. Open TCP and UDP
7446 in the network security group.

## Checking it

- The log line `rendezvous serving N mesh(es) on <bind>:<port>, echo on UDP <port>` at start.
- A node without a mesh certificate, or one from a mesh not in `--root`, fails the TLS handshake.
- Logs name NodeIds and counts, never keys, certificates' private halves or candidate payloads beyond their count.
