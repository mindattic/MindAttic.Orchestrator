using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3930: a TermHost's flow totals in the <c>term-session</c> message.</summary>
[TestFixture]
public class TermFlowTests
{
    private static TermSessionRecord Record() => new()
    {
        Id = "abc123", HostPid = 7, HostStartUtc = new DateTime(2026, 12, 8, 1, 0, 0, DateTimeKind.Utc), Pipe = "p",
        CommandLine = "claude", Cols = 120, Rows = 30, StartedUtc = new DateTime(2026, 12, 8, 1, 0, 1, DateTimeKind.Utc),
    };

    [Test]
    public void The_meter_totals_bytes_and_messages_each_way()
    {
        var meter = new TermFlowMeter();
        meter.CliOutput(100);
        meter.CliOutput(28);
        meter.CliInput(3);
        meter.ViewerSent(133);
        meter.ViewerSent(5);
        meter.ViewerReceived(8);
        meter.Failed();
        var at = new DateTime(2026, 12, 8, 2, 0, 0, DateTimeKind.Utc);

        Assert.That(meter.Snapshot(2, at), Is.EqualTo(new TermFlowCounts
        {
            CliOutBytes = 128, CliOutChunks = 2, CliInBytes = 3, CliInWrites = 1, ViewerOutBytes = 138, ViewerOutFrames = 2,
            ViewerInBytes = 8, ViewerInFrames = 1, Errors = 1, Viewers = 2, AtUtc = at,
        }));
    }

    [Test]
    public void The_meter_loses_no_count_under_concurrent_adds()
    {
        var meter = new TermFlowMeter();
        Parallel.For(0, 8, _ => { for (var i = 0; i < 10_000; i++) { meter.CliOutput(3); meter.ViewerSent(8); } });

        var totals = meter.Snapshot(0, DateTime.UtcNow);
        Assert.That(totals.CliOutBytes, Is.EqualTo(240_000));
        Assert.That(totals.CliOutChunks, Is.EqualTo(80_000));
        Assert.That(totals.ViewerOutBytes, Is.EqualTo(640_000));
        Assert.That(totals.ViewerOutFrames, Is.EqualTo(80_000));
    }

    [Test]
    public void Counts_round_trip_in_a_flow_message()
    {
        var meter = new TermFlowMeter();
        meter.CliOutput(4096);
        meter.ViewerSent(4101);
        var counts = meter.Snapshot(1, new DateTime(2026, 12, 8, 2, 0, 0, DateTimeKind.Utc));
        var sent = new TermSessionEvent(Record() with { Flow = counts }, TermSessionEvents.Flow);

        var parsed = TermBus.Parse(TermBus.Envelope(sent, DateTime.UtcNow, 7));

        Assert.That(parsed, Is.EqualTo(sent));
        Assert.That(parsed!.Event, Is.EqualTo("flow"));
        Assert.That(parsed.Flow, Is.EqualTo(counts));
    }

    [Test]
    public void An_older_hosts_message_without_counts_still_parses_and_its_flow_is_unknown()
    {
        var line = TermBus.Envelope(new TermSessionEvent(Record(), TermSessionEvents.Changed), DateTime.UtcNow, 7);
        Assert.That(line, Does.Not.Contain("\"flow\""), "a message without counts is what an older host writes");

        var parsed = TermBus.Parse(line);

        Assert.That(parsed, Is.Not.Null);
        Assert.That(parsed!.Id, Is.EqualTo("abc123"));
        Assert.That(parsed.Flow, Is.Null);
    }

    [Test]
    public void The_record_alone_carries_no_counts()
    {
        var sent = new TermSessionEvent(Record() with { Flow = new TermFlowCounts { CliOutBytes = 1 } }, TermSessionEvents.Flow);
        Assert.That(sent.ToRecord().Flow, Is.Null);
    }
}
