using System.Text.Json;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using Serilog.Events;

namespace MindAttic.SideBar;

/// <summary>The delivery of the agent mailbox (M.ORCH-T1745, on <see cref="Mailbox"/>): each live agent's unread mail handed to its
/// CLI as a <c>nudge-&lt;pid&gt;-mail.txt</c> file, which the UserPromptSubmit hook adds to its next turn; an idle agent with mail
/// also gets a wake queued (<see cref="Wakeups"/>, M.ORCH-T2067), said to you once per idle stretch.</summary>
public sealed partial class Daemon
{
    /// <summary>The nudge kind mail goes under.</summary>
    internal const string MailKind = "mail";

    /// <summary>How old a nudge file the hook drops unread (its <c>take_nudges</c>: 20 minutes); one taken younger was read.</summary>
    internal static TimeSpan MailStale => Settings.ActivityTunables.MailStale;

    /// <summary>How often the tick looks for mail.</summary>
    internal static TimeSpan MailEvery => Settings.ActivityTunables.MailEvery;

    private Mailbox? mailbox;
    private DateTime mailLookedUtc;

    /// <summary>Each CLI's mail file as last written, by pid: the agent, the messages in it and when it was written. Kept in
    /// <see cref="MailLeftFile"/> too, so a file the hook takes while the daemon restarts is still marked read, not left again.</summary>
    private Dictionary<int, MailLeft>? mailLeft;

    internal sealed record MailLeft(string Agent, HashSet<string> Ids, DateTime WrittenUtc);

    /// <summary>
    /// Hands every live agent its unread mail: an agent's CLI is the newest session whose <c>session_states</c> names it
    /// (<see cref="SessionContext.Agent"/>) and whose CLI process, of any product, still runs. A file written earlier that is gone
    /// now was taken by the hook, and its messages are marked read when it was taken younger than <see cref="MailStale"/> (an older
    /// one the hook dropped unread, so they're left again); a file still there is rewritten when the unread set changed or it went
    /// stale. Returns the messages marked read.
    /// </summary>
    internal int DeliverMail(ContextCycler cycler, OrchestratorSettings settings, DateTime nowUtc, Func<SessionContext, bool>? isAlive = null)
    {
        if (nowUtc - mailLookedUtc < MailEvery) return 0;
        mailLookedUtc = nowUtc;
        TellHungAgents(cycler, settings, nowUtc);
        isAlive ??= MailTargets.IsRunning;
        mailbox ??= new Mailbox(store.Db);
        mailLeft ??= LoadMailLeft(cycler);
        var before = MailLeftText(mailLeft);

        // What the hook has taken since the last look.
        var read = 0;
        foreach (var (pid, left) in mailLeft.ToList())
        {
            if (File.Exists(MailPath(cycler, pid))) continue;
            // Forgotten only once marked: a mark that throws (a busy database) is tried again next tick, not lost to a second delivery.
            var marked = nowUtc - left.WrittenUtc >= MailStale ? 0 : mailbox.MarkRead(left.Ids, nowUtc);
            mailLeft.Remove(pid);
            read += marked;
            if (marked > 0) Say(LogEventLevel.Information, $"mail: {left.Agent} (pid {pid}) took {marked} message(s)");
        }

        var unread = mailbox.UnreadByAgent();
        var live = cycler.Load()
            .Where(c => c.Pid is not null && c.Agent is not null)
            .GroupBy(c => c.Pid!.Value)
            .Select(g => g.MaxBy(cycler.Newest)!)
            .Where(isAlive)
            .GroupBy(c => c.Agent!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.MaxBy(c => c.TurnUtc)!, StringComparer.OrdinalIgnoreCase);

        var keep = new List<int>();
        var idle = new List<int>();
        foreach (var (agent, session) in live)
        {
            var pid = session.Pid!.Value;
            if (!unread.TryGetValue(agent, out var messages) || messages.Count == 0) continue;
            keep.Add(pid);
            // Idle (settled, not waiting on a window nor running a /goal): it only takes its mail at its next prompt, so a wake
            // is queued for it (M.ORCH-T2067), said to you once per idle stretch.
            if (session is { Idle: true, LimitStop: null, Goal: null } && nowUtc - session.TurnUtc >= AllocateWaker.Settle(settings))
            {
                idle.Add(pid);
                WakeQueue.Enqueue(pid, session.TurnUtc, MailKind, MailWakeLine(agent, LimitWaker.Where(session.Cwd), messages.Count), nowUtc);
            }
            var ids = messages.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
            if (mailLeft.TryGetValue(pid, out var left) && left.Agent.Equals(agent, StringComparison.OrdinalIgnoreCase)
                && left.Ids.SetEquals(ids) && nowUtc - left.WrittenUtc < MailStale && File.Exists(MailPath(cycler, pid))) continue;
            if (!CliNudges.Leave(cycler.Directory, pid, MailKind, Mailbox.Nudge(messages))) continue;
            mailLeft[pid] = new MailLeft(agent, ids, nowUtc);
            Say(LogEventLevel.Information, $"mail: left {messages.Count} message(s) for {agent} (pid {pid})");
        }
        // A CLI that ended, or whose agent has nothing unread now, keeps no mail file.
        foreach (var pid in mailLeft.Keys.Where(p => !keep.Contains(p)).ToList()) mailLeft.Remove(pid);
        if (MailLeftText(mailLeft) != before) SaveMailLeft(cycler, mailLeft);
        CliNudges.Retain(cycler.Directory, MailKind, keep);
        // A CLI that took its mail, went busy or ended has no mail wake standing.
        WakeQueue.Retain(MailKind, idle);
        return read;
    }

