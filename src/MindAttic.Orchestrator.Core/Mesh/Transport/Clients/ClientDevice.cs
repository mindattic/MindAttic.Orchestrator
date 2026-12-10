using System.Security.Cryptography;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>A paired client device in the roster (M.ORCH-T3912, docs/electron/remote-clients.md section 3): its id (a NodeId of
/// its public key), name, public key (base64 SubjectPublicKeyInfo, never a private key), when and by whom it was added, when it
/// was last seen, and when, by whom and why it was revoked. A client has no certificate, no issuer right and no link; a revoked
/// one stays listed as revoked.</summary>
public sealed record ClientDevice(string Id, string Name, string PublicKey, DateTimeOffset AddedAt, string AddedBy,
    DateTimeOffset? LastSeen = null, DateTimeOffset? RevokedAt = null, string? RevokedBy = null, string? RevokeReason = null)
{
    public bool IsRevoked => RevokedAt is not null;

    /// <summary>A device for the ECDSA public key <paramref name="subjectPublicKeyInfo"/> named <paramref name="name"/>; null with
    /// why when the key or name isn't acceptable.</summary>
    public static (ClientDevice? Device, string? Problem) For(byte[] subjectPublicKeyInfo, string? name, string addedBy, DateTimeOffset now)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 64 || name.Any(char.IsControl)) return (null, "the device name must be 1 to 64 printable characters");
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(subjectPublicKeyInfo, out var read);
            if (read != subjectPublicKeyInfo.Length) return (null, "the device key isn't a public key");
        }
        catch (CryptographicException) { return (null, "the device key isn't an ECDSA public key"); }
        return (new ClientDevice(NodeKeys.NodeId(subjectPublicKeyInfo), name, Convert.ToBase64String(subjectPublicKeyInfo), now, addedBy, now), null);
    }
}
