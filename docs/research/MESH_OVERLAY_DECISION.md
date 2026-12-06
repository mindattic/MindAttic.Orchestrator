# MindAttic.Mesh overlay: build vs adopt (M.ORCH-T3365)

Status: **proposed, waiting for the owner's sign-off.** Researched 2026-12-06. Part of story M.ORCH-T3364, feature M.ORCH-T3363, epic M.ORCH-T3308. Moves to MindAttic.Mesh with the repo.

## 1. Decision asked for

Recommendation: **adopt NetBird, self-hosted, embedded in MindAttic.Mesh**. Management, signal, relay and STUN run on mindattic-01; each Windows node runs the NetBird client as its service; MindAttic.Mesh supplies the installer, enrolment, policy file, local API, `mesh status` and the `IMeshOverlay` implementation.

| Option | What it means | Recommended? |
| --- | --- | --- |
| **A. Adopt NetBird, wrapped** | Most T3369-T3382 leaves become "configure, wrap, verify"; fastest to ready-for-cut-over. NetBird client (BSD-3) and server (AGPL-3.0) are self-hosted third-party code: no third-party service, no third-party sign-in. | **Yes** |
| B. Build on wireguard-nt | MindAttic writes coordinator, agent, STUN/NAT traversal and relay in C# over WireGuard's Windows kernel driver. The only option that literally meets T3373's "no third-party client"; roughly 2-3x the work, risk concentrated in NAT traversal and relay. | Only if "no third-party client" is a hard rule |
| C. Adopt Nebula | MIT, any range; not WireGuard, certificates expire by default, ACLs per node config, minimal DNS. | No |

Decided under either option: IPv4 range **198.19.128.0/20**, DNS suffix **`mesh.internal`**, mindattic-01 ports (section 6).

## 2. The rules that decided it

- Both overlays run on a node at once during the cut-over (docs/contracts/OVERLAY.md:8); Tailscale stays until the owner cuts over by hand (M.ORCH-T3308).
- Range clear of 100.64.0.0/10, ts.net, and RFC 1918 (OVERLAY.md:34-36).
- No third-party sign-in (T3368); "free of third-party dependencies" (T3308); "no third-party client" (T3373).
- Non-expiring node keys with rotation; Windows service; NAT traversal with a self-hosted relay that can't read traffic (T3379); ACLs by user/group/tag; MagicDNS-like names via NRPT (T3375).
- No home-made crypto (T3363).
- Replacements needed for what the Orchestrator uses Tailscale for today: address/name (TermTailscale.cs:34-39), `whois` for admission (TermTailscale.cs:46), path state for doctor (MeshDoctor.cs:62-63), `tailscale ssh` (DbAdminCommands.cs:36-50, MeshCommands.cs:502-514), `tailscale file cp` (NodeCommands.cs:72-74), phone access (RDP over Tailscale).

## 3. Options scored

| Criterion | NetBird self-hosted | Build on wireguard-nt | headscale + Tailscale clients | Nebula | innernet | ZeroTier (self-hosted controller) |
| --- | --- | --- | --- | --- | --- | --- |
| No third-party sign-in/service | yes, embedded Dex local users (v0.62+) [1] | yes | yes, pre-auth keys [7] | yes, own CA | yes | partly |
| Beside Tailscale on one Windows node | yes once off 100.64/10 (default clashes) [2][3] | yes | **no**: one tailnet at a time [8] | yes | n/a | yes |
| Range outside 100.64/10 | yes [2] | yes | **no**: client only supports 100.64/10 [9] | yes | yes | yes |
| Non-expiring keys + rotation | setup-key peers exempt from expiry [4]; in-place rotation unconfirmed | yes (we design) | tagged nodes exempt (secondary [10]) | CA 1-year default, rotate via new CA [11] | yes | yes |
| Windows service | yes | yes (we write) | yes | yes (Win10+) [12] | **no** (Linux/macOS) [13] | yes |
| NAT traversal + relay that can't read traffic | yes: ICE/STUN, WebSocket relay, relayed traffic can't be decrypted [5][6] | hardest part to build (s.4) | yes, DERP [7] | yes [12] | no relay [13] | yes |
| ACLs user/group/tag | yes | yes | yes [7] | per-node config | partly | yes |
| Names, custom suffix | yes, `NETBIRD_MGMT_DNS_DOMAIN` [14] | we build (T3375) | yes | lighthouse DNS only | no | partly |
| Crypto | WireGuard | WireGuard | WireGuard | Noise [12] | WireGuard | own protocol |
| Licence | client BSD-3; server AGPL-3.0 since v0.53 [15] | wireguard.dll permissive prebuilt; source GPLv2 [16] | BSD-3 (not rechecked) | MIT (not rechecked) | MIT [13] | MPL-2.0 core; controller source-available since 1.16 [17] |
| Effort to ready-for-cut-over | **low-medium** | **high** (~25-35 leaves) | fails | medium | fails | fails |

