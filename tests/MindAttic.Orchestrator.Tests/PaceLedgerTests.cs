using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Settings;
using NUnit.Framework;
using Serilog.Events;

namespace MindAttic.Orchestrator.Tests;

public sealed class PaceLedgerTests
{
    private static readonly DateTime End = new(2026, 10, 15, 21, 50, 0, DateTimeKind.Utc);
    private static DateTime Start => End - BudgetCalculator.BlockLength;
    private readonly TempDirs temp = new();

    [TearDown]
    public void TearDown() => temp.DeleteAll();

    // A report every 5 minutes through the window, climbing to `final` percent at 100k tokens a percent.
    private static List<UsageSample> Steady(double final, DateTime? end = null)
    {
        var e = end ?? End;
        var list = new List<UsageSample>();
        for (var m = 5; m < 300; m += 5)
        {
            var pct = Math.Round(final * m / 295);
            list.Add(new UsageSample(e.AddMinutes(m - 300), pct, e, (long)(pct * 100_000)));
        }
        return list;
    }

    private static LimitObservation Hit(DateTime at, DateTime reset) => new(LimitKind.Session, at, reset, 9_000_000);

    // 100% from 2 hours in to the end: the meter sat at the stop for three hours.
    private static List<UsageSample> Pegged(DateTime? end = null)
    {
        var e = end ?? End;
        return [new(e.AddHours(-4), 50, e, 5_000_000), new(e.AddHours(-3), 100, e, 10_000_000), new(e.AddHours(-1), 100, e, 10_000_000)];
    }

    [TestCase(98, WindowGrade.Ok, TestName = "98% with no hit is ok")]
    [TestCase(70, WindowGrade.Under, TestName = "70% is under")]
    [TestCase(100, WindowGrade.Ok, TestName = "Claude reporting 100% only in the last report, no exempt call, is an in-flight overshoot, ok (M.ORCH-T2885)")]
    public void Grades_a_window_by_where_it_ended(double final, WindowGrade grade) =>
        Assert.That(PaceLedger.Build(End, Steady(final), [], []).Grade, Is.EqualTo(grade));

    [Test]
    public void Sitting_at_100_percent_is_over_and_a_blip_with_an_exempt_call_at_the_stop_is_over()
    {
        Assert.That(PaceLedger.Build(End, Pegged(), [], []).Grade, Is.EqualTo(WindowGrade.Over));
        var exempt = new GateEvent(End.AddMinutes(-3), GateEvent.Exempt, 0, "Bash");
        Assert.That(PaceLedger.Build(End, Steady(100), [], [exempt]).Grade, Is.EqualTo(WindowGrade.Over));
    }

    [Test]
    public void An_over_window_records_what_got_past_the_stop()
    {
        // M.ORCH-T2003: 99% at 2h, 100% at 3h; a refusal at 2h30, and exempt calls before and after the stop.
        List<UsageSample> samples = [new(Start.AddHours(1), 50, End, 5_000_000), new(Start.AddHours(2), 99, End, 9_900_000), new(Start.AddHours(3), 100, End, 10_000_000)];
        List<GateEvent> events =
        [
            new(Start.AddMinutes(90), GateEvent.Exempt, 0, "Bash"), new(Start.AddHours(2).AddMinutes(10), GateEvent.Exempt, 0, "Bash"),
            new(Start.AddHours(2).AddMinutes(20), GateEvent.Exempt, 0, "Edit"), new(Start.AddHours(2).AddMinutes(30), GateEvent.Refused, 0, "Edit"),
        ];
        var w = PaceLedger.Build(End, samples, [], events);
        Assert.That(w.Grade, Is.EqualTo(WindowGrade.Over));
        Assert.That((w.OvershootPercent, w.ExemptAtStop, w.MinutesRefusalToFull), Is.EqualTo((1.0, 2, (double?)30)));
        Assert.That(PaceLedger.Build(End, Steady(70), [], []).MinutesRefusalToFull, Is.Null);
    }

    [Test]
    public void An_over_window_with_no_hit_files_a_ticket_saying_what_got_past_the_stop()
    {
        var h = new Harness(temp.New());
        h.Store.SaveLimits([]);
        h.Watch.Db.AddUsageSamples(Pegged(), DateTime.MinValue);
        h.Watch.Tick(End.AddMinutes(5));
        Assert.That(h.Filed, Has.Some.StartsWith("[pace-ledger over ").And.Contain("1 points past the 99% stop").And.Contain("exempt calls logged at or above it").And.Contain("no refusal logged"));
    }

    [Test]
    public void The_running_windows_minutes_at_target_stop_at_now()
    {
        // At 99% from 2 hours in, an hour ago: an hour at the target so far, not the three left until the window ends.
        var now = Start.AddHours(3);
        List<UsageSample> samples = [new(Start.AddHours(1), 50, End, 5_000_000), new(Start.AddHours(2), 99, End, 9_900_000)];
        Assert.That(PaceLedger.Current(samples, [], [], now)!.MinutesAtTarget, Is.EqualTo(60));
        Assert.That(PaceLedger.Build(End, samples, [], []).MinutesAtTarget, Is.EqualTo(180), "a closed window counts to its end");
    }

