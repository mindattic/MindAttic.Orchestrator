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
    public void Age_is_brief()
    {
        Assert.That(ReleaseGate.Age(Now.AddMinutes(-5), Now), Is.EqualTo("5m"));
        Assert.That(ReleaseGate.Age(Now.AddHours(-3).AddMinutes(-12), Now), Is.EqualTo("3h 12m"));
        Assert.That(ReleaseGate.Age(Now.AddDays(-2).AddHours(-4), Now), Is.EqualTo("2d 4h"));
        Assert.That(ReleaseGate.Age(null, Now), Is.EqualTo("unknown"));
    }
}