Dropped: ionscale (same failures as headscale), WireGuard for Windows embeddable service (static tunnels, a building block for B) [16], Netmaker (not assessed on Windows) [18], Firezone/Defguard (hub models).

## 4. Why not build (option B), and what it would take

wireguard-nt is the right primitive (WireGuardCreateAdapter / SetConfiguration / GetConfiguration; per-peer endpoint, last handshake, rx/tx) and C# can P/Invoke it [16]. The hard part is NAT traversal: STUN must come from the WireGuard socket itself [19], which the kernel driver owns, so a build needs a local UDP proxy (what ICE-based products do [6]) or handshake-learned endpoints (WireGuard's own example is marked proof-of-concept only [20]). A relay must survive UDP-blocking networks, i.e. a TCP/WebSocket transport [5][19], again needing a userspace path beside the driver. A plain WireGuard hub on mindattic-01 would decrypt traffic there and break T3379.

Option B adds: T3374 split three ways (wireguard-nt interop, service lifecycle/sleep, coordinator stream); a socket-sharing design spike before T3378; a TCP/WebSocket transport for T3379; new tickets for a coordinator/enrolment security review and phone access via static configs.

## 5. Address range and DNS suffix

**IPv4 198.19.128.0/20** (4,094 hosts): inside 198.18.0.0/15 (RFC 2544; forwardable, not globally reachable [21]); outside 100.64.0.0/10 and RFC 1918; avoids 198.18.0.0/16 used by many Clash/mihomo fake-IP pools [22]. `mesh doctor` checks no other adapter routes an overlapping prefix; firewall rules name the adapter, not the range (MAT-T563). NetBird accepts it [2]; the Windows client with a non-RFC1918 range is unverified (spike S1).

**IPv6 (later, optional):** a random RFC 4193 ULA /48, recorded when the repo is scaffolded.

**DNS suffix `mesh.internal`** (e.g. `omni.mesh.internal`): .INTERNAL is permanently reserved for private use [23]. Rejected: a public subdomain (split-horizon, leaks), `.local` (mDNS), `home.arpa`. The coordinator's public endpoint still needs a real name under an owner domain for Let's Encrypt [24], e.g. `meshctl.mindattic.com` (owner picks).

## 6. mindattic-01 ports (owner step T3372)

| Option | Public ports | Also |
| --- | --- | --- |
| A (NetBird) | TCP 443 (management, signal, relay, dashboard behind Traefik, TLS-ALPN-01); UDP 3478 (STUN) [24] | TCP 80 free on the box (not public); public A record; Docker + compose v2 |
| B (build) | TCP 443 (coordinator + WebSocket relay); UDP 3478 | optional UDP relay port; public A record |

