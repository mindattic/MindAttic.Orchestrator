using MindAttic.Tickets;
using MindAttic.Tickets.Data;
using MindAttic.Tickets.Log;

namespace MindAttic.Orchestrator.Tickets;

/// <summary>
/// A ticket's approval and priority, kept in one place: the ticket database's queue (<c>ticket_queue</c>), written and read
/// through the MindAttic.Tickets engine (<see cref="TicketsDb"/>, which keeps them on SQL Server when this machine has it
/// configured, <c>data/Tickets.db</c> its copy), exactly where <c>tickets ticket approve</c>, <c>tickets ticket priority</c> and the
/// Tickets Desktop write them (M.ORCH-T761). A ticket the database doesn't hold can't be approved or prioritized until its repo is
/// brought into it (<c>tickets db migrate</c>). The Orchestrator writes none of it itself (M.ORCH-T762): approving, prioritizing,
/// assigning, reserving and blocking are MindAttic.Tickets' (its CLI and Tickets Desktop), and the scheduler reads it there.
/// </summary>
public static class TicketQueue
{
    /// <summary>A ticket found by id: in the database, or in the story file of a repo the database doesn't hold.</summary>
    public sealed record Found(string Repo, Ticket Ticket, bool InDatabase);

    /// <summary><paramref name="id"/>'s ticket: the database's when it holds it, else from the <c>docs/USER_STORIES.md</c> of a
    /// workspace repo the database doesn't hold (every repo when there's no database); null when neither has it.</summary>
    public static Found? Find(TicketsDb? db, string? workspaceRoot, string id)
    {
        if (db?.Ticket(id) is { } held) return new(held.Repo, held.Ticket, true);
        if (string.IsNullOrEmpty(workspaceRoot)) return null;
        var inDb = db?.Repos().Select(r => r.Name).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        foreach (var repo in new Workspace(workspaceRoot).Repos())
        {
            if (inDb.Contains(repo.Name) || !File.Exists(repo.StoriesPath)) continue;
            try
            {
                if (StoryFile.Load(repo.StoriesPath).Tickets.FirstOrDefault(t => t.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) is { } t)
                    return new(repo.Name, t, false);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
        }
        return null;
    }
}
