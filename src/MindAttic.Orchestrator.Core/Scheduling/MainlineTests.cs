using System.Text.RegularExpressions;
using System.Xml.Linq;
using MindAttic.Orchestrator.Settings;
using MindAttic.Tickets.Data;
using MindAttic.Tickets.Log;

namespace MindAttic.Orchestrator.Scheduling;

/// <summary>
/// The full test suite of each repo's main line, run by the daemon with no LLM (M.ORCH-T561). A subagent only builds (it runs no
/// tests, MAT-T121), lands and closes its ticket, and its slot goes to the next ticket; it no longer waits on the
/// whole suite (often 20+ minutes that spend no tokens). Here, every <see cref="CheckEvery"/>, each repo with a solution at its
/// root whose <c>origin/&lt;main line&gt;</c> moved past the last commit tested gets one run of its whole suite, in a detached
/// worktree of its own (<see cref="WorktreeName"/>): one run per repo at a time, so landings made while one runs are covered,
/// coalesced, by the next. A run with failing tests files one <c>fix</c> ticket per test (its name, its failure message and the
/// commits landed since the last green run, and the tickets they landed); a test with an open ticket isn't filed again, and
/// one that passes closes it. A ticket filed goes to the top of the workspace's queue (M.ORCH-T562): above every other open
/// ticket, below the failing-test tickets filed before it, so the next free slot in any CLI takes the oldest failure first.
/// </summary>
public sealed partial class MainlineTests(JsonStore store)
{
    /// <summary>One daemon runs the suites: two would run each one twice.</summary>
    public const string LeaseName = "mainline-tests.lock";

    /// <summary>The store's record of each repo's last tested and last green commit.</summary>
    public const string StateName = "mainline-tests";

    /// <summary>The worktree under <c>WorktreeRoot\&lt;repo&gt;</c> the suite runs in; not a ticket's name, so the sweep leaves it.</summary>
    public const string WorktreeName = "main-tests";

    /// <summary>How every ticket this files starts; what follows up to <see cref="Separator"/> is the test's name.</summary>
    public const string SummaryPrefix = "Fails on main: ";

    internal const string Separator = " — ";

    /// <summary>The name a build that fails is filed under: it fails every test, so it's one ticket, not one per test.</summary>
    public const string BuildName = "the build";

    internal static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(1);
    /// <summary>How long a repo waits before a run that didn't complete is tried again (M.ORCH-T731).</summary>
    internal static readonly TimeSpan RetryIncompleteAfter = TimeSpan.FromMinutes(10);
    /// <summary>After this many runs in a row at one head that didn't complete, the head is given up on (recorded tested, said once).</summary>
    internal const int MaxIncomplete = OrchestratorSettings.DefaultMainTestsMaxIncomplete;
    internal static readonly TimeSpan SuiteTimeout = TimeSpan.FromMinutes(90);

    /// <summary>Each repo's head already found to add only data, docs or markdown past its Tested, so it isn't diffed every check.</summary>
    private readonly Dictionary<string, string> nonCodeHeads = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What a repo's main line was last tested at, and last passed at.</summary>
    public sealed class RepoState
    {
        /// <summary>The main-line commit last tested, or counted as tested (first seen, given up on, or only non-code changed); null when never.</summary>
        public string? Tested { get; set; }
        /// <summary>The main-line commit whose suite last completed with no failures; null when none has.</summary>
        public string? Green { get; set; }
        /// <summary>When <see cref="Green"/> was set (UTC), so the release gate can say how long ago it went green (M.ORCH-T2752).</summary>
        public DateTime? GreenAt { get; set; }
        /// <summary>Tests the <see cref="Green"/> run skipped (not executed); the release gate offers no commit that skipped any.</summary>
        public int GreenSkipped { get; set; }
        /// <summary>Whether <see cref="Tested"/> was given up on after <see cref="MaxIncomplete"/> runs that didn't complete.</summary>
        public bool GaveUp { get; set; }
    }

    /// <summary>One failing test and its message; a build that failed is a failure named <see cref="BuildName"/>, with its errors.</summary>
    public sealed record Failure(string Test, string Message);

    /// <summary>A suite's outcome. <see cref="Completed"/> is false when it couldn't run or ran past its time (<see cref="Note"/>
    /// says why): then nothing is filed or closed. <see cref="Passed"/> holds <see cref="BuildName"/> once the build succeeded.
    /// <see cref="Skipped"/> counts the tests reported not executed.</summary>
    public sealed record SuiteResult(bool Completed, IReadOnlyList<Failure> Failed, IReadOnlySet<string> Passed, string? Note = null, int Skipped = 0);

    /// <summary>A line for the daemon's log; <see cref="Warn"/> marks a failing run.</summary>
    public sealed record Line(bool Warn, string Text);