    [Test]
    public void A_window_is_graded_from_one_accounts_samples_when_a_login_put_another_window_resetting_with_it()
    {
        // M.ORCH-T343: A's window at 99% until a /login an hour before the reset; B's own window resets 5 minutes later and
        // ends at 60%. Mixed, it read peak 99 (A's), final 60 (B's).
        var login = End.AddHours(-1);
        List<UsageSample> samples =
        [
            new(End.AddHours(-3), 60, End, 6_000_000), new(End.AddHours(-1.5), 99, End, 9_900_000),
            new(End.AddMinutes(-40), 30, End.AddMinutes(5), 2_000_000), new(End.AddMinutes(-5), 60, End.AddMinutes(5), 4_000_000),
        ];
        string? AccountAt(DateTime t) => t < login ? "a" : "b";

        var b = PaceLedger.Build(End, samples, [], [], accountAt: AccountAt);
        Assert.That((b.PeakPercent, b.FinalPercent, b.Samples), Is.EqualTo(((double?)60, (double?)60, 2)), "B's window, B's samples");
        var mixed = PaceLedger.Build(End, samples, [], []);
        Assert.That((mixed.PeakPercent, mixed.FinalPercent), Is.EqualTo(((double?)99, (double?)60)), "with no sign-in record nothing is told apart");
    }

    [Test]
    public void The_old_accounts_limit_hit_doesnt_make_the_new_accounts_window_over()
    {
        // M.ORCH-T365: A hit its limit, so you signed in to B; A's hit fell inside B's window's span.
        var login = Start.AddMinutes(10);
        List<UsageSample> samples = [new(Start.AddHours(1), 20, End, 2_000_000), new(End.AddMinutes(-5), 60, End, 6_000_000)];
        string? AccountAt(DateTime t) => t < login ? "a" : "b";

        var w = PaceLedger.Build(End, samples, [Hit(Start.AddMinutes(5), Start.AddHours(2))], [], accountAt: AccountAt);

        Assert.That((w.Grade == WindowGrade.Over, w.LimitHitUtc, w.Account), Is.EqualTo((false, (DateTime?)null, (string?)"b")));
    }

    [Test]
    public void A_window_only_counts_its_own_accounts_gate_events()
    {
        // M.ORCH-T774: the gate log is one shared table for every CLI on the machine. B's window must count only its own
        // held and refused calls (and ones logged before events were tagged at all), never A's.
        var login = End.AddHours(-1);
        List<UsageSample> samples = [new(Start.AddHours(1), 20, End, 2_000_000), new(End.AddMinutes(-5), 60, End, 6_000_000)];
        string? AccountAt(DateTime t) => t < login ? "a" : "b";
        List<GateEvent> events =
        [
            new(Start.AddMinutes(5), GateEvent.Held, 10, "Bash", "a"),
            new(End.AddMinutes(-10), GateEvent.Held, 20, "Bash", "b"),
            new(End.AddMinutes(-8), GateEvent.Refused, 0, "Edit", "a"),
            new(End.AddMinutes(-6), GateEvent.Held, 5, "Bash", null),
        ];

        var w = PaceLedger.Build(End, samples, [], events, accountAt: AccountAt);

        Assert.That((w.Held, w.Refused, w.Account), Is.EqualTo((2, 0, "b")), "b's held event and the untagged one, not a's");
    }

    [Test]
    public void After_a_login_mid_window_the_new_accounts_window_gets_its_own_row()
    {
        // M.ORCH-T345: A's window resets at End; B, signed in to three hours before, resets two hours later. Overlapping
        // by hours, B's was taken for A's seen again and never recorded. B sits at 100% for its last 30 minutes, longer than
        // a whole-percent blip (M.ORCH-T2885), so it grades Over.
        var login = End.AddHours(-3);
        var bEnd = End.AddHours(2);
        List<UsageSample> samples =
        [
            new(End.AddHours(-4), 40, End, 4_000_000), new(login.AddMinutes(-5), 70, End, 7_000_000),
            new(login.AddMinutes(10), 5, bEnd, 500_000), new(bEnd.AddMinutes(-30), 100, bEnd, 10_000_000),
        ];
        string? AccountAt(DateTime t) => t < login ? "a" : "b";

        var first = PaceLedger.Due([], samples, [], [], End.AddMinutes(5), AccountAt);
        Assert.That(first.Select(w => (w.EndUtc, w.Account)), Is.EqualTo(new[] { (End, (string?)"a") }));
        var then = PaceLedger.Due(first, samples, [], [], bEnd.AddMinutes(5), AccountAt);
        Assert.That(then.Select(w => (w.EndUtc, w.Account, w.Grade)), Is.EqualTo(new[] { (bEnd, (string?)"b", WindowGrade.Over) }));
        Assert.That(PaceLedger.Due([.. first, .. then], samples, [], [], bEnd.AddMinutes(10), AccountAt), Is.Empty, "nothing twice");
        Assert.That(PaceLedger.Due(first, samples, [], [], bEnd.AddMinutes(5)), Is.Empty, "with no sign-in record an overlap is the same window, as before");
    }

