using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Scheduling;

/// <summary>
/// /allocate for chats (M.ORCH-T4685): a repo /allocate is on for has its queued tickets sent to its idle chats as well as handed to
/// its /allocate CLI. Run by UiHost, the process that holds the ChatHost link, after each pass of its login cards: each idle chat open
/// in a repo's checkout that isn't working a ticket already is sent that repo's next open, approved, unclaimed, unblocked ticket
/// (<see cref="ChatDispatch"/>), one per chat, a ticket assigned to a user only to a chat on their login and none to a login whose
/// pace is at its stop. Nothing is sent while allocation is paused, in quiet hours or while the plan is stopped. One tick at a time.
/// </summary>
public sealed class ChatAllocate(JsonStore store, ChatSessions chats, ChatDispatch dispatch)
{
    /// <summary>The live CLIs /allocate is on in and the repos each works ("*": all) (seam; <see cref="ContextCycler.AllocateClis"/>).</summary>
    internal Func<IReadOnlyDictionary<int, IReadOnlyList<string>>> Pilots { get; init; } = () => new ContextCycler().AllocateClis();

    /// <summary>Whether a ticket is still open right now (seam; <see cref="Allocate.StillOpen"/>).</summary>
    internal Func<string, string, bool> StillOpen { get; init; } = Allocate.StillOpen;

    private int ticking;
    private readonly Dictionary<string, string> said = new(StringComparer.OrdinalIgnoreCase);

    /// <returns>What's worth a line in the log: each ticket sent, and once each, why one wasn't. Empty while another tick runs.</returns>
    public async Task<IReadOnlyList<string>> TickAsync(SchedulePlan plan, Snapshot snapshot, OrchestratorSettings settings, DateTime nowUtc,
        CancellationToken cancel = default)
    {
        var lines = new List<string>();
        if (Interlocked.Exchange(ref ticking, 1) == 1) return lines;
        try
        {
            if (!settings.Allocate || plan.Stopped || QuietHours.Active(settings.QuietHours, nowUtc.ToLocalTime()) is not null) return lines;
            var idle = chats.All.Where(c => c.Idle).ToList();
            if (idle.Count == 0) return lines;
            var repos = Pilots().Values.SelectMany(r => r).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (repos.Count == 0) return lines;

            // A chat holding a claim on a ticket still in the queue is working it, idle between turns or not.
            var working = plan.Queue.Where(q => q.Assignment?.CliSession is not null).Select(q => q.Assignment!.CliSession!).ToHashSet(StringComparer.Ordinal);
            var worked = plan.Worked.Select(w => w.TicketId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var givenUp = OrphanWatch.Load(store).Where(r => r.Open).Select(r => r.TicketId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var free = idle.Where(c => !working.Contains(c.ChatId)).ToList();
            var candidates = plan.Queue.Where(q => !q.IsAssigned && q.MayWork && q.BlockedBy.Count == 0 && q.RepoPath.Length > 0 && q.Moving is null &&
                (repos.Contains("*") || repos.Contains(q.Repo)) && !worked.Contains(q.Id) && !givenUp.Contains(q.Id));

            foreach (var q in candidates)
            {
                if (free.Count == 0) break;
                var targets = chats.Targets(q.RepoPath).Where(t => free.Any(f => f.ChatId == t.ChatId) &&
                    (q.Assignee is not { } who || TicketPins.Same(t.Login, who)) && !Stopped(snapshot, t.Login)).ToList();
                if (targets.Count == 0 || !StillOpen(q.RepoPath, q.Id)) continue;
                var chat = targets[0];
                var result = await dispatch.DispatchAsync(q, chat, cancel: cancel);
                if (!result.Ok)
                {
                    Say(chat.ChatId, $"chat allocate: {q.Id} waits: {result.Message}");
                    continue;
                }
                free.RemoveAll(f => f.ChatId == chat.ChatId);
                said.Remove(chat.ChatId);
                lines.Add($"chat allocate: {result.Message}");
            }
            return lines;
        }
        finally
        {
            Interlocked.Exchange(ref ticking, 0);
        }

        void Say(string chatId, string line)
        {
            if (said.GetValueOrDefault(chatId) == line) return;
            said[chatId] = line;
            lines.Add(line);
        }
    }

    /// <summary>Whether <paramref name="login"/>'s pace is at its stop: the global login's from the snapshot, any other from its account.</summary>
    private static bool Stopped(Snapshot snapshot, string login) =>
        (TicketPins.Same(login, snapshot.GlobalEmail) ? snapshot.Pace : snapshot.Accounts.FirstOrDefault(a => TicketPins.Same(a.Email, login))?.Pace) is { Stop: true };
}
