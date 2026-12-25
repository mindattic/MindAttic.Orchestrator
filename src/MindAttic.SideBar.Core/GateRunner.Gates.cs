using MindAttic.SideBar.Release;
using MindAttic.SideBar.Scheduling;
using MindAttic.SideBar.Settings;
using MindAttic.Tickets.Data;
using Serilog.Events;

namespace MindAttic.SideBar;

// What each gate does with its step. A gate's own fields are touched only by its own steps, one at a time; what another gate
// reads of it is a volatile flag or the running suite's name.
public sealed partial class GateRunner
{
    /// <summary>Why the main-line tests hold while <see cref="OrchestratorSettings.MainTestsEnabled"/> is off (M.ORCH-T4325).</summary>
    private const string MainTestsOffReason = "main tests are off by setting (MainTestsEnabled)";

    private const string SuiteRunningReason = "a main-line suite is running";

    private readonly Lane mainLane, milestoneLane, featureLane, releaseLane, branchLane, auditLane, crossReviewLane;
    private readonly Lane[] lanes;

    internal IReadOnlyList<Lane> Lanes => lanes;

    private readonly MainlineTests mainTests;
    private readonly FeatureGate featureGate;
    private readonly ReleaseGateRunner releaseGate;
    private readonly BranchBuilds branchBuilds;
    private readonly BranchMerges branchMerges;
    private readonly MilestoneAcceptance milestoneChecks;
    private readonly MilestoneForecasts milestoneForecasts;
    private readonly MilestoneStewards milestoneStewards;
    private readonly CrossReviews crossReviews;

    /// <summary>The settings of the last pass, for the holds read while a step runs.</summary>
    private volatile OrchestratorSettings current = new();

    /// <summary>Whether MainTestsEnabled was off at the last pass: read by the suites' hold, which stops a bisect under way before
    /// its next step, and said in the log once each time it changes.</summary>
    private volatile bool mainTestsOff;

    /// <summary>Whether a main-line suite ran at the end of the main-line tests' last step.</summary>
    private volatile bool suiteRunning;

    private DateTime milestonesCheckedUtc = DateTime.MinValue, milestonesForecastUtc = DateTime.MinValue, auditTriedUtc = DateTime.MinValue;

    /// <summary>Why no heavy work may start on this machine now, or null: memory is read afresh (the tick's reading may be minutes
    /// old), the disk as the tick last judged it, since judging it may run a cleanup the tick would then wait for. A test's stands in.</summary>
    internal Func<OrchestratorSettings, string?> MachineHeld { get; init; } = s =>
    {
        Activity.NodeAdmission.Observe(s, DateTime.UtcNow);
        return Daemon.MachineHeld();
    };

