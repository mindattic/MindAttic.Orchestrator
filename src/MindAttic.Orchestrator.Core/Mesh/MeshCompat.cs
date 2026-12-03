namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// The version-skew guard (M.ORCH-T2568, docs/MESH_ARCHITECTURE.md f): every machine records the integer mesh protocol its build speaks
/// (<see cref="MeshClaims.Protocol"/>) on <c>mesh_members</c> and in <c>/health</c>. The mesh's protocol is the newest any member seen
/// within the stale window speaks. A machine on another protocol keeps watch and interact, but is refused claims, pacing and pairing,
/// and every dashboard shows "LAPTOP needs update".
/// </summary>
public static class MeshCompat
{
    /// <summary>The newest protocol among members seen no more than <paramref name="staleSeconds"/> before <paramref name="nowUtc"/>
    /// (the database's clock), never older than <paramref name="mine"/>; a lost member that once ran a newer build doesn't hold the
    /// mesh back from claiming.</summary>
    public static int Newest(IEnumerable<MeshMembers.Member> members, DateTime nowUtc, int staleSeconds, int mine = MeshClaims.Protocol) =>
        Math.Max(mine, members.Where(m => !IsStale(m.LastSeen, nowUtc, staleSeconds)).Select(m => m.Protocol).DefaultIfEmpty(mine).Max());

    /// <summary>Whether a member last seen at <paramref name="lastSeenUtc"/> counts as lost at <paramref name="nowUtc"/>.</summary>
    public static bool IsStale(DateTime lastSeenUtc, DateTime nowUtc, int staleSeconds) =>
        nowUtc - lastSeenUtc > TimeSpan.FromSeconds(Math.Max(1, staleSeconds));

    /// <summary>Whether a peer speaking <paramref name="protocol"/> may claim, pace or pair with a machine speaking <paramref name="mine"/>.</summary>
    public static bool Compatible(int protocol, int mine = MeshClaims.Protocol) => protocol == mine;

    /// <summary>Why this machine, speaking <paramref name="mine"/>, may not claim in a mesh that speaks <paramref name="newest"/>, or null.</summary>
    public static string? ClaimRefusal(string machine, int mine, int newest) => newest > mine
        ? $"{NeedsUpdate(machine)}: it speaks mesh protocol {mine} and the mesh speaks {newest}, so it claims nothing until it is updated (watch and interact still work)"
        : null;

    /// <summary>The dashboard label of a machine on another protocol.</summary>
    public static string NeedsUpdate(string machine) => $"{machine.ToUpperInvariant()} needs update";
}
