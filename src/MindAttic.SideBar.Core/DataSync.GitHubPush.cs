using MindAttic.SideBar.Status;

namespace MindAttic.SideBar;

/// <summary>Pushes GitHub's webhook reported through this machine's gateway (M.ORCH-T3360, <see cref="Term.GitHubPushWebhook"/>).</summary>
public sealed partial class DataSync
{
    /// <summary>The inbox handler for <see cref="Term.GitHubPushWebhook.Kind"/>: the push becomes a repo-pushed event from
    /// <c>github-webhook</c> (its id GitHub's delivery id, so a redelivery dedupes), taken here and sent to every paired peer, and
    /// recorded in the shared mesh database (M.ORCH-T3436) off this thread, so a node offline during the poke catches up from it.</summary>
    internal void TakeGitHubPush(StatusEnvelope e)
    {
        if (e.PayloadAs<Term.GitHubPushMessage>() is not { } push) return;
        if (Mesh.RepoPushFanOut.FromGitHub(push, DateTime.UtcNow) is not { } pushed)
        {
            log.Information("A GitHub push of {Repo:l} {Branch:l} ({Delivery:l}) was dropped: it isn't a valid repo-pushed event",
                push.Repo, push.Branch, push.Delivery);
            return;
        }
        if (RepoPushes.Announce(pushed, store.LoadSettings) is null) return;
        _ = Task.Run(() => PushRecorder.Record(pushed));
    }

    private Mesh.RepoPushRecorder? pushRecorder;

    /// <summary>Writes each push as this machine's <c>mesh_repo_pushes</c> row, on a spoke keeping those its hub can't take yet
    /// (M.ORCH-T5713).</summary>
    private Mesh.RepoPushRecorder PushRecorder =>
        LazyInitializer.EnsureInitialized(ref pushRecorder, () => new(() => Mesh.MeshRepoPushes.For(store.LoadSettings()), log));
}