    private sealed record Run(string Repo, string Path, string Mainline, string Head, string Since, Task<SuiteResult> Task);

    internal Func<string, string[], (int Code, string Output)> Git { get; init; } = (repo, args) => Dispatcher.Git(repo, args);
    internal Func<string, string> MainlineOf { get; init; } = Dispatcher.Mainline;

    /// <summary>Runs the suite of the solution at the given path; a test's stands in for <c>dotnet test</c>.</summary>
    internal Func<string, SuiteResult>? RunSuite { get; init; }

    /// <summary>Retries after a build fails on a file another process held, and the wait before each (Vault settings, M.ORCH-T1632;
    /// the daemon sets them from its settings before each tick).</summary>
    internal int LockRetries { get; set; } = (int)OrchestratorSettings.DefaultMainTestsLockRetries;

    internal TimeSpan LockRetryDelay { get; set; } = TimeSpan.FromSeconds(OrchestratorSettings.DefaultMainTestsLockRetrySeconds);

    /// <summary>How long one suite may run (the MainTestsTimeoutMinutes Vault setting, M.ORCH-T1662; the daemon sets it before each tick).</summary>
    internal TimeSpan Timeout { get; set; } = SuiteTimeout;

    /// <summary>The suite time limit in <paramref name="s"/>; the 90-minute default when it isn't a usable number.</summary>
    public static TimeSpan TimeoutOf(OrchestratorSettings s) =>
        OrchestratorSettings.MinutesSpan(s.MainTestsTimeoutMinutes, SuiteTimeout);

    /// <summary>What runs a suite (M.ORCH-T4312; the daemon sets it from its settings before each tick): contained, ended past
    /// its memory ceiling, and the first thing the memory guard ends when memory is short.</summary>
    internal IProcessRunner Runner { get; set; } = RunnerOf(OrchestratorSettings.DefaultMainTestsMemoryCeilingGb, OrchestratorSettings.DefaultMainTestsMemorySampleSeconds);

    /// <summary>The suite runner <paramref name="s"/> asks for: its MainTestsMemoryCeilingGb (0 is none) read every MainTestsMemorySampleSeconds.</summary>
    public static IProcessRunner RunnerOf(OrchestratorSettings s) => RunnerOf(s.MainTestsMemoryCeilingGb, s.MainTestsMemorySampleSeconds);

    private static ProcessRunner RunnerOf(double ceilingGb, double sampleSeconds) => new()
    {
        EndLeftovers = true,
        Reclaimable = true,
        MemoryCeilingBytes = double.IsFinite(ceilingGb) && ceilingGb > 0 ? (long)(Math.Min(ceilingGb, 1024 * 1024) * 1024 * 1024 * 1024) : 0,
        MemorySampleEvery = OrchestratorSettings.SecondsSpan(sampleSeconds, 1),
    };

    private SuiteResult DefaultRunSuite(string solution) =>
        Dotnet(Runner, solution, Timeout, LockRetryDelay, LockRetries, EndLeftoverProcesses);

    /// <summary>Ends processes whose program file lives under <paramref name="tree"/> (a testhost or TermHost a previous run left, which
    /// holds the DLLs the build copies over); every other process, and this one, is left alone (M.ORCH-T1632).</summary>
    internal static int EndLeftoverProcesses(string tree)
    {
        string root;
        try { root = Path.GetFullPath(tree).TrimEnd('\\', '/') + Path.DirectorySeparatorChar; }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return 0; }
        var ended = 0;
        foreach (var p in System.Diagnostics.Process.GetProcesses())
            using (p)
            {
                try
                {
                    if (p.Id == Environment.ProcessId) continue;
                    var image = p.MainModule?.FileName;
                    if (image is null || !image.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                    p.Kill(true);
                    p.WaitForExit(5000);
                    ended++;
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            }
        return ended;
    }

    /// <summary>Where a run goes: its own long-running task; a test's runs it inline.</summary>
    internal Func<Func<SuiteResult>, Task<SuiteResult>> Spawn { get; init; } =
        work => Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    /// <summary>Suites run at once across every repo (M.ORCH-T1496: a dotnet test is several GB, and every repo whose main line
    /// moved started one together); a repo past it waits, still untested, for a later check. The daemon runs one at a time.</summary>
    internal int MaxRunning { get; init; } = int.MaxValue;

    /// <summary>Why no suite may start now (the memory guard past ok, M.ORCH-T1496); null lets them. A held repo stays untested
    /// and starts at a later check, its landings coalesced.</summary>
    internal Func<string?> Held { get; init; } = () => null;

    /// <summary>Held from reading <see cref="Held"/> until a run is recorded (M.ORCH-T3012). The daemon gives the feature gate the
    /// same lock: the gate runs off the tick, and each one's Held reads whether the other runs, so neither starts beside the other.</summary>
    internal object StartLock { get; init; } = new();

    private string? heldSaid;

    private readonly Dictionary<string, Run> running = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> retryAfter = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Head, int Count)> incomplete = new(StringComparer.OrdinalIgnoreCase);
    private DateTime checkedUtc = DateTime.MinValue;