    /// <summary>The gates of the workspace in <paramref name="store"/>, said through <paramref name="say"/>, a pass every <paramref name="interval"/>.</summary>
    public GateRunner(JsonStore store, Action<LogEventLevel, string, Exception?> say, TimeSpan interval)
    {
        (this.store, this.say, this.interval) = (store, say, interval);
        lease = new DispatchLease(store.Directory, LeaseName, store.Db);

        // Taken by the main-line tests and the feature gate from reading whether the other runs until their own run is recorded
        // (M.ORCH-T3012), so their suites run one at a time even when a slow step lets the two gates' steps overlap.
        var suiteStart = new object();
        // Each repo's full suite on its main line after a landing, with no LLM (M.ORCH-T561). One suite at a time, and none while RAM
        // is short (M.ORCH-T1496) or the disk is under its floor (M.ORCH-T1679): each is a whole dotnet test of several GB, in its
        // own worktree.
        mainTests = new MainlineTests(store)
        {
            MaxRunning = 1,
            Held = () => (mainTestsOff ? MainTestsOffReason : null) ?? MachineHeld(current)
                ?? (featureGate?.Running is { } gated ? $"the feature gate is running {gated}'s suite" : null),
            StartLock = suiteStart, Spawn = Spawn, SpawnBisect = Spawn,
        };
        featureGate = new FeatureGate(store)
        {
            Held = () => MachineHeld(current) ?? (mainTests.Running.Count > 0 ? SuiteRunningReason : null),
            StartLock = suiteStart, Spawn = Spawn,
        };
        releaseGate = new ReleaseGateRunner(store) { Held = () => NotOurs() ?? MachineHeld(current) ?? SuiteHeld(), Spawn = Spawn };
        // The remote host's work-branch builds (M.ORCH-T1501), off unless RemoteBranchBuilds, and their merge into main once a
        // local test run signs one off (M.ORCH-T1636).
        branchBuilds = new BranchBuilds(store) { Held = () => MachineHeld(current), Spawn = Spawn };
        branchMerges = new BranchMerges(store) { Spawn = Spawn };
        // Its builds run inside its step, so it asks before each whether this is still the daemon to make them.
        milestoneChecks = new MilestoneAcceptance(store)
        {
            Held = () => NotOurs() ?? MachineHeld(current) ?? SuiteHeld()
                ?? MilestoneAcceptance.HeavyHeld(store.Db, current.HeavyProcessLimit, current.HeavyProcessGraceSeconds, DateTime.UtcNow),
        };
        milestoneForecasts = new MilestoneForecasts(store);
        milestoneStewards = new MilestoneStewards(store);
        crossReviews = new CrossReviews(store) { Spawn = Spawn };

        mainLane = new("main-line tests", waited: true) { Doing = () => Names([.. mainTests.Running, .. mainTests.Bisecting.Select(r => $"{r} (bisect)")]) };
        milestoneLane = new("milestone checks", waited: false);
        featureLane = new("feature gate", waited: true) { Doing = () => featureGate.Running };
        releaseLane = new("release gate", waited: true) { Doing = () => releaseGate.Running ? "the candidate's Release build" : null };
        branchLane = new("branch builds", waited: true) { Doing = () => Names([.. branchBuilds.Running, .. branchMerges.Running ? ["merges"] : Array.Empty<string>()]) };
        auditLane = new("audit", waited: false);
        crossReviewLane = new("cross reviews", waited: false) { Doing = () => crossReviews.Running };
        lanes = [mainLane, milestoneLane, featureLane, releaseLane, branchLane, auditLane, crossReviewLane];
    }

    private static string? Names(IReadOnlyCollection<string> names) => names.Count == 0 ? null : string.Join(", ", names);

    private string? NotOurs() => MayStart() ? null : "this daemon doesn't hold the gates' lease, or is stopping";

    /// <summary>Why a heavy build waits for the main-line suites: one runs, or their step outlasted its wait and may be starting one.</summary>
    private string? SuiteHeld() => suiteRunning ? SuiteRunningReason : mainLane.Late ? "the main-line tests' step hasn't ended" : null;

    /// <summary>One pass over the gates. Finished runs are reported whoever holds the lease; only its holder starts new ones.</summary>
    private void Pass(Input now, OrchestratorSettings s)
    {
        current = s;
        LetGoIfHung(DateTime.UtcNow);
        var root = now.Options.WorkspaceRoot;
        var repos = now.Snapshot.Repos.Where(r => r.Path.Length > 0 && !r.Name.StartsWith('('))
            .GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).Select(g => (Name: g.Key, g.First().Path)).ToList();
        TicketsDb? Open() => TicketsDb.OpenIfMigrated(root);