    [Test]
    public void A_limit_hit_is_over_whatever_the_percent()
    {
        var w = PaceLedger.Build(End, Steady(80), [Hit(End.AddMinutes(-40), End)], []);
        Assert.That(w.Grade, Is.EqualTo(WindowGrade.Over));
        Assert.That(w.LimitHitUtc, Is.EqualTo(End.AddMinutes(-40)));
    }

    [Test]
    public void A_long_stretch_without_the_meter_while_tokens_are_spent_is_blind()
    {
        // No reports for the middle two hours, while 40% of the window was spent.
        var samples = Steady(98).Where(s => s.AtUtc < Start.AddHours(1) || s.AtUtc > Start.AddHours(3)).ToList();
        var w = PaceLedger.Build(End, samples, [], []);
        Assert.That(w.Grade, Is.EqualTo(WindowGrade.Blind));
        Assert.That(w.Blind, Is.GreaterThan(TimeSpan.FromHours(1.9)));
    }

    [Test]
    public void A_quiet_stretch_with_nothing_spent_is_not_blind()
    {
        var samples = Steady(98);
        // Nothing reported and nothing spent for an hour: idle, not blind.
        var flat = samples.Select(s => s.AtUtc > Start.AddHours(1) && s.AtUtc < Start.AddHours(2)
            ? null : s).Where(s => s is not null).Select(s => s!).ToList();
        var mid = flat.Last(s => s.AtUtc <= Start.AddHours(1));
        flat = [.. flat.Select(s => s.AtUtc >= Start.AddHours(2) && s.AtUtc < Start.AddHours(2.1) ? s with { WindowFresh = mid.WindowFresh, Percent = mid.Percent } : s)];
        Assert.That(PaceLedger.Build(End, flat, [], []).Gaps, Is.Empty);
    }

    [Test]
    public void A_window_that_reached_the_stop_with_no_gate_events_says_the_gate_logged_nothing()
    {
        // M.ORCH-T3117: held 0 / refused 0 must not read as a gate with nothing to do.
        const string silent = "gate logged nothing at the stop";
        Assert.That(PaceLedger.Build(End, Pegged(), [], []).Why, Does.Contain("Claude reported 100%").And.Contain(silent), "over");
        Assert.That(PaceLedger.Build(End, Steady(99), [], []).Why, Does.Contain(silent), "minutes at target, graded ok");
        Assert.That(PaceLedger.Build(End, Steady(99), [], [new GateEvent(Start.AddHours(4), GateEvent.Held, 30, "Bash")]).Why, Does.Not.Contain(silent), "the gate logged");
        Assert.That(PaceLedger.Build(End, Steady(70), [], []).Why, Does.Not.Contain(silent), "never reached the stop");
        var other = new GateEvent(Start.AddHours(4), GateEvent.Held, 30, "Bash", "other@x.com");
        Assert.That(PaceLedger.Build(End, Pegged(), [], [other]).Why, Does.Not.Contain(silent), "an untagged-owner window keeps every event");
    }

    [Test]
    public void Counts_the_pace_gates_holds_and_refusals_inside_the_window()
    {
        List<GateEvent> events =
        [
            new(Start.AddHours(4), GateEvent.Held, 30, "Bash"),
            new(Start.AddHours(4.5), GateEvent.Held, 90, "Edit"),
            new(Start.AddHours(4.9), GateEvent.Refused, 300, "Bash"),
            new(Start.AddHours(4.95), GateEvent.PromptAnswered, 0, null),
            new(Start.AddHours(4.96), GateEvent.Exempt, 0, "Bash"),
            new(Start.AddHours(4.97), GateEvent.Exempt, 0, "Skill"),
            new(End.AddMinutes(1), GateEvent.Held, 60, "Bash"), // the next window's
        ];
        var w = PaceLedger.Build(End, Steady(99), [], events);
        Assert.That((w.Held, w.HeldMinutes, w.Refused, w.PromptsAnswered, w.Exempt), Is.EqualTo((2, 2.0, 1, 1, 2)), "exempt calls are counted, never as holds");
    }

