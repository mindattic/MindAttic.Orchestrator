using MindAttic.Orchestrator.Sessions;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>Session restore (M.ORCH-T862): the dashboard's terminal tabs as a <see cref="RestoreState"/>, and reopening one's.</summary>
public sealed partial class MainViewModel
{
    /// <summary>The tabs a restore reopened, each with whether it was its person's chosen one, and the one on screen.</summary>
    private List<(TerminalPaneViewModel Pane, bool Chosen)>? restored;
    private TerminalPaneViewModel? restoredShown;
    private string? restoredPerson;

    /// <summary>The /allocate and /crossrepo each tab had when Quick Save All wound its CLI down (M.ORCH-T2071).</summary>
    private readonly Dictionary<TerminalPaneViewModel, (IReadOnlyList<string>? Allocate, IReadOnlyList<string>? Crossrepo)> windMarks = [];

    /// <summary>Every terminal tab now, the session its CLI is in, who's shown and which tab (global login's tab; UI thread).</summary>
    internal RestoreState CaptureRestore(string reason, bool clean)
    {
        var all = Root.AllTerminals;
        // A parked tab (M.ORCH-T2073) is a conversation still to resume: kept, on its parked session, with no host to reattach.
        // Another mesh machine's CLI (M.ORCH-T2656) is that machine's to keep: a restore here would start a fresh local CLI instead.
        var panes = all.Panes.Where(p => (!p.Ended || p.Parked) && !p.IsRemote).ToList();
        // Each CLI's /allocate and /crossrepo, so the autosave carries them too (M.ORCH-T2071). A CLI Quick Save All wound down
        // keeps the marks it had then until /allocate is on again, so the newer autosave never loses what the save state had.
        var cycler = new ContextCycler();
        var allocating = Safe(() => cycler.AllocateClis(), new Dictionary<int, IReadOnlyList<string>>());
        var tabs = panes.Select(p =>
        {
            var pid = p.StatusRow?.CliPid;
            IReadOnlyList<string>? allocate = null, crossrepo = null;
            if (pid is { } id)
            {
                if (allocating.TryGetValue(id, out var repos)) { allocate = repos; windMarks.Remove(p); }
                else if (windMarks.TryGetValue(p, out var held)) allocate = held.Allocate;
                crossrepo = Safe(() => cycler.CrossRepoOf(id), null);
                if (crossrepo is null && windMarks.TryGetValue(p, out var h2)) crossrepo = h2.Crossrepo;
            }
            return (Pane: p, Allocate: allocate, Crossrepo: crossrepo);
        }).Select(x => new RestoreTab
        {
            Allocate = x.Allocate,
            Crossrepo = x.Crossrepo,
            Request = x.Pane.Request,
            SessionId = x.Pane.ParkedSession ?? x.Pane.SessionId,
            Login = x.Pane.Login,
            Chosen = Root.loginTabs.Any(t => ReferenceEquals(t.Terminals?.SelectedPane, x.Pane)),
            // Its TermHost session (M.ORCH-T926): while that host lives the next dashboard reattaches the tab, so a restore
            // never offers it (M.ORCH-T928). Null for an in-process tab.
            HostId = x.Pane.IsHosted && !x.Pane.Parked ? x.Pane.TermId : null,
            HandoffCode = x.Pane.HandoffCode,
            Subagents = x.Pane.StatusRow?.Subagents.Count ?? 0,
        }).ToList();
        var shown = all.SelectedPane is { } s ? panes.IndexOf(s) : -1;
        return new RestoreState
        {
            SavedUtc = DateTime.UtcNow,
            Clean = clean,
            Reason = reason,
            Pid = Environment.ProcessId,
            SelectedPerson = Root.SelectedTab.tab.Key,
            SelectedTab = shown >= 0 ? shown : null,
            Tabs = tabs,
        };
    }

    /// <summary>
    /// Reopens <paramref name="state"/>'s tabs (<see cref="SessionRestoreStore.ReopenRequest"/>): each Claude CLI on its login
    /// with <c>claude --resume</c>, or fresh in its folder when its session isn't known; a Launcher menu pane as one, unless that
    /// login's is already open. Each tab is contained on its own. Returns a line per tab of what was done, for the log.
    /// </summary>
    internal IReadOnlyList<string> RestoreTabs(RestoreState state)
    {
        if (!IsGlobalTab) return Root.RestoreTabs(state);
        var lines = new List<string>();
        restored = [];
        restoredShown = null;
        restoredPerson = state.SelectedPerson;
        for (var i = 0; i < state.Tabs.Count; i++)
        {
            var tab = state.Tabs[i];
            var (pane, line) = ReopenTab(tab);
            lines.Add(line);
            if (pane is null) continue;
            restored.Add((pane, tab.Chosen));
            if (state.SelectedTab == i) restoredShown = pane;
        }
        if (restored.Count > 0)
            StatusMessage = $"Restored {restored.Count} of {state.Tabs.Count} terminal tab(s) from the last session.";
        return lines;
    }

