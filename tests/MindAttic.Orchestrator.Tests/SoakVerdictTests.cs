using System.Globalization;
using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Soak;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3152: orchestrator soak's verdict, read from a seeded soak CSV.</summary>
public sealed class SoakVerdictTests
{
    static readonly DateTime T0 = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
    static readonly SoakLimits Limits = new(LeakMbPerDay: 200, LeakHandlesPerDay: 5000, LongRunning: TimeSpan.FromHours(1));
    string _csv = "";

    [SetUp] public void Up() => _csv = Path.Combine(Path.GetTempPath(), "soak-" + Guid.NewGuid().ToString("N") + ".csv");

    [TearDown] public void Down() { try { File.Delete(_csv); } catch (IOException) { } }

    /// <summary>Seeds the CSV with <paramref name="minutes"/> one-minute samples: the node at <paramref name="level"/> (or
    /// <paramref name="emergencyAt"/> reaching emergency) and one gateway process growing by the given amounts per day.</summary>
    SoakOutcome Seed(int minutes, double mbPerDay, double handlesPerDay, int? emergencyAt = null, string subject = "MindAttic.Orchestrator.Gateway#4242")
    {
        var rows = new List<SoakRow>();
        for (var i = 0; i <= minutes; i++)
        {
            var at = T0.AddMinutes(i);
            var days = i / 1440.0;
            rows.Add(new(at, SoakCsv.Node, SoakCsv.Level, i == emergencyAt ? (int)MemoryLevel.Emergency : (int)MemoryLevel.Ok));
            rows.Add(new(at, SoakCsv.Node, SoakCsv.FreeGb, 12.5));
            rows.Add(new(at, subject, SoakCsv.PrivateMb, 300 + mbPerDay * days));
            rows.Add(new(at, subject, SoakCsv.Handles, 900 + handlesPerDay * days));
        }
        SoakCsv.Append(_csv, rows);
        return SoakVerdict.Judge(SoakCsv.Read(_csv), Limits);
    }

    [Test] public void Steady_soak_passes()
    {
        var o = Seed(180, mbPerDay: 10, handlesPerDay: 100);
        Assert.That(o.Passed, Is.True, string.Join("; ", o.Failures));
        Assert.That(o.ExitCode, Is.Zero);
        Assert.That(o.Notes, Has.Count.EqualTo(2));
    }

    [Test] public void Emergency_sample_fails()
    {
        var o = Seed(180, mbPerDay: 0, handlesPerDay: 0, emergencyAt: 90);
        Assert.That(o.Passed, Is.False);
        Assert.That(o.ExitCode, Is.EqualTo(2));
        Assert.That(o.Failures.Single(), Does.Contain("emergency line").And.Contain("2026-12-01 01:30:00Z"));
    }

    [Test] public void Private_mb_growth_past_the_line_fails()
    {
        var o = Seed(180, mbPerDay: 500, handlesPerDay: 0);
        Assert.That(o.Failures.Single(), Does.Contain("Gateway#4242 PrivateMb +500 MB/day").And.Contain("leak line 200"));
    }

    [Test] public void Handle_growth_past_the_line_fails()
    {
        var o = Seed(180, mbPerDay: 0, handlesPerDay: 8000);
        Assert.That(o.Failures.Single(), Does.Contain("Handles +8000 handles/day"));
    }

    [Test] public void A_process_sampled_under_the_long_running_span_is_not_judged()
    {
        var o = Seed(30, mbPerDay: 100_000, handlesPerDay: 1_000_000);
        Assert.That(o.Passed, Is.True);
        Assert.That(o.Notes, Is.Empty);
    }

    [Test] public void A_zero_leak_line_turns_its_test_off()
    {
        var rows = SoakCsv.Parse(["TimeUtc,Subject,Metric,Value",
            .. Enumerable.Range(0, 121).Select(i => SoakCsv.Line(new(T0.AddMinutes(i), "X#1", SoakCsv.PrivateMb, i * 10.0)))]);
        var o = SoakVerdict.Judge(rows, Limits with { LeakMbPerDay = 0 });
        Assert.That(o.Passed, Is.True);
    }

    [Test] public void Csv_round_trips_and_skips_bad_lines()
    {
        var row = new SoakRow(T0, "TermHost#7", SoakCsv.PrivateMb, 123.456);
        var rows = SoakCsv.Parse([SoakCsv.Header, "", "garbage", "2026-12-01T00:00:00Z,node,Level,notanumber", SoakCsv.Line(row)]);
        Assert.That(rows, Is.EqualTo(new[] { row }));
        Assert.That(SoakCsv.Line(row), Does.StartWith("2026-12-01T00:00:00.0000000Z,TermHost#7,PrivateMb,123.456"));
        Assert.That(SoakCsv.Process("Gateway", 12).ToString(CultureInfo.InvariantCulture), Is.EqualTo("Gateway#12"));
    }
}
