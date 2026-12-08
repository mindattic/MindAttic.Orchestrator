using System.Text.Encodings.Web;
using System.Text.Json;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// The one record of a mesh node shared by the Orchestrator and MindAttic.Mesh (M.ORCH-T3314, docs/contracts/NODE_IDENTITY.md,
/// docs/contracts/node-identity.schema.json): who the node is, the overlay addresses it can be reached on, and the public keys
/// that prove it. It carries public material only, never a private key. On the wire it is camelCase JSON; a change to it is
/// additive (a new optional field) or it bumps <see cref="ContractVersion"/>.
/// </summary>
/// <param name="ContractVersion">The contract's version this record was written to; <see cref="CurrentContractVersion"/> for a new one.</param>
/// <param name="NodeId">The node's stable id, minted once when it first enrolls and kept across renames and reinstalls.</param>
/// <param name="MachineName">The Windows machine name (<see cref="Environment.MachineName"/>), as <c>mesh_members.machine</c> holds it.</param>
/// <param name="DisplayName">The name people see for the node.</param>
/// <param name="OwnerUser">The login that owns the node (an email).</param>
/// <param name="DeviceTags">Free-form tags (<c>desktop</c>, <c>laptop</c>, <c>server</c>...), lower-case.</param>
/// <param name="Overlays">Each overlay network the node is on, with its address there.</param>
/// <param name="WireGuardPublicKey">The node's WireGuard public key (base64), only when it has a <see cref="MeshOverlay.MindAtticMesh"/> overlay.</param>
/// <param name="PeerKeyFingerprint">The fingerprint of the Orchestrator peer key the node signs with.</param>
/// <param name="GatewayUrl">The node's Orchestrator gateway URL, null when it serves none.</param>
/// <param name="ProtocolVersion">The Orchestrator mesh protocol the node speaks (<see cref="MeshClaims.Protocol"/>).</param>
/// <param name="KeyNodeId">The node's mesh-transport NodeId, the hash of its mesh public key (<see cref="Transport.NodeKeys.NodeId(System.Security.Cryptography.ECDsa)"/>);
/// null until the node has a mesh key.</param>
public sealed record MeshNodeIdentity(
    int ContractVersion,
    Guid NodeId,
    string MachineName,
    string DisplayName,
    string OwnerUser,
    IReadOnlyList<string> DeviceTags,
    IReadOnlyList<MeshOverlay> Overlays,
    string? WireGuardPublicKey,
    string? PeerKeyFingerprint,
    string? GatewayUrl,
    int ProtocolVersion,
    string? KeyNodeId = null)
{
    /// <summary>The contract version this build writes.</summary>
    public const int CurrentContractVersion = 1;

    private static readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web) { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The record as the contract's camelCase JSON.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, json);

    /// <summary>The record in <paramref name="text"/>; null for none, one that doesn't parse, or one from a newer contract version.</summary>
    public static MeshNodeIdentity? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            return JsonSerializer.Deserialize<MeshNodeIdentity>(text, json) is { } identity && identity.ContractVersion is > 0 and <= CurrentContractVersion
                ? identity with { DeviceTags = identity.DeviceTags ?? [], Overlays = identity.Overlays ?? [] } : null;
        }
        catch (JsonException) { return null; }
    }
}

/// <summary>One overlay network a <see cref="MeshNodeIdentity"/> is on: its <paramref name="Kind"/> (<see cref="Tailscale"/> or
/// <see cref="MindAtticMesh"/>), the node's <paramref name="Address"/> there and its DNS name there, when it has one.</summary>
public sealed record MeshOverlay(string Kind, string Address, string? DnsName)
{
    /// <summary>The Tailscale tailnet.</summary>
    public const string Tailscale = "tailscale";

    /// <summary>MindAttic.Mesh's own WireGuard overlay.</summary>
    public const string MindAtticMesh = "mindattic-mesh";
}
