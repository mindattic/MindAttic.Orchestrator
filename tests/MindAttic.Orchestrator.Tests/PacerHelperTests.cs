using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Settings;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The edges of Pacer's small helpers, each pinned on its own (M.ORCH-T127).</summary>
public sealed class PacerHelperTests
{
    private static readonly DateTime Day = new(2026, 10, 13, 0, 0, 0, DateTimeKind.Utc);

    private static UsageEvent At(int hour, int minute, long output, long cacheRead = 0) =>
        new(Day.AddHours(hour).AddMinutes(minute), new TokenUsage(0, 0, cacheRead, output));

    // ── SubagentAllowance ───────────────────────────────────────────────────

    [TestCase(0)]
    [TestCase(-3)]
    public void No_subagent_ceiling_allows_none(int max) =>
        Assert.That(Pacer.SubagentAllowance(10_000, 0, 100, 2, max), Is.Zero);

    [TestCase(0.0)]
    [TestCase(-500.0)]
    public void No_sustainable_rate_allows_no_subagents(double sustainable) =>
        Assert.That(Pacer.SubagentAllowance(sustainable, 0, 100, 4, 16), Is.Zero);

    [Test]
    public void The_subagent_allowance_is_clamped_between_one_and_the_ceiling()
    {
        Assert.That(Pacer.SubagentAllowance(10_000, 0, 100, 0, 8), Is.EqualTo(8), "100 more fit, the ceiling caps it");
        Assert.That(Pacer.SubagentAllowance(10_000, 0, 100, int.MaxValue, 8), Is.EqualTo(8), "a huge running count doesn't overflow");
        Assert.That(Pacer.SubagentAllowance(2000, 100_000, 500, 0, 16), Is.EqualTo(1), "far over: still one, a held spawn waits");
        Assert.That(Pacer.SubagentAllowance(2000, 3000, null, 0, 16), Is.EqualTo(1), "no history and over: one less than none is still one");
    }

    [Test]
    public void Over_demand_drains_the_allowance_below_what_is_running()
    {
        Assert.That(Pacer.SubagentAllowance(2000, 4000, 500, 10, 16), Is.EqualTo(6), "2,000/h over at 500/h each: four fewer than the ten running");
        Assert.That(Pacer.SubagentAllowance(2000, 2100, 500, 10, 16), Is.EqualTo(9), "any overage rounds down to at least one fewer");
        Assert.That(Pacer.SubagentAllowance(2000, 3000, null, 5, 16), Is.EqualTo(4), "no history and over: one fewer");
        Assert.That(Pacer.SubagentAllowance(2000, 1000, 0, 3, 16), Is.EqualTo(5), "a zero per-agent cost counts as no history: two more");
    }

    // ── SpareSessions ───────────────────────────────────────────────────────

    [Test]
    public void With_no_session_history_one_spare_session_while_there_is_room_else_none()
    {
        Assert.That(Pacer.SpareSessions(2000, 1000, null), Is.EqualTo(1));
        Assert.That(Pacer.SpareSessions(2000, 1000, 0), Is.EqualTo(1), "a zero cost counts as no history");
        Assert.That(Pacer.SpareSessions(2000, 2000, null), Is.Zero, "exactly at the rate: no room");
        Assert.That(Pacer.SpareSessions(2000, 3000, null), Is.Zero, "over without history is zero, not negative");
    }

    [TestCase(0.0)]
    [TestCase(-100.0)]
    public void No_sustainable_rate_leaves_no_spare_sessions(double sustainable)
    {
        Assert.That(Pacer.SpareSessions(sustainable, 0, 500), Is.Zero);
        Assert.That(Pacer.SpareSessions(sustainable, 0, null), Is.Zero);
    }

    [Test]
    public void Spare_sessions_round_down_and_go_negative_when_over()
    {
        Assert.That(Pacer.SpareSessions(2000, 1000, 300), Is.EqualTo(3), "1,000/h spare over 300/h is 3.3: three");
        Assert.That(Pacer.SpareSessions(2000, 3000, 500), Is.EqualTo(-2), "1,000/h over: two sessions too many");
        Assert.That(Pacer.SpareSessions(2000, 2100, 500), Is.EqualTo(-1), "any overage is at least one too many");
    }

    [Test]
    public void Spare_sessions_are_clamped_to_plus_or_minus_a_hundred()
    {
        Assert.That(Pacer.SpareSessions(1e9, 0, 1), Is.EqualTo(100));
        Assert.That(Pacer.SpareSessions(1, 1e9, 1), Is.EqualTo(-100));
    }