    [Test]
    public void Due_closes_each_ended_window_once_including_hits_from_before_the_samples()
    {
        var earlier = End.AddHours(-10);
        List<UsageSample> samples = [.. Steady(98), .. Steady(50, End.AddHours(5))]; // the second is still running
        List<LimitObservation> hits = [Hit(earlier.AddMinutes(-30), earlier), Hit(End.AddMinutes(-5), End.AddMinutes(10))];
        var now = End.AddMinutes(30);

        var due = PaceLedger.Due([], samples, hits, [], now);
        Assert.That(due.Select(d => d.EndUtc), Is.EqualTo(new[] { earlier, End }), "the hit whose reset is 10 minutes off is the same window");
        Assert.That(due[1].Grade, Is.EqualTo(WindowGrade.Over));

        Assert.That(PaceLedger.Due(due, samples, hits, [], now), Is.Empty, "nothing twice");
    }

    [Test]
    public void The_ledger_round_trips_through_the_database_once_per_window()
    {
        var db = new OrchestratorDb(Path.Combine(temp.New(), "orchestrator.db"));
        var w = PaceLedger.Build(End, Steady(98).Where(s => s.AtUtc < Start.AddHours(1) || s.AtUtc > Start.AddHours(3)).ToList(), [], []) with { Account = "a" };
        db.AppendLedger([w]);
        db.AppendLedger([w with { Why = "again" }]);
        var back = db.LoadLedger().Single();
        Assert.That(back with { Gaps = w.Gaps }, Is.EqualTo(w), "every field comes back as it went in");
        Assert.That(back.Gaps, Is.EqualTo(w.Gaps));
        Assert.That(back.Grade, Is.EqualTo(WindowGrade.Blind));
    }

    [Test]
    public void The_old_ledger_file_is_read_with_a_torn_line_skipped()
    {
        var path = Path.Combine(temp.New(), OrchestratorHistory.LedgerFile);
        var w = PaceLedger.Build(End, Steady(98).Where(s => s.AtUtc < Start.AddHours(1) || s.AtUtc > Start.AddHours(3)).ToList(), [], []);
        File.WriteAllLines(path, [PaceLedger.Serialize(w)]);
        File.AppendAllText(path, "{\"StartUtc\":\"2026-");
        var back = PaceLedger.Load(path);
        Assert.That(back, Has.Count.EqualTo(1));
        Assert.That((back[0].Grade, back[0].Gaps.Count, back[0].EndUtc), Is.EqualTo((WindowGrade.Blind, w.Gaps.Count, End)));
    }

    [Test]
    public void Reads_the_gates_log_and_trims_what_the_ledger_has_counted()
    {
        var path = Path.Combine(temp.New(), "pace-gate.jsonl");
        File.WriteAllLines(path,
        [
            """{"at": "2026-10-01T00:00:00Z", "decision": "held", "held": 12.5, "tool": "Bash", "percent": 90}""",
            """{"at": "2026-10-15T20:00:00Z", "decision": "refused", "held": 300.0, "tool": "Edit", "percent": 99}""",
            """{"at": "2026-10-15T20:01""",
        ]);
        var events = PaceLedger.LoadEvents(path, new DateTime(2026, 10, 10, 0, 0, 0, DateTimeKind.Utc));
        Assert.That(events, Has.Count.EqualTo(1));
        Assert.That(events[0], Is.EqualTo(new GateEvent(new DateTime(2026, 10, 15, 20, 0, 0, DateTimeKind.Utc), GateEvent.Refused, 300, "Edit")));

        PaceLedger.TrimEvents(path, new DateTime(2026, 10, 10, 0, 0, 0, DateTimeKind.Utc));
        Assert.That(File.ReadAllLines(path), Has.Length.EqualTo(2), "the old line goes; the torn one isn't dated, so it stays");
    }

    [Test]
    public void Summary_says_how_long_since_the_last_window_went_over()
    {
        var over = PaceLedger.Build(End, Steady(80), [Hit(End.AddHours(-1), End)], []);
        var ok = PaceLedger.Build(End.AddHours(5), Steady(98, End.AddHours(5)), [], []);
        var line = PaceLedger.Summary([over, ok], End.AddHours(1 + 48));
        Assert.That(line, Does.Contain("2 windows").And.Contain("1 over").And.Contain("1 ok").And.Contain("last over: 2d ago"));
        Assert.That(PaceLedger.Summary([ok], End.AddHours(6)), Does.EndWith("last over: never"));
    }

    private sealed class Harness
    {
        public readonly JsonStore Store;
        public readonly List<(LogEventLevel Level, string Line)> Said = [];
        public readonly List<(string Title, bool Urgent)> Alerts = [];
        public readonly List<string> Filed = [];
        public readonly PaceLedgerWatch Watch;

        public Harness(string dir)
        {
            Store = new JsonStore(dir);
            Watch = new PaceLedgerWatch(Store, "unused", (l, s) => Said.Add((l, s)), (t, _, u) => Alerts.Add((t, u)))
            {
                EventsPath = Path.Combine(Store.Directory, "pace-gate.jsonl"),
                FileTicket = s => { Filed.Add(s); return "M.ORCH-T" + (900 + Filed.Count); },
            };
        }
    }

