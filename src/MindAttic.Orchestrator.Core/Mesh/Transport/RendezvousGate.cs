using System.Security.Cryptography.X509Certificates;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>
/// Who may talk to the rendezvous (M.ORCH-T3697, docs/electron/mesh-transport.md section 6): a node whose certificate passes
/// <see cref="PeerValidator"/> for the mesh named in its SAN, which must be one of the mesh roots this rendezvous serves. The
/// accepted mesh id is what scopes everything the node then sees.
/// </summary>
public sealed class RendezvousGate
{
    private readonly Dictionary<string, PeerValidator> validators = new(StringComparer.Ordinal);

    public RendezvousGate(IEnumerable<X509Certificate2> roots, Func<string, bool>? isRevoked = null)
    {
        foreach (var root in roots) validators[MeshCa.MeshId(root)] = new PeerValidator(root, isRevoked);
    }

    /// <summary>The mesh ids served.</summary>
    public IReadOnlyCollection<string> MeshIds => validators.Keys;

    /// <summary>Checks a caller's certificate; on success <paramref name="meshId"/> is its mesh.</summary>
    public PeerCheck Check(X509Certificate2 leaf, IEnumerable<X509Certificate2>? intermediates, out string? meshId, DateTimeOffset? now = null)
    {
        meshId = null;
        if (NodeCertificate.ReadSan(leaf) is not { } san) return new PeerCheck(false, null, "the certificate names no mesh node");
        if (!validators.TryGetValue(san.MeshId, out var validator)) return new PeerCheck(false, null, "the certificate is from a mesh this rendezvous doesn't serve");
        var check = validator.Validate(leaf, intermediates, now: now);
        if (check.Ok) meshId = san.MeshId;
        return check;
    }
}