    /// <summary>The repos whose suite is running now.</summary>
    public IReadOnlyCollection<string> Running => running.Keys;

    /// <summary>
    /// Reports the runs that finished (filing and closing tickets in <paramref name="openTickets"/>' database) and, every
    /// <see cref="CheckEvery"/> when <paramref name="mayStart"/> (the lease holder), starts a run for each repo whose main line
    /// moved. A repo seen for the first time is only recorded where it stands: the daemon starting isn't a landing.
    /// </summary>
    public IReadOnlyList<Line> Tick(IEnumerable<(string Name, string Path)> repos, string worktreeRoot, Func<TicketsDb?> openTickets, DateTime nowUtc, bool mayStart = true)
    {
        var lines = new List<Line>();
        // Unreadable now (the database busy past its timeout): nothing is done this tick. Defaults would record every repo as
        // tested where it stands and save that over every Green (M.ORCH-T1091); finished runs are reported next tick.
        if (!store.TryLoad<Dictionary<string, RepoState>>(StateName, out var state)) return lines;
        var changed = false;
        lines.AddRange(FinishBisects(openTickets));
        var finished = running.Values.Where(r => r.Task.IsCompleted).Select(done => (Done: done,
            Result: done.Task.IsCompletedSuccessfully ? done.Task.Result
                : new SuiteResult(false, [], new HashSet<string>(), done.Task.Exception?.GetBaseException().Message ?? "it was cancelled"),
            Green: state.GetValueOrDefault(done.Repo)?.Green)).ToList();
        int Attempt(Run done) => incomplete.TryGetValue(done.Repo, out var prior) && prior.Head == done.Head ? prior.Count + 1 : 1;
        foreach (var (done, result, _) in finished)
        {
            // A run that didn't complete (timeout, file lock, dotnet missing, Prepare error) tested nothing: the head stays
            // untested so it's tried again after a pause, not skipped for good (M.ORCH-T731).
            if (!result.Completed && Attempt(done) < SchedulingTunables.MainTestsMaxIncomplete) continue;
            var st = state.TryGetValue(done.Repo, out var s) ? s : state[done.Repo] = new RepoState();
            st.Tested = done.Head;
            st.GaveUp = !result.Completed;
            // Only a run that completed is green: one given up on after MaxIncomplete tries tested nothing (its Failed is empty
            // because nothing ran), and a fake green there hid the commits that may have broken main from later tickets.
            if (result.Completed && result.Failed.Count == 0)
            {
                st.Green = done.Head;
                st.GreenAt = nowUtc;
                st.GreenSkipped = result.Skipped;
            }
            changed = true;
        }
        // Saved before the finished runs are let go or reported: a failed save keeps them for a later tick (M.ORCH-T2300).
        if (changed) store.Save(StateName, state);
        changed = false;
        foreach (var (done, result, green) in finished)
        {
            running.Remove(done.Repo);
            var filedNow = new List<(string Id, Failure Failure)>();
            lines.AddRange(Report(done, result, openTickets, filedNow));
            // New failures are bisected from the last green run to the commit that broke them (M.ORCH-T1687).
            lines.AddRange(QueueBisect(done, green, result, filedNow));
            if (!result.Completed)
            {
                var count = Attempt(done);
                if (count < SchedulingTunables.MainTestsMaxIncomplete)
                {
                    incomplete[done.Repo] = (done.Head, count);
                    retryAfter[done.Repo] = nowUtc + RetryIncompleteAfter;
                    continue;
                }
                lines.Add(new Line(true, $"main tests: {done.Repo}'s full suite at {Short(done.Head)} didn't complete {count} times in a row; giving up on that commit"));
            }
            incomplete.Remove(done.Repo);
            retryAfter.Remove(done.Repo);
        }

        if (mayStart && nowUtc - checkedUtc >= CheckEvery)
        {
            checkedUtc = nowUtc;
            if (heldSaid is not null && Held() is null)
            {
                // Held for RAM or for the disk floor (M.ORCH-T1679): say which one let go.
                lines.Add(new Line(false, $"main tests: {(heldSaid.StartsWith("RAM", StringComparison.Ordinal) ? "memory recovered" : "disk space is back")}; suites due start again"));
                heldSaid = null;
            }
            // A queued bisect takes the heavy slot before any new suite (M.ORCH-T1687); its repo's suite waits for it.
            StartBisects(lines, worktreeRoot);
            foreach (var (name, path) in repos)
            {
                if (running.ContainsKey(name) || bisects.ContainsKey(name)) continue;
                if (retryAfter.TryGetValue(name, out var again) && nowUtc < again) continue;
                // Asked each check: a renamed default branch is followed (M.ORCH-T731). Both are read from the ref files,
                // and git is spawned only when those can't decide (M.ORCH-T2970).
                var mainline = MainlineOf(path);
                var remoteRef = "refs/remotes/origin/" + mainline;
                if (!GitRefs.TryResolve(path, remoteRef, out var head))
                {
                    var (code, output) = Git(path, ["rev-parse", "--verify", "--quiet", remoteRef]);
                    head = code == 0 ? output.Trim() : null;
                }
                if (head is not { Length: > 0 }) continue;
                if (!state.TryGetValue(name, out var st))
                {
                    state[name] = new RepoState { Tested = head };
                    changed = true;
                    continue;
                }
                if (string.Equals(st.Tested, head, StringComparison.OrdinalIgnoreCase)) continue;
                // Only data, docs or markdown landed (the orchestrator's own database sync, a ticket view): nothing a test reads
                // changed, so nothing runs. Tested and Green stay where they were (M.ORCH-T2200): recording the sync's own commit
                // as tested rewrote data/orchestrator.db, which the next sync committed again, every 10 minutes for good.
                if (string.Equals(nonCodeHeads.GetValueOrDefault(name), head, StringComparison.OrdinalIgnoreCase)) continue;
                if (st.Tested is { } before && OnlyNonCode(path, before, head))
                {
                    nonCodeHeads[name] = head;
                    continue;
                }
                // The solution comes from the commit being built, tracked files only: the repo's own folder may be behind
                // origin or hold an untracked or ignored generated solution the fresh worktree doesn't have (M.ORCH-T598).
                if (running.Count + bisects.Count >= MaxRunning) continue;
                lock (StartLock)
                {
                    if (Held() is { } why)
                    {
                        if (heldSaid is null) lines.Add(new Line(false, $"main tests: holding {name}'s full suite (and any others due): {why}"));
                        heldSaid = why;
                        continue;
                    }
                    var (listed, tracked) = Git(path, ["ls-tree", "--name-only", head]);
                    if (listed != 0 || SolutionIn(tracked.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) is not { } solution) continue;
                    var since = Since(path, st.Green ?? st.Tested, head);
                    var tree = Path.Combine(worktreeRoot, name, WorktreeName);
                    running[name] = new Run(name, path, mainline, head, since, Spawn(() =>
                        Prepare(path, tree, head) is { } error ? new SuiteResult(false, [], new HashSet<string>(), error)
                            : (RunSuite ?? DefaultRunSuite)(Path.Combine(tree, solution))));
                }
                lines.Add(new Line(false, $"main tests: running {name}'s full suite on {mainline} at {Short(head)}"));
            }
        }
        if (changed) store.Save(StateName, state);
        return lines;
    }

