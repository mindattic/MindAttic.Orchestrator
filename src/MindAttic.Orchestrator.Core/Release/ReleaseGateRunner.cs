using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Release;

/// <summary>
/// The daemon's side of the release gate (M.ORCH-T2753). Every <see cref="CheckEvery"/> the holder of the main-line suites'
/// lease resolves the candidate (step 1, <see cref="ReleaseGate.Candidate"/>) and, once per new candidate set, runs steps 2
/// and 3 in the background, no LLM: a clean Release build of each core app's solution at its candidate commit, in a detached
/// worktree of its own beside main-tests (<c>WorktreeRoot\&lt;app&gt;\</c><see cref="WorktreeName"/>, checked out and cleaned
/// of everything untracked or ignored each run), then the schema checks. A candidate that changed while they ran discards the
/// result; the next check starts them for the new set. Never while a main-line suite runs or the machine is held.
/// </summary>
public sealed class ReleaseGateRunner(JsonStore store)
{
    /// <summary>The worktree under <c>WorktreeRoot\&lt;app&gt;</c> each Release build runs in; a daemon tree the sweep leaves.</summary>
    public const string WorktreeName = "release-build";

    /// <summary>The outcome of one run of steps 2 and 3: the candidate set it ran for, and each app's and each check's failure (null: passed).</summary>
    public sealed record Outcome(IReadOnlyDictionary<string, string> For, IReadOnlyList<string?> Build, IReadOnlyList<string?> Schema);

    internal Func<string, string[], (int Code, string Output)> Git { get; init; } = (repo, args) => Dispatcher.Git(repo, args);
    internal Func<string, string> MainlineOf { get; init; } = Dispatcher.Mainline;

    /// <summary>Builds the solution at the given path Release; a test's stands in for <c>dotnet build</c>.</summary>
    internal Func<string, ProcessResult>? BuildSolution { get; init; }

    /// <summary>Step 3's checks; a test's stands in for running the two CLIs.</summary>
    internal Func<string?[]>? SchemaChecks { get; init; }

    /// <summary>Where a run goes: its own long-running task; a test's runs it inline.</summary>
    internal Func<Func<Outcome>, Task<Outcome>> Spawn { get; init; } =
        work => Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    /// <summary>Why steps 2 and 3 may not start now (a main-line suite running, RAM or disk short); null lets them. A held run
    /// stays due and starts at a later check.</summary>
    internal Func<string?> Held { get; init; } = () => null;

    /// <summary>How long one app's Release build may run (the main-line suite's limit, a Vault setting; the daemon sets it before each tick).</summary>
    internal TimeSpan Timeout { get; set; } = MainlineTests.SuiteTimeout;

    internal TimeSpan CheckEvery { get; init; } = MainlineTests.CheckEvery;

    internal IReadOnlyList<string> Apps { get; init; } = MeshBuildReport.CoreApps;

    private Task<Outcome>? running;
    private IReadOnlyDictionary<string, string>? runningFor;
    private DateTime checkedUtc = DateTime.MinValue;
    private string? heldSaid;

    /// <summary>Whether steps 2 and 3 are running now.</summary>
    public bool Running => running is not null;

