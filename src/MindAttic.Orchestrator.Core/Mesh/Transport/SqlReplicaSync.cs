using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>The shared database's path for a <see cref="MeshUiReplica"/> (M.ORCH-T3913): <see cref="Flush"/> sends the outbox through
/// <see cref="MeshUiState"/>, last writer wins or <c>if-unchanged</c> for a replay, and <see cref="CatchUp"/> reads every row above the
/// watermark, as the follower, the CLI and the dashboard always have.</summary>
public sealed class SqlReplicaSync(MeshUiReplica replica, MeshUiState state, OrchestratorSettings settings, string? byUser = null) : IReplicaSync
{
    public int Flush() => replica.Flush(state, settings, byUser);

    public IReadOnlyList<MeshUiReplica.Change> CatchUp() => replica.CatchUp(state);

    /// <summary>Whether <paramref name="settings"/>' <c>replica.sync</c> goes through the store: <c>sql</c> and <c>both</c> do,
    /// <c>peer</c> leaves it alone.</summary>
    public static bool UsesStore(OrchestratorSettings settings) =>
        (ReplicaSyncChoice.Normalize(settings.MeshUiReplicaSync) ?? ReplicaSyncChoice.Default) != ReplicaSyncChoice.Peer;

    /// <summary>The store's path for <paramref name="replica"/> through <paramref name="state"/>; null outside a mesh (no state) or
    /// with <c>replica.sync = peer</c>.</summary>
    public static SqlReplicaSync? For(MeshUiReplica replica, OrchestratorSettings settings, MeshUiState? state, string? byUser = null) =>
        state is null || !UsesStore(settings) ? null : new(replica, state, settings, byUser);
}