    /// <summary>Files a fix ticket for each failing test none is open for, and closes the open ones whose test passed.</summary>
    private IEnumerable<Line> Report(Run run, SuiteResult result, Func<TicketsDb?> openTickets, List<(string Id, Failure Failure)>? filedOut = null)
    {
        if (!result.Completed)
        {
            yield return new Line(true, $"main tests: {run.Repo}'s full suite on {run.Mainline} at {Short(run.Head)} didn't complete: {result.Note}");
            yield break;
        }
        if (result.Failed.Count == 0)
            yield return new Line(false, $"main tests: {run.Repo}'s full suite passes on {run.Mainline} at {Short(run.Head)} ({result.Passed.Count(p => p != BuildName)} tests)");
        else
            yield return new Line(true, $"main tests: {result.Failed.Count} failing in {run.Repo} on {run.Mainline} at {Short(run.Head)}: {string.Join(", ", result.Failed.Select(f => f.Test).Take(5))}{(result.Failed.Count > 5 ? ", ..." : "")}");

        List<Line> filed;
        try
        {
            using var db = openTickets();
            if (db is null || !db.Repos().Any(r => r.Name.Equals(run.Repo, StringComparison.OrdinalIgnoreCase)))
            {
                filed = result.Failed.Count == 0 ? [] : [new Line(true, $"main tests: {run.Repo} isn't in the ticket database, so its failing tests weren't filed")];
            }
            else filed = [.. File(db, run.Repo, run.Mainline, run.Head, run.Since, result, AncestorCheck(run), filedOut).Select(l => new Line(l.StartsWith("filed", StringComparison.Ordinal), "main tests: " + l))];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.Data.Common.DbException)
        {
            filed = [new Line(true, $"main tests: couldn't file or close {run.Repo}'s test tickets: {ex.Message}")];
        }
        foreach (var l in filed) yield return l;
    }

