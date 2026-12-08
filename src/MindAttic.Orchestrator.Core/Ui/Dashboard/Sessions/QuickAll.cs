using MindAttic.Orchestrator.Sessions;

namespace MindAttic.Orchestrator.Ui.Dashboard.Sessions;

/// <summary>What a Quick Save All or Quick Load All did, for the completion modal (M.ORCH-T1869).</summary>
public sealed record QuickAllResult(TimeSpan Elapsed, int Acted, int Total, string Note)
{
    /// <summary>Quick Load All only: one line per CLI it resumed (its tab, its repo, its handoff code or "carry on"), for
    /// <c>/quickload all</c>'s report (M.ORCH-T2070).</summary>
    public IReadOnlyList<string> Resumed { get; init; } = [];
}

/// <summary>
/// The UI-neutral steps of Quick Save All and Quick Load All (M.ORCH-T3690): the CLIs worked one repo at a time (a repo's handoff
/// is one slot) and repos in parallel, the mode commands typed back into a resumed CLI, and what each run says it did.
/// </summary>
public static class QuickAll
{
    /// <summary>Runs <paramref name="act"/> on every item: in order within each repo (<paramref name="repoOf"/>, case-insensitive),
    /// the repos side by side. Each result lands at its item's index.</summary>
    public static async Task<TResult[]> PerRepoAsync<T, TResult>(IReadOnlyList<T> items, Func<T, string> repoOf, Func<T, Task<TResult>> act)
    {
        ArgumentNullException.ThrowIfNull(items);
        var results = new TResult[items.Count];
        var byRepo = items.Select((item, i) => (Item: item, Index: i)).GroupBy(x => repoOf(x.Item), StringComparer.OrdinalIgnoreCase);
        await Task.WhenAll(byRepo.Select(async group =>
        {
            foreach (var (item, index) in group) results[index] = await act(item);
        }));
        return results;
    }

    /// <summary>The modes a resumed CLI gets back, in the order they're typed: its /crossrepo, then its /allocate.</summary>
    public static IReadOnlyList<string> ModeCommands(RestoreTab tab) =>
        [.. new[] { SaveStateStore.CrossrepoCommand(tab), SaveStateStore.AllocateCommand(tab) }.OfType<string>()];

    /// <summary>What Quick Save All says it did: the save state written (or not) and the CLIs it wound down.</summary>
    public static string SaveNote(bool written, int tabs, int wound) =>
        (written ? $"Saved {tabs} tab(s) as one save state." : "The save state couldn't be written (see the log).")
        + (wound > 0 ? $" /allocate is off in {wound} CLI(s); their running subagents finish, nothing new starts. Quick Load All turns it back on." : "");

    /// <summary>What Quick Load All says it did with <paramref name="state"/>.</summary>
    public static string LoadNote<TPane>(RestoreState state, QuickLoadPlan<TPane> plan) where TPane : class
    {
        var allocating = plan.Targets.Count(t => t.Tab.Allocate is { Count: > 0 });
        return $"From the {(state.Reason == SaveStateStore.SaveAllReason ? "save state" : "autosave")} of {state.SavedUtc.ToLocalTime():g}: "
            + $"{plan.Reopened} tab(s) reopened, {plan.AlreadyOpen} already open"
            + (allocating > 0 ? $", /allocate turned back on in {allocating}." : ".");
    }

    /// <summary>One line per target whose resume was typed (<paramref name="sent"/>), named by <paramref name="nameOf"/>.</summary>
    public static IReadOnlyList<string> ResumedLines<TPane>(QuickLoadPlan<TPane> plan, IReadOnlyList<bool> sent, Func<TPane, string> nameOf)
        where TPane : class =>
        plan.Targets.Where((_, i) => sent[i]).Select(t =>
            $"{nameOf(t.Pane)} in {Path.GetFileName(t.Tab.Request.Directory.TrimEnd('\\', '/'))}: "
            + (t.Alive ? "kept its place (/crossrepo and /allocate only)"
                : t.Tab.HandoffCode is { Length: > 0 } code ? $"/quickload {code}" : "carry on (no handoff code)")
            + (t.Reopened ? ", reopened" : "")).ToList();
}
