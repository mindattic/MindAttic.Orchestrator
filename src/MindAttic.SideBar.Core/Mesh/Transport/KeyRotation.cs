using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace MindAttic.SideBar.Mesh.Transport;

/// <summary>A node asking for a certificate on a new key: its current certificate, a request signed by the new key, and
/// <see cref="Proof"/>, the old key's signature over that request, which proves it is the same node (all base64).</summary>
public sealed record RotationRequest(string OldCertificate, string Csr, string Proof);

/// <summary>What an issuer hands back for a rotation: the new certificate and the next roster, with the new key added under the
/// same machine and the old one marked rotated.</summary>
public sealed record RotationGrant(X509Certificate2 Certificate, RosterBody Roster);

/// <summary>
/// Rotating a node's key without joining again (M.ORCH-T3696, docs/electron/mesh-transport.md section 5): the node makes a new key
/// and asks an issuer with <see cref="Create"/>; the issuer (<see cref="Approve"/>) checks the old certificate is still a valid,
/// unrevoked member and that the old key signed the request, signs a certificate for the new key under the same machine name, and
/// publishes a roster with the new NodeId added (<see cref="RosterMember.PreviousNodeId"/> naming the old one) and the old one
/// marked rotated, still accepted for the grace period so open links drain, then refused.
/// </summary>
public static class KeyRotation
{
    /// <summary>The request <paramref name="oldKey"/> (the key <paramref name="oldCert"/> certifies) makes for <paramref name="newKey"/>.</summary>
    public static RotationRequest Create(ECDsa oldKey, X509Certificate2 oldCert, ECDsa newKey)
    {
        var csr = Enrolment.CreateRequest(newKey, oldCert.GetNameInfo(X509NameType.SimpleName, false));
        return new RotationRequest(Convert.ToBase64String(oldCert.RawData), Convert.ToBase64String(csr),
            Convert.ToBase64String(oldKey.SignData(Message(csr), HashAlgorithmName.SHA256)));
    }

    private static byte[] Message(byte[] csr) => [.. Encoding.UTF8.GetBytes("mindattic-mesh rotate v1\n"), .. SHA256.HashData(csr)];

    /// <summary>The issuer's side: <paramref name="issuer"/> (carrying its key, <paramref name="chain"/> above the node certificate)
    /// signs a certificate on the new key for <paramref name="lifetime"/> and returns it with the next version of
    /// <paramref name="roster"/>, the old key accepted until <paramref name="now"/> + <paramref name="grace"/>. Null with why when
    /// the old certificate isn't a valid member at <paramref name="now"/> or the request isn't from its key.</summary>
    public static (RotationGrant? Grant, string? Problem) Approve(RotationRequest request, X509Certificate2 issuer, IReadOnlyList<X509Certificate2> chain,
        X509Certificate2 root, RosterBody roster, TimeSpan lifetime, TimeSpan grace, string by, DateTimeOffset now)
    {
        X509Certificate2 oldCert;
        byte[] csr, proof;
        try
        {
            oldCert = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(request.OldCertificate));
            csr = Convert.FromBase64String(request.Csr);
            proof = Convert.FromBase64String(request.Proof);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException) { return (null, "the rotation request isn't readable"); }
        using (oldCert)
        {
            var check = new PeerValidator(root, id => roster.Refuses(id, now)).Validate(oldCert, chain, now: now);
            if (!check.Ok) return (null, "the current certificate isn't valid: " + check.Reason);
            var oldId = check.NodeId!;
            if (roster.Member(oldId) is { RotatedTo: not null }) return (null, "this key has already been rotated");
            using (var oldKey = oldCert.GetECDsaPublicKey())
                if (oldKey is null || !oldKey.VerifyData(Message(csr), proof, HashAlgorithmName.SHA256))
                    return (null, "the request isn't signed by the current key");
            CertificateRequest newRequest;
            try { newRequest = CertificateRequest.LoadSigningRequest(csr, HashAlgorithmName.SHA256); }
            catch (CryptographicException) { return (null, "the certificate request isn't valid"); }
            var newId = NodeKeys.NodeId(newRequest.PublicKey.ExportSubjectPublicKeyInfo());
            if (newId == oldId) return (null, "the new key is the current key");
            if (roster.Member(newId) is not null || roster.IsRevoked(newId)) return (null, "the new key is already known to the mesh");

            var old = roster.Member(oldId) ?? RosterMember.For(oldCert, [RosterMember.Node], by, now);
            // The keeper goes over from what the issuer already signed, never from the request (M.ORCH-T5002).
            if (NodeCertificate.ReadKeeper(oldCert) is not (true, var keeper) || keeper != old.Keeper) return (null, "the current certificate doesn't name the keeper the roster does");
            var cert = NodeCertificate.Issue(issuer, newRequest.PublicKey, old.Machine, MeshCa.MeshId(root), now, lifetime, old.Keeper);
            var next = roster.With(old with { RotatedTo = newId, RotatedUntil = now + grace });
            next = next.With(new RosterMember(newId, old.Machine, old.Roles, Convert.ToBase64String(cert.RawData), now, by, PreviousNodeId: oldId, Keeper: old.Keeper));
            return (new RotationGrant(cert, next with { Version = roster.Version + 1 }), null);
        }
    }

    /// <summary>The machine a NodeId belongs to through any rotations; null when the roster doesn't know it.</summary>
    public static string? MachineOf(RosterBody roster, string nodeId) => roster.Member(nodeId)?.Machine;

    /// <summary>The key that currently stands for <paramref name="nodeId"/>, following each rotation to the newest.</summary>
    public static string Current(RosterBody roster, string nodeId)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (roster.Member(nodeId) is { RotatedTo: { } next } && seen.Add(nodeId)) nodeId = next;
        return nodeId;
    }
}