    // ── Unheld ──────────────────────────────────────────────────────────────

    [TestCase(1000, 0, 1000, TestName = "Unheld_with_no_hold_is_the_measured_rate")]
    [TestCase(1000, 20, 2000, TestName = "Unheld_a_hold_equal_to_the_step_doubles_it")]
    [TestCase(1000, 60, 4000, TestName = "Unheld_scales_by_step_plus_hold_over_step")]
    [TestCase(1000, -30, 1000, TestName = "Unheld_a_negative_hold_counts_as_none")]
    [TestCase(0, 100, 0, TestName = "Unheld_nothing_measured_stays_nothing")]
    public void Unheld_scales_by_the_hold(double measured, double held, double expected) =>
        Assert.That(Pacer.Unheld(measured, held), Is.EqualTo(expected).Within(1e-9));

    // ── AgentDelay ──────────────────────────────────────────────────────────

    [Test]
    public void Agents_are_held_by_default_once_demand_outpaces_the_sustainable_rate()
    {
        // M.ORCH-T706 hard-coded this off; restored by M.ORCH-T1750 (a lone CLI with no subagents to cap ran a window
        // from ~20% to 91.6% while its pace line sat at 34%, since nothing else holds a CLI's own main thread back).
        Assert.That(new OrchestratorSettings().ThrottleAgents, Is.True);
        Assert.That(Pacer.AgentDelay(100_000, 2000, 0, 98, new OrchestratorSettings { MaxAgentDelaySeconds = 300 }), Is.EqualTo(300), "far over demand hits the ceiling");
        Assert.That(Pacer.AgentDelay(100, 0, 0, 98, new OrchestratorSettings { MaxAgentDelaySeconds = 300 }), Is.EqualTo(300), "no room at all hits the ceiling too");
    }

    [Test]
    public void With_agent_throttling_off_nobody_is_held()
    {
        var off = new OrchestratorSettings { ThrottleAgents = false };
        Assert.That(Pacer.AgentDelay(100_000, 2000, 0, 98, off), Is.Zero);
        Assert.That(Pacer.AgentDelay(100, 0, 0, 98, off), Is.Zero, "not even out of room");
        Assert.That(Pacer.AgentDelay(100_000, 2000, 0, 98, new OrchestratorSettings { MaxAgentDelaySeconds = 0 }), Is.Zero, "a zero ceiling is off too");
        Assert.That(Pacer.AgentDelay(100_000, 2000, 0, 98, new OrchestratorSettings { MaxAgentDelaySeconds = -5 }), Is.Zero, "and so is a negative one");
        Assert.That(Pacer.AgentDelay(100_000, 2000, 0, 97, off), Is.Zero, "not even far up the ramp");
    }

    [Test]
    public void No_hold_under_the_throttle_start_however_fast_the_burn()
    {
        // M.ORCH-T2943: tool calls were held 3-45s at 28% used.
        var s = new OrchestratorSettings();
        Assert.That((s.ThrottleStartPercent, s.ThrottleRampExponent), Is.EqualTo((50.0, 2.0)));
        Assert.That(Pacer.AgentDelay(1e9, 2000, 0, 28, s), Is.Zero, "the incident: a huge burn at 28%");
        Assert.That(Pacer.AgentDelay(100, 0, 0, 49.9, s), Is.Zero, "not even out of room, just under the start");
        Assert.That(Pacer.AgentDelay(1e9, 2000, 0, 50, s), Is.Zero, "the start line itself holds nothing yet");
    }

    [Test]
    public void The_hold_ramps_from_tiny_past_the_start_to_full_near_the_target()
    {
        var s = new OrchestratorSettings { MaxAgentDelaySeconds = 300 };
        Assert.That(Pacer.AgentDelay(1e9, 2000, 0, 51, s), Is.GreaterThan(0).And.LessThan(1), "just past 50%: a fraction of a second");
        Assert.That(Pacer.AgentDelay(1e9, 2000, 0, 97, s), Is.EqualTo(300 * Math.Pow(47.0 / 48, 2)).Within(1e-9), "a point under the 98% target: nearly all of it");
        Assert.That(Pacer.AgentDelay(1e9, 2000, 0, 98, s), Is.EqualTo(300), "at the target: the full hold");
        Assert.That(Pacer.AgentDelay(1000, 2000, 0, 97, s), Is.Zero, "demand that fits is never held, however far up the ramp");
    }

