using MindAttic.Orchestrator.Sessions;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>
/// Moves sent but not landed yet (M.ORCH-T638, M.ORCH-T637), shared by every person's tab: the dashboard's one
/// <see cref="PendingMoveSet"/> (M.ORCH-T3680), which keeps the rules.
/// </summary>
public static class PendingMoves
{
    /// <summary>The moves every tab shares.</summary>
    public static PendingMoveSet Set { get; } = new();

    /// <summary>How long a move begun here stays locked without the database showing it (a refresh away, normally).</summary>
    public static TimeSpan LocalGrace => PendingMoveSet.LocalGrace;

    /// <summary>Raised on the thread that began, ended or synced a move (the dashboard's).</summary>
    public static event Action? Changed
    {
        add => Set.Changed += value;
        remove => Set.Changed -= value;
    }

    /// <summary>The move of the CLI running <paramref name="sessionId"/>, if any.</summary>
    public static MoveLock? For(string? sessionId) => Set.For(sessionId);

    /// <summary>The move holding ticket <paramref name="ticketId"/>, if any.</summary>
    public static MoveLock? ForTicket(string? ticketId) => Set.ForTicket(ticketId);

    /// <summary>The move of the CLI in the Launcher tab <paramref name="hostPid"/>, if any.</summary>
    public static MoveLock? ForHost(int? hostPid) => Set.ForHost(hostPid);

    /// <summary>Locks a move this dashboard is sending, at once.</summary>
    public static void Begin(MoveLock move) => Set.Begin(move);

    /// <summary>Unlocks a move this dashboard began that was refused.</summary>
    public static void End(string sessionId) => Set.End(sessionId);

    /// <summary>Takes the moves in flight as the database has them; returns the ones that ended since the last sync.</summary>
    public static IReadOnlyList<MoveLock> Sync(IReadOnlyList<MoveLock> moves, DateTime nowUtc) => Set.Sync(moves, nowUtc);

    internal static void Clear() => Set.Clear();
}
