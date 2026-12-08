using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.Logins;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The login cards' bar maths and the chart series, in Core with no WPF (M.ORCH-T3681).</summary>
[TestFixture]
public sealed class LoginCardsModelTests
{
    private static readonly DateTime Start = new(2026, 10, 16, 14, 0, 0, DateTimeKind.Utc);

    private static Utilization Window(double now, double projected, double exponent = 1, params (double Hours, double Percent)[] line) =>
        new(Start, Start.AddHours(5), Start.AddHours(3), 80, [.. line.Select(p => new UtilizationPoint(Start.AddHours(p.Hours), p.Percent))],
            now, 10, projected, TimeSpan.Zero, exponent);

    [TestCase(null, UsageBand.Low)]
    [TestCase(0d, UsageBand.Low)]
    [TestCase(33d, UsageBand.Low)]
    [TestCase(34d, UsageBand.Mid)]
    [TestCase(66d, UsageBand.Mid)]
    [TestCase(67d, UsageBand.High)]
    [TestCase(100d, UsageBand.High)]
    public void The_band_is_fixed_on_the_raw_percentage(double? used, UsageBand band) =>
        Assert.That(LoginCardsModel.BandOf(used), Is.EqualTo(band));

    [Test]
    public void A_bar_fills_to_its_percent_never_below_zero()
    {
        Assert.That(LoginCardsModel.BarPercent(null), Is.Zero, "no reading yet is an empty bar");
        Assert.That(LoginCardsModel.BarPercent(-3), Is.Zero);
        Assert.That(LoginCardsModel.BarPercent(42.5), Is.EqualTo(42.5));
        Assert.That(new UsageWindow(70, null).Bar, Is.EqualTo(70));
        Assert.That(new UsageWindow(70, null).Band, Is.EqualTo(UsageBand.High));
    }

    [Test]
    public void A_card_reads_its_windows_from_the_roster_row_as_of_now()
    {
        var now = Start;
        var row = new AccountRow
        {
            Account = "a/org", Email = "a@x.com", Org = "Org",
            FiveHourPercent = 40, FiveHourResetUtc = now.AddHours(2),
            WeekPercent = 75, WeekResetUtc = now.AddHours(-1),
        };

        var card = LoginCardsModel.Card("a@x.com", "A", "#123456", row, now, signedIn: true, locked: false, off: false, billing: "Team");

        Assert.That(card.FiveHour, Is.EqualTo(new UsageWindow(40, now.AddHours(2))));
        Assert.That(card.Weekly.Used, Is.Zero, "a week whose reset has passed reads as 0% used");
        Assert.That(card.Org, Is.EqualTo("Org"));
        Assert.That(card.Billing, Is.EqualTo("Team"));

        var unknown = LoginCardsModel.Card("b@x.com", "B", null, null, now, signedIn: false, locked: true, off: true, billing: null);
        Assert.That(unknown.FiveHour, Is.EqualTo(new UsageWindow(null, null)));
        Assert.That(unknown.Weekly.Bar, Is.Zero);
        Assert.That((unknown.Locked, unknown.Off, unknown.SignedIn), Is.EqualTo((true, true, false)));
    }

    [Test]
    public void A_chart_carries_the_logins_cutoffs_and_a_solo_ultra_login_has_no_five_hour_series()
    {
        var u = Window(50, 70, line: [(0, 0), (3, 50)]);
        var cutoffs = new[] { new UsageCutoff { Email = "custom@x.com", WeeklyPercent = 85, FiveHourPercent = 95 } };

        var plain = LoginCardsModel.Chart("a@x.com", u, u, hasFiveHourWindow: true, cutoffs);
        Assert.That((plain.FiveHourCutoffPercent, plain.WeeklyCutoffPercent), Is.EqualTo((98, 90)), "the defaults");
        Assert.That(plain.FiveHour, Is.Not.Null);
        Assert.That(plain.Weekly, Is.Not.Null);

        var custom = LoginCardsModel.Chart("custom@x.com", u, null, hasFiveHourWindow: true, cutoffs);
        Assert.That((custom.FiveHourCutoffPercent, custom.WeeklyCutoffPercent), Is.EqualTo((95, 85)));
        Assert.That(custom.Weekly, Is.Null);

        Assert.That(LoginCardsModel.Chart("ultra@x.com", u, u, hasFiveHourWindow: false, null).FiveHour, Is.Null);
    }