    [TestCase(1.0, 150.0)]
    [TestCase(2.0, 75.0)]
    [TestCase(4.0, 18.75)]
    public void The_ramp_exponent_shapes_the_hold_halfway_up(double exponent, double expected)
    {
        // 74% is halfway from the 50% start to the 98% target.
        var s = new OrchestratorSettings { MaxAgentDelaySeconds = 300, ThrottleRampExponent = exponent };
        Assert.That(Pacer.AgentDelay(1e9, 2000, 0, 74, s), Is.EqualTo(expected).Within(1e-9));
    }

    // ── TypicalPerSession ───────────────────────────────────────────────────

    [Test]
    public void Typical_session_cost_is_null_without_events_in_the_window()
    {
        Assert.That(Pacer.TypicalPerSession([], Day), Is.Null);
        Assert.That(Pacer.TypicalPerSession([[]], Day), Is.Null);
        Assert.That(Pacer.TypicalPerSession([[At(1, 0, 500)]], Day.AddHours(2)), Is.Null, "everything is before the window");
        Assert.That(Pacer.TypicalPerSession([[At(2, 0, 100)]], Day.AddHours(2)), Is.EqualTo(600), "an event right at the start counts");
    }

    [Test]
    public void A_ten_minute_bucket_sums_its_fresh_tokens_into_an_hourly_rate()
    {
        Assert.That(Pacer.TypicalPerSession([[At(10, 0, 100), At(10, 9, 100)]], Day), Is.EqualTo(1200), "both in 10:00-10:10: 200 per 10 minutes");
        Assert.That(Pacer.TypicalPerSession([[At(10, 0, 100, cacheRead: 1_000_000)]], Day), Is.EqualTo(600), "cache reads aren't fresh");
    }

    [Test]
    public void Buckets_are_aligned_to_the_clock_and_kept_apart_per_session()
    {
        // 10:08 and 10:12 straddle 10:10: two buckets (600/h and 1,800/h), with the other session's 1,200/h between them.
        Assert.That(Pacer.TypicalPerSession([[At(10, 8, 100), At(10, 12, 300)], [At(10, 5, 200)]], Day), Is.EqualTo(1200));
        // Two sessions in the same 10 minutes are two stretches of one session's cost, not one combined stretch.
        Assert.That(Pacer.TypicalPerSession([[At(10, 0, 100)], [At(10, 1, 100)]], Day), Is.EqualTo(600));
    }

    [Test]
    public void With_an_even_count_the_upper_middle_bucket_is_the_median()
    {
        IReadOnlyList<UsageEvent> s = [At(10, 0, 400), At(10, 10, 100), At(10, 20, 300), At(10, 30, 200)];
        Assert.That(Pacer.TypicalPerSession([s], Day), Is.EqualTo(1800), "600, 1,200, 1,800, 2,400 an hour: index two");
    }

    // CapByStopHeadroom (M.ORCH-T959)

    private static Pace Allowing(int allowance, int running = 0, bool stop = false) =>
        new(PaceMode.Open, 4, 1_000, 0, null, "5-hour", null, "On pace.") { SubagentAllowance = allowance, Subagents = running, Stop = stop };

    [TestCase(88.0, 3)]
    [TestCase(92.0, 2)]
    [TestCase(96.0, 1)]
    [TestCase(98.5, 0)]
    [TestCase(99.0, 0)]
    [TestCase(100.0, 0)]
    public void Room_under_the_stop_limits_how_many_subagents_start(double percent, int expected) =>
        Assert.That(Pacer.CapByStopHeadroom(Allowing(4), percent, 99, new OrchestratorSettings()).SubagentAllowance, Is.EqualTo(expected));

    [Test]
    public void Subagents_already_running_are_never_cut_by_the_headroom() =>
        Assert.That(Pacer.CapByStopHeadroom(Allowing(6, running: 5), 97, 99, new OrchestratorSettings()).SubagentAllowance, Is.EqualTo(5));

    [Test]
    public void Plenty_of_room_no_report_or_the_stop_leave_the_allowance_alone()
    {
        Assert.That(Pacer.CapByStopHeadroom(Allowing(4), 40, 99, new OrchestratorSettings()).SubagentAllowance, Is.EqualTo(4));
        Assert.That(Pacer.CapByStopHeadroom(Allowing(4), null, 99, new OrchestratorSettings()).SubagentAllowance, Is.EqualTo(4));
        Assert.That(Pacer.CapByStopHeadroom(Allowing(0), 98, 99, new OrchestratorSettings()).SubagentAllowance, Is.Zero);
        Assert.That(Pacer.CapByStopHeadroom(Allowing(4, stop: true), 98, 99, new OrchestratorSettings()).SubagentAllowance, Is.EqualTo(4));
    }