    [Test]
    public void A_new_limit_hit_is_raised_and_ticketed_at_once_but_history_is_only_recorded()
    {
        var h = new Harness(temp.New());
        var old = End.AddDays(-3);
        h.Store.SaveLimits([Hit(old.AddMinutes(-20), old)]);
        h.Watch.Db.AddUsageSamples(Steady(60, End.AddHours(5)), DateTime.MinValue);

        h.Watch.Tick(End);
        Assert.That(h.Filed, Is.Empty, "a hit from before the ledger is history");
        Assert.That(h.Watch.Db.LoadLedger().Single().Grade, Is.EqualTo(WindowGrade.Over), "but it's on the record");

        // A test limit hit appears in the transcripts.
        h.Store.SaveLimits([Hit(old.AddMinutes(-20), old), Hit(End.AddMinutes(30), End.AddHours(5))]);
        h.Watch.Tick(End.AddMinutes(31));
        Assert.That(h.Filed, Has.Count.EqualTo(1));
        Assert.That(h.Filed[0], Does.StartWith("[pace-ledger hit "));
        Assert.That(h.Alerts, Does.Contain(("Ran out of tokens", true)));
        Assert.That(h.Said.Any(s => s.Level == LogEventLevel.Error), Is.True);

        // Its window closing over is the same news: recorded, not ticketed again; a restarted daemon doesn't re-raise it.
        var watch = new PaceLedgerWatch(h.Store, "unused", (_, _) => { }, (t, _, u) => h.Alerts.Add((t, u)))
        {
            EventsPath = h.Watch.EventsPath,
            FileTicket = s => { h.Filed.Add(s); return "M.ORCH-T999"; },
        };
        watch.Tick(End.AddHours(5).AddMinutes(5));
        Assert.That(h.Filed, Has.Count.EqualTo(1));
        Assert.That(h.Watch.Db.LoadLedger().Last().Grade, Is.EqualTo(WindowGrade.Over));
    }

    [Test]
    public void An_earlier_sighting_of_a_wall_already_raised_is_not_a_second_hit()
    {
        var h = new Harness(temp.New());
        h.Store.SaveLimits([]);
        h.Watch.Tick(End);
        h.Store.SaveLimits([Hit(End.AddMinutes(30), End.AddHours(5))]);
        h.Watch.Tick(End.AddMinutes(31));
        Assert.That(h.Filed, Has.Count.EqualTo(1));

        // Another session's message for the same wall, read later, moves the stored hit a few seconds earlier.
        h.Store.SaveLimits([Hit(End.AddMinutes(30).AddSeconds(-3), End.AddHours(5))]);
        h.Watch.Tick(End.AddMinutes(33));
        Assert.That((h.Filed.Count, h.Alerts.Count(a => a.Title == "Ran out of tokens")), Is.EqualTo((1, 1)), "one wall, one alarm, one ticket");

        // A restarted daemon remembers the walls it raised, and a wall hit while it was down is still news.
        var restarted = new PaceLedgerWatch(h.Store, "unused", (_, _) => { }, (t, _, u) => h.Alerts.Add((t, u)))
        {
            EventsPath = h.Watch.EventsPath,
            FileTicket = s => { h.Filed.Add(s); return "M.ORCH-T999"; },
        };
        h.Store.SaveLimits([Hit(End.AddMinutes(30).AddSeconds(-3), End.AddHours(5)), Hit(End.AddHours(5.5), End.AddHours(10))]);
        restarted.Tick(End.AddHours(5.6));
        Assert.That(h.Filed, Has.Count.EqualTo(2), "only the new wall");
        Assert.That(h.Filed[1], Does.Contain(End.AddHours(10).ToString("yyyy-MM-ddTHH:mmZ")));
    }

    [Test]
    public void A_blind_window_closing_live_files_one_ticket()
    {
        var h = new Harness(temp.New());
        h.Watch.Db.AddUsageSamples(Steady(98).Where(s => s.AtUtc < Start.AddHours(1) || s.AtUtc > Start.AddHours(3)).ToList(), DateTime.MinValue);
        h.Watch.Tick(End.AddMinutes(5));
        Assert.That(h.Filed.Single(), Does.StartWith("[pace-ledger blind]"));
        Assert.That(h.Alerts.Single().Title, Is.EqualTo("Pace was blind"));
    }

