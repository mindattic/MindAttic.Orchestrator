using System.Globalization;
using System.Text.Json;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Scheduling;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Foreman;

/// <summary>
/// The Foreman's review of the stories (M.ORCH-T5559): <c>tickets ticket review</c> for each repo with an open CLI, every
/// <see cref="OrchestratorSettings.ForemanReviewHours"/> and when its approved work runs out, but no sooner than
/// <see cref="OrchestratorSettings.ForemanReviewMinMinutes"/> after the last. On, it closes and orders what is clear and, every
/// <see cref="OrchestratorSettings.ForemanJudgeHours"/>, has a small model judge the rest; in watch mode it only lists. One review runs at
/// a time, on a thread of its own, and in a mesh only under the repo's lease (<see cref="MeshLeases.ForemanReviewKey"/>). What it finds is
/// taken in at the next <see cref="Tick"/>; <see cref="Tick"/> and <see cref="Load"/> are the Foreman's thread's alone.
/// </summary>
/// <param name="cycler">Says where each CLI works now.</param>
/// <param name="store">Holds the row the last reviews are kept in, and the assignments.</param>
/// <param name="runner">Runs the <c>tickets</c> CLI.</param>
/// <param name="root">The workspace root; only repos directly in it are reviewed, as only those have tickets.</param>
/// <param name="say">Logs a line.</param>
public sealed class ForemanReview(ContextCycler cycler, JsonStore store, IProcessRunner runner, Func<string> root, Action<string> say)
{
    /// <summary>The claims a review's lease is taken from; null outside a mesh (seam).</summary>
    internal Func<OrchestratorSettings, INodeClaims?> Mesh { get; init; } = s => MeshLeases.For(s);

    /// <summary>The folder each Claude CLI works in, by process id (seam).</summary>
    internal Func<IReadOnlyDictionary<int, string?>> Folders { get; init; } = () => CliWork.NewestSessions(cycler).ToDictionary(c => c.Key, c => (string?)c.Value.Cwd);

    /// <summary>The review running now, if any (tests wait on it).</summary>
    internal Task? Running => running;

    private sealed record Job(string Repo, string Root, bool Apply, bool Judge, bool? Dry, IReadOnlyList<string> Working, OrchestratorSettings Settings, DateTime AtUtc);

    /// <summary>What came of a job: a report, or why there is none.</summary>
    private sealed record Outcome(Job Job, ReviewJson? Report, string? Problem, bool TooOld = false);

    /// <summary>What <c>ticket review --json</c> prints, as far as it is used here.</summary>
    internal sealed record ReviewJson(IReadOnlyList<FindingJson>? Findings, AppliedJson? Applied, JudgedJson? Judged, string? Unknown);
    internal sealed record FindingJson(string Id, string Grade);
    internal sealed record AppliedJson(IReadOnlyDictionary<string, string>? Closed, IReadOnlyDictionary<string, long>? Ordered, IReadOnlyList<string>? RolledUp);
    internal sealed record JudgedJson(int Asked, string? Failed, IReadOnlyList<ProposedJson>? Proposed);
    internal sealed record ProposedJson(string Id);

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private readonly Dictionary<string, ForemanReviewed> rows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> notBefore = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyDictionary<int, string?> folders = new Dictionary<int, string?>();
    private SchedulePlan? foldersOf;
    private Task<Outcome>? running;
    private DateTime cliRetryUtc;
    private bool loaded, tooOldSaid;

    /// <summary>Each repo's last review, by name.</summary>
    public IReadOnlyList<ForemanReviewed> Rows => [.. rows.Values.OrderBy(r => r.Repo, StringComparer.OrdinalIgnoreCase)];