    /// <summary>
    /// Records a finished run (whoever holds the lease) and, every <see cref="CheckEvery"/> when <paramref name="mayStart"/>,
    /// records the candidate and starts steps 2 and 3 when they're due for it. Each core app's checkout is
    /// <c><paramref name="workspaceRoot"/>\&lt;app&gt;</c>.
    /// </summary>
    public IReadOnlyList<MainlineTests.Line> Tick(string workspaceRoot, string worktreeRoot, DateTime nowUtc, bool mayStart)
    {
        var lines = new List<MainlineTests.Line>();
        if (running is { IsCompleted: true } done)
        {
            var ranFor = runningFor!;
            var outcome = done.IsCompletedSuccessfully ? done.Result
                : new Outcome(ranFor, [$"the run failed: {done.Exception?.GetBaseException().Message ?? "it was cancelled"}"], []);
            var kept = false;
            store.Update<ReleaseGate>(ReleaseGate.StateName, g =>
            {
                kept = g.RecordRun(ranFor, ReleaseGate.BuildStep, outcome.Build, nowUtc);
                if (kept && outcome.Schema.Count > 0) g.RecordRun(ranFor, ReleaseGate.SchemaStep, outcome.Schema, nowUtc);
            });
            // Let go only once recorded: a failed save throws out of the tick and keeps it for the next one.
            running = null;
            runningFor = null;
            lines.Add(Report(outcome, kept));
        }
        if (!mayStart || running is not null || nowUtc - checkedUtc < CheckEvery) return lines;
        checkedUtc = nowUtc;

        if (!store.TryLoad<Dictionary<string, MainlineTests.RepoState>>(MainlineTests.StateName, out var suites)) return lines;
        var resolution = ReleaseGate.Candidate(suites, Apps, (app, commit) => OnOrigin(Path.Combine(workspaceRoot, app), commit));
        var loaded = store.TryLoad<ReleaseGate>(ReleaseGate.StateName, out var current);
        if (loaded && current.Settled(resolution)) return lines;
        if (Held() is { } held)
        {
            // Recorded, not started: the candidate shows; steps 2 and 3 start once the hold lets go.
            if (!(loaded && current.Settled(resolution, started: false)))
                store.Update<ReleaseGate>(ReleaseGate.StateName, g => g.Record(resolution, nowUtc));
            if (resolution.Passed && heldSaid is null) lines.Add(new MainlineTests.Line(false, $"release gate: holding the candidate's Release build: {held}"));
            heldSaid = resolution.Passed ? held : null;
            return lines;
        }
        heldSaid = null;
        IReadOnlyDictionary<string, string>? due = null;
        store.Update<ReleaseGate>(ReleaseGate.StateName, g =>
        {
            g.Record(resolution, nowUtc);
            due = g.TakeDue();
        });
        if (due is null) return lines;
        runningFor = due;
        running = Spawn(() => Run(due, workspaceRoot, worktreeRoot));
        lines.Add(new MainlineTests.Line(false, $"release gate: building the candidate Release ({Describe(due)}), then the schema checks"));
        return lines;
    }

    private static MainlineTests.Line Report(Outcome o, bool kept)
    {
        if (!kept) return new MainlineTests.Line(false, $"release gate: the candidate changed while its build ran ({Describe(o.For)}); that result is discarded");
        var failures = o.Build.Concat(o.Schema).Where(f => f is { Length: > 0 }).ToList();
        return failures.Count == 0 ? new MainlineTests.Line(false, $"release gate: build ok and schema ok for {Describe(o.For)}")
            : new MainlineTests.Line(true, $"release gate: {string.Join("; ", failures)}");
    }

    private static string Describe(IReadOnlyDictionary<string, string> commits) =>
        string.Join(", ", commits.Select(c => $"{c.Key.Replace("MindAttic.", "")} {(c.Value.Length > 7 ? c.Value[..7] : c.Value)}"));

    /// <summary>Steps 2 and 3 for <paramref name="commits"/>: each app built in turn (core-app order), then the schema checks.</summary>
    internal Outcome Run(IReadOnlyDictionary<string, string> commits, string workspaceRoot, string worktreeRoot)
    {
        var build = new List<string?>();
        foreach (var app in Apps.Where(commits.ContainsKey).Concat(commits.Keys.Where(k => !Apps.Contains(k, StringComparer.OrdinalIgnoreCase))))
            build.Add(BuildApp(app, commits[app], Path.Combine(workspaceRoot, app), Path.Combine(worktreeRoot, app, WorktreeName)));
        var schema = (SchemaChecks ?? DefaultSchemaChecks)();
        return new Outcome(commits, build, schema);
    }

