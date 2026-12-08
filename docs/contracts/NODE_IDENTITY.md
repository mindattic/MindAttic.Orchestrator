# Node identity contract

The one record of a mesh node that the Orchestrator and MindAttic.Mesh share (M.ORCH-T3314, epic M.ORCH-T3308). It says
who the node is, which overlay networks it is on and at what address, and which public keys prove it.

- C#: `MindAttic.Orchestrator.Mesh.MeshNodeIdentity` (with `MeshOverlay`) in
  `src/MindAttic.Orchestrator.Core/Mesh/MeshNodeIdentity.cs`; `ToJson()` writes it, `Parse()` reads it.
- Schema: [`node-identity.schema.json`](node-identity.schema.json) (JSON Schema 2020-12).
- Consumers: the MindAttic.Mesh coordinator registry, the mesh agent's local API, and the Orchestrator membership that
  publishes both overlay addresses.

## Fields

| Field | Type | Meaning |
|---|---|---|
| `contractVersion` | integer | The version of this contract the record was written to. `1` today. |
| `nodeId` | GUID | Stable id, minted once when the node first enrolls; survives renames and reinstalls. |
| `machineName` | string | The Windows machine name, as `mesh_members.machine` holds it. |
| `displayName` | string | The name people see for the node. |
| `ownerUser` | string | The login (email) that owns the node. |
| `deviceTags` | string[] | Lower-case free-form tags: `desktop`, `laptop`, `server`... May be empty. |
| `overlays` | object[] | Each overlay network the node is on: `kind` (`tailscale` or `mindattic-mesh`), `address` (its IP there), `dnsName` (or null). |
| `wireGuardPublicKey` | string or null | The node's WireGuard public key, base64. Only when it has a `mindattic-mesh` overlay; null otherwise. |
| `peerKeyFingerprint` | string or null | Fingerprint of the Orchestrator peer key the node signs with. |
| `gatewayUrl` | string or null | The node's Orchestrator gateway URL; null when it serves none. |
| `protocolVersion` | integer | The Orchestrator mesh protocol the node speaks (`MeshClaims.Protocol`). |
| `keyNodeId` | string or null | The node's mesh-transport NodeId (M.ORCH-T3694): lowercase base32 of the first 20 bytes of SHA-256 over its mesh public key's SubjectPublicKeyInfo, 32 characters. Null until the node has a mesh key. |

## Mesh keys and certificates (M.ORCH-T3694)

The transport identity behind `keyNodeId`, in `src/MindAttic.Orchestrator.Core/Mesh/Transport/` and designed in
[`docs/electron/mesh-transport.md`](../electron/mesh-transport.md) section 3:

- `NodeKeys`: the node's ECDSA P-256 key pair, a PKCS#8 file sealed with DPAPI (`CurrentUser`) at
  `%LOCALAPPDATA%\MindAttic\Orchestrator\mesh\node.key.dpapi`, ACL'd to that user; `NodeId(...)` is the hash above.
- `MeshCa`: the mesh root (10 years, key sealed with DPAPI `LocalMachine` on the founding node, leaving it only through
  `ExportRoot`, a passphrase-encrypted PKCS#8 export for an explicit owner command) and issuer certificates (1 year). The
  mesh id is the first 16 hex characters of SHA-256 over the root's SubjectPublicKeyInfo.
- `NodeCertificate`: an issuer-signed node certificate, `CN=<machine>`, SAN URI `mindattic-mesh://<meshId>/node/<NodeId>`,
  EKU server and client auth, not a CA, 16-byte random serial, 1 year by default; renewed once two thirds of its life has
  passed.
- `PeerValidator`: accepts a peer only when its chain ends at the mesh root (custom root trust, no Windows store, no online
  revocation), its key's NodeId equals its SAN's and its mesh id is this mesh's, it has both EKUs and isn't a CA, neither
  it nor an issuer in its chain is revoked, and when dialling it is the NodeId meant.

No private key, passphrase or export is ever logged, printed, committed or put in this record.

## Rules

- **Public material only.** The record never holds a private key, a pre-shared key, a token or a password, in any
  field, under any version. A producer that has one keeps it on the node.
- **camelCase JSON.** Property names are exactly as above. Null-valued optional fields are written as `null`.
- **Versioning.** A change is additive (a new optional field, a new `overlays[].kind`) and leaves `contractVersion`
  alone; readers ignore fields they don't know. Anything else (removing or renaming a field, changing a type or a
  meaning, making a field required) bumps `contractVersion`. A reader drops a record whose `contractVersion` is newer
  than it knows (`Parse` returns null).

## Sample

`MeshNodeIdentity.ToJson()` of a node on both overlays writes exactly this (the values are illustrative):

```json
{
  "contractVersion": 1,
  "nodeId": "3f2b8c1e-6d4a-4b7e-9a51-0c8e2f7d9b14",
  "machineName": "DESKTOP-01",
  "displayName": "Desk",
  "ownerUser": "owner@example.com",
  "deviceTags": [
    "desktop"
  ],
  "overlays": [
    {
      "kind": "tailscale",
      "address": "100.64.0.12",
      "dnsName": "desktop-01.tailnet-example.ts.net"
    },
    {
      "kind": "mindattic-mesh",
      "address": "10.77.0.2",
      "dnsName": null
    }
  ],
  "wireGuardPublicKey": "xTIBA5rboUvnH4htodjb6e697QjLERt1NAB4mZqp8Dg=",
  "peerKeyFingerprint": "SHA256:9b1c0f4e2a7d6e8f3c5b1a0d9e8f7c6b5a4d3e2f1c0b9a8d7e6f5c4b3a2d1e0f",
  "gatewayUrl": "https://desktop-01.tailnet-example.ts.net:7443/",
  "protocolVersion": 2,
  "keyNodeId": "mfrggzdfmztwq2lknnwg23tpobyxe43u"
}
```
