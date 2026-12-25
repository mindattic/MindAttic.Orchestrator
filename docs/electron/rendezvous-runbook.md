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

1. `dotnet publish src\MindAttic.SideBar.Rendezvous -c Release -o R:\Apps\MindAttic.SideBar.Rendezvous` and copy the
   folder to the box.
2. Put the root, certificate and machine-sealed key under `C:\ProgramData\MindAttic\Rendezvous` (ACL: SYSTEM and
   Administrators only).
3. `sc.exe create MindAttic.Orchestrator.Rendezvous binPath= "<folder>\MindAttic.Orchestrator.Rendezvous.exe --root ... --cert ... --key ... --snapshot ..." start= auto`
   (it runs as LocalSystem, matching the machine-scope key), then `sc.exe start MindAttic.Orchestrator.Rendezvous`.
4. Open the firewall: `New-NetFirewallRule -DisplayName "MindAttic Rendezvous" -Direction Inbound -Protocol TCP -LocalPort 7446 -Action Allow`
   and the same for `-Protocol UDP`. Forward both on the router if the box is behind NAT.
5. It runs beside the MindAttic.Mesh coordinator on its own ports; neither depends on the other.

### mindattic-01 (Linux, M.ORCH-T5157)

mindattic-01 is Ubuntu 24.04 with the .NET 10 runtime from Ubuntu's packages, so the rendezvous goes there
framework-dependent for linux-x64 and runs under systemd. There is no DPAPI on Linux: `keygen` writes the key as an unsealed
PKCS#8 PEM with mode 0600, owned by the account that ran it, which is the service's own (a `.pem` key path picks this form on
Windows too; `RendezvousKeyFile` in Core). `--key-scope` does not apply to it.

`scripts/deploy-rendezvous.ps1` does all of it from an issuer machine and is safe to run again:

```
powershell -NoProfile -File scripts\deploy-rendezvous.ps1 -Certify   # first install: keygen on the box, issue here, start
powershell -NoProfile -File scripts\deploy-rendezvous.ps1            # later: publish, copy, restart
```

| What | Where |
|---|---|
| Binaries | `/mnt/HC_Volume_107837455/rendezvous/app` (root-owned, read-only to the service; the previous build stays in `app.old`) |
| State | `/mnt/HC_Volume_107837455/rendezvous/state` (owner `rendezvous`, 0700): `rendezvous.key` (0600), `rendezvous.csr`, `rendezvous.cer`, `root.cer`, `rosters/`, `presence.json` |
| Account | `rendezvous`, a system user with no shell and no login |
| Unit | `/etc/systemd/system/mindattic-rendezvous.service`: `Restart=always`, `NoNewPrivileges`, `ProtectSystem=strict` with `ReadWritePaths` only to the state folder, no capabilities, IPv4/IPv6/Unix sockets only |
| Ports | TCP 7446 (HTTPS) and UDP 7446 (echo). Caddy holds 80 and 443 |

With `-Certify` and no certificate on the box yet, the script runs keygen there as `rendezvous`, copies back only the CSR, runs
`orchestrator mesh rendezvous issue <csr> --name mindattic-01 --out <cer>` here and copies `root.cer` and the issued
certificate to the state folder. The private key never leaves the box.

Firewalls: the host has no filtering of its own (ufw inactive, nftables `INPUT` accepts; only Tailscale's chains are there).
The Hetzner Cloud firewall in front of it needs two inbound rules, TCP 7446 and UDP 7446 from `0.0.0.0/0` and `::/0`. Add
them in the Hetzner console (Firewalls, the server's firewall, Rules, Add rule) or with the API's `set_rules` action, which
replaces every rule, so send the existing ones with the new two. Until then the rendezvous answers only on the Tailscale address.

Day to day: `systemctl status mindattic-rendezvous`, `journalctl -u mindattic-rendezvous -f`. Never touch `mssql-server` or
`caddy` from here.

### Any Linux host (M.ORCH-T5180)

`tools/publish-rendezvous.ps1` publishes it self-contained for linux-x64 and win-x64 (`-Runtime` picks one, `-Out` the folder,
`artifacts/rendezvous/<runtime>` by default), so the box needs no .NET, only OpenSSL 3 and ICU (`libssl3`, `libicu`).
`deploy/rendezvous/mindattic-rendezvous.service` is its unit: its own `rendezvous` user, `Type=notify`, restart on failure,
systemd 250 or later. mindattic-01 keeps the unit and paths `scripts/deploy-rendezvous.ps1` writes; don't install both.

The key is a 0600 PEM owned by root in `/etc/mindattic/rendezvous`, a folder only root opens. The service's account can't read
it there: systemd reads the key and both certificates as root and passes them in with `LoadCredential`. It isn't sealed under
the Platform machine key, since that key is root-only too and the service couldn't open it.

As root on the box:

1. Copy `linux-x64` to `/opt/mindattic/rendezvous` (owned by root) and `chmod +x` the `MindAttic.Orchestrator.Rendezvous` in it.
2. `useradd --system --user-group --no-create-home --shell /usr/sbin/nologin rendezvous`
3. `/opt/mindattic/rendezvous/MindAttic.Orchestrator.Rendezvous keygen` writes `rendezvous.key` and `rendezvous.csr` to
   `/etc/mindattic/rendezvous`. Issue the `.csr` as above, and copy `root.cer` and `rendezvous.cer` into that folder.
4. Copy the unit to `/etc/systemd/system`, then `systemctl daemon-reload` and `systemctl enable --now mindattic-rendezvous`.

Other options (ports, relay limits) go in `/etc/mindattic/rendezvous/rendezvous.env` as
`RENDEZVOUS_OPTIONS=--port 7446 --echo-port 7446`. Rosters and the presence snapshot are in `/var/lib/mindattic/rendezvous`.

### Azure

A small Windows VM set up exactly as for mindattic-01 (the project targets `net10.0-windows` because Core does). App Service
does not fit: it terminates TLS itself (no end-to-end client certificates) and has no inbound UDP. A Windows container on
Azure Container Instances runs it too, but DPAPI keys don't move between machines and a container's machine changes with each
restart, so the VM is the supported route until keys can come from a vault. Make the key on the VM itself. Open TCP and UDP
7446 in the network security group.

## Pointing nodes at it

Set the mesh-shared setting `MeshRendezvous` to the host, or to several in order of preference separated by commas; each node
uses the first that answers ([mesh-transport.md](mesh-transport.md) section 6). A gateway takes the change when it restarts.

## Checking it

- The log line `rendezvous serving N mesh(es) on <bind>:<port>, echo on UDP <port>` at start.
- A certificate from a mesh not in `--root` fails the TLS handshake. A caller with no certificate completes it (so a joiner
  reaches the join mailbox, M.ORCH-T4493) and gets 401 on every other route: `curl -k https://<host>:7446/peers` answers 401.
- The UDP echo answers a `ReflexiveEcho.Request` with the caller's address, signed by the rendezvous certificate's key.
- Logs name NodeIds and counts, never keys, certificates' private halves or candidate payloads beyond their count.
