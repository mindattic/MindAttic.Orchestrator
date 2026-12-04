using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2783: the mirror check's steps over a fake transport, a passing run and each failing step.</summary>
public sealed class MirrorCheckTests
{
    private const string Nonce = "mirror-test01";
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(300);

    private sealed class FakeViewer(string machine, string replay) : IMirrorViewer
    {
        public string Machine => machine;
        public string Replay => replay;
        public string Typed = "";
        public TimeSpan? OutputAfter = TimeSpan.FromMilliseconds(40);
        public string? TypingHolder;
        public bool Hang;
        public bool Disposed;

        public Task TypeAsync(string text, CancellationToken ct) { Typed += text; return Task.CompletedTask; }

        public async Task<TimeSpan?> WaitForOutputAsync(string needle, TimeSpan timeout, CancellationToken ct)
        {
            if (Hang) await Task.Delay(System.Threading.Timeout.Infinite, ct);
            return OutputAfter;
        }

        public Task<string?> WaitForTypingAsync(TimeSpan timeout, CancellationToken ct) => Task.FromResult(TypingHolder);

        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }

    private sealed class FakeTransport : IMirrorTransport
    {
        public readonly FakeViewer A = new("ALPHA", "");
        public readonly FakeViewer B = new("BRAVO", "") { TypingHolder = "ALPHA" };
        public FakeViewer Fresh = new("BRAVO", "prompt> " + Nonce + "\r\n");
        public string? Session = "probe-1";
        public string? FailAttach;
        public bool HangStart;
        public int Ended;

        public async Task<string> StartProbeAsync(CancellationToken ct)
        {
            if (HangStart) await Task.Delay(System.Threading.Timeout.Infinite, ct);
            return Session ?? throw new InvalidOperationException("the node refused the probe session");
        }

        public Task<IMirrorViewer> AttachAsync(string sessionId, string label, CancellationToken ct)
        {
            if (label == FailAttach) throw new InvalidOperationException($"viewer {label} refused");
            return Task.FromResult<IMirrorViewer>(label switch { "A" => A, "B" => B, _ => Fresh });
        }

        public Task EndProbeAsync(string sessionId, CancellationToken ct) { Ended++; return Task.CompletedTask; }
    }

    private static Task<MirrorCheck.Result> Run(FakeTransport t, double echoMaxMs = 500) =>
        MirrorCheck.RunAsync(t, Timeout, echoMaxMs, Nonce);

    [Test]
    public async Task A_good_mirror_passes_every_step_and_ends_the_probe()
    {
        var t = new FakeTransport();
        var result = await Run(t);
        Assert.That(result.Steps.Select(s => s.Name), Is.EqualTo(MirrorCheck.StepNames));
        Assert.That(result.Ok, Is.True, MirrorCheck.Failure(result));
        Assert.That(result.EchoMs, Is.EqualTo(40));
        Assert.That(t.A.Typed, Is.EqualTo(Nonce + "\r"));
        Assert.That(t.Ended, Is.EqualTo(1));
        Assert.That(t.A.Disposed && t.B.Disposed && t.Fresh.Disposed, Is.True);
    }

    [Test]
    public async Task Nonce_missing_from_Bs_live_output_fails_live_output()
    {
        var t = new FakeTransport();
        t.B.OutputAfter = null;
        var result = await Run(t);
        Assert.That(result.FirstFailed!.Name, Is.EqualTo(MirrorCheck.LiveStep));
        Assert.That(result.FirstFailed.Detail, Does.Contain(Nonce));
        Assert.That(t.Ended, Is.EqualTo(1));
    }

    [Test]
    public async Task Nonce_missing_from_a_fresh_replay_fails_replay()
    {
        var t = new FakeTransport { Fresh = new("BRAVO", "prompt> ") };
        var result = await Run(t);
        Assert.That(result.FirstFailed!.Name, Is.EqualTo(MirrorCheck.ReplayStep));
        Assert.That(t.Fresh.Disposed, Is.True);
    }

