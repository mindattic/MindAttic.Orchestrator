using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Sessions;

namespace MindAttic.Orchestrator.Ui.Dashboard.Sessions;

/// <summary>One open CLI as quick save and load see it (M.ORCH-T4110), whoever hosts it: a WPF pane, or a TermHost session
/// behind a tab of the tabs slice.</summary>
public interface IOpenCli
{
    /// <summary>The name its tab shows.</summary>
    string Name { get; }

    /// <summary>The folder it runs in, whose handoff file a quicksave writes.</summary>
    string Directory { get; }

    /// <summary>Its Claude session id, when known.</summary>
    string? SessionId { get; }

    /// <summary>Its TermHost session id; null when it runs unhosted.</summary>
    string? TermId { get; }

    /// <summary>The pid of its CLI process, once the status read has seen it.</summary>
    int? CliPid { get; }

    /// <summary>Whether its CLI has exited.</summary>
    bool Ended { get; }

    /// <summary>Whether it is parked: its tab kept, its CLI resumed when shown.</summary>
    bool Parked { get; }

    /// <summary>The code of its last quicksave handoff, carried by the autosave and the next save state; a host that autosaves
    /// its tabs does so when this is set.</summary>
    string? HandoffCode { get; set; }

    /// <summary>What reopens it (M.ORCH-T4111), kept in a save state: its name and folder when the host knows no more.</summary>
    PaneRequest Request => new(Name, Directory);

    /// <summary>The login its CLI is on (its email); null for the global login, or when the host doesn't know.</summary>
    string? Login => null;

    /// <summary>Whether a CLI just reopened is up and can be typed into (M.ORCH-T4112): the status read has seen it.</summary>
    bool Ready => CliPid is not null;

    /// <summary>Types <paramref name="text"/> as one paste and presses Enter; false when it couldn't be typed.</summary>
    Task<bool> TypeAsync(string text);
}

/// <summary>The open CLIs of the host a <see cref="DashboardModel"/> runs in (M.ORCH-T4110): what quick save and load work on
/// in place of WPF's panes. <see cref="OpenClis.For"/> gives a model's.</summary>
public interface IOpenClis
{
    /// <summary>The open, real CLIs: not ended, not a Launcher menu tab, not an unlisted one.</summary>
    IReadOnlyList<IOpenCli> Open { get; }

    /// <summary>The CLI on screen in this host; null when none is, or the host has no screen (a page names its own).</summary>
    IOpenCli? Shown { get; }

    /// <summary>Tells the person what a run did.</summary>
    void Notify(string title, string text);

    /// <summary>Every tab now as a save state keeps it (M.ORCH-T4111): the open CLIs as the seam has them, unless the host keeps
    /// more of its tabs (parked ones, each person's chosen one, who is on screen) and gives its own.</summary>
    RestoreState Capture(string reason, bool clean) => OpenCliSaveAll.Capture(this, reason, clean);

    /// <summary>Reopens one saved tab (M.ORCH-T4085, <see cref="SessionRestoreStore.ReopenRequest"/>): its CLI, or null when
    /// none was opened, and a line for the log. Never throws. A host that reopens no tabs through the seam opens none.</summary>
    (IOpenCli? Cli, string Line) Reopen(RestoreTab tab) => (null, $"{tab.Request.Title}: not reopened (this host reopens no tabs here)");

    /// <summary>The last run's autosave as the host read it at start (M.ORCH-T4112), which Quick Load All restores when it is
    /// newer than the last save state; null when the host read none.</summary>
    RestoreState? Previous => null;

    /// <summary>The CLI that is <paramref name="tab"/>, still running: the same TermHost session, else the same Claude session.
    /// A host looks among every tab it has, not only <see cref="Open"/>.</summary>
    IOpenCli? OpenOf(RestoreTab tab) => Open.FirstOrDefault(c => OpenCliSaveAll.Is(tab, c));

    /// <summary>Resumes <paramref name="tab"/>'s parked tab in place (M.ORCH-T2073) and gives it; null when the host has none
    /// parked on it, or it didn't resume.</summary>
    IOpenCli? ResumeParked(RestoreTab tab) => null;

    /// <summary>Puts <paramref name="cli"/> on screen; nothing in a host with no screen.</summary>
    void Show(IOpenCli cli) { }
}

