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
}
