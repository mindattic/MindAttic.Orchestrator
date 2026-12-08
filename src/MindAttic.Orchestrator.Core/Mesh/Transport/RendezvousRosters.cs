using System.Security.Cryptography.X509Certificates;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>
/// The rendezvous's copy of each served mesh's roster (M.ORCH-T3782), one <see cref="RosterStore"/> per mesh in
/// <paramref name="dir"/>. Nodes offer it newer rosters (<see cref="Offer"/>) and receive the one held with their registration;
/// <see cref="Refuses"/> is <see cref="RendezvousGate"/>'s revocation hook, so a revoked node can't reach the rendezvous at all.
/// </summary>
public sealed class RendezvousRosters
{
    private readonly Dictionary<string, (X509Certificate2 Root, RosterStore Store)> meshes = new(StringComparer.Ordinal);

    public RendezvousRosters(string dir, IEnumerable<X509Certificate2> roots)
    {
        Directory.CreateDirectory(dir);
        foreach (var root in roots)
        {
            var meshId = MeshCa.MeshId(root);
            meshes[meshId] = (root, new RosterStore(Path.Combine(dir, $"roster-{meshId}.json")));
        }
    }

    /// <summary>The roster held for <paramref name="meshId"/>, signed; null when none is.</summary>
    public RevocationList? Signed(string meshId) => meshes.TryGetValue(meshId, out var mesh) ? mesh.Store.Signed : null;

    /// <summary>Keeps <paramref name="list"/> for <paramref name="meshId"/> when it is newer and properly signed: null with the
    /// NodeIds it now refuses (whose registrations and relay sessions the caller drops), else why not.</summary>
    public (string? Problem, IReadOnlyList<string> Refused) Offer(string meshId, RevocationList list, DateTimeOffset now)
    {
        if (!meshes.TryGetValue(meshId, out var mesh)) return ("the rendezvous doesn't serve that mesh", []);
        if (mesh.Store.Offer(list, mesh.Root, now) is { } problem) return (problem, []);
        var roster = mesh.Store.Roster!;
        return (null, [.. roster.Revoked.Select(r => r.NodeId).Concat(roster.Members.Select(m => m.NodeId)).Distinct().Where(n => roster.Refuses(n, now))]);
    }

    /// <summary>Whether <paramref name="meshId"/>'s roster refuses <paramref name="nodeId"/> now.</summary>
    public bool Refuses(string meshId, string nodeId) => meshes.TryGetValue(meshId, out var mesh) && mesh.Store.Refuses(nodeId);

    /// <summary>Whether any served mesh's roster refuses <paramref name="nodeId"/> now (NodeIds are key hashes, so they don't collide
    /// between meshes).</summary>
    public bool Refuses(string nodeId) => meshes.Values.Any(m => m.Store.Refuses(nodeId));
}
