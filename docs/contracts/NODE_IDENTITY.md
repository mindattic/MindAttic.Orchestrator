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
  "protocolVersion": 2
}
```
