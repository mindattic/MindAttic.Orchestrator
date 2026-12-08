using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Tickets;

namespace MindAttic.Orchestrator.Ui.Dashboard.Work;

/// <summary>
/// The work areas UiHost publishes (M.ORCH-T3772): the assigned work, each login's agents, and the repo cards with the
/// cross-repo queue, each a slice its host sets as it works them out (WPF's global tab, from its plan, its agents read and its
/// snapshot). Each raises its source's Changed on the caller's thread.
/// </summary>
public sealed class WorkModel
{
    /// <summary>The Assigned to picker's people and each login's assigned work.</summary>
    public UiSliceValue<AssignedSlice> AssignedSource { get; } = new(Contract.OrchestratorStatePaths.Assigned, AssignedSlice.Empty);

    /// <summary>Each login's agents.</summary>
    public UiSliceValue<AgentsSlice> AgentsSource { get; } = new(Contract.OrchestratorStatePaths.Agents, AgentsSlice.Empty);

    /// <summary>Every repo's card and the cross-repo queue.</summary>
    public UiSliceValue<ReposSlice> ReposSource { get; } = new(Contract.OrchestratorStatePaths.Repos, ReposSlice.Empty);

    /// <summary>Sets the assigned slice: see <see cref="AssignedSlice.Of"/>.</summary>
    public void SetAssigned(IReadOnlyList<PersonEntry> people, IEnumerable<(string Login, bool IsGlobal)> logins,
        IReadOnlyList<QueueItem> queue, IReadOnlyList<ClosedTicket> closed, Func<string, string?> friendlyName, DateTime now) =>
        AssignedSource.Set(AssignedSlice.Of(people, logins, queue, closed, friendlyName, now));

    /// <summary>Sets the agents slice: each of <paramref name="logins"/> with its agents of <paramref name="agents"/>.</summary>
    public void SetAgents(IEnumerable<Agent> agents, IEnumerable<string> logins, DateTime nowUtc) =>
        AgentsSource.Set(new(AgentRows.Slice(agents, logins, nowUtc)));

    /// <summary>Sets the repos slice: a card for each of <paramref name="repos"/>, and a row for each of <paramref name="plan"/>'s
    /// queue at its first rank, with its proposal, its re-delegation note from <paramref name="delegations"/> and the move holding
    /// it from <paramref name="movingText"/> (null when none).</summary>
    public void SetRepos(IEnumerable<RepoStatus> repos, SchedulePlan plan, IReadOnlyDictionary<string, string> delegations,
        Func<QueueItem, string?> movingText, DateTime nowUtc)
    {
        var proposals = new Dictionary<string, Proposal>(StringComparer.Ordinal);
        foreach (var p in plan.Proposals) proposals.TryAdd(p.Item.Id, p);
        var ranks = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (item, at) in plan.Queue.Select((q, i) => (q, i + 1))) ranks.TryAdd(item.Id, at);
        ReposSource.Set(new(
            [.. repos.Select(r => RepoTiles.Of(r, nowUtc))],
            [.. plan.Queue.Select(q => RepoTiles.Row(q, ranks[q.Id], proposals.GetValueOrDefault(q.Id), delegations.GetValueOrDefault(q.Id),
                movingText(q), nowUtc))]));
    }
}
