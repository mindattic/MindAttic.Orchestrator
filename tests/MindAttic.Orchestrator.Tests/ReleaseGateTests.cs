using MindAttic.Orchestrator;
using MindAttic.Orchestrator.Release;
using MindAttic.Orchestrator.Scheduling;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2752: the release gate's candidate is each core app's exact green commit, or the app that has none, named.</summary>
public sealed class ReleaseGateTests
{
    private static readonly DateTime Now = new(2026, 12, 4, 18, 0, 0, DateTimeKind.Utc);
    private static readonly string[] Apps = ["MindAttic.Vault", "MindAttic.Tickets"];

    private static MainlineTests.RepoState Green(string sha, int skipped = 0) =>
        new() { Tested = sha, Green = sha, GreenAt = Now.AddHours(-3), GreenSkipped = skipped };

    private static ReleaseGate.Resolution Resolve(Dictionary<string, MainlineTests.RepoState> suites, Func<string, string, bool?>? onOrigin = null) =>
        ReleaseGate.Candidate(suites, Apps, onOrigin ?? ((_, _) => true));

    [Test]
    public void Every_app_green_on_its_last_tested_commit_is_the_candidate()
    {
        var r = Resolve(new() { ["mindattic.vault"] = Green("aaaaaaa1"), ["MindAttic.Tickets"] = Green("bbbbbbb1") });
        Assert.That(r.Passed, Is.True);
        Assert.That(r.Greens.Select(g => (g.App, g.Commit)), Is.EqualTo(new[] { ("MindAttic.Vault", "aaaaaaa1"), ("MindAttic.Tickets", "bbbbbbb1") }));
        Assert.That(r.Greens[0].GreenAt, Is.EqualTo(Now.AddHours(-3)));
    }

    [Test]
    public void A_red_head_after_the_green_one_offers_nothing_and_names_the_app()
    {
        var r = Resolve(new() { ["MindAttic.Vault"] = new() { Tested = "aaaaaaa2", Green = "aaaaaaa1" }, ["MindAttic.Tickets"] = Green("bbbbbbb1") });
        Assert.That(r.Passed, Is.False);
        Assert.That(r.Failures.Single(), Does.StartWith("MindAttic.Vault: its full suite failed at aaaaaaa"));
        Assert.That(r.Greens.Select(g => g.App), Is.EqualTo(new[] { "MindAttic.Tickets" }));
    }

    [Test]
    public void Untested_never_green_given_up_and_missing_apps_each_fail()
    {
        Assert.That(Resolve(new() { ["MindAttic.Tickets"] = Green("b") }).Failures.Single(), Is.EqualTo("MindAttic.Vault: the daemon hasn't tested its main line yet"));
        Assert.That(Resolve(new() { ["MindAttic.Vault"] = new(), ["MindAttic.Tickets"] = Green("b") }).Failures.Single(), Does.Contain("hasn't tested"));
        Assert.That(Resolve(new() { ["MindAttic.Vault"] = new() { Tested = "a1" }, ["MindAttic.Tickets"] = Green("b") }).Failures.Single(), Does.Contain("never passed"));
        Assert.That(Resolve(new() { ["MindAttic.Vault"] = new() { Tested = "a2", Green = "a1", GaveUp = true }, ["MindAttic.Tickets"] = Green("b") }).Failures.Single(),
            Does.Contain("never completed (given up on)"));
    }

    [Test]
    public void A_green_run_that_skipped_tests_is_not_offered()
    {
        var r = Resolve(new() { ["MindAttic.Vault"] = Green("aaaaaaa1", skipped: 2), ["MindAttic.Tickets"] = Green("b") });
        Assert.That(r.Failures.Single(), Is.EqualTo("MindAttic.Vault: 2 test(s) skipped at aaaaaaa"));
    }

    [Test]
    public void A_commit_not_on_origin_main_or_unknown_there_fails()
    {
        var suites = new Dictionary<string, MainlineTests.RepoState> { ["MindAttic.Vault"] = Green("aaaaaaa1"), ["MindAttic.Tickets"] = Green("bbbbbbb1") };
        Assert.That(Resolve(suites, (app, _) => app != "MindAttic.Vault").Failures.Single(), Is.EqualTo("MindAttic.Vault: aaaaaaa isn't on origin/main"));
        Assert.That(Resolve(suites, (app, _) => app == "MindAttic.Vault" ? null : true).Failures.Single(), Does.Contain("couldn't check aaaaaaa"));
    }