    /// <summary>M.ORCH-T559: a per-CLI login's windows are its own account's, graded from its own readings, and one ending
    /// minutes from a global window is never taken for it.</summary>
    [Test]
    public void A_per_cli_logins_windows_are_graded_on_its_own_account_beside_the_global_logins()
    {
        var dir = temp.New();
        var h = new Harness(Path.Combine(dir, "store"));
        var dirs = new MindAttic.Orchestrator.Sessions.AccountDirs(Path.Combine(dir, "accounts"), Path.Combine(dir, ".claude"), Path.Combine(dir, ".claude.json"));
        var b = dirs.For("b@example.com");
        Directory.CreateDirectory(b.Directory);
        File.WriteAllText(b.ConfigPath, """{"oauthAccount":{"accountUuid":"acct-b"}}""");
        File.WriteAllText(b.SamplesPath, System.Text.Json.JsonSerializer.Serialize(Steady(70, End.AddMinutes(5))));
        h.Watch.Db.AddUsageSamples(Steady(98), DateTime.MinValue);
        var watch = new PaceLedgerWatch(h.Store, "unused", (l, s) => h.Said.Add((l, s)), (t, _, u) => h.Alerts.Add((t, u)))
        {
            EventsPath = h.Watch.EventsPath,
            FileTicket = s => { h.Filed.Add(s); return "M.ORCH-T999"; },
            AccountDirs = dirs,
        };

        watch.Tick(End.AddMinutes(30));
        var ledger = watch.Db.LoadLedger();
        Assert.That(ledger.Select(w => (w.Account, w.Grade)), Is.EquivalentTo(new (string?, WindowGrade)[] { (null, WindowGrade.Ok), ("acct-b", WindowGrade.Under) }));
        Assert.That(h.Said.Any(s => s.Line.Contains("b@example.com")), Is.True, "its line names the account");

        watch.Tick(End.AddMinutes(45));
        Assert.That(watch.Db.LoadLedger(), Has.Count.EqualTo(2), "each window is recorded once");
    }

    /// <summary>M.ORCH-T774: before the gate tagged its events by account, a per-CLI login's row was built with no events at
    /// all (the comment said they "aren't kept per account"), so its "closed over" tickets never said what the gate did
    /// around the window. Tagged, its row counts its own held and refused calls, not another account's sharing the log.</summary>
    [Test]
    public void A_per_cli_logins_window_counts_only_its_own_accounts_gate_events()
    {
        var dir = temp.New();
        var h = new Harness(Path.Combine(dir, "store"));
        var dirs = new MindAttic.Orchestrator.Sessions.AccountDirs(Path.Combine(dir, "accounts"), Path.Combine(dir, ".claude"), Path.Combine(dir, ".claude.json"));
        var b = dirs.For("b@example.com");
        Directory.CreateDirectory(b.Directory);
        File.WriteAllText(b.ConfigPath, """{"oauthAccount":{"accountUuid":"acct-b"}}""");
        var bEnd = End.AddMinutes(5);
        File.WriteAllText(b.SamplesPath, System.Text.Json.JsonSerializer.Serialize(Steady(70, bEnd)));
        h.Watch.Db.AddGateEvents(
        [
            (new GateEvent(bEnd.AddMinutes(-10), GateEvent.Held, 12, "Bash", "acct-b"), 65.0),
            (new GateEvent(bEnd.AddMinutes(-8), GateEvent.Held, 3, "Bash", "acct-a"), 50.0),
            (new GateEvent(bEnd.AddMinutes(-6), GateEvent.Refused, 0, "Edit", "acct-b"), 70.0),
            (new GateEvent(bEnd.AddMinutes(-4), GateEvent.Held, 7, "Bash", null), 71.0),
        ]);
        var watch = new PaceLedgerWatch(h.Store, "unused", (l, s) => h.Said.Add((l, s)), (t, _, u) => h.Alerts.Add((t, u)))
        {
            EventsPath = h.Watch.EventsPath,
            FileTicket = s => { h.Filed.Add(s); return "M.ORCH-T999"; },
            AccountDirs = dirs,
        };

        watch.Tick(bEnd.AddMinutes(30));
        var row = watch.Db.LoadLedger().Single(w => w.Account == "acct-b");
        Assert.That((row.Held, row.Refused), Is.EqualTo((1, 1)), "only acct-b's own tagged held and refused events: not acct-a's, and not the untagged one either");
    }