/// <summary>Whose open CLIs a <see cref="DashboardModel"/>'s quick save and load work on (M.ORCH-T4110): the TermHost sessions
/// behind its tabs (<see cref="TermHostOpenClis"/>) unless its host gave its own, as WPF does with its panes.</summary>
public static class OpenClis
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DashboardModel, IOpenClis> Owned = [];

    /// <summary><paramref name="model"/>'s open CLIs.</summary>
    public static IOpenClis For(DashboardModel model) => Owned.GetValue(model, m => new TermHostOpenClis(m));

    /// <summary>Makes <paramref name="clis"/> the open CLIs of <paramref name="model"/>, in place of any it had.</summary>
    public static void Use(DashboardModel model, IOpenClis clis)
    {
        ArgumentNullException.ThrowIfNull(clis);
        Owned.AddOrUpdate(model, clis);
    }
}

/// <summary>
/// A forced quicksave of one open CLI (M.ORCH-T4110), over <see cref="IOpenClis"/> so WPF and UiHost run the same code:
/// <c>cmd.sessions.quicksaveShown</c>, and the per-CLI step of Quick Save All.
/// </summary>
public static class OpenCliQuicksave
{
    /// <summary>How long one CLI's forced <c>/quicksave</c> is given to land in its repo's handoff file before it's given up on
    /// (not an error, just reported; one stuck CLI never holds a Quick Save All up).</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);

    /// <summary>How often the handoff file is read while waiting.</summary>
    public static readonly TimeSpan Poll = TimeSpan.FromSeconds(2);

    /// <summary>Handles <see cref="SessionsQuicksaveShownCommand"/> on <paramref name="commands"/> over <paramref name="model"/>'s
    /// open CLIs, read at each run so a host can set its own after the commands are made.</summary>
    internal static void Add(DashboardCommands commands, DashboardModel model) =>
        commands.Handle<SessionsQuicksaveShownCommand, bool>(SessionsQuicksaveShownCommand.Name, (p, _) => QuicksaveShownAsync(OpenClis.For(model), p.SessionId));

    /// <summary>Quicksaves the open CLI <paramref name="sessionId"/> names (its Claude session or its TermHost session), or the
    /// shown one when null, and tells the person how it went; false when there's no such open CLI.</summary>
    public static async Task<bool> QuicksaveShownAsync(IOpenClis clis, string? sessionId, TimeSpan? timeout = null, TimeSpan? poll = null)
    {
        ArgumentNullException.ThrowIfNull(clis);
        var shown = sessionId is null ? clis.Shown : clis.Open.FirstOrDefault(c => Is(c.SessionId, sessionId) || Is(c.TermId, sessionId));
        if (shown is not { Ended: false } cli) return false;
        var code = await QuicksaveOneAsync(cli, timeout, poll).ConfigureAwait(false);
        clis.Notify("Quicksave", code is { Length: > 0 }
            ? $"{cli.Name} saved ({code})."
            : $"{cli.Name} didn't quicksave in time (busy, hung, or not a quicksave-capable provider).");
        return true;
    }

    /// <summary>Types <c>/quicksave</c> into <paramref name="cli"/> and waits for its repo's handoff file to show a save written
    /// after this moment, up to <paramref name="timeout"/> (<see cref="Timeout"/>); null (not an error, just reported) when it
    /// never typed, or the CLI never took the turn in time (busy, hung, or not a quicksave-capable provider). The code is kept
    /// on the CLI (M.ORCH-T1869), so the autosave and the next save state carry it.</summary>
    public static async Task<string?> QuicksaveOneAsync(IOpenCli cli, TimeSpan? timeout = null, TimeSpan? poll = null)
    {
        ArgumentNullException.ThrowIfNull(cli);
        var baselineUtc = DateTime.UtcNow;
        if (!await cli.TypeAsync("/quicksave").ConfigureAwait(false)) return null;
        var path = QuicksaveCapture.SessionPath(cli.Directory);
        var deadlineUtc = baselineUtc + (timeout ?? Timeout);
        while (DateTime.UtcNow < deadlineUtc)
        {
            await Task.Delay(poll ?? Poll).ConfigureAwait(false);
            if (QuicksaveCapture.TryReadCode(path, baselineUtc) is { Length: > 0 } code)
            {
                cli.HandoffCode = code;
                return code;
            }
        }
        return null;
    }

    private static bool Is(string? id, string wanted) => id is { Length: > 0 } && string.Equals(id, wanted, StringComparison.OrdinalIgnoreCase);
}