    [Test]
    public void Recording_sets_the_candidate_and_a_changed_candidate_clears_later_steps()
    {
        var gate = new ReleaseGate();
        var suites = new Dictionary<string, MainlineTests.RepoState> { ["MindAttic.Vault"] = Green("a1"), ["MindAttic.Tickets"] = Green("b1") };
        gate.Record(Resolve(suites), Now);
        gate.Steps["build"] = new ReleaseGate.StepState { Status = ReleaseGate.Pass, At = Now };
        gate.Record(Resolve(suites), Now.AddMinutes(1));
        Assert.That(gate.Steps.Keys, Is.EquivalentTo(new[] { ReleaseGate.GreenStep, "build" }), "same candidate: later steps stand");
        Assert.That(gate.Candidates["MindAttic.Vault"].Commit, Is.EqualTo("a1"));

        suites["MindAttic.Vault"] = Green("a2");
        gate.Record(Resolve(suites), Now.AddMinutes(2));
        Assert.That(gate.Steps.Keys, Is.EqualTo(new[] { ReleaseGate.GreenStep }), "a new candidate starts the later steps over");

        suites["MindAttic.Vault"] = new() { Tested = "a3", Green = "a2" };
        gate.Record(Resolve(suites), Now.AddMinutes(3));
        Assert.That(gate.Candidates, Is.Empty);
        Assert.That((gate.Steps[ReleaseGate.GreenStep].Status, gate.Steps[ReleaseGate.GreenStep].At), Is.EqualTo((ReleaseGate.Fail, Now.AddMinutes(3))));
        Assert.That(gate.Steps[ReleaseGate.GreenStep].Reason, Does.StartWith("MindAttic.Vault:"));
    }

    [Test]
    public void Schema_checks_pass_only_on_exit_zero_and_name_why_otherwise()
    {
        const string mesh = ReleaseGate.MeshSchemaCheck, tickets = ReleaseGate.TicketsSchemaCheck;
        Assert.That(ReleaseGate.SchemaCheckFailure(mesh, 0, "Schema version 6, this login holds data rights only."), Is.Null);
        Assert.That(ReleaseGate.SchemaCheckFailure(tickets, 0, ""), Is.Null);
        Assert.That(ReleaseGate.SchemaCheckFailure(mesh, 2, "The schema is version 5; this build needs 6.\n"),
            Is.EqualTo($"{mesh}: owner step due: The schema is version 5; this build needs 6."));
        Assert.That(ReleaseGate.SchemaCheckFailure(tickets, 2, "This machine's login is db_owner; node logins get data rights only."),
            Does.StartWith($"{tickets}: owner step due: ").And.Contain("db_owner"));
        Assert.That(ReleaseGate.SchemaCheckFailure(tickets, 3, "The ticket database didn't answer: timeout\r\n  more"),
            Is.EqualTo($"{tickets}: the shared database didn't answer: The ticket database didn't answer: timeout more"));
        Assert.That(ReleaseGate.SchemaCheckFailure(mesh, 1, "This machine isn't in a mesh."), Is.EqualTo($"{mesh}: not configured here: This machine isn't in a mesh."));
        Assert.That(ReleaseGate.SchemaCheckFailure(mesh, -1, "timed out after 2 min"), Is.EqualTo($"{mesh}: exited -1: timed out after 2 min"));
        Assert.That(ReleaseGate.SchemaCheckFailure(mesh, 5, null), Is.EqualTo($"{mesh}: exited 5"));
        Assert.That(ReleaseGate.SchemaCheckFailure(mesh, 2, new string('x', 500))!.Length, Is.LessThan(400), "long output is cut");
    }

    [Test]
    public void A_tickets_cli_without_the_schema_check_is_missing()
    {
        Assert.That(ReleaseGate.SchemaCheckFailure(ReleaseGate.TicketsSchemaCheck, -1, "Error: Unknown command 'schema'."), Is.EqualTo(ReleaseGate.TicketsCheckMissing));
        Assert.That(ReleaseGate.SchemaCheckFailure(ReleaseGate.TicketsSchemaCheck, 255, "Error: Unknown option 'check'."), Is.EqualTo(ReleaseGate.TicketsCheckMissing));
        Assert.That(ReleaseGate.SchemaCheckFailure(ReleaseGate.MeshSchemaCheck, -1, "Error: Unknown command 'schema'."), Is.EqualTo($"{ReleaseGate.MeshSchemaCheck}: missing"));
    }