    [Test]
    public async Task A_failed_fresh_attach_fails_replay()
    {
        var t = new FakeTransport { FailAttach = "replay" };
        var result = await Run(t);
        Assert.That(result.FirstFailed!.Name, Is.EqualTo(MirrorCheck.ReplayStep));
        Assert.That(result.FirstFailed.Detail, Does.Contain("refused"));
    }

    [Test]
    public async Task A_Typing_frame_naming_another_machine_fails_typing()
    {
        var t = new FakeTransport();
        t.B.TypingHolder = "CHARLIE";
        var failed = (await Run(t)).FirstFailed!;
        Assert.That(failed.Name, Is.EqualTo(MirrorCheck.TypingStep));
        Assert.That(failed.Detail, Does.Contain("CHARLIE").And.Contain("ALPHA"));
    }

    [Test]
    public async Task No_Typing_frame_fails_typing()
    {
        var t = new FakeTransport();
        t.B.TypingHolder = null;
        Assert.That((await Run(t)).FirstFailed!.Name, Is.EqualTo(MirrorCheck.TypingStep));
    }

    [Test]
    public async Task Typing_holder_matches_the_machine_ignoring_case()
    {
        var t = new FakeTransport();
        t.B.TypingHolder = "alpha";
        Assert.That((await Run(t)).Ok, Is.True);
    }

    [Test]
    public async Task An_echo_over_MirrorEchoMaxMs_fails_echo()
    {
        var t = new FakeTransport();
        t.A.OutputAfter = TimeSpan.FromMilliseconds(900);
        var result = await Run(t, echoMaxMs: 500);
        Assert.That(result.FirstFailed!.Name, Is.EqualTo(MirrorCheck.EchoStep));
        Assert.That(result.FirstFailed.Detail, Does.Contain("900").And.Contain("500"));
        Assert.That(result.EchoMs, Is.EqualTo(900));
    }

    [Test]
    public async Task No_echo_at_all_fails_echo()
    {
        var t = new FakeTransport();
        t.A.OutputAfter = null;
        Assert.That((await Run(t)).FirstFailed!.Name, Is.EqualTo(MirrorCheck.EchoStep));
    }

    [Test]
    public async Task A_hung_wait_times_out_on_its_step()
    {
        var t = new FakeTransport();
        t.B.Hang = true;
        var result = await Run(t);
        Assert.That(result.FirstFailed!.Name, Is.EqualTo(MirrorCheck.LiveStep));
        Assert.That(result.FirstFailed.Detail, Does.Contain("no answer"));
        Assert.That(t.Ended, Is.EqualTo(1));
    }

    [Test]
    public async Task A_hung_start_times_out_and_nothing_is_ended()
    {
        var t = new FakeTransport { HangStart = true };
        var result = await Run(t);
        Assert.That(result.Steps.Single().Name, Is.EqualTo(MirrorCheck.StartStep));
        Assert.That(result.Ok, Is.False);
        Assert.That(t.Ended, Is.EqualTo(0));
    }

    [Test]
    public async Task A_refused_start_fails_start_probe()
    {
        var t = new FakeTransport { Session = null };
        var result = await Run(t);
        Assert.That(MirrorCheck.Failure(result), Does.StartWith(MirrorCheck.StartStep).And.Contain("refused"));
    }

    [TestCase("A", MirrorCheck.AttachAStep)]
    [TestCase("B", MirrorCheck.AttachBStep)]
    public async Task A_refused_viewer_fails_its_attach_and_still_ends_the_probe(string label, string step)
    {
        var t = new FakeTransport { FailAttach = label };
        var result = await Run(t);
        Assert.That(result.FirstFailed!.Name, Is.EqualTo(step));
        Assert.That(result.Steps.Last().Name, Is.EqualTo(MirrorCheck.EndStep));
        Assert.That(t.Ended, Is.EqualTo(1));
    }
}