    /// <summary>The ticket work of a finished run in <paramref name="repo"/>: what was filed and closed, said.</summary>
    internal static IReadOnlyList<string> File(TicketsDb db, string repo, string mainline, string head, string since, SuiteResult result,
        Func<string, bool?>? isAncestor = null, List<(string Id, Failure Failure)>? filedOut = null)
    {
        var said = new List<string>();
        var all = db.Tickets(repo).Select(t => t.Ticket).ToList();
        var open = all.Where(t => t.Status == TicketRules.Open && TestOf(t.Summary) is not null).ToList();
        // Compared as the summary holds them (one line, no '|'), so a parameterized test's name still matches its ticket.
        var passed = result.Passed.Select(OneLine).ToHashSet(StringComparer.Ordinal);
        var filed = new List<string>();
        foreach (var f in result.Failed)
        {
            if (open.FirstOrDefault(t => TestOf(t.Summary) == OneLine(f.Test)) is { } already)
            {
                said.Add($"{f.Test} still fails in {repo}; {already.Id} is open for it");
                continue;
            }
            // A fix for this test landed after the run's commit (the run is long and overlaps landings): the failure is stale (M.ORCH-T904).
            if (isAncestor is not null && FixedSince(all, f.Test, isAncestor) is { } fix)
            {
                said.Add($"{f.Test} fixed since this run started ({fix.Id} closed by a commit after {Short(head)}); not filed");
                continue;
            }
            var t = db.Add(repo, "fix", TicketRules.Open, Summary(f, mainline, since), $"{mainline}@{Short(head)}");
            open.Add(t);
            filed.Add(t.Id);
            filedOut?.Add((t.Id, f));
            said.Add($"filed {t.Id} in {repo}: {f.Test} fails on {mainline}");
        }
        foreach (var t in open.Where(t => TestOf(t.Summary) is { } test && passed.Contains(test)).ToList())
        {
            db.Close(t.Id, TicketRules.Closed, $"passes on {mainline}@{Short(head)}");
            said.Add($"closed {t.Id} in {repo}: {TestOf(t.Summary)} passes on {mainline} again");
        }
        if (filed.Count > 0) ToTheTop(db, filed);
        return said;
    }

    /// <summary>
    /// A "Fails on main" ticket for <paramref name="test"/> closed as fixed (not won't-do) by a commit that is not an ancestor of
    /// the run's commit, i.e. the fix landed after the run started; null when there is none. <paramref name="isAncestor"/> answers
    /// whether a commit is an ancestor of the run's commit: true, false, or null when unknown (then the ticket doesn't count:
    /// when in doubt, file). False must mean the commit actually landed on the mainline after the run started, not merely that
    /// it isn't an ancestor of the run's commit (a pre-rebase or branch-only hash that never reached main would also answer
    /// false to that alone (M.ORCH-T1093)); see <see cref="AncestorCheck"/> for the real check. Never throws.
    /// </summary>
    internal static Ticket? FixedSince(IEnumerable<Ticket> tickets, string test, Func<string, bool?> isAncestor)
    {
        try
        {
            var name = OneLine(test);
            foreach (var t in tickets)
            {
                if (t.Status != TicketRules.Closed || TestOf(t.Summary) != name) continue;
                foreach (var commit in CommitsIn(t.Ref))
                    if (isAncestor(commit) == false) return t;
            }
        }
        catch (Exception) { /* a check that fails is no check: the ticket is filed */ }
        return null;
    }

