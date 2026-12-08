using System.ComponentModel;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Status;
using MindAttic.Tickets.Data;

namespace MindAttic.Orchestrator.Ui.Dashboard.Plans;

/// <summary>What <see cref="PlansModel.Apply"/> did with a read: left the rows alone, rebuilt the same rows (each "2h ago" moved
/// on), or changed which plans are listed.</summary>
public enum PlansApplied { Kept, Refreshed, Changed }

/// <summary>
/// The saved plans and the Roadmap's done share, with no WPF (M.ORCH-T3686, from the dashboard's Plans list, M.ORCH-T1826, and
/// the Dashboard menu's Roadmap item, M.ORCH-T3455). A plan is a markdown file under <c>docs\plans</c> in the workspace or any
/// repo, read off the UI thread (<see cref="Read"/>) and applied on it; the Roadmap is read with the settings' closed-epic days
/// and working credit (<see cref="ReadRoadmap"/>). One for the whole dashboard, shown from every tab. Not thread-safe: applied
/// and read on the dashboard's scheduler. <see cref="Slice"/> is what a host publishes as the plans slice
/// (<see cref="IUiSliceSource"/>, M.ORCH-T3772).
/// </summary>
public sealed class PlansModel : IUiSliceSource
{
    private IReadOnlyList<PlanRow> rows = [];
    private bool isOpen;
    private RoadmapTree? roadmap;
    private Action? sliceChanged;

    /// <summary>Raised when the rows, the open state or the Roadmap change.</summary>
    public event EventHandler? Changed;

    /// <summary>Every saved plan, newest first.</summary>
    public IReadOnlyList<PlanRow> Rows => rows;

    /// <summary>How many plans are saved.</summary>
    public int Count => rows.Count;

    /// <summary>Whether the Plans list is open; the same on every tab.</summary>
    public bool IsOpen
    {
        get => isOpen;
        set
        {
            if (isOpen == value) return;
            isOpen = value;
            OnChanged();
        }
    }

    /// <summary>The Roadmap's done share, 0 to 1; null until it has been read.</summary>
    public double? RoadmapFraction => roadmap?.Fraction;

    /// <summary>The Dashboard menu's Roadmap item: "Roadmap (42%)", or "Roadmap" before the first read.</summary>
    public string RoadmapLabel => RoadmapLabelOf(RoadmapFraction);

    /// <summary>The plans slice as it stands.</summary>
    public PlansSlice Slice => new(rows, isOpen, PlansLine(Count), TitleOf(Count), EmptyLine, RoadmapFraction, RoadmapLabel);

    /// <summary>The phases slice as it stands: empty until the Roadmap has been read.</summary>
    public PhasesSlice Phases => PhasesOf(roadmap);

    /// <summary>The phases slice, a second source beside the plans one, set whenever the Roadmap is read (M.ORCH-T3772).</summary>
    public UiSliceValue<PhasesSlice> PhasesSource { get; } = new(Contract.OrchestratorStatePaths.Phases, PhasesSlice.Empty);

    string IUiSliceSource.StatePath => Contract.OrchestratorStatePaths.Plans;

    object IUiSliceSource.Slice() => Slice;

    event Action? IUiSliceSource.Changed
    {
        add => sliceChanged += value;
        remove => sliceChanged -= value;
    }

    private void OnChanged()
    {
        Changed?.Invoke(this, EventArgs.Empty);
        sliceChanged?.Invoke();
    }

    /// <summary>Opens the list, or closes it (<see cref="TogglePlansCommand"/>).</summary>
    public void Toggle() => IsOpen = !IsOpen;

    /// <summary>Closes the list (<see cref="ClosePlansCommand"/>).</summary>
    public void Close() => IsOpen = false;

    /// <summary>Takes a read of the plans, rows newest first. Unchanged and on screen, the rows are left alone so the open list
    /// keeps its scroll and focus; otherwise they're rebuilt (the list is short), which also moves each row's "2h ago" on.</summary>
    public PlansApplied Apply(IReadOnlyList<PlanEntry> plans, DateTime nowUtc)
    {
        var same = rows.Count == plans.Count && rows.Select(r => r.Key).SequenceEqual(plans.Select(p => p.Key), StringComparer.OrdinalIgnoreCase);
        if (same && isOpen) return PlansApplied.Kept;
        rows = [.. plans.Select(p => PlanRow.From(p, nowUtc))];
        if (same) return PlansApplied.Refreshed;
        OnChanged();
        return PlansApplied.Changed;
    }

    /// <summary>Takes a read of the Roadmap.</summary>
    public void SetRoadmap(RoadmapTree tree)
    {
        roadmap = tree;
        PhasesSource.Set(Phases);
        OnChanged();
    }

    /// <summary>The plans saved in <paramref name="workspaceRoot"/> and in <paramref name="built"/>'s repos; null (the last list
    /// stays) when they couldn't be read. Never throws; safe off the UI thread.</summary>
    public static IReadOnlyList<PlanEntry>? Read(string workspaceRoot, Snapshot built, OrchestratorSettings? settings)
    {
        try { return PlanCatalog.Read(workspaceRoot, built, settings ?? new OrchestratorSettings()); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    /// <summary>The Roadmap as Tickets Desktop's Roadmap reads it, with the saved settings' closed-epic days and working credit
    /// (the defaults when none can be read). Off the UI thread; throws what the read throws.</summary>
    public static RoadmapTree ReadRoadmap(string? workspaceRoot)
    {
        var settings = new JsonStore().TryLoadSettings(out var loaded) ? loaded : new OrchestratorSettings();
        return new RoadmapSource().Read(workspaceRoot, settings.RoadmapClosedEpicDays, settings.RoadmapWorkingCredit, DateTime.UtcNow);
    }

    /// <summary>The Plans button's tooltip and accessible name.</summary>
    public static string PlansLine(int count) => count switch
    {
        <= 0 => "Plans",
        1 => "Plans: 1 saved plan",
        _ => $"Plans: {count} saved plans",
    };

    /// <summary>The list's title, with its count.</summary>
    public static string TitleOf(int count) => count > 0 ? $"Plans ({count})" : "Plans";

    /// <summary>What the list says with no plan saved: where to put one.</summary>
    public const string EmptyLine = @"No plans yet. Save a markdown file under docs\plans in the workspace or any repo.";

    /// <summary>The Roadmap item's text for a done share: its percent when known.</summary>
    public static string RoadmapLabelOf(double? fraction) => fraction is { } done ? $"Roadmap ({done * 100:0}%)" : "Roadmap";

    /// <summary>The Roadmap's repos as phases, in portfolio order: each repo's active milestone, its done share and its top-level
    /// tickets.</summary>
    public static PhasesSlice PhasesOf(RoadmapTree? tree) => tree is null ? PhasesSlice.Empty : new(
        [.. tree.Shown(null, RoadmapSort.Portfolio).Select(r => new PhaseRow(r.Repo, r.MilestoneId, r.Milestone, r.ChecksPassed, r.ChecksTotal,
            r.Fraction, r.OpenTasks, [.. r.Epics.Select(e => new PhaseEpic(e.Id, e.Name, e.Level, e.Status, e.Who, e.Fraction))]))],
        tree.Fraction);

    /// <summary>Hands <paramref name="path"/> to the shell with <paramref name="act"/> (open or reveal); one that can't be started
    /// is logged, never thrown at the click.</summary>
    public static void Shell(string path, Action<string> act)
    {
        try { act(path); }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            OrchestratorLog.For("Dashboard").Error(ex, "Opening or showing a plan's file failed");
        }
    }
}
