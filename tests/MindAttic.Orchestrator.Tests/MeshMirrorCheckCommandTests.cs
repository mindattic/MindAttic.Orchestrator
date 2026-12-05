using System.Text.Json;
using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary><c>orchestrator mesh mirror-check</c> (M.ORCH-T3105): what <see cref="MeshMirrorCheckCommand.Report"/> prints and its exit.</summary>
public sealed class MeshMirrorCheckCommandTests
{
    private static MirrorCheck.Result Passed() => new(
        MirrorCheck.StepNames.Select(n => new MirrorCheck.Step(n, true, n + " fine")).ToList(), "mirror-abc", 12);

    private static MirrorCheck.Result FailedAtLive() => new(
    [
        new(MirrorCheck.StartStep, true, "session p1"),
        new(MirrorCheck.AttachAStep, true, "on HERE"),
        new(MirrorCheck.AttachBStep, true, "on HERE"),
        new(MirrorCheck.TypeStep, true, "typed mirror-abc through A"),
        new(MirrorCheck.LiveStep, false, "B's live output never showed mirror-abc in 30 s"),
        new(MirrorCheck.EndStep, true, "session p1 ended"),
    ], "mirror-abc", null);

    [Test]
    public void Every_step_passing_prints_each_step_and_exits_0()
    {
        var output = new StringWriter();

        var exit = MeshMirrorCheckCommand.Report("Omni", Passed(), json: false, output);

        Assert.That(exit, Is.EqualTo(0));
        var lines = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.That(lines, Has.Length.EqualTo(MirrorCheck.StepNames.Count + 1));
        Assert.That(lines[0], Is.EqualTo("ok    start probe: start probe fine"));
        Assert.That(lines[^1], Does.StartWith("Mirror check on Omni passed"));
    }

    [Test]
    public void A_failing_step_exits_2_and_the_last_line_names_it()
    {
        var output = new StringWriter();

        var exit = MeshMirrorCheckCommand.Report("Omni", FailedAtLive(), json: false, output);

        Assert.That(exit, Is.EqualTo(2));
        Assert.That(output.ToString(), Does.Contain("FAIL  live output: B's live output never showed mirror-abc in 30 s"));
        Assert.That(output.ToString().TrimEnd(), Does.EndWith("Mirror check on Omni failed at live output: B's live output never showed mirror-abc in 30 s"));
    }

    [Test]
    public void Json_prints_the_result_with_the_failure_and_the_same_exit()
    {
        var output = new StringWriter();

        var exit = MeshMirrorCheckCommand.Report("Omni", FailedAtLive(), json: true, output);

        Assert.That(exit, Is.EqualTo(2));
        using var doc = JsonDocument.Parse(output.ToString());
        var root = doc.RootElement;
        Assert.That(root.GetProperty("node").GetString(), Is.EqualTo("Omni"));
        Assert.That(root.GetProperty("ok").GetBoolean(), Is.False);
        Assert.That(root.GetProperty("nonce").GetString(), Is.EqualTo("mirror-abc"));
        Assert.That(root.GetProperty("failure").GetString(), Does.StartWith("live output: "));
        Assert.That(root.GetProperty("steps").GetArrayLength(), Is.EqualTo(6));
    }

    [Test]
    public void The_nodes_json_parses_back_into_the_same_result()
    {
        var output = new StringWriter();
        MeshMirrorCheckCommand.Report("SnowCrash", FailedAtLive(), json: true, output);

        var back = MeshMirrorCheckCommand.ParseResult(output.ToString());

        Assert.That(back, Is.Not.Null);
        Assert.That(back!.Steps, Is.EqualTo(FailedAtLive().Steps));
        Assert.That(back.Nonce, Is.EqualTo("mirror-abc"));
        Assert.That(MeshMirrorCheckCommand.ParseResult("not json"), Is.Null);
        Assert.That(MeshMirrorCheckCommand.ParseResult("{\"ok\":true}"), Is.Null);
    }

    [Test]
    public void Both_ways_names_each_step_with_its_side_and_exit_2_names_the_failing_side()
    {
        var output = new StringWriter();

        var exit = MeshMirrorCheckCommand.ReportBoth("Omni", [("SnowCrash->Omni", Passed()), ("Omni->SnowCrash", FailedAtLive())], json: false, output);

        Assert.That(exit, Is.EqualTo(2));
        var text = output.ToString();
        Assert.That(text, Does.Contain("ok    SnowCrash->Omni start probe: start probe fine"));
        Assert.That(text, Does.Contain("FAIL  Omni->SnowCrash live output: "));
        Assert.That(text.TrimEnd(), Does.EndWith("Mirror check with Omni failed at Omni->SnowCrash live output: B's live output never showed mirror-abc in 30 s"));
    }

    [Test]
    public void Both_ways_passing_exits_0_and_json_lists_both_sides()
    {
        var output = new StringWriter();

        var exit = MeshMirrorCheckCommand.ReportBoth("Omni", [("SnowCrash->Omni", Passed()), ("Omni->SnowCrash", Passed())], json: true, output);

        Assert.That(exit, Is.EqualTo(0));
        using var doc = JsonDocument.Parse(output.ToString());
        Assert.That(doc.RootElement.GetProperty("ok").GetBoolean(), Is.True);
        Assert.That(doc.RootElement.GetProperty("sides").EnumerateArray().Select(s => s.GetProperty("side").GetString()),
            Is.EqualTo(new[] { "SnowCrash->Omni", "Omni->SnowCrash" }));
    }

    [Test]
    public void A_side_that_could_not_run_fails_as_one_run_step()
    {
        var output = new StringWriter();

        var exit = MeshMirrorCheckCommand.ReportBoth("Omni",
            [("SnowCrash->Omni", Passed()), ("Omni->SnowCrash", MeshMirrorCheckCommand.Unrun("its Orchestrator is older than this one"))], json: false, output);

        Assert.That(exit, Is.EqualTo(2));
        Assert.That(output.ToString().TrimEnd(), Does.EndWith("failed at Omni->SnowCrash run: its Orchestrator is older than this one"));
    }
}
