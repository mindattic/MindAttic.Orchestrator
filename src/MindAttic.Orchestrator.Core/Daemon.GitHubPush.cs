using MindAttic.Orchestrator.Status;

namespace MindAttic.Orchestrator;

/// <summary>Pushes GitHub's webhook reported through this machine's gateway (M.ORCH-T3360, <see cref="Term.GitHubPushWebhook"/>).</summary>
public sealed partial class Daemon
{
    /// <summary>The inbox handler for <see cref="Term.GitHubPushWebhook.Kind"/>: the push becomes a repo-pushed event from
    /// <c>github-webhook</c> (its id GitHub's delivery id, so a redelivery dedupes), taken here and sent to every paired peer, and
    /// recorded in the shared mesh database (M.ORCH-T3436) off this thread, so a node offline during the poke catches up from it.</summary>
    private void TakeGitHubPush(StatusEnvelope e)
    {
        if (e.PayloadAs<Term.GitHubPushMessage>() is not { } push) return;
        if (Mesh.RepoPushFanOut.FromGitHub(push, DateTime.UtcNow) is not { } pushed)
        {
            log.Information("A GitHub push of {Repo:l} {Branch:l} ({Delivery:l}) was dropped: it isn't a valid repo-pushed event",
                push.Repo, push.Branch, push.Delivery);
            return;
        }
        if (RepoPushes.Announce(pushed, store.LoadSettings) is null) return;
        _ = Task.Run(() => RecordGitHubPush(pushed));
    }

    /// <summary>Writes <paramref name="pushed"/> as this machine's <c>mesh_repo_pushes</c> row; never throws.</summary>
    private void RecordGitHubPush(Mesh.RepoPushedEvent pushed)
    {
        try
        {
            if (Mesh.MeshRepoPushes.For(store.LoadSettings()) is not { } pushes) return;
            if (!pushes.Record(pushed))
                log.Information("GitHub push {EventId} isn't recorded in the mesh database: its schema is older than version {Version}",
                    pushed.EventId, Mesh.MeshRepoPushes.SchemaVersion);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log.Warning("Recording GitHub push {EventId} in the mesh database failed: {Message:l}", pushed.EventId, ex.Message);
        }
    }
}
