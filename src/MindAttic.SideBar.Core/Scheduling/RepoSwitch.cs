using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Scheduling;

/// <summary>
/// Which other repo a CLI with /allocate on works while its own has nothing it can take (M.ORCH-T5656), instead of going idle. Its
/// own repo is asked first every time; the other repo is kept until it is dry too, and a new one is picked only once the CLI holds
/// no claim. The CLI's folder never moves: its <see cref="CliMarks.Switch"/> mark widens what it may work to that one repo.
/// </summary>
public static class RepoSwitch
{
    /// <summary>How many repos one ask tries before the CLI is left idle: each is a whole look at that repo's queue.</summary>
    internal const int MaxTargets = 5;

    /// <summary>
    /// A CLI that may switch, as <see cref="Allocate.NextOrSwitch"/> needs it: the repo it is switched to now, how that is
    /// recorded (null: back to its own alone; false when it couldn't be), how many other CLIs each repo has, and the repos its
    /// /crossrepo keeps it to (null: any).
    /// </summary>
    public sealed record Cli(int Pid, string? Current, Func<string?, bool> Set, IReadOnlyDictionary<string, int> Others, IReadOnlyList<string>? Within)
    {
        /// <summary>The CLI's session, which its claims may name when its process id has changed; null when it isn't known.</summary>
        public string? Session { get; init; }
    }

    /// <summary>Whether <paramref name="hold"/> means the repo has nothing for this CLI, which another repo might have. A hold on
    /// the CLI, its login or the machine (pace, RAM, disk, quiet hours, a pause) would hold it in any repo.</summary>
    public static bool IsDry(NextHold? hold) => hold is NextHold.NoApprovedWork or NextHold.Blocked or NextHold.BeingWorked
        or NextHold.Elsewhere or NextHold.Released or NextHold.Skipped;

    /// <summary>
    /// CLI <paramref name="pid"/> as one that may switch, or null when it may not: the setting is off, /allocate is off in it, or
    /// <paramref name="repos"/> (what it asks for) isn't the one plain repo its /allocate names. One on several repos, a wildcard or
    /// all of them has its list from you.
    /// </summary>
    public static Cli? For(int pid, IReadOnlyList<string> repos, IReadOnlyDictionary<int, IReadOnlyList<string>> pilots, ContextCycler cycler,
        OrchestratorSettings settings, Snapshot snapshot, IReadOnlyDictionary<int, SessionContext>? newest = null, IReadOnlyDictionary<int, string>? switched = null)
    {
        if (!settings.AllocateSwitchRepos || repos is not [var home] || !IsPlain(home)) return null;
        if (!pilots.TryGetValue(pid, out var listed) || listed is not [var allocated] || !allocated.Equals(home, StringComparison.OrdinalIgnoreCase)) return null;
        newest ??= CliWork.NewestSessions(cycler);
        switched ??= cycler.SwitchClis();
        var others = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        void Count(string repo) => others[repo] = others.GetValueOrDefault(repo) + 1;
        foreach (var (other, session) in newest)
        {
            if (other == pid || !ContextCycler.IsClaude(other)) continue;
            var here = Allocate.RepoFor(session.Cwd, snapshot)?.Name;
            if (here is not null) Count(here);
            if (switched.GetValueOrDefault(other) is { } target && !target.Equals(here, StringComparison.OrdinalIgnoreCase)) Count(target);
        }
        return new(pid, switched.GetValueOrDefault(pid), repo => CliMarks.SetSwitch(cycler.Directory, pid, repo), others, cycler.CrossRepoOf(pid))
        {
            Session = newest.GetValueOrDefault(pid)?.SessionId,
        };
    }

    private static bool IsPlain(string repo) => !Allocate.IsAll(repo) && repo.IndexOfAny(['*', '?']) < 0;