    [Test]
    public void The_schema_step_passes_only_when_both_checks_do()
    {
        var gate = new ReleaseGate();
        gate.RecordStep(ReleaseGate.SchemaStep, [null, null], Now);
        Assert.That((gate.Steps[ReleaseGate.SchemaStep].Status, gate.Steps[ReleaseGate.SchemaStep].Reason), Is.EqualTo((ReleaseGate.Pass, (string?)null)));

        gate.RecordStep(ReleaseGate.SchemaStep, [null, ReleaseGate.TicketsCheckMissing], Now.AddMinutes(1));
        Assert.That(gate.Steps[ReleaseGate.SchemaStep].Status, Is.EqualTo(ReleaseGate.Fail));
        Assert.That(gate.Steps[ReleaseGate.SchemaStep].Reason, Is.EqualTo(ReleaseGate.TicketsCheckMissing));
        Assert.That(gate.Steps[ReleaseGate.SchemaStep].At, Is.EqualTo(Now.AddMinutes(1)));

        gate.RecordStep(ReleaseGate.SchemaStep, ["mesh: a", "tickets: b"], Now);
        Assert.That(gate.Steps[ReleaseGate.SchemaStep].Reason, Is.EqualTo("mesh: a; tickets: b"));
    }

    private static ReleaseGate PassingGate(string vault = "a1", string tickets = "b1")
    {
        var gate = new ReleaseGate();
        gate.Record(Resolve(new() { ["MindAttic.Vault"] = Green(vault), ["MindAttic.Tickets"] = Green(tickets) }), Now);
        return gate;
    }

    [Test]
    public void Steps_two_and_three_are_due_once_per_candidate_set_and_again_only_when_asked()
    {
        var gate = PassingGate();
        var due = gate.TakeDue();
        Assert.That(due, Is.EqualTo(new Dictionary<string, string> { ["MindAttic.Vault"] = "a1", ["MindAttic.Tickets"] = "b1" }));
        Assert.That(gate.TakeDue(), Is.Null, "the same set runs once");
        Assert.That(gate.Settled(Resolve(new() { ["MindAttic.Vault"] = Green("a1"), ["MindAttic.Tickets"] = Green("b1") })), Is.True);

        gate.RunRequested = true;
        Assert.That(gate.TakeDue(), Is.Not.Null, "orchestrator release gate --run asks again");
        Assert.That(gate.RunRequested, Is.False);

        gate.Record(Resolve(new() { ["MindAttic.Vault"] = Green("a2"), ["MindAttic.Tickets"] = Green("b1") }), Now.AddMinutes(1));
        Assert.That(gate.TakeDue()!["MindAttic.Vault"], Is.EqualTo("a2"), "a new candidate is due");

        gate.Record(Resolve(new() { ["MindAttic.Vault"] = new() { Tested = "a3", Green = "a2" }, ["MindAttic.Tickets"] = Green("b1") }), Now.AddMinutes(2));
        Assert.That(gate.TakeDue(), Is.Null, "no candidate, nothing to build");
    }

    [Test]
    public void The_build_step_passes_when_every_app_built()
    {
        var gate = PassingGate();
        var due = gate.TakeDue()!;
        var ok = new ProcessResult(0, "Build succeeded.", "", false) { Exited = true };
        var built = due.Select(d => ReleaseGate.BuildFailure(d.Key, d.Value, ok, TimeSpan.FromMinutes(90))).ToList();
        Assert.That(gate.RecordRun(due, ReleaseGate.BuildStep, built, Now.AddMinutes(5)), Is.True);
        Assert.That((gate.Steps[ReleaseGate.BuildStep].Status, gate.Steps[ReleaseGate.BuildStep].Reason), Is.EqualTo((ReleaseGate.Pass, (string?)null)));
    }