Check whether anything on mindattic-01 already holds 80/443 (e.g. T3360's webhook receiver); not inspected.

## 7. Effect on T3369-T3382

| Ticket | Under A (recommended) | Under B |
| --- | --- | --- |
| T3369 registry/enrolment/IPAM | configure management; one-off setup keys minted by the owner, kept in Vault; range 198.19.128.0/20; owner as embedded-IdP local user; `mesh enroll` wrapper | as written |
| T3370 ACL policy | keep the MindAttic.Mesh policy file; validate and compile into NetBird groups/policies via the management API | as written |
| T3371 coordinator service | docker compose on mindattic-01; data volume in backups; health probe; Tailscale untouched | as written |
| T3372 owner firewall/DNS | TCP 443, UDP 3478, A record | same (+ relay UDP) |
| T3374 Windows service | silent NetBird client install + `netbird service install`, setup-key enrolment; verify reboot/sleep | as written, split three ways |
| T3375 names + NRPT | NetBird DNS domain `mesh.internal`; verify Windows resolution; NRPT only if NetBird doesn't | as written |
| T3376 local API | named-pipe API over the NetBird daemon (`netbird status --json`; JSON socket v0.75+ [25]): MeshNodeIdentity, peers P2P/Relayed, resolve | as written |
| T3377-T3379 traversal + relay | configure; acceptance test direct -> relayed -> direct | large: socket spike, STUN, punching, WebSocket relay |
| T3380/T3381 rotation/revocation | revoke = disable peer; in-place key rotation unconfirmed (S3): else re-enrol with same name/IP or a small build | as written |
| T3382 status + page | `mesh status` wraps NetBird status (P2P/Relayed [26]); NetBird dashboard or our page over its API; logs to MindAttic.Log | as written |
| T3366 repo scaffold | SPEC pins NetBird version + licence notes (AGPL server unmodified, internal use) | SPEC names wireguard-nt |

Under either option, `tailscale ssh`/`file cp` -> OpenSSH + scp over the overlay; `whois` -> overlay IP -> node -> user from the registry or NetBird API; `tailscale ping` -> local API path state. These belong to "Orchestrator over either overlay" (T3384).

## 8. Spikes before committing to A

S1 NetBird Windows client on 198.19.128.0/20 beside Tailscale and ProtonVPN; S2 `mesh.internal` resolves on Windows without side effects; S3 key rotation keeping IP/name; S4 Docker on mindattic-01 and 80/443 free. If S1 or S3 fails badly, build that piece (B) behind the same `IMeshOverlay` seam.

## 9. Not confirmed

NetBird Windows: wireguard-nt vs wireguard-go; NRPT use; mobile apps. headscale tagged-node expiry in current release; headscale/Nebula licences and Nebula audit scope; Windows and Class E; mindattic-01 ports and Docker.

## Sources

1. https://docs.netbird.io/selfhosted/identity-providers/local
2. https://docs.netbird.io/manage/settings/networks
3. https://wiki.archlinux.org/title/Netbird
4. https://docs.netbird.io/manage/settings/enforce-periodic-user-authentication
5. https://docs.netbird.io/about-netbird/how-netbird-works
6. https://www.mintlify.com/netbirdio/netbird/architecture/how-it-works (unofficial mirror)
7. https://headscale.net/stable/about/features/
8. https://tailscale.com/docs/features/client/fast-user-switching?tab=windows ; https://github.com/tailscale/tailscale/issues/183
9. https://git.laurivan.com/Mirrors/juanfont.headscale/raw/tag/v0.26.0/config-example.yaml ; https://tailscale.com/docs/reference/reserved-ip-addresses
10. https://www.github.com/juanfont/headscale/issues/1851 ; https://git.coopcloud.tech/coop-cloud/headscale/compare/expiry..node-expiry
11. https://nebula.defined.net/docs/guides/rotating-certificate-authority ; https://sources.debian.org/src/nebula/1.6.1%2Bdfsg-3/cmd/nebula-cert/ca.go
12. https://slack.engineering/introducing-nebula-the-open-source-global-overlay-network-from-slack/ ; https://www.defined.net/security/whitepaper/
13. https://github.com/tonarino/innernet
14. https://docs.netbird.io/selfhosted/environment-variables ; https://docs.netbird.io/manage/dns
15. https://netbird.io/knowledge-hub/netbird-agpl-announcement ; https://forum.netbird.io/t/agpl-license-update/153
16. https://git.zx2c4.com/wireguard-nt/about/
17. https://docs.zerotier.com/changelog/2025/08/21/zt1-v1.16.0
18. https://raw.githubusercontent.com/gravitl/netmaker/master/README.md
19. https://tailscale.com/blog/how-nat-traversal-works
20. https://git.zx2c4.com/wireguard-tools/tree/contrib/nat-hole-punching/README
21. https://www.iana.org/assignments/iana-ipv4-special-registry/iana-ipv4-special-registry.xhtml
22. https://github.com/MetaCubeX/mihomo/issues/1546
23. https://www.theregister.com/2024/08/08/dot_internal_ratified/ ; https://www.iana.org/news/2024/proposed-private-use-tld
24. https://docs.netbird.io/selfhosted/selfhosted-quickstart
25. https://docs.netbird.io/client/json-socket
26. https://docs.netbird.io/help/troubleshooting-client
