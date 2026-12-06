using System.IO.Pipes;
using System.Text;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Term.Wpf;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>A pane whose CLI shows in its own window keeps a headless tap on its host (M.ORCH-T3330): watch-only, nothing drawn,
/// its live output still reaching the usage scanner and its exit still ending the pane.</summary>
public sealed class RelayTapTests
{
    [Test]
    public void Only_a_host_serving_several_viewers_is_tapped()
    {
        Assert.That(RelayTap.Supports(1), Is.False);
        Assert.That(RelayTap.Supports(TermProtocol.MultiViewer), Is.True);
        Assert.That(RelayTap.Supports(99), Is.False);
    }

    [Test]
    public async Task A_tap_attaches_watch_only_taps_live_output_draws_nothing_and_reports_the_exit()
    {
        var pipe = $"orch-tap-test-{Guid.NewGuid():N}";
        await using var host = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var tapped = new StringBuilder();
        var exited = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var drawn = 0;
        using var tap = new RelayTap();
        tap.OutputTap = text => { lock (tapped) tapped.Append(text); };
        tap.Exited += code => exited.TrySetResult(code);

        var waiting = host.WaitForConnectionAsync();
        tap.Attach(pipe, TermProtocol.MultiViewer, () => true);
        tap.Connection!.TerminalOutput += (_, _) => Interlocked.Increment(ref drawn);
        await waiting.WaitAsync(TimeSpan.FromSeconds(5));

        var (kind, payload) = await TermProtocol.ReadFrameAsync(host).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(kind, Is.EqualTo(TermFrameKind.Hello));
        var hello = TermProtocol.ReadViewerHello(payload);
        Assert.That(hello, Is.Not.Null);
        Assert.That(hello!.Interactive, Is.False);
        Assert.That(hello.Owner, Is.False);

        async Task Send(TermFrameKind k, byte[] p) => await host.WriteAsync(TermProtocol.Frame(k, p));
        await Send(TermFrameKind.Hello, TermProtocol.Hello(TermProtocol.MultiViewer, 120, 30));
        await Send(TermFrameKind.Size, TermProtocol.Size(120, 30, owned: false));
        await Send(TermFrameKind.Replay, TermProtocol.Replay(120, 30, TermModes.None, "old screen"u8, []));
        await Send(TermFrameKind.Live, []);
        await Send(TermFrameKind.Output, "Current session 42% used"u8.ToArray());
        await Send(TermFrameKind.Exit, TermProtocol.Exit(3));

        Assert.That(await exited.Task.WaitAsync(TimeSpan.FromSeconds(5)), Is.EqualTo(3));
        lock (tapped) Assert.That(tapped.ToString(), Is.EqualTo("Current session 42% used"));
        Assert.That(drawn, Is.Zero, "a tap is paused for good: nothing reaches a renderer");
    }
}
