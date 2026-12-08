using System.Text;
using MindAttic.Orchestrator.Flow;
using MindAttic.Orchestrator.Status;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The app bus on Flow (M.ORCH-T4121): an envelope sent to an inbox pipe and one read from a stream show on the bus
/// edge of the process that sent or read it, and on the daemon's.</summary>
public sealed class AppBusFlowTests
{
    private static (FlowCounter Process, FlowCounter Daemon) Edges()
    {
        var registry = new FlowRegistry(FlowOptions.Default);
        return (registry.Counter(AppBusFlow.EdgeOf("n1", AppBusFlow.UiHost)), registry.Counter(AppBusFlow.EdgeOf("n1", AppBusFlow.Daemon)));
    }

    [Test]
    public void A_bus_edge_runs_from_the_process_to_the_daemon()
    {
        Assert.That(AppBusFlow.EdgeOf("n1", AppBusFlow.UiHost).Value, Is.EqualTo("bus:p:n1:uihost>p:n1:daemon"));
        Assert.That(AppBusFlow.EdgeOf("n1", AppBusFlow.Gateway).Value, Is.EqualTo("bus:p:n1:gateway>p:n1:daemon"));
    }

    [Test]
    public async Task An_envelope_sent_to_an_inbox_pipe_shows_on_both_edges()
    {
        var pipe = "mindattic-orchestrator-status-in-test-" + Guid.NewGuid().ToString("N");
        var (process, daemon) = Edges();
        var poked = new TaskCompletionSource();
        using var inbox = new StatusInbox { PipeName = pipe, Listeners = 1, Flow = daemon }.On(StatusInbox.Poke, _ => poked.TrySetResult());
        inbox.Start();
        var envelope = StatusEnvelope.Of(StatusInbox.Poke, new { Source = "test" });
        var bytes = Encoding.UTF8.GetByteCount(StatusStream.Serialize(envelope)) + 1;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!StatusInbox.TrySend(envelope, pipe, 500, process)) await Task.Delay(50, stop.Token);
        await poked.Task.WaitAsync(stop.Token);

        Assert.That(process.Totals.MessagesSent, Is.EqualTo(1));
        Assert.That(process.Totals.BytesSent, Is.EqualTo(bytes));
        Assert.That(daemon.Totals.MessagesReceived, Is.EqualTo(1));
        Assert.That(daemon.Totals.BytesReceived, Is.EqualTo(bytes));
    }

    [Test]
    public void A_send_no_inbox_takes_is_an_error_on_the_edge()
    {
        var (process, _) = Edges();
        Assert.That(StatusInbox.TrySend(StatusEnvelope.Of(StatusInbox.Poke, new { }), "no-such-inbox-" + Guid.NewGuid(), 100, process), Is.False);
        Assert.That(process.Totals.Errors, Is.EqualTo(1));
        Assert.That(process.Totals.MessagesSent, Is.Zero);
    }

    [Test]
    public async Task An_envelope_read_from_a_stream_shows_on_both_edges()
    {
        var pipe = "mindattic-orchestrator-status-test-" + Guid.NewGuid().ToString("N");
        var (process, daemon) = Edges();
        using var server = new StatusStreamServer { PipeName = pipe, Flow = daemon };
        server.Start();
        var lines = new List<string>();
        var gotTwo = new TaskCompletionSource();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var client = StatusStreamClient.RunAsync((StatusEnvelope e) =>
        {
            lock (lines)
            {
                if (e.Kind == StatusMessage.Heartbeat) return;
                lines.Add(StatusStream.Serialize(e));
                if (lines.Count == 1) server.Publish(StatusEnvelope.Of("flow-test", new { Source = "test" }));
                if (lines.Count >= 2) gotTwo.TrySetResult();
            }
        }, _ => { }, stop.Token, pipe, process);
        await gotTwo.Task.WaitAsync(stop.Token);
        stop.Cancel();
        await client;

        Assert.That(process.Totals.MessagesReceived, Is.GreaterThanOrEqualTo(2));
        Assert.That(process.Totals.BytesReceived, Is.GreaterThan(0));
        Assert.That(process.Totals.MessagesSent, Is.Zero);
        // The server counts a line once it is flushed, so the first is counted by the time the second was read.
        Assert.That(daemon.Totals.MessagesSent, Is.GreaterThanOrEqualTo(1));
        Assert.That(daemon.Totals.BytesSent, Is.GreaterThan(0));
    }
}