    /// <summary>
    /// The repos <paramref name="cli"/> could switch to from <paramref name="home"/>, best first: those no CLI is in, then those
    /// with more free approved tickets than CLIs, each in queue order. Whether one has something for this CLI is only known by
    /// asking for it.
    /// </summary>
    internal static IReadOnlyList<string> Targets(SchedulePlan plan, OrchestratorSettings settings, string home, Cli cli)
    {
        var worked = plan.Worked.Select(w => w.TicketId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var free = plan.Queue
            .Where(q => q.MayWork && !q.IsAssigned && q.BlockedBy.Count == 0 && q.RepoPath.Length > 0 && !worked.Contains(q.Id)
                && !q.Repo.Equals(home, StringComparison.OrdinalIgnoreCase)
                && !settings.AllocateSkip.Contains(q.Repo, StringComparer.OrdinalIgnoreCase)
                && (cli.Within is null || Allocate.Named(cli.Within, q.Repo)))
            .GroupBy(q => q.Repo, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Repo: g.Key, Tickets: g.Count(), Clis: cli.Others.GetValueOrDefault(g.Key))).ToList();
        return [.. free.Where(r => r.Clis == 0).Concat(free.Where(r => r.Clis > 0 && r.Tickets > r.Clis)).Select(r => r.Repo)];
    }

    /// <summary>The repos <paramref name="cli"/> holds a live claim in.</summary>
    internal static IReadOnlySet<string> ClaimedIn(SchedulePlan plan, Cli cli) =>
        plan.Queue.Where(q => q.IsAssigned && q.Assignment is { } a && (a.Cli == cli.Pid || (cli.Session is not null && a.CliSession == cli.Session)))
            .Select(q => q.Repo).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>What an ask came to: the tickets, or why there are none, and the other repo they are from (null: the CLI's own).</summary>
    internal readonly record struct Answer(IReadOnlyList<Allocate.Handout> Handed, string? Why, NextHold? Hold, string? Repo);

    /// <summary>
    /// Asks <paramref name="next"/> (repos, whether to claim) for <paramref name="repos"/> and, when they are dry and
    /// <paramref name="cli"/> may switch, for the repo it is switched to, then for new ones. A claim's mark is written before it, so
    /// the gate already lets the CLI work there, and put back when nothing was claimed after all. Without
    /// <paramref name="claim"/> nothing is written.
    /// </summary>
    internal static Answer Ask(Func<IReadOnlyList<string>, bool, (IReadOnlyList<Allocate.Handout> Handed, string? Why, NextHold? Hold)> next,
        IReadOnlyList<string> repos, bool claim, SchedulePlan plan, OrchestratorSettings settings, Cli? cli)
    {
        var (handed, why, hold) = next(repos, claim);
        var own = new Answer(handed, why, hold, null);
        if (cli is null) return own;
        var claimed = ClaimedIn(plan, cli);
        // Its subagents still working the other repo need the mark until they land.
        void Return()
        {
            if (claim && cli.Current is { } was && !claimed.Contains(was)) cli.Set(null);
        }
        if (handed.Count > 0) { Return(); return own; }
        if (!IsDry(hold)) return own;

        var targets = new List<string>();
        if (cli.Current is { } current && (cli.Within is null || Allocate.Named(cli.Within, current))) targets.Add(current);
        if (claimed.Count == 0) targets.AddRange(Targets(plan, settings, repos[0], cli).Where(t => !t.Equals(cli.Current, StringComparison.OrdinalIgnoreCase)));
        foreach (var target in targets.Take(MaxTargets))
        {
            var (there, thereWhy, thereHold) = next([target], false);
            // Held for the CLI's or machine's own sake: no repo has anything for it now, and that is the reason to say.
            if (there.Count == 0 && !IsDry(thereHold)) return new([], thereWhy, thereHold, null);
            if (there.Count == 0) continue;
            if (!claim) return new(there, null, null, target);
            var switching = !target.Equals(cli.Current, StringComparison.OrdinalIgnoreCase);
            if (switching && !cli.Set(target)) return own with { Why = $"{why}; {target} has work, but switching to it couldn't be recorded" };
            (there, _, _) = next([target], true);
            if (there.Count > 0) return new(there, null, null, target);
            if (switching) cli.Set(cli.Current);
        }
        Return();
        return own;
    }
}
