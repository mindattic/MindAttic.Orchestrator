using MindAttic.Orchestrator.Status;

namespace MindAttic.Orchestrator;

/// <summary>Pushes GitHub's webhook reported through this machine's gateway (M.ORCH-T3360, <see cref="Term.GitHubPushWebhook"/>).</summary>
public sealed partial class Daemon
{
    /// <summary>The inbox handler for <see cref="Term.GitHubPushWebhook.Kind"/>: the push becomes a repo-pushed event from
    /// <c>github-webhook</c> (its id GitHub's delivery id, so a redelivery dedupes), taken here and sent to every paired peer.</summary>
    private void TakeGitHubPush(StatusEnvelope e)
    {
        if (e.PayloadAs<Term.GitHubPushMessage>() is not { } push) return;
        if (Mesh.RepoPushFanOut.FromGitHub(push, DateTime.UtcNow) is not { } pushed)
        {
            log.Information("A GitHub push of {Repo:l} {Branch:l} ({Delivery:l}) was dropped: it isn't a valid repo-pushed event",
                push.Repo, push.Branch, push.Delivery);
            return;
        }
        RepoPushes.Announce(pushed, store.LoadSettings);
    }
}
