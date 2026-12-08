using System.Windows.Input;
using MindAttic.Components.Wpf.Mvvm;
using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Ui.Dashboard.Sessions;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>
/// The dashboard's Save button (M.ORCH-T1769) and its save states (M.ORCH-T1869), like an emulator's. Its left click is
/// Quick Save All (M.ORCH-T1803: the one Quicksave button that also pauses); its right-click menu force-quicksaves the shown
/// CLI alone (its handoff code kept on its tab, so the session-restore autosave carries it) or runs Quick Load All.
/// Quick Save All saves the whole dashboard as one package: it first stops new spending (/allocate off
/// in every CLI, each letting its running subagents land), force-quicksaves every open CLI, then writes every tab (login,
/// folder, Claude session, handoff code, /allocate and /crossrepo, subagents running) to a <see cref="SaveStateStore"/> slot.
/// Quick Load All restores the newer of that package and the session-restore autosave (so a crash or a Windows restart comes
/// back too): every tab not open is reopened with <c>claude --resume</c>, each CLI gets <c>/quickload</c> on its handoff (or a
/// "carry on"), then its /crossrepo and /allocate back, which picks its interrupted tickets up again; the tab that was on screen
/// is shown. One CLI failing never holds the rest up; each run reports what it did.
/// </summary>
public sealed partial class MainViewModel
{
    private void InitSave()
    {
        QuicksaveShownCommand = new RelayCommand(() => RunCommand(SessionsQuicksaveShownCommand.Name),
            () => AllTerminals.SelectedPane is { Ended: false, Request.IsMenu: false, Request.Unlisted: false });
        QuickSaveAllCommand = new RelayCommand(() => RunCommand(SessionsQuickSaveAllCommand.Name), () => !(IsGlobalTab && dashboard.Sessions.IsSaving));
        QuickLoadAllCommand = new RelayCommand(() => RunCommand(SessionsQuickLoadAllCommand.Name), () => !(IsGlobalTab && dashboard.Sessions.IsLoading));
    }

    /// <summary>Left-click: quicksaves the shown CLI alone.</summary>
    public ICommand QuicksaveShownCommand { get; private set; } = null!;

    /// <summary>Right-click menu, "Quick Save All" (<see cref="MainWindow"/> confirms first and reports what it did).</summary>
    public ICommand QuickSaveAllCommand { get; private set; } = null!;

    /// <summary>Right-click menu, "Quick Load All" (<see cref="MainWindow"/> confirms first and reports what it did).</summary>
    public ICommand QuickLoadAllCommand { get; private set; } = null!;

    /// <summary>Open, real CLI panes - the same set Save all &amp; close worked (M.ORCH-T1724): not the Launcher's own
    /// menu tab, not an ended one, not an unlisted one.</summary>
    private List<TerminalPaneViewModel> OpenPanes() => AllTerminals.Panes.Where(p => !p.Ended && !p.Request.IsMenu && !p.Request.Unlisted).ToList();

    /// <summary>This window's panes as Core's quick save and load see them (M.ORCH-T4110): the open real ones, the one on
    /// screen, and a toast on the shown tab for what a run did.</summary>
    private sealed class PaneClis(MainViewModel root) : IOpenClis
    {
        public IReadOnlyList<IOpenCli> Open => root.OpenPanes();

        public IOpenCli? Shown => root.AllTerminals.SelectedPane;

        public void Notify(string title, string text) =>
            WpfUiScheduler.Instance.Post(() => root.Shown.Toasts.Insert(0, new ToastViewModel(title, text, Palette.Working, null)));

        public RestoreState Capture(string reason, bool clean)
        {
            var state = root.CaptureRestore(reason, clean);
            SessionRestore.Changed();
            return state;
        }

        public RestoreState? Previous => SessionRestore.Previous;

        public IOpenCli? OpenOf(RestoreTab tab) => root.OpenPaneOf(tab);

        public IOpenCli? ResumeParked(RestoreTab tab) =>
            root.ParkedPaneOf(tab) is { } stub && root.AllTerminals.Resume(stub) is null ? stub : null;

        public (IOpenCli? Cli, string Line) Reopen(RestoreTab tab)
        {
            var (pane, line) = root.ReopenTab(tab);
            return (pane, line);
        }

        public void Show(IOpenCli cli)
        {
            if (cli is TerminalPaneViewModel pane) root.ShowPane(pane);
        }
    }