    /// <summary>Reopens one saved tab (<see cref="SessionRestoreStore.ReopenRequest"/>, global login's tab): its new pane (null
    /// when none was opened: a Launcher menu already open, or it failed) and a line for the log. Never throws.</summary>
    internal (TerminalPaneViewModel? Pane, string Line) ReopenTab(RestoreTab tab)
    {
        try
        {
            var dirs = new AccountDirs();
            string ConfigDirOf(string? login) => login is null ? Setup.AgentGate.ClaudeDir : dirs.For(login).Directory;
            var request = SessionRestoreStore.ReopenRequest(tab, ConfigDirOf, LoginLook.ForConfigDir);
            if (request.IsMenu && AllTerminals.Panes.Any(p => p.Request.IsMenu && !p.Ended &&
                    string.Equals(p.Login, request.Login, StringComparison.OrdinalIgnoreCase)))
                return (null, $"{request.Title}: its Launcher menu was already open");
            var before = AllTerminals.Panes.Count;
            if (AllTerminals.Open(request, showWindow: false) is { } error) return (null, $"{request.Title} in {request.Directory}: not reopened ({error})");
            if (AllTerminals.Panes.Count <= before) return (null, $"{request.Title}: not reopened (no tab came up)");
            var pane = AllTerminals.Panes[^1];
            if (!request.IsMenu && tab.SessionId is { Length: > 0 } session && string.Equals(request.Provider, "Claude", StringComparison.OrdinalIgnoreCase))
                pane.SessionId = session;
            pane.HandoffCode = tab.HandoffCode;
            return (pane, request.IsMenu ? $"{request.Title}: reopened the Launcher menu"
                : pane.SessionId is { } s ? $"{request.Title} in {request.Directory}: reopened, resuming session {s}"
                : $"{request.Title} in {request.Directory}: reopened fresh (no session known)");
        }
        catch (Exception ex)
        {
            OrchestratorLog.For("Restore").Error(ex, "Reopening {Title:l} failed; contained", tab.Request.Title);
            return (null, $"{tab.Request.Title}: not reopened ({ex.Message})");
        }
    }

    /// <summary>The TermHost sessions of the tabs each person last had chosen (M.ORCH-T1436), from the last run's restore file.</summary>
    internal static IReadOnlyList<string> RememberedTerms(RestoreState? previous) =>
        [.. previous?.Tabs.Where(t => t.Chosen && t.HostId is { Length: > 0 }).Select(t => t.HostId!) ?? []];

    /// <summary>The TermHost session of the CLI tab that was on screen when the last run's restore file was written
    /// (M.ORCH-T1510); null when none was, or it ran unhosted.</summary>
    internal static string? RememberedShown(RestoreState? previous) =>
        previous is { SelectedTab: { } i } && i >= 0 && i < previous.Tabs.Count && previous.Tabs[i].HostId is { Length: > 0 } id ? id : null;

    /// <summary>After the first refresh, on a start that reattached its hosted CLIs (M.ORCH-T1436): each person's last chosen
    /// tab, by its TermHost session, chosen again; one whose session is gone leaves that person's default. Never throws.</summary>
    internal void ReselectRemembered(RestoreState? previous)
    {
        if (!IsGlobalTab) { Root.ReselectRemembered(previous); return; }
        try
        {
            SyncTerminals();
            foreach (var id in RememberedTerms(previous))
                if (AllTerminals.Panes.FirstOrDefault(p => string.Equals(p.TermId, id, StringComparison.OrdinalIgnoreCase)) is { } pane)
                    OwnerOf(pane).Terminals.Choose(id);
            // And what was on screen (M.ORCH-T1510): the CLI tab shown, else the person shown, so a restart (clean or not) opens
            // where it was left, not on whichever reattached tab happened to come up last.
            if (RememberedShown(previous) is { } shownId
                && AllTerminals.Panes.FirstOrDefault(p => string.Equals(p.TermId, shownId, StringComparison.OrdinalIgnoreCase)) is { } shown)
                ShowPane(shown);
            else if (previous?.SelectedPerson is { } key
                     && loginTabs.FirstOrDefault(t => string.Equals(t.tab.Key, key, StringComparison.OrdinalIgnoreCase)) is { } person)
            {
                if (person.OrgId != selectedOrgId) SelectOrg(person.OrgId);
                Select(person);
            }
            ShowChosenPane();
        }
        catch (Exception ex) { OrchestratorLog.For("Restore").Error(ex, "Reselecting each person's remembered CLI tab failed; contained"); }
    }

    /// <summary>After the first refresh (every login's tab is up by then): each restored person's chosen tab chosen again, then
    /// the person and the tab that were on screen.</summary>
    internal void ReselectRestored()
    {
        if (!IsGlobalTab) { Root.ReselectRestored(); return; }
        if (restored is null) return;
        try
        {
            SyncTerminals();
            foreach (var (pane, chosen) in restored)
                if (chosen && AllTerminals.Panes.Contains(pane)) OwnerOf(pane).Terminals.SelectedPane = pane;
            if (restoredShown is { } shown && AllTerminals.Panes.Contains(shown)) ShowPane(shown);
            else if (restoredPerson is { } key && loginTabs.FirstOrDefault(t => string.Equals(t.tab.Key, key, StringComparison.OrdinalIgnoreCase)) is { } person)
            {
                if (person.OrgId != selectedOrgId) SelectOrg(person.OrgId);
                Select(person);
            }
        }
        catch (Exception ex) { OrchestratorLog.For("Restore").Error(ex, "Reselecting the restored tabs failed; contained"); }
        finally
        {
            restored = null;
            restoredShown = null;
            restoredPerson = null;
        }
    }
}
