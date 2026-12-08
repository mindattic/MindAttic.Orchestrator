using System.Diagnostics;
using MindAttic.Orchestrator.Sessions;

namespace MindAttic.Orchestrator.Ui.Dashboard.Sessions;

/// <summary>
/// Quick Save All (M.ORCH-T1869) over <see cref="IOpenClis"/> (M.ORCH-T4111), so WPF and UiHost run the same code,
/// <c>cmd.sessions.quickSaveAll</c>: the whole dashboard saved as one package. Every CLI's /allocate and /crossrepo is read,
/// /allocate is turned off everywhere so no new work starts (running subagents finish and land), every open CLI is
/// force-quicksaved (sequenced within a repo, whose handoff is one slot, parallel across repos), and every tab is written to a
/// <see cref="SaveStateStore"/> slot. Closes nothing.
/// </summary>
public static class OpenCliSaveAll
{
    /// <summary>Handles <see cref="SessionsQuickSaveAllCommand"/> on <paramref name="commands"/> over <paramref name="model"/>'s
    /// open CLIs, read at each run, and tells the person what the run did; false when one is already running.</summary>
    internal static void Add(DashboardCommands commands, DashboardModel model) =>
        commands.Handle<SessionsQuickSaveAllCommand, bool>(SessionsQuickSaveAllCommand.Name, async (_, _) =>
        {
            var clis = OpenClis.For(model);
            var result = await RunAsync(model.Sessions, clis);
            if (result.Note == SessionsModel.SaveRunning) return false;
            clis.Notify("Quick Save All", result.Total == 0 ? "No CLI is open."
                : $"{result.Acted} of {result.Total} CLI(s) quicksaved. {result.Note}");
            return true;
        });

    /// <summary>Runs Quick Save All on <paramref name="clis"/>; one CLI failing never holds the rest up. <paramref name="cycler"/>
    /// reads and winds down the CLIs' marks and <paramref name="store"/> takes the save state (each the machine's own by default).</summary>
    public static async Task<QuickAllResult> RunAsync(SessionsModel sessions, IOpenClis clis, ContextCycler? cycler = null,
        SaveStateStore? store = null, TimeSpan? timeout = null, TimeSpan? poll = null)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(clis);
        if (!sessions.TryBeginSave()) return new(TimeSpan.Zero, 0, 0, SessionsModel.SaveRunning);
        var clock = Stopwatch.StartNew();
        try
        {
            var open = clis.Open;
            if (open.Count == 0) return new(clock.Elapsed, 0, 0, "");

            // What each CLI was doing, read before /allocate goes off, so a load puts it back.
            cycler ??= new ContextCycler();
            var allocating = Safe(() => cycler.AllocateClis(), new Dictionary<int, IReadOnlyList<string>>());
            var marks = new Dictionary<IOpenCli, (IReadOnlyList<string>? Allocate, IReadOnlyList<string>? Crossrepo)>();
            foreach (var cli in open)
                marks[cli] = cli.CliPid is { } pid
                    ? (allocating.TryGetValue(pid, out var repos) ? repos : null, Safe(() => cycler.CrossRepoOf(pid), null))
                    : (null, null);

            foreach (var (cli, m) in marks) sessions.Wind(cli, m.Allocate, m.Crossrepo);

            // Stop spending: nothing new is claimed or started; subagents already working finish and land.
            var wound = Safe(() => CliMarks.WindDownEverywhere(cycler.Directory), 0);

            // Awaited on the caller's context: a host's Capture reads its tabs on the thread the run began on.
            var codes = await QuickAll.PerRepoAsync(open, c => c.Directory, c => OpenCliQuicksave.QuicksaveOneAsync(c, timeout, poll));

            // The package: every tab as the host keeps it, plus what was read above.
            var state = clis.Capture(SaveStateStore.SaveAllReason, clean: false);
            var tabs = state.Tabs.Select(tab => open.FirstOrDefault(c => Is(tab, c)) is { } cli && marks[cli] is var m
                ? tab with { Allocate = m.Allocate ?? tab.Allocate, Crossrepo = m.Crossrepo ?? tab.Crossrepo } : tab).ToList();
            var path = (store ?? new SaveStateStore()).Save(state with { Tabs = tabs });

            var saved = codes.Count(c => c is { Length: > 0 });
            var note = QuickAll.SaveNote(path is not null, tabs.Count, wound);
            OrchestratorLog.For("SaveState").Information("Quick Save All: {Saved} of {Total} quicksaved, {Wound} wound down, {Tabs} tab(s) saved to {Path:l}",
                saved, open.Count, wound, tabs.Count, path ?? "(not written)");
            return new(clock.Elapsed, saved, open.Count, note);
        }
        finally { sessions.EndSave(); }
    }

    /// <summary><paramref name="clis"/>' open CLIs as a save state, from what the seam says of each: what reopens it, its
    /// sessions, its login and its handoff code, and which one is on screen.</summary>
    public static RestoreState Capture(IOpenClis clis, string reason, bool clean)
    {
        ArgumentNullException.ThrowIfNull(clis);
        var open = clis.Open;
        var shown = clis.Shown is { } s ? open.ToList().IndexOf(s) : -1;
        return new RestoreState
        {
            SavedUtc = DateTime.UtcNow,
            Clean = clean,
            Reason = reason,
            Pid = Environment.ProcessId,
            SelectedTab = shown >= 0 ? shown : null,
            Tabs = [.. open.Select(c => new RestoreTab
            {
                Request = c.Request,
                SessionId = c.SessionId,
                Login = c.Login,
                HostId = c.Parked ? null : c.TermId,
                HandoffCode = c.HandoffCode,
            })],
        };
    }

    /// <summary>Whether <paramref name="tab"/> is <paramref name="cli"/>'s: the same TermHost session, else the same Claude session.</summary>
    internal static bool Is(RestoreTab tab, IOpenCli cli) =>
        tab.HostId is { Length: > 0 } host && string.Equals(cli.TermId, host, StringComparison.OrdinalIgnoreCase)
        || tab.SessionId is { Length: > 0 } session && string.Equals(cli.SessionId, session, StringComparison.OrdinalIgnoreCase);

    private static T Safe<T>(Func<T> read, T fallback)
    {
        try { return read(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return fallback; }
    }
}