    [Test]
    public void The_stop_is_the_lowest_of_the_hooks_stop_the_pace_target_and_the_weekly_ceiling()
    {
        // M.ORCH-T1003: the headroom was measured to a fixed 99%.
        Assert.That(Pacer.StopPercent(new OrchestratorSettings()), Is.EqualTo(98), "the default pace target");
        Assert.That(Pacer.StopPercent(new OrchestratorSettings { PaceTargetPercent = 90 }), Is.EqualTo(90), "a member's own 5-hour cutoff");
        Assert.That(Pacer.StopPercent(new OrchestratorSettings { PaceTargetPercent = 100 }), Is.EqualTo(PaceLedger.TargetPercent), "never past the hooks' stop");
        var week = new WeeklyCap(80, null, null, 72.5, 3, 98);
        Assert.That(Pacer.StopPercent(new OrchestratorSettings(), week), Is.EqualTo(72.5), "the week's ceiling, at full precision");
        // At a 90% stop and 84% used, 2 more fit, not 5.
        Assert.That(Pacer.CapByStopHeadroom(Allowing(5), 84, Pacer.StopPercent(new OrchestratorSettings { PaceTargetPercent = 90 }), new OrchestratorSettings()).SubagentAllowance, Is.EqualTo(2));
    }

    [Test]
    public void A_bigger_headroom_setting_fits_fewer_subagents()
    {
        // Stop 90, used 84, no burst margin (90 is under the default 96 margin line): 6 points of room.
        // The default 3-point headroom fits 2 (M.ORCH-T1003's own case above); a 6-point headroom fits only 1.
        var wide = new OrchestratorSettings { HeadroomPerSubagentPercent = 6 };
        Assert.That(Pacer.CapByStopHeadroom(Allowing(5), 84, 90, wide).SubagentAllowance, Is.EqualTo(1));
    }

    [Test]
    public void A_higher_burst_margin_line_removes_the_margin_for_a_stop_under_it()
    {
        // Stop 97 is at or above the default 96 margin line, so the default settings add the burst margin (capped at
        // PaceLedger.TargetPercent, 99): room 99, 3 more fit at 90% used. Raising the margin line past 97 removes it:
        // room is the stop itself, 97, so only 2 fit.
        Assert.That(Pacer.CapByStopHeadroom(Allowing(5), 90, 97, new OrchestratorSettings()).SubagentAllowance, Is.EqualTo(3));
        var raised = new OrchestratorSettings { BurstMarginFromPercent = 98 };
        Assert.That(Pacer.CapByStopHeadroom(Allowing(5), 90, 97, raised).SubagentAllowance, Is.EqualTo(2));
    }

    [Test]
    public void A_non_positive_headroom_setting_falls_back_to_the_default_instead_of_dividing_by_zero()
    {
        var zero = new OrchestratorSettings { HeadroomPerSubagentPercent = 0 };
        // Same as the default-settings case at 96% against a 99% stop (TestCase above): 1 fits, not Infinity/NaN/MinValue.
        Assert.That(Pacer.CapByStopHeadroom(Allowing(4), 96, 99, zero).SubagentAllowance, Is.EqualTo(1));
    }

    [Test]
    public void The_three_settings_round_trip_through_the_vault_values()
    {
        var s = new OrchestratorSettings { HeadroomPerSubagentPercent = 6, BurstMarginFromPercent = 97, StopBurstMarginPercent = 4 };
        var vault = OrchestratorVaultSettings.From(s);
        Assert.That(vault.HeadroomPerSubagentPercent, Is.EqualTo(6));
        Assert.That(vault.BurstMarginFromPercent, Is.EqualTo(97));
        Assert.That(vault.StopBurstMarginPercent, Is.EqualTo(4));
        var back = vault.ApplyTo(new OrchestratorSettings());
        Assert.That(back.HeadroomPerSubagentPercent, Is.EqualTo(6));
        Assert.That(back.BurstMarginFromPercent, Is.EqualTo(97));
        Assert.That(back.StopBurstMarginPercent, Is.EqualTo(4));
    }
}
