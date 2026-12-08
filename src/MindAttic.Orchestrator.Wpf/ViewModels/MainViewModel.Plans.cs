using System.Collections.ObjectModel;
using System.Windows.Input;
using MindAttic.Components.Wpf.Mvvm;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Status;
using MindAttic.Orchestrator.Ui.Dashboard.Plans;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>One row of the Plans list (M.ORCH-T1826): a saved plan's title (a link that opens its file), the repo it was
/// saved in and when it was last written, its status when the file gives one, and its summary.</summary>
public sealed class PlanRowViewModel(PlanRow row)
{
    /// <summary>The row for <paramref name="plan"/>, its "2d ago" counted from <paramref name="nowUtc"/>.</summary>
    public PlanRowViewModel(PlanEntry plan, DateTime nowUtc) : this(PlanRow.From(plan, nowUtc)) { }

    /// <summary>What names it across refreshes: its path and when it was written.</summary>
    public string Key => row.Key;
    /// <summary>Its title: the file's first heading, else its file name.</summary>
    public string Title => row.Title;
    /// <summary>The repo it was saved in; the workspace's own name for one at the workspace root.</summary>
    public string Repo => row.Repo;
    /// <summary>What its <c>Status:</c> line says; empty when it has none.</summary>
    public string Status => row.Status;
    /// <summary>Whether the file gives a status.</summary>
    public bool HasStatus => Status.Length > 0;
    /// <summary>Its first paragraph, cut to the settings' length; empty when it has none.</summary>
    public string Summary => row.Summary;
    /// <summary>Whether it has a summary.</summary>
    public bool HasSummary => Summary.Length > 0;
    /// <summary>The file's full path: what the title opens and Show in folder reveals.</summary>
    public string Path => row.Path;
    /// <summary>Its repo and how long ago it was last written, "MindAttic.Orchestrator · 2d ago".</summary>
    public string Where => row.Where;
    /// <summary>What a screen reader says for the row.</summary>
    public string AccessibleName => row.AccessibleName;
}

/// <summary>
/// The saved plans in the dashboard (M.ORCH-T1826): the menu bar's Plans button and the list it opens. A plan is a markdown
/// file under <c>docs\plans</c> in the workspace or any repo: a half-formed idea, or a feature not ready for an implementation
/// ticket yet. Read with the rest of the refresh, off the UI thread (<see cref="PlanCatalog"/>), from the repos the snapshot
/// already lists. Kept on the global login's tab and shown from every tab, like the Inbox; the list and its state live in
/// Core's <see cref="Ui.Dashboard.Plans.PlansModel"/> (M.ORCH-T3686).
/// </summary>
public sealed partial class MainViewModel
{
    private volatile IReadOnlyList<PlanEntry>? plansRead;
    private PlansModel plansModel => dashboard.Plans;
    private readonly ObservableCollection<PlanRowViewModel> planRows = [];
    private ICommand? togglePlansCommand, closePlansCommand, openPlanCommand, revealPlanCommand;

    /// <summary>The saved plans and the Roadmap's done share, the whole dashboard's.</summary>
    internal PlansModel Plans => Root.plansModel;

    /// <summary>The plans saved in the workspace and in <paramref name="built"/>'s repos; null (the last list stays) when they
    /// couldn't be read. Never throws.</summary>
    internal IReadOnlyList<PlanEntry>? PlansNow(Snapshot built, OrchestratorSettings? settings) => PlansModel.Read(WorkspaceRoot, built, settings);

    /// <summary>Shows the plans the refresh read: rows kept newest first, the count and its texts said on every tab.</summary>
    private void ApplyPlans()
    {
        if (!IsGlobalTab) { Root.ApplyPlans(); return; }
        if (plansRead is not { } plans) return;
        var applied = plansModel.Apply(plans, DateTime.UtcNow);
        if (applied == PlansApplied.Kept) return;
        planRows.Clear();
        foreach (var row in plansModel.Rows) planRows.Add(new PlanRowViewModel(row));
        if (applied == PlansApplied.Refreshed) return;
        foreach (var name in new[] { nameof(PlansCount), nameof(HasPlans), nameof(PlansToolTip), nameof(PlansTitle) })
            RaiseOnEveryTab(name);
    }

    /// <summary>Every saved plan, newest first.</summary>
    public ObservableCollection<PlanRowViewModel> PlansItems => Root.planRows;

    /// <summary>How many plans are saved.</summary>
    public int PlansCount => Root.planRows.Count;

    /// <summary>Whether any plan is saved.</summary>
    public bool HasPlans => PlansCount > 0;

    /// <summary>The Plans button's tooltip and accessible name.</summary>
    public string PlansToolTip => PlansLine(PlansCount);

    internal static string PlansLine(int count) => PlansModel.PlansLine(count);

    /// <summary>The list's title, with its count.</summary>
    public string PlansTitle => PlansModel.TitleOf(PlansCount);

    /// <summary>What the list says with no plan saved: where to put one.</summary>
    public string PlansEmptyText => PlansEmptyLine;

    internal const string PlansEmptyLine = PlansModel.EmptyLine;

    /// <summary>Whether the Plans list is open; the same on every tab.</summary>
    public bool IsPlansOpen { get => Root.plansModel.IsOpen; set { Root.plansModel.IsOpen = value; RaiseOnEveryTab(nameof(IsPlansOpen)); } }

    /// <summary>The menu bar's Plans button: opens the list, or closes it.</summary>
    public ICommand TogglePlansCommand => Root.togglePlansCommand ??= new RelayCommand(() => Root.RunCommand(Ui.Dashboard.Plans.TogglePlansCommand.Name));

    /// <summary>Closes the list (its close button, Esc, the backdrop).</summary>
    public ICommand ClosePlansCommand => Root.closePlansCommand ??= new RelayCommand(() => Root.RunCommand(Ui.Dashboard.Plans.ClosePlansCommand.Name));

    /// <summary>Opens a row's file in whatever program opens markdown (its title).</summary>
    public ICommand OpenPlanCommand => Root.openPlanCommand ??= new RelayCommand(p => { if (p is PlanRowViewModel row) Root.RunCommand(Ui.Dashboard.Plans.OpenPlanCommand.Name, new Ui.Dashboard.Plans.OpenPlanCommand(row.Path)); });

    /// <summary>Shows a row's file selected in Explorer.</summary>
    public ICommand RevealPlanCommand => Root.revealPlanCommand ??= new RelayCommand(p => { if (p is PlanRowViewModel row) Root.RunCommand(Ui.Dashboard.Plans.RevealPlanCommand.Name, new Ui.Dashboard.Plans.RevealPlanCommand(row.Path)); });
}