    /// <summary>"Quick Save All" (right-click menu, confirmed first by <see cref="MainWindow"/>): the whole dashboard saved as
    /// one package (M.ORCH-T1869). Every CLI's /allocate and /crossrepo is read, /allocate is turned off everywhere so no new
    /// work starts (running subagents finish and land), every open CLI is force-quicksaved (sequenced within a repo, whose
    /// handoff is one slot, parallel across repos), and every tab is written to a save-state slot. Closes nothing. Core runs it
    /// (<see cref="OpenCliSaveAll"/>, M.ORCH-T4111) over this window's panes.</summary>
    internal Task<QuickAllResult> QuickSaveAllAsync() =>
        IsGlobalTab ? OpenCliSaveAll.RunAsync(dashboard.Sessions, OpenClis.For(dashboard)) : Root.QuickSaveAllAsync();

    /// <summary>"Quick Load All" (right-click menu, confirmed first by <see cref="MainWindow"/>): the newer of the last save
    /// state and the session-restore autosave, restored (M.ORCH-T1869). Every saved tab not open now is reopened (its CLI with
    /// <c>claude --resume</c> on its login), then each CLI gets <c>/quickload</c> on its handoff (else a "carry on"), then its
    /// /crossrepo and /allocate as they were; the tab that was on screen is shown again. Core runs it
    /// (<see cref="OpenCliLoadAll"/>, M.ORCH-T4112) over this window's panes.
    /// <para>On start (M.ORCH-T2069) it runs on its own with <paramref name="alive"/>, the CLIs whose TermHost outlived the last
    /// run and were reattached: they never lost their place, so each gets only its /crossrepo and /allocate back (what Quick
    /// Save All turned off), never a /quickload over the work it's still doing; the tab on screen is left as reselected.</para></summary>
    internal async Task<QuickAllResult> QuickLoadAllAsync(IReadOnlySet<TerminalPaneViewModel>? alive = null)
    {
        if (!IsGlobalTab) return await Root.QuickLoadAllAsync(alive);
        return await OpenCliLoadAll.RunAsync(dashboard.Sessions, OpenClis.For(dashboard), alive is null ? null : new HashSet<IOpenCli>(alive));
    }
    /// <summary>On start (M.ORCH-T2069, M.ORCH-T1803 part 2): when the newer of the last save state and the last run's
    /// autosave was saved after the state last restored, Quick Load All runs on its own - no prompt, nothing closed: every CLI
    /// reopened gets <c>/quickload</c> on its handoff (else a "carry on"), and every one its /crossrepo and /allocate back.
    /// <paramref name="alive"/> is the CLIs reattached from a TermHost that outlived the last run (see
    /// <see cref="QuickLoadAllAsync"/>). Null when there was nothing newer to restore.</summary>
    internal async Task<QuickAllResult?> RestoreAllOnStartAsync(IReadOnlySet<TerminalPaneViewModel> alive)
    {
        var store = new SaveStateStore();
        var state = SaveStateStore.Pick(store.Latest(), SessionRestore.Previous);
        if (!SaveStateStore.IsNewer(state, store.LastLoadedUtc())) return null;
        var result = await QuickLoadAllAsync(alive);
        OrchestratorLog.For("SaveState").Information("Restore all on start: {Acted} of {Total} CLI(s) resumed in {Seconds:0.0}s. {Note:l}",
            result.Acted, result.Total, result.Elapsed.TotalSeconds, result.Note);
        return result;
    }

    /// <summary>The open pane that is <paramref name="tab"/>: the same TermHost session, else the same Claude session.</summary>
    private TerminalPaneViewModel? OpenPaneOf(RestoreTab tab) => AllTerminals.Panes.FirstOrDefault(p => !p.Ended &&
        (tab.HostId is { Length: > 0 } host && string.Equals(p.TermId, host, StringComparison.OrdinalIgnoreCase)
         || tab.SessionId is { Length: > 0 } session && string.Equals(p.SessionId, session, StringComparison.OrdinalIgnoreCase)));

    /// <summary>The parked tab (M.ORCH-T2073) that is <paramref name="tab"/>: parked on the same Claude session.</summary>
    private TerminalPaneViewModel? ParkedPaneOf(RestoreTab tab) => tab.SessionId is { Length: > 0 } session
        ? AllTerminals.Panes.FirstOrDefault(p => p.Parked && string.Equals(p.ParkedSession, session, StringComparison.OrdinalIgnoreCase))
        : null;

    private static T Safe<T>(Func<T> read, T fallback)
    {
        try { return read(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return fallback; }
    }
}