    /// <summary>The commit-looking tokens (7 to 40 hex digits) of a ticket's ref, e.g. "abc1234" or "SomeTest; abc1234".</summary>
    internal static IReadOnlyList<string> CommitsIn(string? reference) =>
        reference is null ? [] : [.. CommitHash().Matches(reference).Select(m => m.Value).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary><c>git merge-base --is-ancestor &lt;commit&gt; &lt;run head&gt;</c>: 0 yes, 1 no; anything else (an unknown commit,
    /// a repo the fix hasn't been fetched into yet) is fetched once and asked again, then unknown. A commit that isn't an
    /// ancestor of the run's head counts as a later fix only once it's also confirmed an ancestor of
    /// <c>origin/&lt;mainline&gt;</c>: this checkout is shared by every agent working the repo, so a pre-rebase or branch-only
    /// commit a ticket's ref still names can remain a loose object here without ever landing on main; that must not read as
    /// "fixed since" (M.ORCH-T1093).</summary>
    private Func<string, bool?> AncestorCheck(Run run)
    {
        var fetched = false;
        void FetchOnce()
        {
            if (fetched) return;
            fetched = true;
            Git(run.Path, ["fetch", "--quiet", "origin"]);
        }
        bool? IsAncestor(string commit, string of)
        {
            var (code, _) = Git(run.Path, ["merge-base", "--is-ancestor", commit, of]);
            return code is 0 or 1 ? code == 0 : null;
        }
        bool? Ask(string commit)
        {
            try
            {
                var onHead = IsAncestor(commit, run.Head);
                if (onHead is null)
                {
                    FetchOnce();
                    onHead = IsAncestor(commit, run.Head);
                }
                if (onHead != false) return onHead; // an ancestor of the run's head, or still unknown after a fetch
                var onMainline = IsAncestor(commit, "origin/" + run.Mainline);
                if (onMainline is null)
                {
                    FetchOnce();
                    onMainline = IsAncestor(commit, "origin/" + run.Mainline);
                }
                return onMainline == true ? false : null;
            }
            catch (Exception) { return null; }
        }
        return Ask;
    }

    /// <summary>
    /// Puts the failing-test tickets at the top of the whole workspace's queue (M.ORCH-T562), in the order they failed: the ones
    /// already open (any repo) as the queue has them, then <paramref name="filed"/> as they failed, given descending priorities
    /// all above the highest any other open ticket holds. Only a priority that changes is written.
    /// </summary>
    internal static void ToTheTop(TicketsDb db, IReadOnlyList<string> filed)
    {
        var queue = db.Queue();
        var isNew = filed.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var failing = queue.Where(q => !isNew.Contains(q.Ticket.Id) && IsFailingTest(q.Ticket)).Select(q => q.Ticket.Id).Concat(filed).ToList();
        var band = failing.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var top = Math.Max(0, queue.Where(q => !band.Contains(q.Ticket.Id)).Select(q => q.Priority).DefaultIfEmpty(0).Max());
        for (var i = 0; i < failing.Count; i++) db.SetPriority(failing[i], top + failing.Count - i);
    }

    private static bool IsFailingTest(Ticket t) =>
        t.Type.Equals("fix", StringComparison.OrdinalIgnoreCase) && TestOf(t.Summary) is not null;

    /// <summary>The ticket's one line: the test, how it failed, the tickets landed since the last green run and their commits,
    /// so the fix starts from what just changed (M.ORCH-T562).</summary>
    internal static string Summary(Failure f, string mainline, string since)
    {
        var message = OneLine(f.Message);
        if (message.Length > 300) message = message[..297] + "...";
        if (message.Length == 0) message = "no message";
        var tickets = LandedTickets(since);
        var landed = since.Length == 0 ? "not known"
            : $"{(tickets.Count > 0 ? "tickets " + string.Join(", ", tickets) : "no ticket named")} in {since}";
        return OneLine($"{SummaryPrefix}{f.Test}{Separator}{message} (landed on {mainline} since the last green run: {landed})");
    }

    /// <summary>The ticket IDs the commit subjects in <paramref name="since"/> name, newest first as they're listed, each once.</summary>
    internal static IReadOnlyList<string> LandedTickets(string since) =>
        [.. since.Split("; ").SelectMany(c => TicketId().Matches(c).Select(m => m.Value)).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>The test a ticket this filed is for; null for any other ticket.</summary>
    internal static string? TestOf(string summary)
    {
        if (!summary.StartsWith(SummaryPrefix, StringComparison.Ordinal)) return null;
        var end = summary.IndexOf(Separator, SummaryPrefix.Length, StringComparison.Ordinal);
        return end < 0 ? null : summary[SummaryPrefix.Length..end];
    }

    private static string OneLine(string text) => Whitespace().Replace(text.Replace('|', '/'), " ").Trim();

    /// <summary>The solution among a commit's root entries (.slnx before .sln, then by name); null when it has none, which isn't run.</summary>
    internal static string? SolutionIn(IEnumerable<string> rootEntries)
    {
        var names = rootEntries.Where(n => !n.Contains('/') && !n.Contains('\\')).ToList();
        return names.Where(n => n.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase)
            .Concat(names.Where(n => n.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase)).FirstOrDefault();
    }

    /// <summary>Whether every path changed between the two commits is data, docs or markdown.</summary>
    private bool OnlyNonCode(string repo, string from, string to)
    {
        var (code, output) = Git(repo, ["diff", "--name-only", from, to]);
        if (code != 0) return false;
        var paths = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return paths.Length > 0 && paths.All(NonCode);
    }

    internal static bool NonCode(string path) =>
        path.StartsWith("data/", StringComparison.OrdinalIgnoreCase) || path.StartsWith("docs/", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".md", StringComparison.OrdinalIgnoreCase);

    /// <summary>The commits from <paramref name="from"/> (exclusive) to <paramref name="head"/>, newest first: "abc1234 Subject (ID); ...".
    /// Only those that changed code: a database sync or a ticket view (data, docs, markdown) isn't what broke a test.</summary>
    private string Since(string repo, string? from, string head)
    {
        if (from is null) return "";
        var (code, output) = Git(repo, ["log", "--no-merges", "-n", "20", "--format=%h %s", $"{from}..{head}", "--", ".",
            ":(exclude)data", ":(exclude)docs", ":(exclude)*.md"]);
        return code != 0 ? "" : string.Join("; ", output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    /// <summary>Puts the suite's worktree at <paramref name="head"/>, detached, making it the first time; the error, if it couldn't.</summary>
    internal string? Prepare(string repo, string tree, string head)
    {
        if (System.IO.File.Exists(Path.Combine(tree, ".git")) && Git(tree, ["checkout", "--detach", "--force", "-q", head]).Code == 0)
        {
            // Untracked files a test left behind go; ignored ones (bin, obj) stay, so the build is incremental.
            Git(tree, ["clean", "-fdq"]);
            InitSubmodules(tree);
            return null;
        }
        try
        {
            if (Directory.Exists(tree)) Directory.Delete(tree, recursive: true);
            Directory.CreateDirectory(Path.GetDirectoryName(tree)!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return $"couldn't make {tree}: {ex.Message}"; }
        Git(repo, ["worktree", "prune"]);
        var (code, output) = Git(repo, ["worktree", "add", "--detach", tree, head]);
        if (code != 0) return $"git worktree add failed: {output.Trim()}";
        InitSubmodules(tree);
        return null;
    }

    /// <summary>A checkout leaves submodule folders empty, so a repo with submodules fails to build there (MSB3202); best effort,
    /// a repo without any, or a failed update, just carries on (M.ORCH-T1541).</summary>
    private void InitSubmodules(string tree)
    {
        if (System.IO.File.Exists(Path.Combine(tree, ".gitmodules")))
            Git(tree, ["submodule", "update", "--init", "--recursive"]);
    }

    private static string Short(string sha) => sha.Length > 7 ? sha[..7] : sha;

    /// <summary>
    /// <c>dotnet test</c> on <paramref name="solution"/>, read from its TRX results. Build servers are off: one left running
    /// would hold the output pipes open (and the run "timed out"). No results and a failed exit is a build that failed.
    /// </summary>
    internal static SuiteResult Dotnet(IProcessRunner runner, string solution, TimeSpan timeout, TimeSpan? retryDelay = null, int retries = 2, Func<string, int>? endLeftovers = null)
    {
        // A copy that fails because another process holds the file (MSB3027/MSB3021: a leftover testhost, antivirus, an
        // overlapping build) is the machine, not main: retried, and if it persists the run isn't completed, so no
        // "Fails on main: the build" ticket is filed for it (M.ORCH-T600).
        SuiteResult result = null!;
        var tree = Path.GetDirectoryName(Path.GetFullPath(solution))!;
        for (var attempt = 0; attempt <= retries; attempt++)
        {
            if (attempt > 0) Thread.Sleep(retryDelay ?? TimeSpan.FromSeconds(30));
            endLeftovers?.Invoke(tree);
            result = DotnetOnce(runner, solution, timeout);
            if (!(result.Completed && result.Failed.Count == 1 && result.Failed[0].Test == BuildName && IsFileLock(result.Failed[0].Message))) return result;
        }
        return new SuiteResult(false, [], new HashSet<string>(), $"the build couldn't copy a file another process held, after {retries + 1} tries: {result.Failed[0].Message}");
    }

    /// <summary>Whether a build's errors are a file another process holds, not a fault in the code.</summary>
    internal static bool IsFileLock(string errors) =>
        errors.Split("; ").Where(e => e.Contains(": error ", StringComparison.Ordinal)).ToList() is { Count: > 0 } lines && lines.All(IsLockError);

    private static bool IsLockError(string line) =>
        line.Contains("MSB3027", StringComparison.Ordinal) || line.Contains("MSB3021", StringComparison.Ordinal);

    private static SuiteResult DotnetOnce(IProcessRunner runner, string solution, TimeSpan timeout)
    {
        // Beside the worktree (main-tests-results), not in it: the next checkout's clean would take it.
        var tree = Path.GetDirectoryName(Path.GetFullPath(solution))!;
        var results = tree + "-results";
        try
        {
            if (Directory.Exists(results)) Directory.Delete(results, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new SuiteResult(false, [], new HashSet<string>(), $"couldn't clear {results}: {ex.Message}"); }
        ProcessResult r;
        try { r = runner.Run("dotnet", ["test", solution, "--disable-build-servers", "--logger", "trx", "--results-directory", results], timeout); }
        catch (System.ComponentModel.Win32Exception ex) { return new SuiteResult(false, [], new HashSet<string>(), $"couldn't run dotnet: {ex.Message}"); }
        // One that exited with its pipes still held (a lingering testhost) finished: its TRX results stand (bughunt 2026-10-27).
        if (r.StoppedFor is { } why) return new SuiteResult(false, [], new HashSet<string>(), $"it was stopped: {why}");
        if (r.TimedOut && !r.Exited) return new SuiteResult(false, [], new HashSet<string>(), $"it ran past {timeout.TotalMinutes:0} minutes and was stopped");
        var trx = Directory.Exists(results) ? Directory.GetFiles(results, "*.trx", SearchOption.AllDirectories) : [];
        if (trx.Length == 0)
            return r.ExitCode == 0 ? new SuiteResult(true, [], new HashSet<string> { BuildName })
                : new SuiteResult(true, [new Failure(BuildName, BuildErrors(r.Output + "\n" + r.Error))], new HashSet<string>());
        var documents = trx.Select(System.IO.File.ReadAllText).ToList();
        var (failed, passed) = ReadTrx(documents);
        var skipped = SkippedIn(documents);
        // Some projects' results don't make the build good: one that didn't compile (a compiler or MSBuild error) writes no TRX
        // while the rest do, and its tests silently dropped out while an open "the build" ticket was closed as passing.
        var output = r.Output + "\n" + r.Error;
        if (r.ExitCode != 0 && CompileError.IsMatch(output)) failed = [.. failed, new Failure(BuildName, BuildErrors(output))];
        else passed.Add(BuildName);
        return new SuiteResult(true, failed, passed, Skipped: skipped);
    }

    /// <summary>The tests reported skipped (outcome NotExecuted or Inconclusive) across TRX files, each counted once.</summary>
    internal static int SkippedIn(IEnumerable<string> documents)
    {
        var skipped = new HashSet<string>(StringComparer.Ordinal);
        foreach (var text in documents)
        {
            XDocument doc;
            try { doc = XDocument.Parse(text); }
            catch (System.Xml.XmlException) { continue; }
            foreach (var result in doc.Descendants().Where(e => e.Name.LocalName == "UnitTestResult"))
                if ((string?)result.Attribute("outcome") is "NotExecuted" or "Inconclusive")
                    skipped.Add((string?)result.Attribute("testId") ?? (string?)result.Attribute("testName") ?? "");
        }
        return skipped.Count;
    }

    /// <summary>A compiler or MSBuild error line ("error CS0103", "error MSB3073"): a project that didn't build, not a failing test.</summary>
    private static readonly System.Text.RegularExpressions.Regex CompileError = new(@": error (CS|MSB|NETSDK|NU)\d{4}", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>The build's first few errors, else the end of its output.</summary>
    internal static string BuildErrors(string output)
    {
        var errors = output.Split('\n').Select(l => l.Trim()).Where(l => l.Contains(": error ", StringComparison.Ordinal)).Distinct()
            .OrderBy(IsLockError).Take(3).ToList(); // a real error is never crowded out by file-lock noise
        if (errors.Count > 0) return string.Join("; ", errors);
        var tail = output.Trim();
        return tail.Length > 300 ? tail[^300..] : tail;
    }

    /// <summary>The failed tests (by class and name, with their first message line) and the passed ones, across TRX files.</summary>
    internal static (List<Failure> Failed, HashSet<string> Passed) ReadTrx(IEnumerable<string> documents)
    {
        var failed = new List<Failure>();
        var passed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var text in documents)
        {
            XDocument doc;
            try { doc = XDocument.Parse(text); }
            catch (System.Xml.XmlException) { continue; }
            var classes = doc.Descendants().Where(e => e.Name.LocalName == "UnitTest")
                .Select(u => (Id: (string?)u.Attribute("id"), Class: (string?)u.Elements().FirstOrDefault(e => e.Name.LocalName == "TestMethod")?.Attribute("className")))
                .Where(u => u.Id is not null).GroupBy(u => u.Id!).ToDictionary(g => g.Key, g => g.First().Class);
            foreach (var result in doc.Descendants().Where(e => e.Name.LocalName == "UnitTestResult"))
            {
                var test = (string?)result.Attribute("testName") ?? "";
                if ((string?)result.Attribute("testId") is { } id && classes.GetValueOrDefault(id) is { Length: > 0 } cls) test = $"{cls}.{test}";
                switch ((string?)result.Attribute("outcome"))
                {
                    case "Passed":
                        passed.Add(test);
                        break;
                    case "Failed" or "Error" or "Timeout" or "Aborted":
                        var message = result.Descendants().FirstOrDefault(e => e.Name.LocalName == "Message")?.Value ?? "";
                        failed.Add(new Failure(test, message.Trim()));
                        break;
                }
            }
        }
        // A test that failed in one file and passed in another (two target frameworks) still fails.
        passed.ExceptWith(failed.Select(f => f.Test));
        return ([.. failed.DistinctBy(f => f.Test)], passed);
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"\b[0-9a-f]{7,40}\b", RegexOptions.IgnoreCase)]
    private static partial Regex CommitHash();

    [GeneratedRegex(@"\b(?:[A-Z]\.)?[A-Z][A-Z0-9]*-T\d+\b")]
    private static partial Regex TicketId();
}