    /// <summary>One app's clean Release build at <paramref name="commit"/>: its root solution, every project in it.</summary>
    internal string? BuildApp(string app, string commit, string repo, string tree)
    {
        var at = $"{app} at {(commit.Length > 7 ? commit[..7] : commit)}";
        var (listed, tracked) = Git(repo, ["ls-tree", "--name-only", commit]);
        if (listed != 0) return $"{at}: couldn't read the commit: {tracked.Trim()}";
        if (MainlineTests.SolutionIn(tracked.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) is not { } solution)
            return $"{at}: no solution at its root to build";
        if (Prepare(repo, tree, commit) is { } error) return $"{at}: {error}";
        var r = (BuildSolution ?? DefaultBuild)(Path.Combine(tree, solution));
        return ReleaseGate.BuildFailure(app, commit, r, Timeout);
    }

    private ProcessResult DefaultBuild(string solution)
    {
        MainlineTests.EndLeftoverProcesses(Path.GetDirectoryName(Path.GetFullPath(solution))!);
        try { return ProcessRunner.Contained.Run("dotnet", ["build", solution, "-c", "Release", "--disable-build-servers", "-nologo"], Timeout); }
        catch (System.ComponentModel.Win32Exception ex) { return new ProcessResult(-1, "", $"couldn't run dotnet: {ex.Message}", false) { Exited = true }; }
    }

    /// <summary>Puts the build's worktree at <paramref name="commit"/>, detached and clean (nothing untracked or ignored left, so
    /// no bin or obj from an earlier build), making it the first time; the error, if it couldn't.</summary>
    internal string? Prepare(string repo, string tree, string commit)
    {
        if (File.Exists(Path.Combine(tree, ".git")) && Git(tree, ["checkout", "--detach", "--force", "-q", commit]).Code == 0)
        {
            var (cleaned, output) = Git(tree, ["clean", "-ffdxq"]);
            if (cleaned != 0) return $"couldn't clean {tree}: {output.Trim()}";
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
        var (code, added) = Git(repo, ["worktree", "add", "--detach", tree, commit]);
        if (code != 0) return $"git worktree add failed: {added.Trim()}";
        InitSubmodules(tree);
        return null;
    }

    private void InitSubmodules(string tree)
    {
        if (File.Exists(Path.Combine(tree, ".gitmodules")))
            Git(tree, ["submodule", "update", "--init", "--recursive"]);
    }

    /// <summary>Whether <paramref name="commit"/> is on the checkout's origin main line (the daemon's fetches keep it current); null when git couldn't say.</summary>
    private bool? OnOrigin(string checkout, string commit)
    {
        if (!Directory.Exists(checkout)) return null;
        return Git(checkout, ["merge-base", "--is-ancestor", commit, "origin/" + MainlineOf(checkout)]).Code switch { 0 => true, 1 => false, _ => null };
    }

    private static string?[] DefaultSchemaChecks() => RunSchemaChecks(ProcessRunner.Default, BranchQueue.OrchestratorExe() ?? "orchestrator");

    /// <summary>
    /// Step 3's two checks (M.ORCH-T2754), each a failure reason or null when it passed: <paramref name="orchestratorExe"/>'s
    /// <c>mesh schema --check</c> and the tickets CLI on PATH's <c>db schema --check</c>, each given two minutes.
    /// </summary>
    public static string?[] RunSchemaChecks(IProcessRunner runner, string orchestratorExe)
    {
        var mesh = Check(runner, orchestratorExe, ["mesh", "schema", "--check"]);
        var tickets = Check(runner, "tickets", ["db", "schema", "--check"]);
        return [ReleaseGate.SchemaCheckFailure(ReleaseGate.MeshSchemaCheck, mesh.Code, mesh.Output),
                ReleaseGate.SchemaCheckFailure(ReleaseGate.TicketsSchemaCheck, tickets.Code, tickets.Output)];
    }

    private static (int Code, string Output) Check(IProcessRunner runner, string file, string[] args)
    {
        try
        {
            var r = runner.Run(file, args, TimeSpan.FromMinutes(2));
            if (r.TimedOut && !r.Exited) return (-1, "timed out after 2 min");
            return (r.ExitCode, (r.Output + "\n" + r.Error).Trim());
        }
        catch (System.ComponentModel.Win32Exception ex) { return (-1, $"{file}: {ex.Message}"); }
    }
}
