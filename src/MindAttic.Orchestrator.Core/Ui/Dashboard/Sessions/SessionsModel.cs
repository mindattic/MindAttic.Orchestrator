using MindAttic.Orchestrator.Sessions;

namespace MindAttic.Orchestrator.Ui.Dashboard.Sessions;

/// <summary>
/// Save and restore as the dashboard runs them (M.ORCH-T3690): one Quick Save All and one Quick Load All at a time, and the
/// /allocate and /crossrepo each CLI had when Quick Save All wound it down (M.ORCH-T2071), kept until its /allocate is on again so
/// the newer autosave never loses what the save state had. Panes are keyed by reference.
/// </summary>
public sealed class SessionsModel
{
    private readonly Dictionary<object, (IReadOnlyList<string>? Allocate, IReadOnlyList<string>? Crossrepo)> windMarks =
        new(ReferenceEqualityComparer.Instance);
    private int saving, loading;

    /// <summary>Whether a Quick Save All is running.</summary>
    public bool IsSaving => Volatile.Read(ref saving) == 1;

    /// <summary>Whether a Quick Load All is running.</summary>
    public bool IsLoading => Volatile.Read(ref loading) == 1;

    /// <summary>Starts a Quick Save All; false when one is already running.</summary>
    public bool TryBeginSave() => Interlocked.CompareExchange(ref saving, 1, 0) == 0;

    /// <summary>The Quick Save All is done.</summary>
    public void EndSave() => Volatile.Write(ref saving, 0);

    /// <summary>Starts a Quick Load All; false when one is already running.</summary>
    public bool TryBeginLoad() => Interlocked.CompareExchange(ref loading, 1, 0) == 0;

    /// <summary>The Quick Load All is done.</summary>
    public void EndLoad() => Volatile.Write(ref loading, 0);

    /// <summary>The note a run that found one already running says.</summary>
    public const string SaveRunning = "A Quick Save All is already running.";

    /// <summary>The note a run that found one already running says.</summary>
    public const string LoadRunning = "A Quick Load All is already running.";

    /// <summary>Quick Save All read <paramref name="pane"/>'s modes before winding it down; kept when it was allocating.</summary>
    public void Wind(object pane, IReadOnlyList<string>? allocate, IReadOnlyList<string>? crossrepo)
    {
        if (allocate is not null) windMarks[pane] = (allocate, crossrepo);
    }

    /// <summary>The /allocate and /crossrepo the autosave keeps for <paramref name="pane"/>, given what it has now: its /allocate
    /// when on (which lets go of what was held), else what Quick Save All held; its /crossrepo when on, else what was held.</summary>
    public (IReadOnlyList<string>? Allocate, IReadOnlyList<string>? Crossrepo) MarksOf(object pane, IReadOnlyList<string>? allocating,
        IReadOnlyList<string>? crossrepo)
    {
        IReadOnlyList<string>? allocate = null;
        if (allocating is not null) { allocate = allocating; windMarks.Remove(pane); }
        else if (windMarks.TryGetValue(pane, out var held)) allocate = held.Allocate;
        if (crossrepo is null && windMarks.TryGetValue(pane, out var h2)) crossrepo = h2.Crossrepo;
        return (allocate, crossrepo);
    }

    /// <summary>The TermHost sessions of the tabs each person last had chosen (M.ORCH-T1436), from the last run's restore file.</summary>
    public static IReadOnlyList<string> RememberedTerms(RestoreState? previous) =>
        [.. previous?.Tabs.Where(t => t.Chosen && t.HostId is { Length: > 0 }).Select(t => t.HostId!) ?? []];

    /// <summary>The TermHost session of the CLI tab that was on screen when the last run's restore file was written
    /// (M.ORCH-T1510); null when none was, or it ran unhosted.</summary>
    public static string? RememberedShown(RestoreState? previous) =>
        previous is { SelectedTab: { } i } && i >= 0 && i < previous.Tabs.Count && previous.Tabs[i].HostId is { Length: > 0 } id ? id : null;

    /// <summary>The slice as it is now.</summary>
    public SessionsSlice Slice() => new(IsSaving, IsLoading);
}