    [Test]
    public void The_target_is_an_accent_level_and_the_pace_a_dashed_line_reaching_it_at_the_reset()
    {
        var s = LoginCharts.FiveHour(Window(50, 70, line: [(0, 0), (1, 10), (3, 50)]));

        var target = s.ReferenceLines![0];
        Assert.That(target.Label, Is.EqualTo("80% target"));
        Assert.That(target.Tone, Is.EqualTo(ChartTone.Accent));
        Assert.That(target.Path.Select(p => p.Percent), Is.EqualTo(new[] { 80d, 80d }));
        var pace = s.ReferenceLines[1];
        Assert.That(pace.Dash, Is.EqualTo(ChartDash.Dashed));
        Assert.That(pace.Tone, Is.Null);
        Assert.That(pace.Path, Has.Count.EqualTo(2), "straight on the linear profile");
        Assert.That(pace.Path[^1].Percent, Is.EqualTo(80).Within(1e-9));
        Assert.That(LoginCharts.FiveHour(Window(50, 70, exponent: 0.5, line: [(0, 0), (3, 50)])).ReferenceLines![1].Path,
            Has.Count.EqualTo(61), "the front-loaded curve");
    }

    [Test]
    public void Each_stretch_is_toned_by_the_pace_and_the_projection_by_where_it_lands()
    {
        // Pace at 1h is 16%, at 3h 48%: 10% at 1h is under, 50% at 3h over.
        var s = LoginCharts.FiveHour(Window(50, 70, line: [(0, 0), (1, 10), (3, 50)]));

        Assert.That(s.Points.Select(p => p.Tone), Is.EqualTo(new ChartTone?[] { ChartTone.Good, ChartTone.Good, ChartTone.Bad }));
        Assert.That(s.EndLabel, Is.EqualTo("now 50%"));
        Assert.That(s.Projection!.Label, Is.EqualTo("70% at reset"));
        Assert.That(s.Projection.Tone, Is.EqualTo(ChartTone.Good));
        Assert.That(LoginCharts.FiveHour(Window(50, 90, line: [(0, 0)])).Projection!.Tone, Is.EqualTo(ChartTone.Warn));
        Assert.That(LoginCharts.FiveHour(Window(50, 110, line: [(0, 0)])).Projection!.Tone, Is.EqualTo(ChartTone.Bad));
    }

    [Test]
    public void Compact_keeps_the_lines_with_only_the_projected_percent_labelled()
    {
        var u = Window(50, 70, line: [(0, 0), (3, 50)]);
        foreach (var s in new[] { LoginCharts.FiveHour(u, compact: true), LoginCharts.Weekly(u, compact: true) })
        {
            Assert.That(s.EndLabel, Is.Null);
            Assert.That(s.Projection!.Label, Is.EqualTo("70%"));
            Assert.That(s.ReferenceLines!.Select(l => l.Label), Is.All.Null);
            Assert.That(s.ReferenceLines, Has.Count.EqualTo(2));
        }
    }

    [Test]
    public void Ended_idle_and_unknown_windows_have_their_own_forms()
    {
        var ended = LoginCharts.FiveHour(Window(55, 55, line: [(0, 0), (3, 55)]) with { Ended = true });
        Assert.That(ended.EndLabel, Is.EqualTo("ended 55%"));
        Assert.That(ended.Projection, Is.Null);

        var empty = LoginCharts.Weekly(new Utilization(Start, Start.AddDays(7), Start, 80, [], 0, 0, 0, TimeSpan.Zero, Ended: true));
        Assert.That(empty.Points, Is.Empty);
        Assert.That(empty.ReferenceLines, Is.Null);

        var idle = LoginCharts.FiveHour(Window(85, 85, line: [(0, 85), (5, 85)]) with { Idle = true });
        Assert.That(idle.EndLabel, Is.EqualTo("idle 85%"));
        Assert.That(idle.Points.Select(p => p.Tone), Is.All.EqualTo(ChartTone.Bad), "over the 80% target");
        Assert.That(idle.ReferenceLines, Has.Count.EqualTo(1), "the target only");

        var unknown = LoginCharts.FiveHour(Window(0, 0) with { Unknown = true });
        Assert.That(unknown.Points, Is.Empty);
        Assert.That(unknown.ReferenceLines, Has.Count.EqualTo(1));
    }

    [Test]
    public void The_terminal_chart_takes_its_share_floored_and_capped()
    {
        Assert.That(TerminalChartSize.HeightFor(1000), Is.EqualTo(120).Within(0.001));
        Assert.That(TerminalChartSize.HeightFor(4000), Is.EqualTo(TerminalChartSize.MaxHeight));
        Assert.That(TerminalChartSize.HeightFor(300), Is.EqualTo(TerminalChartSize.MinHeight));
        Assert.That(TerminalChartSize.HeightFor(160), Is.EqualTo(40).Within(0.001), "the floor gives way to a quarter of a short frame");
        Assert.That(TerminalChartSize.HeightFor(double.NaN), Is.Zero);
    }