        Step(mainLane, () => RunMainlineTests(repos, Open, s));
        Step(milestoneLane, () => RunMilestoneChecks(repos, Open, s, root));
        Step(featureLane, () => RunFeatureGate(repos, Open, s));
        Step(releaseLane, () => RunReleaseGate(s, root));
        Step(branchLane, () => RunBranchBuilds(repos, s, root));
        Step(auditLane, () => RunAuditIfDue(now.Options, s));
        Step(crossReviewLane, () => RunCrossReviews(repos, Open, now.Snapshot, s));
        SaveStatus();
    }

    private void Say(bool warn, string text) => say(warn ? LogEventLevel.Warning : LogEventLevel.Information, text, null);

    /// <summary>
    /// Starts each repo's full suite on its main line once something landed there, and reports the runs that finished, failing
    /// tests filed as fix tickets (<see cref="MainlineTests"/>).
    /// </summary>
    private void RunMainlineTests(IReadOnlyList<(string Name, string Path)> repos, Func<TicketsDb?> open, OrchestratorSettings s)
    {
        if (mainTestsOff != !s.MainTestsEnabled)
        {
            mainTestsOff = !s.MainTestsEnabled;
            Say(false, mainTestsOff
                ? "main tests: off by setting (MainTestsEnabled): no main-line suite, bisect or feature gate run starts; a run in flight finishes and finished runs are still reported"
                : "main tests: on again by setting (MainTestsEnabled); suites due start again");
        }
        mainTests.LockRetries = (int)Math.Clamp(s.MainTestsLockRetries, 0, 10);
        mainTests.LockRetryDelay = OrchestratorSettings.SecondsSpan(s.MainTestsLockRetrySeconds, 0);
        mainTests.Timeout = MainlineTests.TimeoutOf(s);
        mainTests.Runner = MainlineTests.RunnerOf(s);
        mainTests.BisectMaxSteps = MainlineTests.BisectMaxStepsOf(s);
        mainTests.BisectTimeout = MainlineTests.BisectTimeoutOf(s);
        try
        {
            foreach (var line in mainTests.Tick(repos, s.WorktreeRoot, open, DateTime.UtcNow, s.MainTestsEnabled && MayStart())) Say(line.Warn, line.Text);
        }
        finally { suiteRunning = mainTests.Running.Count > 0; }
    }

    /// <summary>
    /// The active and accepting milestones' build and exists checks (M.ORCH-T1684), at the main-line suites' cadence
    /// (<see cref="MainlineTests.CheckEvery"/>): with no such milestone it's one read of the ticket database. A build starts only
    /// while the machine isn't held (memory, disk), no main-line suite runs and the heavy-process lease is free. Once every
    /// <see cref="MilestoneForecasts.Every"/> the same step also works out and records each one's forecast (M.ORCH-T1688), and
    /// then lets the steward look (M.ORCH-T1686), which acts on a milestone at most once every <see cref="MilestoneStewards.Every"/>.
    /// </summary>
    private void RunMilestoneChecks(IReadOnlyList<(string Name, string Path)> repos, Func<TicketsDb?> open, OrchestratorSettings s, string root)
    {
        var now = DateTime.UtcNow;
        if (now - milestonesCheckedUtc < MainlineTests.CheckEvery || !MayStart()) return;
        milestonesCheckedUtc = now;
        var paths = repos.ToDictionary(r => r.Name, r => r.Path, StringComparer.OrdinalIgnoreCase);
        milestoneChecks.RepoPath = name => paths.GetValueOrDefault(name);
        milestoneChecks.WorkspaceRoot = root;
        milestoneChecks.WorktreeRoot = s.WorktreeRoot;
        milestoneChecks.Timeout = MilestoneAcceptance.TimeoutOf(s);
        var forecastDue = now - milestonesForecastUtc >= MilestoneForecasts.Every;
        if (forecastDue) milestonesForecastUtc = now;
        foreach (var line in milestoneChecks.RunDue(open)) Say(line.Warn, line.Text);
        // The checks can take many minutes of builds: what follows is left to the next daemon when the lease went meanwhile.
        if (!forecastDue || !MayStart()) return;
        foreach (var line in milestoneForecasts.RecordDue(open, DateTime.UtcNow)) Say(line.Warn, line.Text);
        foreach (var line in milestoneStewards.RunDue(open, DateTime.UtcNow)) Say(line.Warn, line.Text);
    }

    /// <summary>
    /// The feature test gate (M.ORCH-T2398): an owner-assigned branch whose tasks are all done gets its repo's full suite on main,
    /// no LLM, never while a main-line suite runs or the machine is held.
    /// </summary>
    private void RunFeatureGate(IReadOnlyList<(string Name, string Path)> repos, Func<TicketsDb?> open, OrchestratorSettings s)
    {
        featureGate.Timeout = OrchestratorSettings.MinutesSpan(s.FeatureGateTimeoutMinutes, MainlineTests.SuiteTimeout);
        featureGate.Runner = MainlineTests.RunnerOf(s);
        featureGate.CheckEvery = OrchestratorSettings.SecondsSpan(s.FeatureGateCheckSeconds, 5);
        featureGate.LockRetries = (int)Math.Clamp(s.MainTestsLockRetries, 0, 10);
        featureGate.LockRetryDelay = OrchestratorSettings.SecondsSpan(s.MainTestsLockRetrySeconds, 0);
        foreach (var line in featureGate.Tick(repos, s.WorktreeRoot, open, DateTime.UtcNow, s.MainTestsEnabled && MayStart())) Say(line.Warn, line.Text);
    }

    /// <summary>
    /// The release gate's steps 2 and 3 (M.ORCH-T2753): once per new candidate set, a clean Release build of every core app at
    /// its candidate commit and the schema checks, no LLM, never while a main-line suite runs or the machine is held.
    /// </summary>
    private void RunReleaseGate(OrchestratorSettings s, string root)
    {
        releaseGate.Timeout = MainlineTests.TimeoutOf(s);
        foreach (var line in releaseGate.Tick(root, s.WorktreeRoot, DateTime.UtcNow, MayStart())) Say(line.Warn, line.Text);
    }

    /// <summary>
    /// Builds each repo's <c>origin/work/*</c> branches that moved, each in its own worktree, and records the builds that
    /// finished (<see cref="BranchBuilds"/>, M.ORCH-T1501), then merges the ones a local test run signed off into main
    /// (<see cref="BranchMerges"/>, M.ORCH-T1636), which is where a branch's ticket is closed (M.ORCH-T1661). Off (the default):
    /// nothing; turned off mid-build, the builds running are still recorded, none start.
    /// </summary>
    private void RunBranchBuilds(IReadOnlyList<(string Name, string Path)> repos, OrchestratorSettings s, string root)
    {
        if (!s.RemoteBranchBuilds && branchBuilds.Running.Count == 0 && !branchMerges.Running) return;
        branchBuilds.MaxRunning = (int)Math.Clamp(double.IsFinite(s.BranchBuildsMaxRunning) ? s.BranchBuildsMaxRunning : 1, 1, 32);
        branchBuilds.Timeout = OrchestratorSettings.SecondsSpan(s.BranchBuildsTimeoutMinutes * 60, 60);
        branchBuilds.CheckEvery = branchMerges.CheckEvery = OrchestratorSettings.SecondsSpan(s.BranchBuildsCheckSeconds, 5);
        branchMerges.WorkspaceRoot = root;
        foreach (var line in branchBuilds.Tick(repos, s.WorktreeRoot, DateTime.UtcNow, s.RemoteBranchBuilds && MayStart())) Say(line.Warn, line.Text);
        foreach (var line in branchMerges.Tick(repos, s.WorktreeRoot, DateTime.UtcNow, s.RemoteBranchBuilds && MayStart())) Say(line.Warn, line.Text);
    }

    /// <summary>The other vendor's review of each ticket that closes (M.ORCH-T5636), while CrossReviewOnClose is on. It waits on a
    /// model, not this machine, so no memory or disk hold applies.</summary>
    private void RunCrossReviews(IReadOnlyList<(string Name, string Path)> repos, Func<TicketsDb?> open, Snapshot snapshot, OrchestratorSettings s)
    {
        foreach (var line in crossReviews.Tick(repos, open, snapshot, s, DateTime.UtcNow, MayStart())) Say(line.Warn, line.Text);
    }

    /// <summary>
    /// The scheduled audit: when the last one is older than <see cref="OrchestratorSettings.AuditEveryHours"/>, run it and report
    /// what's new. Under the gates' lease, not the git-chores one: it only reads files, so it can't collide with
    /// <see cref="DataSync"/>'s commits, and neither service ever waits for the other's lease.
    /// </summary>
    private void RunAuditIfDue(OrchestratorOptions options, OrchestratorSettings s)
    {
        if (s.AuditEveryHours <= 0 || !MayStart()) return;
        // Capped at a century: a huge value typed to mean "never" overflowed.
        var every = TimeSpan.FromHours(Math.Min(s.AuditEveryHours, 36_525 * 24));
        // A run whose save failed isn't retried every pass (it scans the whole workspace): it's said, and tried again when the
        // next one is due.
        if (DateTime.UtcNow - auditTriedUtc < every) return;
        var runner = new Audit.AuditRunner(options, store);
        // A failed read isn't "no audit yet": running now would diff against nothing and hide what's new, so wait for a readable one.
        if (!runner.TryLatest(out var before)) return;
        if (before is not null && DateTime.UtcNow - before.RanUtc < every) return;
        auditTriedUtc = DateTime.UtcNow;
        Audit.AuditReport after;
        try { after = runner.Run(stop.Token); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Say(true, $"audit: couldn't save it (trying again in {s.AuditEveryHours}h): {ex.Message}");
            return;
        }
        var news = Audit.AuditNews.Between(before, after);
        if (news.Any)
        {
            Say(true, $"audit: {news}");
            Alert?.Invoke("Audit found something new", news.ToString());
        }
        else Say(false, $"audit: nothing new ({after.Drift.Count} drifted files, {after.Duplicates.Count} duplicate groups, {after.Took.TotalSeconds:0}s)");
    }
}
