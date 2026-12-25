using MindAttic.SideBar.Ui.Contract;
using MindAttic.Tickets.Data;
using MindAttic.Tickets.Log;

namespace MindAttic.SideBar.Ui.Dashboard.Sidebar;

/// <summary>
/// How much of every repo's stories is done and where each repo stands on its milestone (M.ORCH-T5591), as UiHost publishes it at
/// stories. Read read-only from the workspace's ticket database as a <see cref="BackgroundPoll"/> while something listens, and
/// again only when the store's change version moved. Wont-do tickets count nowhere.
/// </summary>
public sealed class StoriesFeed(string? workspaceRoot) : IUiSliceSource
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DashboardModel, StoriesFeed> Owned = [];

    /// <summary><paramref name="model"/>'s one feed; made on first use.</summary>
    public static StoriesFeed For(DashboardModel model) => Owned.GetValue(model, m => new(m.Aggregator.Options.WorkspaceRoot));

    private readonly Lock gate = new();
    private StoriesSlice current = new(false, 0, 0, 0, []);
    private Action? changed;
    private BackgroundPoll? poll;
    private long? version;

    /// <summary>The slice as last read.</summary>
    public StoriesSlice Current => Volatile.Read(ref current);

    string IUiSliceSource.StatePath => OrchestratorStatePaths.Stories;

    object IUiSliceSource.Slice() => Current;

    /// <summary>Raised after the slice changed; the first listener starts the reads and the last one gone stops them.</summary>
    public event Action? Changed
    {
        add
        {
            lock (gate)
            {
                changed += value;
                poll ??= new(Tick);
            }
        }
        remove
        {
            lock (gate)
            {
                changed -= value;
                if (changed is not null) return;
                poll?.Dispose();
                poll = null;
            }
        }
    }

    /// <summary>Reads the tickets when they changed since the last read, raising <see cref="Changed"/> when the slice differs. Never
    /// throws; a read that failed keeps the last slice and is tried again next time.</summary>
    private void Tick()
    {
        try
        {
            using var db = TicketsDb.OpenIfMigrated(workspaceRoot);
            if (db is null) return;
            var now = db.CurrentVersion();
            if (now != 0 && now == version) return; // 0: the store tracks no versions, so every pass reads.
            var cache = TicketCache.For(workspaceRoot);
            cache.Refresh(db);
            var milestones = db.Milestones();
            var progress = db.MilestoneMembersAll().ToDictionary(m => m.Key, m => TicketsDb.MilestoneProgress(m.Value), StringComparer.OrdinalIgnoreCase);
            var next = Of(cache.Snapshot.Rows.Values.Select(r => (r.Repo, r.Level, r.Status)), milestones, progress);
            version = now;
            var before = Interlocked.Exchange(ref current, next);
            if (before with { Repos = [] } == next with { Repos = [] } && before.Repos.SequenceEqual(next.Repos)) return;
            changed?.Invoke();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "The stories done couldn't be read");
        }
    }

    /// <summary>The slice <paramref name="tickets"/> and <paramref name="milestones"/> come to. The totals are over every repo; a repo
    /// is listed while it has an open ticket or an unfinished milestone. Its milestone is the active one, else the one in acceptance,
    /// else the next planned, else the last reached.</summary>
    internal static StoriesSlice Of(IEnumerable<(string Repo, string? Level, string Status)> tickets, IReadOnlyList<Milestone> milestones,
        IReadOnlyDictionary<string, (int Done, int Total)> progress)
    {
        var counts = new Dictionary<string, (int Done, int Total, int Open)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (repo, level, status) in tickets)
        {
            if (status == TicketRules.WontDo) continue;
            var (done, total, open) = counts.GetValueOrDefault(repo);
            var story = string.Equals(level?.Trim(), "story", StringComparison.OrdinalIgnoreCase);
            var closed = status == TicketRules.Closed;
            counts[repo] = (done + (story && closed ? 1 : 0), total + (story ? 1 : 0), open + (closed ? 0 : 1));
        }

        var kept = milestones.Where(m => m.State != MilestoneStates.Dropped).OrderBy(m => m.Order).ToList();
        var byRepo = kept.SelectMany(m => m.Repos.Select(r => (Repo: r, Milestone: m))).ToLookup(x => x.Repo, x => x.Milestone, StringComparer.OrdinalIgnoreCase);
        List<StoriesRepo> repos = [];
        foreach (var repo in counts.Keys.Union(byRepo.Select(g => g.Key), StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            var (done, total, open) = counts.GetValueOrDefault(repo);
            var own = byRepo[repo].ToList();
            if (open == 0 && !own.Any(m => m.IsOpen)) continue;
            var at = own.FirstOrDefault(m => m.State == MilestoneStates.Active) ?? own.FirstOrDefault(m => m.State == MilestoneStates.Accepting)
                ?? own.FirstOrDefault(m => m.State == MilestoneStates.Planned) ?? own.LastOrDefault();
            var (atDone, atTotal) = at is null ? default : progress.GetValueOrDefault(at.Id);
            repos.Add(new(repo, done, total, open, at?.Name, at?.State, atDone, atTotal, own.Count(m => m.State == MilestoneStates.Reached), own.Count));
        }
        return new(true, counts.Values.Sum(c => c.Done), counts.Values.Sum(c => c.Total), counts.Values.Sum(c => c.Open), repos);
    }
}
