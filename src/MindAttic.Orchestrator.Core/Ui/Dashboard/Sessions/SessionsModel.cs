using MindAttic.Orchestrator.Sessions;

namespace MindAttic.Orchestrator.Ui.Dashboard.Sessions;

/// <summary>
/// Save and restore as the dashboard runs them (M.ORCH-T3690): one Quick Save All and one Quick Load All at a time, and the
/// /allocate and /crossrepo each CLI had when Quick Save All wound it down (M.ORCH-T2071), kept until its /allocate is on again so
/// the newer autosave never loses what the save state had. Panes are keyed by reference. <see cref="Slice"/> is what a host
/// publishes as the sessions slice (<see cref="IUiSliceSource"/>, M.ORCH-T3772).
/// </summary>
public sealed class SessionsModel : IUiSliceSource
{
    private readonly Dictionary<object, (IReadOnlyList<string>? Allocate, IReadOnlyList<string>? Crossrepo)> windMarks =
        new(ReferenceEqualityComparer.Instance);
    private int saving, loading;
    private readonly object keepGate = new();
    private volatile SessionsSlice kept = SessionsSlice.Empty;

    /// <summary>Whether a Quick Save All is running.</summary>
    public bool IsSaving => Volatile.Read(ref saving) == 1;

    /// <summary>Whether a Quick Load All is running.</summary>
    public bool IsLoading => Volatile.Read(ref loading) == 1;

    /// <summary>Raised when a Quick Save All or a Quick Load All starts or ends, on the caller's thread.</summary>
    public event Action? Changed;

    /// <summary>Raised when the kept page (<see cref="KeepPage"/>) changes, on the caller's thread, so it is written to the
    /// restore file.</summary>
    public event Action? PageChanged;

    /// <summary>The page this machine's main window last showed; null until one reports it.</summary>
    public SessionPage? Page => kept.Page;

    /// <summary>Starts a Quick Save All; false when one is already running.</summary>
    public bool TryBeginSave() => Flip(ref saving, 0, 1);

    /// <summary>The Quick Save All is done.</summary>
    public void EndSave() => Flip(ref saving, 1, 0);

    /// <summary>Starts a Quick Load All; false when one is already running.</summary>
    public bool TryBeginLoad() => Flip(ref loading, 0, 1);

    /// <summary>The Quick Load All is done.</summary>
    public void EndLoad() => Flip(ref loading, 1, 0);

    private bool Flip(ref int flag, int from, int to)
    {
        if (Interlocked.CompareExchange(ref flag, to, from) != from) return false;
        Changed?.Invoke();
        return true;
    }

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

    /// <summary>The host keeps <paramref name="shown"/> as the tab on screen and <paramref name="chosen"/> as each login's
    /// chosen tab (M.ORCH-T4349), which the slice carries so a page opens on them; raises <see cref="Changed"/> when they
    /// differ from what was kept.</summary>
    public void Keep(string? shown, IReadOnlyDictionary<string, string> chosen)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        lock (keepGate)
        {
            var was = kept;
            if (string.Equals(was.Shown, shown, StringComparison.OrdinalIgnoreCase) && was.Chosen.Count == chosen.Count
                && chosen.All(kv => was.Chosen.TryGetValue(kv.Key, out var id) && string.Equals(id, kv.Value, StringComparison.OrdinalIgnoreCase))) return;
            kept = was with { Shown = shown, Chosen = chosen };
        }
        Changed?.Invoke();
    }

    /// <summary>The host keeps <paramref name="page"/> as the page this machine's main window shows (M.ORCH-T4668), which the
    /// slice carries so every frontend opens on it; raises <see cref="Changed"/> and <see cref="PageChanged"/> when it differs
    /// from what was kept. A blank path is ignored.</summary>
    public void KeepPage(SessionPage? page)
    {
        if (page is null || string.IsNullOrWhiteSpace(page.Path)) return;
        var next = page with { Login = string.IsNullOrWhiteSpace(page.Login) ? null : page.Login };
        lock (keepGate)
        {
            if (kept.Page == next) return;
            kept = kept with { Page = next };
        }
        Changed?.Invoke();
        PageChanged?.Invoke();
    }

    /// <summary>Handles <see cref="SessionsPageCommand"/>: the main window's page, kept (<see cref="KeepPage"/>).</summary>
    internal static void Add(DashboardCommands commands, SessionsModel sessions)
    {
        commands.Declare<SessionsPageCommand, bool>(SessionsPageCommand.Name, "the main window's page, kept per machine (M.ORCH-T4668)",
            p => string.IsNullOrWhiteSpace(p.Path) ? ["The page is blank."] : []);
        commands.Handle<SessionsPageCommand, bool>(SessionsPageCommand.Name, (p, _) =>
        {
            sessions.KeepPage(new SessionPage(p.Path, p.Login));
            return Task.FromResult(true);
        });
    }

    /// <summary>The slice as it is now.</summary>
    public SessionsSlice Slice() => kept with { Saving = IsSaving, Loading = IsLoading };

    string IUiSliceSource.StatePath => Contract.OrchestratorStatePaths.Sessions;

    object IUiSliceSource.Slice() => Slice();
}
