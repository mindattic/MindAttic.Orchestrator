using System.Text.Json;
using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>A CLI that stopped for a window is told to carry on once it resets, or you're told it's waiting (M.ORCH-T256).</summary>
public sealed class LimitWakerTests
{
    private string dir = "";
    private ContextCycler cycler = null!;
    private JsonStore store = null!;
    private static readonly DateTime Now = new(2026, 10, 18, 11, 15, 0, DateTimeKind.Utc);

    [SetUp]
    public void SetUp()
    {
        dir = Path.Combine(Path.GetTempPath(), "waker-" + Guid.NewGuid().ToString("N"));
        cycler = new ContextCycler(Path.Combine(dir, "session-context"));
        store = new JsonStore(Path.Combine(dir, "store"));
        Directory.CreateDirectory(cycler.Directory);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(dir, recursive: true);

    private LimitWaker Waker(Func<int, bool>? alive = null) => new(cycler, store)
    {
        IsAlive = alive ?? (_ => true),
    };

    /// <summary>The nudges left for CLIs' hooks (M.ORCH-T864): the only way a CLI is told anything, never typed into its box.</summary>
    private List<string> Nudges() => [.. Directory.EnumerateFiles(cycler.Directory, CliNudges.Prefix + "*.txt").Select(File.ReadAllText)];

    private void State(string sid, int pid, string state, DateTime at, DateTime? until, string window = "5-hour", string cwd = @"D:\Projects\MindAttic\Prose")
    {
        var body = new Dictionary<string, object?> { ["state"] = state, ["at"] = at.ToString("yyyy-MM-ddTHH:mm:ssZ"), ["pid"] = pid, ["cwd"] = cwd };
        if (until is { } u)
            body["limit_stop"] = new Dictionary<string, object> { ["until"] = new DateTimeOffset(u).ToUnixTimeSeconds(), ["window"] = window, ["at"] = at.ToString("yyyy-MM-ddTHH:mm:ssZ") };
        File.WriteAllText(Path.Combine(cycler.Directory, sid + ".state.json"), JsonSerializer.Serialize(body));
    }

    private static Pace Open => new(PaceMode.Open, 4, 1, 0, null, "5-hour", Now.AddHours(5), "On pace.");

    [Test]
    public void A_held_database_is_not_taken_for_no_remembered_wakes()
    {
        // M.ORCH-T541: a busy load read as an empty list, so the stop was said again and the next save overwrote the memory.
        State("s1", 42, "idle", Now.AddHours(-1), until: Now.AddMinutes(-5));
        Assert.That(Waker().Tick(Open, nudge: true, Now), Has.Count.EqualTo(1));
        State("s2", 43, "idle", Now.AddHours(-1), until: Now.AddMinutes(-5), cwd: @"D:\Projects\MindAttic\Other");

        var before = OrchestratorDb.BusyTimeoutMs;
        OrchestratorDb.BusyTimeoutMs = 100;
        var restarted = Waker();
        try
        {
            using var held = store.Db.Open();
            OrchestratorDb.Execute(held, "BEGIN EXCLUSIVE;");
            Assert.That(restarted.Tick(Open, nudge: true, Now.AddMinutes(1)), Is.Empty, "nothing woken without the remembered wakes");
            OrchestratorDb.Execute(held, "ROLLBACK;");
        }
        finally { OrchestratorDb.BusyTimeoutMs = before; }

        Assert.That(restarted.Tick(Open, nudge: true, Now.AddMinutes(2)).Select(w => w.SessionId), Is.EqualTo(new[] { "s2" }));
        Assert.That(Waker().Tick(Open, nudge: true, Now.AddMinutes(3)), Is.Empty, "both remembered across a restart");
        Assert.That(Nudges(), Has.Count.EqualTo(2), "one nudge file each for s1 and s2, left once");
    }

    [Test]
    public void Once_the_window_resets_a_cli_is_left_a_resume_for_its_hook_once()
    {
        State("s1", 42, "idle", Now.AddHours(-1), until: Now.AddMinutes(-5));
        var w = Waker().Tick(Open, nudge: true, Now).Single();
        Assert.That(w.Line, Does.Contain("the CLI in Prose").And.Contain("5-hour window reset").And.Contain("nothing is typed into its box"));
        Assert.That(File.ReadAllText(Path.Combine(cycler.Directory, "nudge-42-resume.txt")), Does.Contain("The 5-hour window you stopped for reset"),
            "left for the CLI's UserPromptSubmit hook, not typed (M.ORCH-T864)");

        Assert.That(Waker().Tick(Open, nudge: true, Now.AddMinutes(1)), Is.Empty, "once per stop, a restart included (the store remembers it)");
        Assert.That(Nudges(), Has.Count.EqualTo(1));
    }

    [Test]
    public void Nothing_is_woken_before_the_reset_while_the_pace_stops_or_winds_down_or_when_busy_closed_or_not_held()
    {
        State("early", 42, "idle", Now.AddHours(-1), until: Now.AddSeconds(-20));
        State("busy", 43, "busy", Now.AddHours(-1), until: Now.AddMinutes(-5));
        State("plain", 44, "idle", Now.AddHours(-1), until: null);
        State("gone", 45, "idle", Now.AddHours(-1), until: Now.AddMinutes(-5));
        var waker = Waker(alive: pid => pid != 45);
        Assert.That(waker.Tick(Open, true, Now), Is.Empty, "inside the grace, busy, never held, or its CLI closed");
        Assert.That(waker.Tick(Open with { Stop = true }, true, Now.AddMinutes(2)), Is.Empty, "the pace still stops: the reset isn't in yet");
        Assert.That(Nudges(), Is.Empty);
    }

    [Test]
    public void Only_the_newest_session_of_a_cli_counts_and_a_stop_long_past_is_left_alone()
    {
        State("old", 42, "idle", Now.AddHours(-3), until: Now.AddMinutes(-5));
        State("new", 42, "idle", Now.AddHours(-2), until: null); // /clear'd since: the session on screen isn't waiting
        State("stale", 50, "idle", Now.AddHours(-12), until: Now.AddHours(-7));
        Assert.That(Waker().Tick(Open, true, Now), Is.Empty);
    }

    [Test]
    public void A_session_cleared_into_but_without_a_turn_yet_isnt_typed_the_stop_of_the_one_before()
    {
        // M.ORCH-T516: the SessionStart hook writes no 'at', so the cleared-into session lost to the stopped one by turn time.
        State("old", 42, "idle", Now.AddHours(-3), until: Now.AddMinutes(-5));
        File.SetLastWriteTimeUtc(Path.Combine(cycler.Directory, "old.state.json"), Now.AddHours(-3));
        File.WriteAllText(Path.Combine(cycler.Directory, "new.state.json"), JsonSerializer.Serialize(new { pid = 42, cwd = @"D:\Projects\MindAttic\Prose", auth = "subscription" }));
        File.SetLastWriteTimeUtc(Path.Combine(cycler.Directory, "new.state.json"), Now.AddHours(-1));
        Assert.That(Waker().Tick(Open, true, Now), Is.Empty);
        Assert.That(Nudges(), Is.Empty);
    }

    [Test]
    public void A_weekly_stop_after_a_five_hour_one_wakes_it_when_the_week_lifts_not_hours_later_forgotten()
    {
        State("s1", 42, "idle", Now.AddHours(-1), until: Now.AddMinutes(-5));
        var waker = Waker();
        Assert.That(waker.Tick(Open with { Stop = true, Governing = "weekly" }, true, Now.AddMinutes(-6)), Is.Empty, "the week holds it from before the reset");
        Assert.That(waker.Tick(Open with { Stop = true, Governing = "weekly" }, true, Now.AddHours(7)), Is.Empty, "the week holds it");
        Assert.That(waker.Tick(Open, true, Now.AddHours(7).AddMinutes(1)).Single().Line, Does.Contain("told to carry on"), "the week lifted: woken");

        State("w1", 42, "idle", Now.AddMinutes(1), until: Now.AddHours(30), window: "weekly");
        Assert.That(waker.Tick(Open, true, Now.AddHours(30).AddMinutes(2)).Single().Line, Does.Contain("weekly window reset"));
    }

    [Test]
    public void With_the_setting_off_the_stopped_cli_is_only_said_to_you_and_left_no_nudge()
    {
        State("off", 42, "idle", Now.AddHours(-1), until: Now.AddMinutes(-4));
        Assert.That(Waker().Tick(Open, nudge: false, Now).Single().Line, Does.Contain("resume-after-reset is off"));
        Assert.That(Nudges(), Is.Empty, "off: nothing is left for its hook");
    }

    [Test]
    public void A_stop_or_reset_on_another_day_is_said_with_its_weekday()
    {
        State("w1", 77, "idle", Now.AddDays(-3), until: Now.AddMinutes(-5), window: "weekly");
        var stopped = Now.AddDays(-3).ToLocalTime().ToString("ddd h:mm tt", System.Globalization.CultureInfo.InvariantCulture);
        Assert.That(Waker().Tick(Open, true, Now).Single().Line, Does.Contain($"stopped for the limit at {stopped})"),
            "a weekly stop days back isn't read as today's");
        var reset = new LimitStop("5-hour", Now.AddHours(-26), Now.AddHours(-30));
        Assert.That(LimitWaker.ResumePrompt(reset, Now), Does.Contain(Now.AddHours(-26).ToLocalTime().ToString("ddd h:mm tt", System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Test]
    public void Only_one_daemon_holds_the_wake_lease_and_it_isnt_allocates()
    {
        using var first = new MindAttic.Orchestrator.Scheduling.DispatchLease(store.Directory, LimitWaker.LeaseName);
        using var second = new MindAttic.Orchestrator.Scheduling.DispatchLease(store.Directory, LimitWaker.LeaseName);
        using var dispatch = new MindAttic.Orchestrator.Scheduling.DispatchLease(store.Directory);
        Assert.That((first.TryAcquire(), second.TryAcquire(), dispatch.TryAcquire()), Is.EqualTo((true, false, true)),
            "a second daemon doesn't type the resume again; an open dashboard holding allocate's lease doesn't stop the wakes");
    }

    private static readonly DateTime Reset = Now.AddMinutes(30);

    private static Pace Wall => Open with { Stop = true, ResetUtc = Reset };

    [Test]
    public void A_cli_frozen_at_the_wall_gets_a_resume_due_one_minute_past_the_reset()
    {
        // M.ORCH-T595: a turn that errored over the limit never reached its Stop hook, so no limit_stop was recorded and it
        // stayed "busy" forever: nothing ever sent it back.
        State("frozen", 42, "busy", Now.AddMinutes(-10), until: null);
        var waker = Waker();
        Assert.That(waker.Tick(Wall, true, Now), Is.Empty, "held: nothing woken at the wall");
        var resume = waker.Scheduled!["42"];
        Assert.That((resume.SessionId, resume.UntilUtc, resume.DueUtc(LimitWaker.ResumeDelay)), Is.EqualTo(("frozen", Reset, Reset.AddMinutes(1))));

        Assert.That(waker.Tick(Open, true, Reset.AddSeconds(30)), Is.Empty, "not due before reset + 1 minute");
        var w = waker.Tick(Open, true, Reset.AddMinutes(1)).Single();
        Assert.That((w.SessionId, w.Stop.UntilUtc), Is.EqualTo(("frozen", Reset)));
        Assert.That(Nudges().Single(), Does.Contain("The 5-hour window you stopped for reset"));

        Assert.That(waker.Tick(Open, true, Reset.AddMinutes(2)), Is.Empty, "fires once");
        Assert.That(Waker().Tick(Open, true, Reset.AddMinutes(3)), Is.Empty, "and not again after a restart");
        Assert.That(Nudges(), Has.Count.EqualTo(1));
    }

    [Test]
    public void A_resume_recorded_at_the_wall_survives_a_daemon_restart()
    {
        State("frozen", 42, "busy", Now.AddMinutes(-10), until: null);
        Waker().Tick(Wall, true, Now);
        var restarted = Waker();
        Assert.That(restarted.Tick(Open, true, Reset.AddMinutes(2)).Single().SessionId, Is.EqualTo("frozen"));
        Assert.That(restarted.Scheduled, Is.Empty, "delivered, so dropped from the store");
    }

    [Test]
    public void A_scheduled_resume_is_dropped_when_the_cli_went_on_closed_or_was_woken_for_its_own_stop()
    {
        State("prompted", 42, "busy", Now.AddMinutes(-10), until: null);
        State("closed", 43, "busy", Now.AddMinutes(-10), until: null, cwd: @"D:\Projects\MindAttic\Other");
        State("ownstop", 44, "busy", Now.AddMinutes(-10), until: null, cwd: @"D:\Projects\MindAttic\Third");
        State("waiting", 45, "idle", Now.AddHours(-2), until: null, cwd: @"D:\Projects\MindAttic\Fourth");
        var alive = new HashSet<int> { 42, 43, 44, 45 };
        var waker = Waker(alive: alive.Contains);
        waker.Tick(Wall, true, Now);
        Assert.That(waker.Scheduled!.Keys, Is.EquivalentTo(new[] { "42", "43", "44" }), "an idle CLI not stopped by the wall isn't working");

        State("prompted", 42, "busy", Reset.AddSeconds(30), until: null); // typed into after the reset: going again
        alive.Remove(43);
        State("ownstop", 44, "idle", Now.AddMinutes(1), until: Reset, cwd: @"D:\Projects\MindAttic\Third"); // its Stop hook came
        var wakes = waker.Tick(Open, true, Reset.AddMinutes(2));
        Assert.That(wakes.Select(w => w.SessionId), Is.EqualTo(new[] { "ownstop" }), "woken once, for its own stop");
        Assert.That(waker.Scheduled, Is.Empty);
        Assert.That(waker.Tick(Open, true, Reset.AddMinutes(5)), Is.Empty);
    }

    [Test]
    public void The_daemon_alerts_for_every_wake_since_nothing_is_typed_into_a_cli()
    {
        var alerts = new List<string>();
        var daemon = new Daemon(store) { AlertSink = (_, message, _) => alerts.Add(message) };
        var stop = new LimitStop("5-hour", Now, Now.AddHours(-1));
        daemon.ReportWakes([new LimitWaker.Wake("a", "Prose", stop, "told"), new LimitWaker.Wake("b", "Prose", stop, "waiting")]);
        Assert.That(alerts, Is.EqualTo(new[] { "told", "waiting" }));
    }

    [Test]
    public void A_cli_past_its_five_hour_cutoff_has_its_resume_queued_after_the_reset_plus_the_delay_and_not_before()
    {
        // M.ORCH-T3908: the stopped /allocate CLI carries on with no one there and no timer an agent made: its resume is queued
        // on its own prompt queue, typed once it settles idle, at reset + the resume delay.
        var settings = new OrchestratorSettings { LimitWakeGraceMinutes = 1, LimitResumeDelayMinutes = 2 };
        var queued = new List<(int Pid, string Text)>();
        var waker = new LimitWaker(cycler, store) { IsAlive = _ => true, Queue = (pid, text) => { queued.Add((pid, text)); return true; } };
        State("stopped", 42, "busy", Now.AddMinutes(-10), until: null);
        Assert.That(waker.Tick(Wall, true, Now, settings), Is.Empty, "held at the cutoff");
        State("stopped", 42, "idle", Now, until: Reset);

        Assert.That(waker.Tick(Open, true, Reset.AddMinutes(1), settings), Is.Empty, "past the grace but not the delay");
        Assert.That(queued, Is.Empty);
        var w = waker.Tick(Open, true, Reset.AddMinutes(2), settings).Single();
        Assert.That((w.SessionId, w.Stop.UntilUtc), Is.EqualTo(("stopped", Reset)));
        Assert.That(queued.Single().Pid, Is.EqualTo(42));
        Assert.That(queued.Single().Text, Does.Contain("The 5-hour window you stopped for reset"));
        Assert.That(w.Line, Does.Contain("resume queued"));
        Assert.That(Nudges(), Is.Empty, "queued, so no hook nudge as well");
        Assert.That(waker.Tick(Open, true, Reset.AddMinutes(3), settings), Is.Empty, "once");
        Assert.That(LimitWaker.ResumeUtc(Reset, settings), Is.EqualTo(Reset.AddMinutes(2)));
    }

    [Test]
    public void A_weekly_stop_is_never_queued_a_resume()
    {
        var queued = 0;
        var waker = new LimitWaker(cycler, store) { IsAlive = _ => true, Queue = (_, _) => { queued++; return true; } };
        State("week", 42, "idle", Now.AddHours(-1), until: Now.AddMinutes(-5), window: "weekly");
        Assert.That(waker.Tick(Open, true, Now, new OrchestratorSettings { LimitResumeDelayMinutes = 2 }), Has.Count.EqualTo(1));
        Assert.That((queued, Nudges().Count), Is.EqualTo((0, 1)), "only the hook's nudge");
    }
}
