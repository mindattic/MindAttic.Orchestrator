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

**Limits (M.ORCH-T5193).** Options, the same on every host; `--help` gives their ranges. Set them in `rendezvous.env` on
[any Linux host](#any-linux-host-morch-t5180), on the service's command line on [Windows](#windows-service), or after the
image name in [Docker](#docker). A source is an IPv4 address or an IPv6 /64, so whatever is in front must keep the caller's
address: where it is rewritten, every caller counts as one source.

| Option | Default | What it does |
|---|---|---|
| `--max-connections` | 1000 | open connections in all, and as many WebSockets (relay sessions, db tunnel links) again |
| `--connections-per-source` | 64 | open connections from one source, WebSockets included; one more is dropped before its handshake |
| `--max-header-kb`, `--max-body-kb` | 16, 1024 | the largest headers (431) and body (413) on any route; a join mailbox letter stays at 16 KB |
| `--header-timeout-seconds` | 10 | the longest a TLS handshake, then a request's headers, may take |
| `--request-timeout-seconds` | 30 | the longest a request may run beyond `--signal-wait-seconds`; the relay and `/mesh/link` have no end |
| `--backoff-failures`, `--backoff-window-seconds`, `--backoff-seconds` | 10, 60, 300 | a source with that many failed handshakes or refused (401) requests within the window has its connections dropped for the back-off |
| `--echo-per-minute` | 300 | echo answers one source gets a minute; the rest get none |
| `--tracked-sources` | 10000 | sources the back-off and the echo each keep count of; past that, new ones aren't counted |

A request from an admitted member clears its source's failures and back-off, so a revoked or broken machine doesn't shut out the
members behind the same address while one of them is still connected. A source that starts backing off is logged once, as a warning.

**Audit.** Every request writes one line when it ends, a refused one too:
`audit <NodeId or none> from <source> <method> <route> <status> in <bytes> out <bytes>`. The route is its pattern
(`/join/{handle}`), so no handle, session or query is in it, and never anything of a body. The bytes are HTTP bodies; what a
relay carried is in the relay metrics. A connection dropped before its handshake is done has no request, so no line.

State is in memory. A registration lapses `--presence-seconds` (75) after its last refresh, taking its waiting signals with
it. `--snapshot <file>` writes live registrations every 30 s and on stop and reads them back at start.

## Where it runs

Any host both nodes can reach from outbound connections: a public address (or a port forward the owner controls), inbound
TCP and UDP, and nothing in front that terminates TLS. A platform that does its own TLS (an app-hosting service) or takes
no inbound UDP doesn't work, since the node certificates are checked end to end. Nothing in the code names a host; nodes
find it through `MeshRendezvous`.

| Host | Binaries | Key | Section |
|---|---|---|---|
| Linux, systemd (mindattic-01, any small VPS) | self-contained `linux-x64` | 0600 PEM | [Linux](#linux-systemd) |
| Windows, as a service | self-contained `win-x64` | DPAPI, machine scope | [Windows service](#windows-service) |
| Docker (Linux Engine) | image of the `linux-x64` folder | 0600 PEM on a mounted volume | [Docker](#docker) |

`tools/publish-rendezvous.ps1` publishes both self-contained builds (`-Runtime` picks one, `-Out` the folder,
`artifacts/rendezvous/<runtime>` by default), so no host needs .NET. Linux needs OpenSSL 3 and ICU (`libssl3`, `libicu`).
`MindAttic.Orchestrator.Rendezvous --help` lists every option.

## Ports

| Port | Protocol | What | Needed |
|---|---|---|---|
| 7446 (`--port`) | TCP | HTTPS with mutual TLS: presence, punch signals, roster, join mailbox, relay WebSockets | always |
| 7446 (`--echo-port`) | UDP | observed-address echo | for direct (punched) paths; without it only the relay works |
| 443 | TCP and UDP | the same two, for networks that block other ports | optional |

A node sends the echo to the UDP port with the **same number** as the TCP port in its `MeshRendezvous` entry, so keep
`--port` and `--echo-port` equal, and open or redirect UDP wherever you do TCP. The service listens on one port of each. To
offer 443 beside 7446, redirect 443 to 7446 in front of it (below, per host) and list both on the nodes
(`rdv.example.com,rdv.example.com:443`): each uses the first that answers. Don't offer 443 on a box where another program
holds it (on mindattic-01, Caddy does). Only the listening side needs rules; the nodes connect outbound.

A cloud firewall or network security group in front of the box needs the same inbound rules, from `0.0.0.0/0` and `::/0`.
A box behind NAT needs both protocols forwarded on its router.

## Keygen and issue

The rendezvous is a mesh node like any other: an issuer issues it a node certificate (`NodeCertificate.Issue`) for a key made
on the rendezvous box (`NodeKeys`), and the roster carries it with the `rendezvous` role, not `node`, so no node keeps a link
to it. Two commands do it (M.ORCH-T4484), the same on every host:

1. **On the rendezvous box**: `MindAttic.Orchestrator.Rendezvous keygen --key <file> --csr <file> [--key-scope user|machine]`
   makes its key and writes a PEM certificate request signed by that key. On Windows the key is sealed with DPAPI (machine
   scope by default, for a service; user scope when it runs as a user). On Linux, or for a `.pem` key path, it is an
   unsealed PKCS#8 PEM with mode 0600 (`RendezvousKeyFile` in Core; `--key-scope` doesn't apply). It refuses to overwrite a
   key file that exists. On Linux the files default to `/etc/mindattic/rendezvous`.
2. **On an issuer node (SnowCrash)**: copy the `.csr` (public) there and run
   `orchestrator mesh rendezvous issue rendezvous.csr --name <host> --out rendezvous.cer`. It checks the request's
   signature, signs a certificate for `MeshNodeCertDays`, publishes the next roster with it as a `rendezvous` member and
   writes the certificate, then the issuer's, as PEM to `--out`. Exit 1 when the machine isn't an issuer, 2 when the request
   or roster is refused.

Then copy to the box each mesh root it serves (`root.cer`, public; on the issuer it is
`%LOCALAPPDATA%\MindAttic\Orchestrator\mesh\root.cer`) and the `rendezvous.cer` that issue wrote. The key never leaves the
box and is never logged; the process loads it into memory only. The rendezvous sends the issuer certificate from
`rendezvous.cer` with its own, so nodes chain it to the root; a `--cert` holding the DER certificate alone still loads.

Before the certificate runs out (`MeshNodeCertDays`), issue the same `.csr` again, replace `rendezvous.cer` and restart.

A node trusts the host only by its certificate: it chains to the mesh root, isn't revoked, and the roster the node holds
gives its NodeId the `rendezvous` role (M.ORCH-T5182, [mesh-transport.md](mesh-transport.md) section 6). So issue while the
nodes are linked (LAN or overlay), or while the old host still runs, and every node takes the new roster before it needs
the host. Moving to another host is the same: keygen and issue there, then change `MeshRendezvous` on each node.

## Linux (systemd)

This covers mindattic-01 and any small VPS. mindattic-01 is Linux (Ubuntu 24.04) and runs the rendezvous under systemd, not
as a Windows service.

### mindattic-01 (Linux, M.ORCH-T5157)

This box has the .NET 10 runtime from Ubuntu's packages, so its script publishes framework-dependent for linux-x64. Its key is
owned by the service's own account, the one that ran `keygen`.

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

Publish the self-contained `linux-x64` folder (`tools/publish-rendezvous.ps1 -Runtime linux-x64`).
`deploy/rendezvous/mindattic-rendezvous.service` is its unit: its own `rendezvous` user, `Type=notify`, restart on failure,
systemd 250 or later. mindattic-01 keeps the unit and paths `scripts/deploy-rendezvous.ps1` writes; don't install both.

The key is a 0600 PEM owned by root in `/etc/mindattic/rendezvous`, a folder only root opens. The service's account can't read
it there: systemd reads the key and both certificates as root and passes them in with `LoadCredential`. It isn't sealed under
the Platform machine key, since that key is root-only too and the service couldn't open it.

As root on the box:

1. Copy `linux-x64` to `/opt/mindattic/rendezvous` (owned by root) and `chmod +x` the `MindAttic.Orchestrator.Rendezvous` in it.
2. `useradd --system --user-group --no-create-home --shell /usr/sbin/nologin rendezvous`
3. `/opt/mindattic/rendezvous/MindAttic.Orchestrator.Rendezvous keygen` writes `rendezvous.key` and `rendezvous.csr` to
   `/etc/mindattic/rendezvous`. Issue the `.csr` ([Keygen and issue](#keygen-and-issue)), and copy `root.cer` and `rendezvous.cer` into that folder.
4. Copy the unit to `/etc/systemd/system`, then `systemctl daemon-reload` and `systemctl enable --now mindattic-rendezvous`.

5. Open the ports with the firewall the box runs (skip if it filters nothing):

   ```
   # ufw
   ufw allow 7446/tcp && ufw allow 7446/udp
   # firewalld
   firewall-cmd --permanent --add-port=7446/tcp --add-port=7446/udp && firewall-cmd --reload
   ```

6. Optional, 443 as well. The unit has no capabilities, so it can't bind below 1024; redirect instead, and allow 443 in
   the firewall in front:

   ```
   iptables -t nat -A PREROUTING -p tcp --dport 443 -j REDIRECT --to-ports 7446
   iptables -t nat -A PREROUTING -p udp --dport 443 -j REDIRECT --to-ports 7446
   ```

   Repeat with `ip6tables` for IPv6, and keep the rules across reboots with the distribution's own means
   (`iptables-persistent`, firewalld's `--add-forward-port=port=443:proto=tcp:toport=7446`, and the same for `udp`).

Other options (ports, limits) go in `/etc/mindattic/rendezvous/rendezvous.env` as
`RENDEZVOUS_OPTIONS=--port 7446 --echo-port 7446`. Rosters and the presence snapshot are in `/var/lib/mindattic/rendezvous`.

## Windows service

On the box, in an elevated PowerShell. It runs as LocalSystem, matching the machine-scope key.

1. Publish with `tools\publish-rendezvous.ps1 -Runtime win-x64` and copy the folder to
   `C:\Program Files\MindAttic\Rendezvous`.
2. Make the data folder and limit it to SYSTEM and Administrators:

   ```
   New-Item -ItemType Directory -Force C:\ProgramData\MindAttic\Rendezvous
   icacls C:\ProgramData\MindAttic\Rendezvous /inheritance:r /grant "SYSTEM:(OI)(CI)F" "Administrators:(OI)(CI)F"
   ```

3. Make the key and request, then [issue](#keygen-and-issue) and put `root.cer` and `rendezvous.cer` in that folder:

   ```
   $d = "C:\ProgramData\MindAttic\Rendezvous"
   & "C:\Program Files\MindAttic\Rendezvous\MindAttic.Orchestrator.Rendezvous.exe" keygen --key $d\rendezvous.key.dpapi --csr $d\rendezvous.csr
   icacls $d\rendezvous.key.dpapi /grant SYSTEM:R
   ```

4. Install and start:

   ```
   $exe = "C:\Program Files\MindAttic\Rendezvous\MindAttic.Orchestrator.Rendezvous.exe"
   New-Service -Name MindAttic.Orchestrator.Rendezvous -StartupType Automatic -BinaryPathName "`"$exe`" --root $d\root.cer --cert $d\rendezvous.cer --key $d\rendezvous.key.dpapi --port 7446 --echo-port 7446 --snapshot $d\presence.json"
   Start-Service MindAttic.Orchestrator.Rendezvous
   ```

5. Open the firewall:

   ```
   New-NetFirewallRule -DisplayName "MindAttic Rendezvous TCP" -Direction Inbound -Protocol TCP -LocalPort 7446 -Action Allow
   New-NetFirewallRule -DisplayName "MindAttic Rendezvous UDP" -Direction Inbound -Protocol UDP -LocalPort 7446 -Action Allow
   ```

For 443, Windows has no UDP port redirect (`netsh portproxy` is TCP only and hides the caller's address), so run the service
on it instead of 7446: `--port 443 --echo-port 443`, rules for 443, and `host:443` in `MeshRendezvous`.

## Docker

`deploy/rendezvous/Dockerfile` packages the published `linux-x64` folder; the folder is the build context. The container
runs as the image's unprivileged `app` user (UID 1654). Key, certificates, rosters and the presence snapshot are on a volume
mounted at `/etc/mindattic/rendezvous`, the Linux default folder, so no path options are needed.

Publish on a machine with the repo, then build where the repo (or the published folder and the Dockerfile) is:

```
powershell -NoProfile -File tools\publish-rendezvous.ps1 -Runtime linux-x64
docker build -f deploy/rendezvous/Dockerfile -t mindattic-rendezvous artifacts/rendezvous/linux-x64
```

Then, on the Docker host (a POSIX shell):

```
docker run --rm -v rendezvous-data:/etc/mindattic/rendezvous mindattic-rendezvous keygen
docker create --name rendezvous --restart unless-stopped -v rendezvous-data:/etc/mindattic/rendezvous \
  -p 7446:7446/tcp -p 7446:7446/udp mindattic-rendezvous
docker cp rendezvous:/etc/mindattic/rendezvous/rendezvous.csr .
# issue it on SnowCrash, then:
docker cp root.cer rendezvous:/etc/mindattic/rendezvous/
docker cp rendezvous.cer rendezvous:/etc/mindattic/rendezvous/
docker start rendezvous
```

- The certificates must be readable by UID 1654 (mode 0644). With a bind mount instead of the named volume, `chown 1654`
  the host folder and keep it 0700.
- The image starts with `--snapshot` only. Arguments after the image name replace that, so give it again with any other
  option.
- For 443 as well, add `-p 443:7446/tcp -p 443:7446/udp`.
- The echo must see the caller's real address. Docker Engine on Linux keeps it for published IPv4 ports; Docker Desktop
  (Windows or macOS) rewrites it, so don't host there.
- Docker's published ports bypass `ufw` and firewalld's input rules, so publish only these. The cloud firewall still applies.
- To update, rebuild, `docker rm -f rendezvous` and repeat `docker create` and `docker start`; the volume keeps the key.
- Losing the volume loses the key: run keygen and issue again.

## Pointing nodes at it

Set the mesh-shared setting `MeshRendezvous` ("Mesh rendezvous" in Settings) on **both** nodes, SnowCrash and Omni: until
they reach each other there is no link to carry it between them. The value is the host (`host` or `host:port`;
`MeshRendezvousPort`, 7446, when it names none), or several in order of preference separated by commas; each node uses the
first that answers ([mesh-transport.md](mesh-transport.md) section 6). A gateway takes the change when it restarts.

## Checking it

- The service is up: `systemctl status mindattic-rendezvous` and `journalctl -u mindattic-rendezvous`,
  `Get-Service MindAttic.Orchestrator.Rendezvous`, or `docker logs rendezvous`.
- On each node after its gateway restarts: `gateway.log` says `NAT traversal through the rendezvous`, and
  `orchestrator mesh doctor`'s `rendezvous` check is ok. A warning that the echo gave no public address means UDP is
  blocked or not forwarded.
- The log line `rendezvous serving N mesh(es) on <bind>:<port>, echo on UDP <port>` at start.
- A certificate from a mesh not in `--root` fails the TLS handshake. A caller with no certificate completes it (so a joiner
  reaches the join mailbox, M.ORCH-T4493) and gets 401 on every other route: `curl -k https://<host>:7446/peers` answers 401.
  With `--db-tunnel-target`, `/mesh/link` is the other exception: it checks the member inside its WebSocket.
- The UDP echo answers a `ReflexiveEcho.Request` with the caller's address, signed by the rendezvous certificate's key.
- Logs name NodeIds and counts, never keys, certificates' private halves or candidate payloads beyond their count.