    /// <summary>Takes up the reviews the row holds, once, so a restarted daemon doesn't review everything again. A row that can't be read
    /// throws, to be tried again.</summary>
    public void Load()
    {
        if (loaded) return;
        if (store.Has(ForemanLoop.StateName))
        {
            if (!store.TryLoad<ForemanStatus>(ForemanLoop.StateName, out var was)) throw new IOException("the foreman row couldn't be read");
            foreach (var r in was.Reviews) rows[r.Repo] = r;
        }
        loaded = true;
    }

    /// <summary>Takes in the review that finished, if one did, and starts the next one due. Never waits for either.</summary>
    public IReadOnlyList<ForemanReviewed> Tick(string mode, IReadOnlyList<ForemanVerdict> verdicts, IReadOnlyList<TermSessionRecord> hosts,
        Snapshot snapshot, SchedulePlan plan, OrchestratorSettings settings, DateTime nowUtc)
    {
        Load();
        if (running is { IsCompleted: true } done)
        {
            running = null;
            Take(done.Result, nowUtc);
        }
        var min = TimeSpan.FromMinutes(settings.ForemanReviewMinMinutes);
        var every = Longer(TimeSpan.FromHours(settings.ForemanReviewHours), min);
        var workspace = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root()));
        var open = Open(verdicts, hosts, snapshot, plan, workspace);
        // One nobody has open is forgotten once its times say nothing any more.
        var keep = Longer(every, TimeSpan.FromHours(settings.ForemanJudgeHours));
        foreach (var gone in rows.Values.Where(r => !open.ContainsKey(r.Repo) && nowUtc - (r.AtUtc ?? DateTime.MinValue) > keep).ToList()) rows.Remove(gone.Repo);

        var due = new List<(RepoStatus Repo, bool? Dry, bool RanDry, DateTime? LastUtc)>();
        foreach (var repo in open.Values)
        {
            var row = rows.GetValueOrDefault(repo.Name);
            var dry = Dry(repo.Name, plan);
            if (row is { Dry: true } && dry == false) rows[repo.Name] = row = row with { Dry = false };
            var ranDry = dry == true && row is { Dry: false };
            var since = row?.AtUtc is { } last ? nowUtc - last : TimeSpan.MaxValue;
            if (since >= every || (ranDry && since >= min)) due.Add((repo, dry, ranDry, row?.AtUtc));
        }
        if (running is not null || nowUtc < cliRetryUtc) return Rows;
        foreach (var (repo, dry, _, _) in due.Where(d => nowUtc >= notBefore.GetValueOrDefault(d.Repo.Name)).OrderByDescending(d => d.RanDry).ThenBy(d => d.LastUtc ?? DateTime.MinValue).Take(1))
        {
            var on = mode == ForemanModes.On;
            var judge = on && (rows.GetValueOrDefault(repo.Name)?.JudgedUtc is not { } judged || nowUtc - judged >= TimeSpan.FromHours(settings.ForemanJudgeHours));
            var job = new Job(repo.Name, workspace, on, judge, dry, Working(repo, plan), settings, nowUtc);
            var stale = plan.Queue.Where(q => q.IsStale).Select(q => q.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            running = Task.Run(() => Run(job, stale));
        }
        return Rows;
    }

    private static TimeSpan Longer(TimeSpan a, TimeSpan b) => a > b ? a : b;

    /// <summary>The repos of the workspace some hosted CLI is open in: where it works now, else what it was opened for.</summary>
    private Dictionary<string, RepoStatus> Open(IReadOnlyList<ForemanVerdict> verdicts, IReadOnlyList<TermSessionRecord> hosts, Snapshot snapshot, SchedulePlan plan, string workspace)
    {
        // Every session's state is read for this, so only once for each plan the daemon makes.
        if (!ReferenceEquals(foldersOf, plan))
            try { (folders, foldersOf) = (Folders(), plan); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        var byId = hosts.ToDictionary(h => h.Id, StringComparer.OrdinalIgnoreCase);
        var open = new Dictionary<string, RepoStatus>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in verdicts.Where(v => v.Reason != ForemanReason.Menu))
        {
            var repo = (v.Pid is { } pid && folders.TryGetValue(pid, out var cwd) ? Allocate.RepoFor(cwd, snapshot) : null)
                ?? snapshot.Repos.FirstOrDefault(r => r.Name.Equals(v.Repo, StringComparison.OrdinalIgnoreCase))
                ?? Allocate.RepoFor(byId.GetValueOrDefault(v.HostSession)?.Cwd, snapshot);
            // The workspace root itself and a repo of another root have no tickets the CLI could be asked about.
            if (repo is { Path.Length: > 0 } && workspace.Equals(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(repo.Path))), StringComparison.OrdinalIgnoreCase))
                open[repo.Name] = repo;
        }
        return open;
    }

    /// <summary>Whether no open ticket of <paramref name="repo"/> is approved for work; null when its tickets couldn't be read.</summary>
    private static bool? Dry(string repo, SchedulePlan plan) =>
        plan.UnknownRepos.Contains(repo) ? null : !plan.Queue.Any(q => q.MayWork && q.Repo.Equals(repo, StringComparison.OrdinalIgnoreCase));

    /// <summary>The tickets of <paramref name="repo"/> the plan has someone on, which the review leaves alone.</summary>
    private static List<string> Working(RepoStatus repo, SchedulePlan plan)
    {
        var mine = repo.OpenTickets.Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. plan.Queue.Where(q => q.IsAssigned).Select(q => q.Id).Concat(plan.Worked.Select(w => w.TicketId)).Where(mine.Contains)];
    }

    /// <summary>One review, off the Foreman's thread. Never throws.</summary>
    private Outcome Run(Job job, IReadOnlySet<string> stale)
    {
        try
        {
            var mesh = Mesh(job.Settings);
            var key = MeshLeases.ForemanReviewKey(job.Repo);
            long? lease = null;
            if (mesh is not null && (lease = MeshLeases.TakeRepoLease(mesh, key, out var refused)) is null) return new(job, null, refused);
            try
            {
                // Read now: a ticket claimed since the plan was made is being worked too.
                var claimed = store.LoadAssignments().Where(a => job.Repo.Equals(a.Repo, StringComparison.OrdinalIgnoreCase) && !stale.Contains(a.TicketId)).Select(a => a.TicketId);
                var result = runner.Run(Daemon.TicketsCli, Args(job, claimed), OrchestratorSettings.SecondsSpan(job.Settings.ForemanReviewTimeoutSeconds, 1));
                if (result.TimedOut) return new(job, null, $"stopped: it took over {job.Settings.ForemanReviewTimeoutSeconds} s");
                if (result.ExitCode != 0)
                {
                    var text = result.Error + "\n" + result.Output;
                    return new(job, null, FirstLine(text), TooOld: text.Contains("Unknown command", StringComparison.OrdinalIgnoreCase) || text.Contains("Unknown option", StringComparison.OrdinalIgnoreCase));
                }
                return Parse(result.Output) is { } report ? new(job, report, null) : new(job, null, "its answer couldn't be read");
            }
            finally { if (mesh is not null && lease is { } held) MeshLeases.ReleaseRepoLease(mesh, key, held); }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return new(job, null, $"{ex.GetType().Name}: {FirstLine(ex.Message)}"); }
    }

    private static List<string> Args(Job job, IEnumerable<string> claimed)
    {
        var s = job.Settings;
        static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
        List<string> args = ["ticket", "review", "--json", "--root", job.Root, "--repo", job.Repo, "--quiet-hours", N(s.ForemanDoneQuietHours), "--stale-days", N(s.ForemanStaleDays)];
        if (job.Apply) args.AddRange(["--apply", "--max-close", N(s.ForemanCloseMax)]);
        if (job.Judge)
        {
            args.AddRange(["--judge", "--max-judge", N(s.ForemanJudgeMax)]);
            if (s.ForemanJudgeModel.Trim() is { Length: > 0 } model) args.AddRange(["--model", model]);
        }
        foreach (var id in job.Working.Concat(claimed).Distinct(StringComparer.OrdinalIgnoreCase)) args.AddRange(["--working", id]);
        return args;
    }

    /// <summary>The report in what the CLI printed; null when there is none.</summary>
    internal static ReviewJson? Parse(string output)
    {
        var start = output.IndexOf('{');
        if (start < 0) return null;
        try { return JsonSerializer.Deserialize<ReviewJson>(output[start..], Web) is { Findings: not null } report ? report : null; }
        catch (JsonException) { return null; }
    }

    private static string FirstLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "it failed and said nothing";

    /// <summary>Puts what a review came to in its repo's row and in the log. One that didn't run leaves the last review's times.</summary>
    private void Take(Outcome o, DateTime nowUtc)
    {
        var (repo, was) = (o.Job.Repo, rows.GetValueOrDefault(o.Job.Repo) ?? new ForemanReviewed { Repo = o.Job.Repo });
        if (o.TooOld)
        {
            cliRetryUtc = nowUtc + TimeSpan.FromHours(o.Job.Settings.ForemanReviewHours);
            if (!tooOldSaid) say($"foreman: no reviews: the tickets CLI here is too old for them ({o.Problem}); trying again every {o.Job.Settings.ForemanReviewHours} h");
            tooOldSaid = true;
            rows[repo] = was with { Problem = "the tickets CLI here is too old to review" };
            return;
        }
        if (o.Report is not { } report)
        {
            notBefore[repo] = nowUtc + TimeSpan.FromMinutes(o.Job.Settings.ForemanReviewMinMinutes);
            if (o.Problem != was.Problem) say($"foreman: {repo} wasn't reviewed (trying again in {o.Job.Settings.ForemanReviewMinMinutes} min): {o.Problem}");
            rows[repo] = was with { Problem = o.Problem };
            return;
        }
        tooOldSaid = false;
        notBefore.Remove(repo);
        IReadOnlyList<string> Graded(string grade) => [.. report.Findings!.Where(f => f.Grade == grade).Select(f => f.Id)];
        var row = new ForemanReviewed
        {
            Repo = repo, AtUtc = o.Job.AtUtc, Applied = o.Job.Apply, Dry = o.Job.Dry ?? was.Dry,
            Clear = Graded("clear"), Order = Graded("order"), Doubtful = Graded("doubtful").Count,
            Closed = [.. report.Applied?.Closed?.Keys ?? [], .. report.Applied?.RolledUp ?? []],
            Ordered = [.. report.Applied?.Ordered?.Keys ?? []],
            Proposed = [.. (report.Judged?.Proposed ?? []).Select(p => p.Id)],
            // A judgement that got no answer is asked for again at the next review.
            JudgedUtc = report.Judged is { Failed: null } ? o.Job.AtUtc : was.JudgedUtc,
            Problem = report.Judged?.Failed is { } failed ? $"no judgement: {failed}" : o.Job.Apply && report.Unknown is { } unknown ? $"nothing applied: {unknown}" : null,
        };
        rows[repo] = row;
        say($"foreman: reviewed {repo}: {InWords(row)}" + (row.Problem is { } p ? $"; {p}" : ""));
    }

    /// <summary>What a review did, or in watch mode would have done, in words.</summary>
    public static string InWords(ForemanReviewed r)
    {
        static string Ids(IReadOnlyList<string> ids) => ids.Count == 0 ? "0" : $"{ids.Count} ({string.Join(", ", ids)})";
        return (r.Applied ? $"closed {Ids(r.Closed)}, ordered {Ids(r.Ordered)}, proposed {Ids(r.Proposed)}" : $"would close {Ids(r.Clear)} and order {Ids(r.Order)}")
            + $", {r.Doubtful} doubtful";
    }
}
