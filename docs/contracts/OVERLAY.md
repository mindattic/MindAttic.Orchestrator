# Contract: the overlay seam

M.ORCH-T3317, part of M.ORCH-T3312 (every joint is a contract), epic M.ORCH-T3308.

The overlay is the private network mesh nodes reach each other over. Today that is Tailscale; next it is MindAttic.Mesh
(M.ORCH-T3363). Core, the gateway and the mesh agent's local API talk to the overlay only through
`MindAttic.Orchestrator.Term.IMeshOverlay` (`src/MindAttic.Orchestrator.Term/IMeshOverlay.cs`), so the owner can cut over
by hand without anything above the seam changing. Both overlays can run on a node at once during the cut-over.

## The interface

| Member | Returns | Rule |
| --- | --- | --- |
| `Kind` | `MeshOverlayKind` | `Tailscale` or `MindAtticMesh`; fixed for the instance's life. |
| `SelfAddresses` | this node's overlay addresses | Empty while the overlay isn't up; never addresses from another network. |
| `Peers()` | every other node the overlay knows | Online and offline nodes alike (`Online` says which); never this node; empty while the overlay isn't up. |
| `ResolveAsync(name)` | the node's overlay address, or null | Takes a short name (`omni`) or a full one under the overlay's DNS suffix; null when no node has that name or the overlay doesn't answer in time. Never resolves through public DNS. |
| `IsOverlayAddress(ip)` | true when `ip` is in this overlay's range | Pure: decided by the range below, no I/O. It is how the gateway knows a connection came over the overlay. |
| `Health` | `Missing`, `Down`, `Degraded` or `Up` | `Missing`: not installed. `Down`: installed, not connected. `Degraded`: connected but reporting a problem. `Up`: connected and well. |

A `MeshOverlayPeer` carries `Name` (short), `DnsName` (full, no trailing dot), `Addresses`, `Online`, `UserId` (the
overlay's user the node belongs to, as text; null when the overlay doesn't say), `Os` (null when unknown) and `HostName` (the
node's own machine name, which can differ from `Name` for a renamed device; null when the overlay doesn't say). A caller matching a
peer to a known machine matches `Name` or `HostName`.

No member throws for an overlay that is missing, down or slow: it answers empty, null or the matching `Health`. Calls that
reach the overlay's daemon are bounded by a timeout (Tailscale's is `TermTailscale.Timeout`).

## Address ranges and DNS suffixes

| Overlay | IPv4 range | DNS suffix |
| --- | --- | --- |
| Tailscale | `100.64.0.0/10` (CGNAT space) | MagicDNS: `<tailnet>.ts.net` |
| MindAttic.Mesh | chosen by the build-vs-adopt decision (M.ORCH-T3364) | chosen by the same decision |

The MindAttic.Mesh range and suffix must never overlap Tailscale's: not inside `100.64.0.0/10` and not under `ts.net`, so
`IsOverlayAddress` and `ResolveAsync` on each overlay give a definite answer while both run side by side. They must also stay
clear of the private ranges home and office LANs use (`10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`). When M.ORCH-T3364
picks them, this table is updated in the same commit.

## Implementations

- Tailscale: wraps `TermTailscale` (the `tailscale` CLI against the local tailscaled), M.ORCH-T3386.
- MindAttic.Mesh: the overlay's own implementation over the mesh agent on each node (M.ORCH-T3363, M.ORCH-T3376).
