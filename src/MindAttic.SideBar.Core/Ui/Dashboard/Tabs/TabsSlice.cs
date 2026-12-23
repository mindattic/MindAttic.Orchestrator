using MindAttic.SideBar.Sessions;

namespace MindAttic.SideBar.Ui.Dashboard.Tabs;

/// <summary>What a tab hosts: a terminal running a CLI, or a chat page.</summary>
public enum TabKind
{
    Terminal,
    Chat,
}

/// <summary>A tab's one published status (<see cref="TabStatusRules.StateOf"/>).</summary>
public enum TabState
{
    Idle,
    Busy,
    Asking,
    Goal,
    Locked,
    Disabled,
}

/// <summary>One tab in the tabs slice (M.ORCH-T3680): its id, what it hosts, its title, status, colour ("#RRGGBB", null for
/// its login's), its order key (<see cref="Mesh.FractionalIndex"/>), the node it runs on, its provider and its repo; and, for a
/// terminal CLI on this machine, whether its own window is shown and that window's process id when known (M.ORCH-T4983).</summary>
public sealed record TabEntry(
    string Id,
    TabKind Kind,
    string Title,
    TabState Status,
    string? Color,
    string Order,
    string? Node = null,
    string? Provider = null,
    string? Repo = null,
    bool WindowShown = false,
    int? WindowPid = null,
    string? AskingText = null,
    string? HeldText = null,
    string? Goal = null,
    string? AskingId = null);

/// <summary>One login's tabs, in order.</summary>
public sealed record LoginTabs(string Login, IReadOnlyList<TabEntry> Tabs);

/// <summary>A move sent but not landed yet, as the slice publishes it.</summary>
public sealed record PendingTabMove(string SessionId, string? FromLogin, string? ToLogin, string ToName, string Repo,
    DateTime StartedUtc, IReadOnlyList<string> Tickets)
{
    public static PendingTabMove Of(MoveLock move) =>
        new(move.SessionId, move.FromEmail, move.ToEmail, move.ToName, move.Repo, move.StartedUtc, [.. move.Tickets]);
}

/// <summary>The tabs slice (M.ORCH-T3680): every login's tabs and the moves in flight.</summary>
public sealed record TabsSlice(IReadOnlyList<LoginTabs> Logins, IReadOnlyList<PendingTabMove> PendingMoves);