    /// <summary>M.ORCH-T774: a per-CLI login's own limit hits are now kept (<see cref="Sessions.AccountDir.LimitsPath"/>,
    /// written by <see cref="AccountPacer"/> from its own sessions' transcripts), so a real wall it hit grades its window
    /// "hit the 5-hour limit", not "Claude reported 100%" (the only thing a per-CLI window could ever say before).</summary>
    [Test]
    public void A_per_cli_logins_window_grades_a_real_wall_it_hit_not_just_claudes_reported_percent()
    {
        var dir = temp.New();
        var h = new Harness(Path.Combine(dir, "store"));
        var dirs = new MindAttic.Orchestrator.Sessions.AccountDirs(Path.Combine(dir, "accounts"), Path.Combine(dir, ".claude"), Path.Combine(dir, ".claude.json"));
        var b = dirs.For("b@example.com");
        Directory.CreateDirectory(b.Directory);
        File.WriteAllText(b.ConfigPath, """{"oauthAccount":{"accountUuid":"acct-b"}}""");
        var bEnd = End.AddMinutes(5);
        File.WriteAllText(b.SamplesPath, System.Text.Json.JsonSerializer.Serialize(Pegged(bEnd)));
        // Tagged with the account it's for (M.ORCH-T774 review): a bare array of hits couldn't say whose they were, so a
        // re-signed folder would keep reading the previous account's.
        File.WriteAllText(b.LimitsPath, System.Text.Json.JsonSerializer.Serialize(new { Account = "acct-b", Observations = new[] { Hit(bEnd.AddMinutes(-20), bEnd) } }));
        var watch = new PaceLedgerWatch(h.Store, "unused", (l, s) => h.Said.Add((l, s)), (t, _, u) => h.Alerts.Add((t, u)))
        {
            EventsPath = h.Watch.EventsPath,
            FileTicket = s => { h.Filed.Add(s); return "M.ORCH-T999"; },
            AccountDirs = dirs,
        };

        watch.Tick(bEnd.AddMinutes(30));
        var row = watch.Db.LoadLedger().Single(w => w.Account == "acct-b");
        Assert.That(row.Why, Does.Contain("hit the 5-hour limit"));
        Assert.That(row.LimitHitUtc, Is.Not.Null);
        // A per-CLI login's own hit is never raised anywhere else (unlike the global ledger's, RaiseNewHits never sees its
        // limits.json), so it must still alert and file here, or a window that blew past the 99% stop into a real wall
        // would go unreported now that it grades as one (M.ORCH-T774 review).
        Assert.That(h.Alerts, Is.Not.Empty, "a per-CLI login's own wall still raises an alert");
        Assert.That(h.Filed, Has.Some.Contains("Agents ran out of tokens").And.Contains("b@example.com"), "and still files a ticket, naming what actually happened");
    }

    /// <summary>M.ORCH-T774 (review): a folder re-signed to a different Claude account must never keep reading the previous
    /// account's limit hits -- a weekly one in particular could otherwise block a brand new sign-in for days.</summary>
    [Test]
    public void A_re_signed_folders_window_isnt_held_to_the_previous_accounts_limit_hit()
    {
        var dir = temp.New();
        var h = new Harness(Path.Combine(dir, "store"));
        var dirs = new MindAttic.Orchestrator.Sessions.AccountDirs(Path.Combine(dir, "accounts"), Path.Combine(dir, ".claude"), Path.Combine(dir, ".claude.json"));
        var b = dirs.For("b@example.com");
        Directory.CreateDirectory(b.Directory);
        // The folder is signed in as a new account now, "acct-c", but its limits.json is still tagged "acct-b" from before.
        File.WriteAllText(b.ConfigPath, """{"oauthAccount":{"accountUuid":"acct-c"}}""");
        var bEnd = End.AddMinutes(5);
        File.WriteAllText(b.SamplesPath, System.Text.Json.JsonSerializer.Serialize(Pegged(bEnd)));
        File.WriteAllText(b.LimitsPath, System.Text.Json.JsonSerializer.Serialize(new { Account = "acct-b", Observations = new[] { Hit(bEnd.AddMinutes(-20), bEnd) } }));
        var watch = new PaceLedgerWatch(h.Store, "unused", (l, s) => h.Said.Add((l, s)), (t, _, u) => h.Alerts.Add((t, u)))
        {
            EventsPath = h.Watch.EventsPath,
            FileTicket = s => { h.Filed.Add(s); return "M.ORCH-T999"; },
            AccountDirs = dirs,
        };

        watch.Tick(bEnd.AddMinutes(30));
        var row = watch.Db.LoadLedger().Single(w => w.Account == "acct-c");
        Assert.That(row.LimitHitUtc, Is.Null, "acct-b's old hit is never acct-c's");
        Assert.That(row.Why, Does.Not.Contain("hit the 5-hour limit"));
    }

