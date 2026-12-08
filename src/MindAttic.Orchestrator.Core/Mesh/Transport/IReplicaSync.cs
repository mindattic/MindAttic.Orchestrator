namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>How a <see cref="MeshUiReplica"/>'s edits leave this node and the other nodes' rows come in (M.ORCH-T3913):
/// <see cref="SqlReplicaSync"/> through the shared database, <see cref="PeerReplicaSync"/> over mesh links. The <c>replica.sync</c>
/// setting (<see cref="ReplicaSyncChoice"/>) picks which run: <c>sql</c> the store only, <c>peer</c> the links only, <c>both</c> both.</summary>
public interface IReplicaSync
{
    /// <summary>Sends the replica's due edits; answers how many went.</summary>
    int Flush();

    /// <summary>Takes in the rows held elsewhere that the replica lacks; answers the keys now shown differently.</summary>
    IReadOnlyList<MeshUiReplica.Change> CatchUp();
}
