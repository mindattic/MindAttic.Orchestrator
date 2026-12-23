using MindAttic.SideBar.Settings;
using MindAttic.Tickets.Data;

namespace MindAttic.SideBar.Scheduling;

/// <summary>A ticket a CLI claimed and released itself (M.ORCH-T5582).</summary>
/// <param name="Cli">The CLI, by process id.</param>
/// <param name="Session">Its session at the release.</param>
/// <param name="Changes">How many changes the ticket's history held then (<see cref="ReleasedTickets.ChangesOf"/>); null when unread.</param>
public sealed record ReleasedTicket(string TicketId, int? Cli, string? Session, DateTime AtUtc, int? Changes);

/// <summary>
/// The tickets CLIs claimed and gave back with <c>orchestrator release</c> (M.ORCH-T5582): a CLI that released one isn't handed it
/// again by <see cref="Allocate.Next"/> until the ticket changes or <see cref="OrchestratorSettings.ReleasedHoldHours"/> pass. Any
/// other CLI still gets it, and <c>orchestrator claim</c> still takes it by name. Only a CLI's own release of its own claim is kept
/// here: one the engine makes (an aborted subagent's, a held node's, a closed CLI's) drops the assignment alone.
/// </summary>
public static class ReleasedTickets
{
    /// <summary>The store row holding the list of <see cref="ReleasedTicket"/>s.</summary>
    public const string StoreName = "released-tickets";

    /// <summary>Keeps that CLI <paramref name="cli"/> (<paramref name="session"/>) released <paramref name="claim"/>; nothing when the
    /// claim isn't its own.</summary>
    public static void Record(JsonStore store, OrchestratorSettings settings, Assignment claim, int? cli, string? session, int? changes, DateTime nowUtc)
    {
        if (!claim.IsClaim || !Same(claim.Cli, claim.CliSession, cli, session)) return;
        // Kept through the Foreman's longest back-off whatever the hold: it judges its prompts by them.
        var keep = new[] { TimeSpan.FromHours(settings.ReleasedHoldHours), OrchestratorSettings.SecondsSpan(settings.ForemanBackoffMaxSeconds) }.Max();
        store.Update<List<ReleasedTicket>>(StoreName, all =>
        {
            all.RemoveAll(r => nowUtc - r.AtUtc >= keep || (r.TicketId.Equals(claim.TicketId, StringComparison.OrdinalIgnoreCase) && Same(r.Cli, r.Session, cli, session)));
            all.Add(new(claim.TicketId, cli, session, nowUtc, changes));
        });
    }

    /// <summary>What CLI <paramref name="cli"/> (<paramref name="session"/>) released.</summary>
    public static IReadOnlyList<ReleasedTicket> By(JsonStore store, int? cli, string? session) =>
        [.. store.Load<List<ReleasedTicket>>(StoreName).Where(r => Same(r.Cli, r.Session, cli, session))];

    /// <summary>Those of <paramref name="items"/> held back from CLI <paramref name="cli"/>, each with when its hold ends.</summary>
    internal static IReadOnlyDictionary<string, DateTime> Held(JsonStore store, OrchestratorSettings settings, IReadOnlyList<QueueItem> items,
        int? cli, string? session, DateTime nowUtc, Func<string?, string, int?>? changesOf = null)
    {
        var held = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        if (settings.ReleasedHoldHours <= 0 || items.Count == 0) return held;
        foreach (var r in By(store, cli, session))
            if (r.AtUtc.AddHours(settings.ReleasedHoldHours) is var until && until > nowUtc
                && items.FirstOrDefault(q => q.Id.Equals(r.TicketId, StringComparison.OrdinalIgnoreCase)) is { } q
                // One whose history can't be read, then or now, is held for the time alone.
                && (r.Changes is not { } then || (changesOf ?? ChangesOf)(Path.GetDirectoryName(q.RepoPath), q.Id) is not { } now || now == then))
                held[q.Id] = until;
        return held;
    }

    /// <summary>How many changes ticket <paramref name="id"/>'s history holds (its approval, text, labels, links, priority...), not
    /// counting who works it, which every claim and release writes; null when it can't be read.</summary>
    public static int? ChangesOf(string? workspaceRoot, string id)
    {
        try
        {
            using var db = TicketsDb.OpenIfMigrated(workspaceRoot);
            return db?.History(id).Count(e => e.Field != "working");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Data.Common.DbException)
        {
            return null;
        }
    }

    // A /clear gives the same CLI a new session, a resume the same session a new process.
    private static bool Same(int? cli, string? session, int? otherCli, string? otherSession) =>
        (cli is not null && cli == otherCli) || (session is not null && session == otherSession);
}