    /// <summary>M.ORCH-T725: a per-CLI folder signed in as the global account must not hide that account's global rows, or every
    /// global window is re-reported each minute.</summary>
    [Test]
    public void A_per_cli_folder_sharing_the_global_account_doesnt_make_its_global_windows_due_again()
    {
        var dir = temp.New();
        var h = new Harness(Path.Combine(dir, "store"));
        var dirs = new MindAttic.Orchestrator.Sessions.AccountDirs(Path.Combine(dir, "accounts"), Path.Combine(dir, ".claude"), Path.Combine(dir, ".claude.json"));
        const string config = """{"oauthAccount":{"accountUuid":"acct-a"}}""";
        File.WriteAllText(Path.Combine(dir, ".claude.json"), config);
        var a = dirs.For("a@example.com");
        Directory.CreateDirectory(a.Directory);
        File.WriteAllText(a.ConfigPath, config);
        File.WriteAllText(a.SamplesPath, System.Text.Json.JsonSerializer.Serialize(Steady(70, End.AddMinutes(5))));
        h.Watch.Db.AddUsageSamples(Pegged(), DateTime.MinValue);
        var watch = new PaceLedgerWatch(h.Store, "unused", (l, s) => h.Said.Add((l, s)), (t, _, u) => h.Alerts.Add((t, u)))
        {
            EventsPath = h.Watch.EventsPath,
            FileTicket = s => { h.Filed.Add(s); return "M.ORCH-T999"; },
            AccountDirs = dirs,
            Db = h.Watch.Db,
            Account = new ClaudeAccount { ConfigPath = Path.Combine(dir, ".claude.json"), StatePath = Path.Combine(dir, "account.json"), Db = h.Watch.Db },
        };

        watch.Account!.Read(End.AddDays(-1));
        watch.Tick(End.AddMinutes(30));
        Assert.That(watch.Db.LoadLedger().Select(w => (w.Account, w.Grade)), Does.Contain(((string?)"acct-a", WindowGrade.Over)), "the global window is graded");
        Assert.That(h.Alerts.Count(a => a.Title == "Window went over"), Is.EqualTo(1));
        var rows = watch.Db.LoadLedger().Count;
        var alerts = h.Alerts.Count;
        watch.Tick(End.AddMinutes(45));
        watch.Tick(End.AddMinutes(60));
        Assert.That(watch.Db.LoadLedger(), Has.Count.EqualTo(rows), "each window is recorded once");
        Assert.That(h.Alerts, Has.Count.EqualTo(alerts), "an over window is raised once");
    }

    private PaceLedgerWatch WatchWithAccountA(string dir, Harness h, bool withGlobalAccount, out MindAttic.Orchestrator.Sessions.AccountDir a)
    {
        var dirs = new MindAttic.Orchestrator.Sessions.AccountDirs(Path.Combine(dir, "accounts"), Path.Combine(dir, ".claude"), Path.Combine(dir, ".claude.json"));
        a = dirs.For("a@example.com");
        Directory.CreateDirectory(a.Directory);
        File.WriteAllText(a.ConfigPath, """{"oauthAccount":{"accountUuid":"acct-a"}}""");
        return new PaceLedgerWatch(h.Store, "unused", (l, s) => h.Said.Add((l, s)), (t, _, u) => h.Alerts.Add((t, u)))
        {
            EventsPath = h.Watch.EventsPath,
            FileTicket = s => { h.Filed.Add(s); return "M.ORCH-T999"; },
            AccountDirs = dirs,
            Db = h.Watch.Db,
            Account = withGlobalAccount
                ? new ClaudeAccount { ConfigPath = Path.Combine(dir, ".claude.json"), StatePath = Path.Combine(dir, "account.json"), Db = h.Watch.Db }
                : null,
        };
    }

    /// <summary>M.ORCH-T2008: the per-CLI pass runs after the global pass in the same tick; it must see the rows the global pass just
    /// took, or it grades the same stretch from its own samples and adds a second window a couple of hours off the first.</summary>
    [Test]
    public void The_per_cli_pass_doesnt_add_a_second_window_beside_one_the_global_pass_just_took()
    {
        var dir = temp.New();
        var h = new Harness(Path.Combine(dir, "store"));
        var watch = WatchWithAccountA(dir, h, withGlobalAccount: false, out var a);
        // The global meter and the per-CLI login's own meter saw the same stretch, their windows' resets two hours apart.
        h.Watch.Db.AddUsageSamples(Steady(70), DateTime.MinValue);
        File.WriteAllText(a.SamplesPath, System.Text.Json.JsonSerializer.Serialize(Steady(70, End.AddHours(2))));

        watch.Tick(End.AddHours(3));
        Assert.That(watch.Db.LoadLedger(), Has.Count.EqualTo(1), "one window for the stretch, not one per pass");
        watch.Tick(End.AddHours(3).AddMinutes(5));
        Assert.That(watch.Db.LoadLedger(), Has.Count.EqualTo(1), "and the next tick doesn't add the other either");
    }

    /// <summary>M.ORCH-T2008: when the sign-in record can't say who was signed in globally (no record for the moment), a per-CLI
    /// login's row overlapping a global window must still hide it from the overlap dedupe, not be dropped as "another account's".</summary>
    [Test]
    public void An_unknown_global_account_doesnt_hide_a_per_cli_row_from_the_overlap_dedupe()
    {
        var dir = temp.New();
        var h = new Harness(Path.Combine(dir, "store"));
        var watch = WatchWithAccountA(dir, h, withGlobalAccount: true, out _);
        // a@example.com's own window is already in the ledger, ending two hours after the global meter's.
        var perCli = PaceLedger.Build(End.AddHours(2), Steady(70, End.AddHours(2)), [], []) with { Account = "acct-a" };
        watch.Db.AppendLedger([perCli]);
        h.Watch.Db.AddUsageSamples(Steady(70), DateTime.MinValue);

        watch.Tick(End.AddHours(3));
        Assert.That(watch.Db.LoadLedger().Select(w => w.Account), Is.EqualTo(new string?[] { "acct-a" }), "the global window overlapping it isn't recorded a second time");
    }
}