    [Test]
    public void One_app_that_fails_to_build_fails_the_step_naming_it_and_its_errors()
    {
        var gate = PassingGate("aaaaaaa1");
        var due = gate.TakeDue()!;
        var broken = new ProcessResult(1, "noise\nVault\\A.cs(3,5): error CS0103: The name 'x' does not exist\n", "", false) { Exited = true };
        var ok = new ProcessResult(0, "", "", false) { Exited = true };
        var results = new[] { ReleaseGate.BuildFailure("MindAttic.Vault", due["MindAttic.Vault"], broken, TimeSpan.FromMinutes(90)),
            ReleaseGate.BuildFailure("MindAttic.Tickets", due["MindAttic.Tickets"], ok, TimeSpan.FromMinutes(90)) };
        Assert.That(gate.RecordRun(due, ReleaseGate.BuildStep, results, Now), Is.True);
        Assert.That(gate.Steps[ReleaseGate.BuildStep].Status, Is.EqualTo(ReleaseGate.Fail));
        Assert.That(gate.Steps[ReleaseGate.BuildStep].Reason, Does.StartWith("MindAttic.Vault at aaaaaaa: the Release build failed (exit 1): ").And.Contain("error CS0103"));

        Assert.That(ReleaseGate.BuildFailure("MindAttic.Tickets", "b1", ProcessResult.Killed, TimeSpan.FromMinutes(90)),
            Is.EqualTo("MindAttic.Tickets at b1: the Release build ran past 90 minutes and was stopped"));
    }

    [Test]
    public void A_candidate_that_changed_mid_run_discards_the_result()
    {
        var gate = PassingGate();
        var due = gate.TakeDue()!;
        gate.Record(Resolve(new() { ["MindAttic.Vault"] = Green("a2"), ["MindAttic.Tickets"] = Green("b1") }), Now.AddMinutes(1));
        Assert.That(gate.RecordRun(due, ReleaseGate.BuildStep, [null, null], Now.AddMinutes(2)), Is.False);
        Assert.That(gate.Steps.ContainsKey(ReleaseGate.BuildStep), Is.False);
        Assert.That(gate.RanFor, Is.Null, "the new set is due");
    }

    [Test]
    public void A_run_builds_each_app_at_its_commit_then_checks_the_schemas()
    {
        var root = Path.Combine(Path.GetTempPath(), "release-gate-test-" + Guid.NewGuid().ToString("N"));
        var git = new List<string>();
        var built = new List<string>();
        var runner = new ReleaseGateRunner(null!)
        {
            Git = (repo, args) =>
            {
                git.Add(string.Join(" ", args));
                return args[0] == "ls-tree" ? (0, Path.GetFileName(repo) + ".slnx\nsrc\n") : (0, "");
            },
            BuildSolution = sln =>
            {
                built.Add(sln);
                return Path.GetFileName(sln) == "MindAttic.Tickets.slnx" ? new ProcessResult(1, "x.cs(1,1): error CS1002: ; expected", "", false) { Exited = true }
                    : new ProcessResult(0, "", "", false) { Exited = true };
            },
            SchemaChecks = () => [null, ReleaseGate.TicketsCheckMissing],
            Apps = Apps,
        };
        try
        {
            var o = runner.Run(new Dictionary<string, string> { ["MindAttic.Tickets"] = "b1", ["MindAttic.Vault"] = "a1" }, Path.Combine(root, "ws"), Path.Combine(root, "wt"));
            Assert.That(built, Is.EqualTo(new[] { Path.Combine(root, "wt", "MindAttic.Vault", ReleaseGateRunner.WorktreeName, "MindAttic.Vault.slnx"),
                Path.Combine(root, "wt", "MindAttic.Tickets", ReleaseGateRunner.WorktreeName, "MindAttic.Tickets.slnx") }), "core-app order, each in its own release-build tree");
            Assert.That(git, Does.Contain($"worktree add --detach {Path.Combine(root, "wt", "MindAttic.Vault", ReleaseGateRunner.WorktreeName)} a1"));
            Assert.That(o.Build[0], Is.Null);
            Assert.That(o.Build[1], Does.StartWith("MindAttic.Tickets at b1: the Release build failed"));
            Assert.That(o.Schema, Is.EqualTo(new[] { null, ReleaseGate.TicketsCheckMissing }));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public void Age_is_brief()
    {
        Assert.That(ReleaseGate.Age(Now.AddMinutes(-5), Now), Is.EqualTo("5m"));
        Assert.That(ReleaseGate.Age(Now.AddHours(-3).AddMinutes(-12), Now), Is.EqualTo("3h 12m"));
        Assert.That(ReleaseGate.Age(Now.AddDays(-2).AddHours(-4), Now), Is.EqualTo("2d 4h"));
        Assert.That(ReleaseGate.Age(null, Now), Is.EqualTo("unknown"));
    }
}
