using System.Security.Cryptography.X509Certificates;

namespace MindAttic.SideBar.Mesh.Transport;

/// <summary>What <see cref="PeerValidator.Validate"/> decided: <paramref name="Ok"/>, the peer's NodeId when its certificate named
/// one, and why it was refused (empty when accepted).</summary>
public sealed record PeerCheck(bool Ok, string? NodeId, string Reason);

/// <summary>
/// Decides whether a peer's certificate is a member of this mesh (M.ORCH-T3694, docs/electron/mesh-transport.md section 3): it
/// chains to <paramref name="root"/> alone (the Windows trust store is never consulted, there is no online revocation check), it
/// allows both server and client auth and is not a CA, its NodeId recomputed from its key equals the NodeId and mesh id in its
/// SAN, neither it nor any issuer in its chain is revoked (<paramref name="isRevoked"/>, given a NodeId; the roster answers it),
/// and when dialling, it is the NodeId the dialler meant to reach.
/// </summary>
public sealed class PeerValidator(X509Certificate2 root, Func<string, bool>? isRevoked = null)
{
    private readonly string meshId = MeshCa.MeshId(root);

    /// <summary>Checks <paramref name="leaf"/>, building its chain through <paramref name="intermediates"/> (the issuer certificates
    /// the peer sent), at <paramref name="now"/> (the current time when null).</summary>
    public PeerCheck Validate(X509Certificate2 leaf, IEnumerable<X509Certificate2>? intermediates = null, string? expectedNodeId = null, DateTimeOffset? now = null)
    {
        if (NodeCertificate.ReadSan(leaf) is not { } san) return Refuse(null, "the certificate names no mesh node");
        var nodeId = NodeKeys.NodeId(leaf);
        if (!string.Equals(nodeId, san.NodeId, StringComparison.Ordinal)) return Refuse(nodeId, "the certificate's NodeId doesn't match its key");
        if (!string.Equals(san.MeshId, meshId, StringComparison.Ordinal)) return Refuse(nodeId, "the certificate is from another mesh");
        if (leaf.Extensions["2.5.29.19"] is X509BasicConstraintsExtension { CertificateAuthority: true }) return Refuse(nodeId, "a CA certificate can't be a node");
        if (leaf.Extensions["2.5.29.37"] is not X509EnhancedKeyUsageExtension eku
            || !HasUsage(eku, NodeCertificate.ServerAuth) || !HasUsage(eku, NodeCertificate.ClientAuth))
            return Refuse(nodeId, "the certificate isn't for both server and client auth");
        if (expectedNodeId is not null && !string.Equals(nodeId, expectedNodeId, StringComparison.Ordinal))
            return Refuse(nodeId, "the peer isn't the node that was dialled");

        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(root);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.VerificationTime = (now ?? DateTimeOffset.UtcNow).UtcDateTime;
        if (intermediates is not null) chain.ChainPolicy.ExtraStore.AddRange(intermediates.ToArray());
        if (!chain.Build(leaf)) return Refuse(nodeId, "the certificate doesn't chain to the mesh root: " +
            string.Join(", ", chain.ChainStatus.Select(s => s.Status)));
        var elements = chain.ChainElements.Select(e => e.Certificate).ToList();
        if (!elements[^1].RawDataMemory.Span.SequenceEqual(root.RawDataMemory.Span)) return Refuse(nodeId, "the certificate doesn't chain to the mesh root");
        if (isRevoked is not null)
        {
            if (isRevoked(nodeId)) return Refuse(nodeId, "the node is revoked");
            foreach (var issuer in elements.Skip(1).SkipLast(1))
                if (isRevoked(NodeKeys.NodeId(issuer))) return Refuse(nodeId, "the node's issuer is revoked");
        }
        var (readable, keeper) = NodeCertificate.ReadKeeper(leaf);
        if (!readable) return Refuse(nodeId, "the certificate doesn't say whose machine it is");
        if (keeper is not null) kept[nodeId] = keeper;
        return new PeerCheck(true, nodeId, "");
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> kept = new(StringComparer.Ordinal);

    /// <summary>Whether <paramref name="nodeId"/> showed a kept node's certificate here (M.ORCH-T5002), which says so before the roster
    /// naming its keeper has arrived.</summary>
    public bool SeenKept(string nodeId) => kept.ContainsKey(nodeId);

    /// <summary>The keeper that certificate named; null when it named none, or none was shown here.</summary>
    public string? SeenKeeper(string nodeId) => kept.GetValueOrDefault(nodeId);

    private static bool HasUsage(X509EnhancedKeyUsageExtension eku, string oid)
    {
        foreach (var usage in eku.EnhancedKeyUsages)
            if (usage.Value == oid) return true;
        return false;
    }

    private static PeerCheck Refuse(string? nodeId, string reason) => new(false, nodeId, reason);
}