    private Scheduling.HungAgentWatch? hungAgents;

    /// <summary>Looks for subagents hung mid-turn (<see cref="Scheduling.HungAgentWatch"/>, M.ORCH-T5709) at the mail's own pace,
    /// and says each new hang once: in the log and the Needs-you alert, beside the nudge left for its CLI, since a CLI blocked
    /// waiting on that very agent takes no nudge until it's interrupted.</summary>
    private void TellHungAgents(ContextCycler cycler, OrchestratorSettings settings, DateTime nowUtc)
    {
        try
        {
            foreach (var hung in (hungAgents ??= new Scheduling.HungAgentWatch(cycler)).Tick(settings, nowUtc))
            {
                var line = $"hung subagent {hung.AgentId}{(hung.TicketId is null ? "" : $" on {hung.TicketId}")} in CLI {hung.Cli}: " +
                    $"nothing written for {(int)hung.Silent.TotalMinutes} min and no tool running. Its CLI is told; nothing was stopped.";
                Say(LogEventLevel.Warning, line);
                Alert("Needs you", line);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            Say(LogEventLevel.Warning, $"hung subagents: couldn't look (retrying next tick): {ex.Message}");
        }
    }

    private Wakeups? wakeQueue;

    /// <summary>The wakeup queue (<see cref="Wakeups"/>) in the orchestrator's store.</summary>
    internal Wakeups WakeQueue => wakeQueue ??= new Wakeups(store);

    /// <summary>What's said when an idle agent has mail waiting (M.ORCH-T2067).</summary>
    internal static string MailWakeLine(string agent, string where, int count) =>
        $"Agent {agent} in {where} is idle with {count} unread message{(count == 1 ? "" : "s")} waiting. It takes {(count == 1 ? "it" : "them")} at its next prompt; " +
        "nothing is typed into its box, so it carries on when you next talk to it.";

    /// <summary>Says each wake the queue has not said yet (log and the Needs-you alert): an idle CLI only takes what was left for
    /// its hook at its next prompt (M.ORCH-T864).</summary>
    internal void ReportQueuedWakes()
    {
        foreach (var w in WakeQueue.Take())
        {
            Say(LogEventLevel.Warning, w.Line);
            Alert("Needs you", w.Line);
        }
    }

    private static string MailPath(ContextCycler cycler, int pid) => Path.Combine(cycler.Directory, $"{CliNudges.Prefix}{pid}-{MailKind}.txt");

    /// <summary>Where <see cref="mailLeft"/> is kept between daemon runs (not <c>nudge-</c>, so no hook takes it).</summary>
    internal const string MailLeftFile = "mail-left.json";

    internal static string MailLeftText(Dictionary<int, MailLeft> left) =>
        JsonSerializer.Serialize(left.OrderBy(e => e.Key).Select(e => new { Pid = e.Key, e.Value.Agent, Ids = e.Value.Ids.Order(StringComparer.Ordinal), e.Value.WrittenUtc }));

    /// <summary>What an earlier run left, so mail its CLI took while the daemon was down is marked read; none when unreadable.</summary>
    internal static Dictionary<int, MailLeft> LoadMailLeft(ContextCycler cycler)
    {
        try
        {
            var path = Path.Combine(cycler.Directory, MailLeftFile);
            if (!File.Exists(path)) return [];
            var rows = JsonSerializer.Deserialize<List<MailLeftRow>>(File.ReadAllText(path)) ?? [];
            var left = new Dictionary<int, MailLeft>();
            foreach (var r in rows.Where(r => r.Agent is { Length: > 0 } && r.Ids is not null))
                left[r.Pid] = new MailLeft(r.Agent!, r.Ids!.ToHashSet(StringComparer.Ordinal), DateTime.SpecifyKind(r.WrittenUtc, DateTimeKind.Utc));
            return left;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    private void SaveMailLeft(ContextCycler cycler, Dictionary<int, MailLeft> left)
    {
        try
        {
            Directory.CreateDirectory(cycler.Directory);
            var path = Path.Combine(cycler.Directory, MailLeftFile);
            File.WriteAllText(path + ".tmp", MailLeftText(left));
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Say(LogEventLevel.Warning, $"mail: couldn't keep what was left for a restart: {ex.Message}");
        }
    }

    private sealed record MailLeftRow(int Pid, string? Agent, List<string>? Ids, DateTime WrittenUtc);
}