    [Test]
    public void Rows_are_found_by_email_or_the_current_account()
    {
        AccountRow[] rows = [new() { Account = "a/org", Email = "a@x.com" }, new() { Account = "b/org", Email = "b@x.com" }];
        Assert.That(LoginCardsModel.RowFor(rows, "A@X.com", "b/org")?.Account, Is.EqualTo("a/org"));
        Assert.That(LoginCardsModel.RowFor(rows, null, "b/org")?.Account, Is.EqualTo("b/org"));
        Assert.That(LoginCardsModel.RowFor(rows, null, null), Is.Null);
        Assert.That(LoginCardsModel.CanAddCli(signedIn: true, locked: true), Is.False);
        Assert.That(LoginCardsModel.AddCliLockedTip(false), Is.Null);
    }

    [Test]
    public void Updating_the_slices_runs_on_the_scheduler_and_reports_only_a_change()
    {
        var scheduler = new RecordingScheduler();
        var model = new LoginCardsModel(scheduler);
        var changes = 0;
        model.Changed += (_, _) => changes++;
        var card = new LoginCard("a@x.com", "A", null, true, false, false, new(10, null), new(20, null), null, null);
        IReadOnlyList<LoginCard> logins = [card];
        IReadOnlyList<LoginChart> charts = [];

        model.Update(logins, charts);
        Assert.That(model.Logins, Is.Empty, "nothing changes until the scheduler runs it");
        scheduler.RunAll();
        Assert.That(model.Logins, Is.EqualTo(logins));
        Assert.That(changes, Is.EqualTo(1));

        model.Update([card with { }], charts);
        scheduler.RunAll();
        Assert.That(changes, Is.EqualTo(1), "an equal card is no change");
    }

    [Test]
    public void The_published_slices_carry_the_fed_cards_and_charts()
    {
        var scheduler = new RecordingScheduler();
        var model = new LoginCardsModel(scheduler);
        var published = 0;
        model.LoginsSource.Changed += () => published++;
        var team = new LoginCard("a@x.com", "A", "#123456", true, false, false, new(40, Start.AddHours(2)), new(75, Start.AddDays(3)), "Team", "Org");
        var ultra = new LoginCard("b@x.com", "B", null, true, true, true, new(null, null), new(12, null), "Ultra", null);
        UsageCutoff[] cutoffs = [new() { Email = "a@x.com", WeeklyPercent = 95, FiveHourPercent = 60 }];
        var teamChart = LoginCardsModel.Chart("a@x.com", Window(30, 50, line: (1, 30)), Window(60, 70, line: (1, 60)), hasFiveHourWindow: true, cutoffs);
        var ultraChart = LoginCardsModel.Chart("b@x.com", Window(30, 50), Window(12, 20), hasFiveHourWindow: false, cutoffs,
            fiveHourFallback: 95, weeklyFallback: 88);

        model.Update([team, ultra], [teamChart, ultraChart]);
        scheduler.RunAll();

        Assert.That(model.LoginsSource.Value.Logins, Is.EqualTo(new[] { team, ultra }));
        Assert.That(published, Is.EqualTo(1));
        var charts = model.ChartsSource.Value.Charts;
        Assert.That(charts.Select(c => c.Email), Is.EqualTo(new[] { "a@x.com", "b@x.com" }));
        Assert.That((charts[0].FiveHourCutoffPercent, charts[0].WeeklyCutoffPercent), Is.EqualTo((60, 95)), "the login's own cutoffs");
        Assert.That(charts[0].FiveHour, Is.Not.Null);
        Assert.That((charts[1].FiveHourCutoffPercent, charts[1].WeeklyCutoffPercent), Is.EqualTo((95, 88)), "the live settings with none of its own");
        Assert.That(charts[1].FiveHour, Is.Null, "a solo Ultra login has no 5-hour series");
        Assert.That(charts[1].Weekly, Is.Not.Null);
    }

    private sealed class RecordingScheduler : IUiScheduler
    {
        private readonly List<Action> posted = [];

        public void Post(Action work) => posted.Add(work);

        public void PostIdle(Action work) => posted.Add(work);

        public void RunAll()
        {
            var now = posted.ToArray();
            posted.Clear();
            foreach (var work in now) work();
        }
    }
}
