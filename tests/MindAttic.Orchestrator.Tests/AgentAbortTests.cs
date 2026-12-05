using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Settings;
using MindAttic.Tickets.Log;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T786, refined by M.ORCH-T2779: the last-resort cool-off. Fires either when the new-start cool-off is
/// already on and the trend is still past the pace line, or -- at once, no wait -- when a login's usage is already at or
/// past its cutoff (most often several subagents started at once before their spend was reflected). Either way the
/// orchestrator aborts just enough ticket subagents (not landing first, strictly fewest tokens spent so far first, ties
/// broken by earliest start time, never by burn rate) to bend it back under, releases their claims and puts their tickets
/// first in the queue; a manual session's own subagents are never touched.</summary>
public sealed class AgentAbortTests
{
    // Now as the clock has it: a subagent's mark is only alive within hours of its file's own time.
    private static readonly DateTime Now = DateTime.UtcNow;
    private static readonly DateTime End = Now.AddHours(3);

    /// <summary>Three hours left, on course for <paramref name="projected"/>% against the 98% line.</summary>
    private static Utilization Trend(double projected, DateTime? now = null) =>
        new(End.AddHours(-5), End, now ?? Now, 98, [], 50, 10, projected, TimeSpan.Zero);

    private static AbortCandidate C(string id, double rate, DateTime? startedUtc = null, bool landing = false, long tokensSpent = 0) =>
        new(id, "A-T" + id[1..], rate, landing, tokensSpent, startedUtc ?? Now);

    [Test]
    public void It_aborts_strictly_by_tokens_spent_not_start_time_or_burn_rate()
    {
        // a1 is oldest (started -4h) and burns fastest (10%/h) but has middling tokens spent (50k).
        // a2 is middle-aged (-2h), burns slowest (1%/h), and has spent the fewest tokens (5k).
        // a3 is the most recently started (-10m, the "youngest") yet has already spent the most tokens (80k).
        var running = new[]
        {
            C("a1", 10, Now.AddHours(-4), tokensSpent: 50_000),
            C("a2", 1, Now.AddHours(-2), tokensSpent: 5_000),
            C("a3", 5, Now.AddMinutes(-10), tokensSpent: 80_000),
        };
        // 2%/h to shed: a2 (fewest tokens, 5k) goes first but its 1%/h isn't enough alone, so next-fewest (a1, 50k) joins.
        Assert.That(AgentAbort.Choose(Trend(104), running, [], Now).Select(c => c.AgentId), Is.EqualTo(new[] { "a2", "a1" }),
            "fewest tokens spent (a2) goes first; a3, the youngest, is skipped even though it's most recently started, because it already spent the most");
        Assert.That(AgentAbort.Choose(Trend(143), running, [], Now).Select(c => c.AgentId), Is.EqualTo(new[] { "a2", "a1", "a3" }),
            "only once a2 and a1 together still can't cover it does a3 -- the most-recently-started, but the biggest spender -- join, and last");
        Assert.That(AgentAbort.Choose(Trend(98), running, [], Now), Is.Empty, "on the line is not past it");
        Assert.That(AgentAbort.Choose(Trend(90), running, [], Now), Is.Empty, "under the line");
    }

    [Test]
    public void A_transcripts_agent_id_is_keyed_as_its_mark_is_named()
    {
        // The transcript names it agent-<id> (its file name); the gate's mark, bare <id> (bughunt 2026-10-27).
        Assert.That(AgentAbort.MarkName(AgentAbort.BareId("agent-a1b2c3")), Is.EqualTo("a1b2c3"));
        Assert.That(AgentAbort.BareId("a1b2c3"), Is.EqualTo("a1b2c3"), "already bare: unchanged");
    }

    [Test]
    public void One_landing_its_work_is_aborted_last()
    {
        // a1 is the youngest of all three (and burns the most) but is landing its work. a2 and a3 are tied on tokens
        // spent (both unset, 0), so the tie is broken by earliest start time: a3 (-2h) ahead of a2 (-1h).
        var running = new[] { C("a1", 9, Now, landing: true), C("a2", 4, Now.AddHours(-1)), C("a3", 3, Now.AddHours(-2)) };
        Assert.That(AgentAbort.Choose(Trend(116), running, [], Now).Select(c => c.AgentId), Is.EqualTo(new[] { "a3", "a2" }),
            "a1 is landing: the ones at a safe stop go first, whatever its age or burn rate");
        Assert.That(AgentAbort.Landing("Commit and push the change"), Is.True);
        Assert.That(AgentAbort.Landing("Running git rebase origin/main"), Is.True);
        Assert.That(AgentAbort.Landing("Editing Daemon.cs"), Is.False);
        Assert.That(AgentAbort.Landing(null), Is.False);
    }

    [Test]
    public void Recent_aborts_still_in_the_trend_are_counted_as_shed_while_they_roll_out()
    {
        var running = new[] { C("a2", 5), C("a3", 3) };
        // 6%/h over, but one aborted a minute ago burned 7%/h: most of it is still in the 10-minute rate, nothing more goes.
        Assert.That(AgentAbort.Choose(Trend(116), running, [new AbortMark("a1", Now.AddMinutes(-1), 7)], Now), Is.Empty);
        // Rolled out (past the settle time): the trend is what it is, and it's still over.
        Assert.That(AgentAbort.Choose(Trend(116), running, [new AbortMark("a1", Now.AddMinutes(-11), 7)], Now).Select(c => c.AgentId),
            Is.EqualTo(new[] { "a2", "a3" }));
    }

    [Test]
    public void It_is_due_only_once_the_cool_off_has_had_its_chance()
    {
        var cooling = new Pace(PaceMode.Open, 6, 10_000, 0, 1_000, "5-hour", End, "On pace.") { SubagentAllowance = 4, Subagents = 6, CoolOffPercent = 118 };
        var after = TimeSpan.FromMinutes(3);
        Assert.That(AgentAbort.Due(cooling, Trend(118), Now.AddMinutes(-3), after, Now), Is.True);
        Assert.That(AgentAbort.Due(cooling, Trend(118), Now.AddMinutes(-1), after, Now), Is.False, "the throttle gets its minutes first");
        Assert.That(AgentAbort.Due(cooling with { CoolOffPercent = null }, Trend(118), Now.AddHours(-1), after, Now), Is.False, "no cool-off");
        Assert.That(AgentAbort.Due(cooling with { Stop = true }, Trend(118), Now.AddMinutes(-1), after, Now), Is.True, "the hard cutoff fires at once (M.ORCH-T2779), whatever the cool-off wait");
        Assert.That(AgentAbort.Due(cooling, Trend(118) with { Ended = true }, Now.AddHours(-1), after, Now), Is.False, "no window running");
        Assert.That(AgentAbort.Due(cooling, null, Now.AddHours(-1), after, Now), Is.False);
    }

    [Test]
    public void It_is_due_at_once_when_already_over_the_cutoff_no_cool_off_or_wait_needed()
    {
        // Already at/past the 5-hour stop (M.ORCH-T2779): a batch of concurrent starts pushed it over before the per-call
        // hook could refuse the next one. No CoolOffPercent at all, and no time to settle into it -- it still fires now.
        var over = new Pace(PaceMode.Over, 0, 0, 0, null, "5-hour", End, "Past the 5-hour limit.") { Stop = true };
        Assert.That(AgentAbort.Over(over, Trend(101)), Is.True);
        Assert.That(AgentAbort.Due(over, Trend(101), null, TimeSpan.FromMinutes(3), Now), Is.True, "no coolingSinceUtc, no wait: still due");
        Assert.That(AgentAbort.Over(over, Trend(101) with { Ended = true }), Is.False, "no real window running to pick from");
        Assert.That(AgentAbort.Over(over with { Stop = false }, Trend(101)), Is.False, "not at the cutoff");
        Assert.That(AgentAbort.Applies(over), Is.True);
        Assert.That(AgentAbort.Applies(new Pace(PaceMode.Open, 6, 0, 0, null, "5-hour", End, "On pace.")), Is.False, "neither cooling off nor at the cutoff");
    }

    [Test]
    public void A_subagents_burn_is_its_recent_fresh_tokens_against_the_window()
    {
        var events = new[] { Event(Now.AddMinutes(-2), 15_000), Event(Now.AddMinutes(-8), 5_000), Event(Now.AddMinutes(-30), 99_000) };
        // 20k in the last 10 minutes is 120k an hour: 12% of a 1M window an hour.
        Assert.That(AgentAbort.PercentPerHour(events, null, 1_000_000, Now), Is.EqualTo(12).Within(1e-9));
        var activity = new SubagentActivity("a1", "s1", "general-purpose", Now.AddHours(-1), Now, new TokenUsage(50_000, 0, 1_000_000, 0));
        Assert.That(AgentAbort.PercentPerHour(null, activity, 1_000_000, Now), Is.EqualTo(5).Within(1e-9), "no responses known: its run's average, cache reads left out");
        Assert.That(AgentAbort.PercentPerHour(events, null, 0, Now), Is.Zero, "no limit");
    }

    [Test]
    public void The_daemon_aborts_releases_the_claim_and_puts_the_ticket_first_never_a_manual_sessions_subagent()
    {
        var dir = Path.Combine(Path.GetTempPath(), "abort-" + Guid.NewGuid().ToString("N"));
        try
        {
            var marks = Path.Combine(dir, "session-context");
            var subagents = Path.Combine(marks, "subagents");
            Directory.CreateDirectory(subagents);
            foreach (var a in new[] { "a1", "a2", "manual" }) File.WriteAllText(Path.Combine(subagents, a), ""); // running, no CLI recorded
            var store = new JsonStore(Path.Combine(dir, "store"));
            store.SaveAssignments([
                new Assignment("A-T1", "A", @"D:\W\A-T1", "Claude", Now, true) { Cli = 7 },
                new Assignment("A-T2", "A", @"D:\W\A-T2", "Claude", Now, true) { Cli = 7 },
            ]);
            var session = new TranscriptSession("s1", @"D:\W\A", Now, default, null)
            {
                TicketedSubagents =
                [
                    // a1 has spent 20k tokens in all, and its burn (12%/h) alone covers the overage.
                    new TicketedSubagent("a1", "A-T1", "fix", @"D:\W\A-T1", [Event(Now.AddMinutes(-1), 20_000)]), // 12%/h
                    // a2 burns slower (1.2%/h) but has spent more overall (2k recent + 30k outside the burn window = 32k):
                    // more tokens spent than a1, so it's skipped even though a1's rate is what actually drives the pick.
                    new TicketedSubagent("a2", "A-T2", "fix", @"D:\W\A-T2", [Event(Now.AddMinutes(-1), 2_000), Event(Now.AddMinutes(-30), 30_000)]),  // 1.2%/h
                ],
            };
            Snapshot At(DateTime now, double projected) => new(now, [new RepoStatus("A", @"D:\W\A", RepoState.Working, [], [session], [T("A-T1"), T("A-T2"), T("A-T3")], null, default)], [])
            {
                Budget = new BudgetStatus(new UsageBlock(End.AddHours(-5), End, default, now), 1_000_000, false, 50, default, default, null, null, 0, null, 90),
                Pace = new Pace(PaceMode.Open, 6, 10_000, 0, 1_000, "5-hour", End, "On pace.") { SubagentAllowance = 2, Subagents = 3, CoolOffPercent = projected },
                Utilization = Trend(projected, now),
            };
            var aborter = new AgentAborter(store, marks, Path.Combine(dir, "projects"));
            var settings = new OrchestratorSettings();

            Assert.That(aborter.Tick(At(Now, 118), settings, Now), Is.Empty, "the cool-off just came on: it gets its minutes first");
            var later = Now.AddMinutes(3);
            var aborted = aborter.Tick(At(later, 118), settings, later);
            Assert.That(aborted.Select(a => (a.AgentId, a.TicketId)), Is.EqualTo(new[] { ("a1", "A-T1") }),
                "a1 has spent fewer tokens overall (20k vs a2's 32k) and its rate alone covers the 6.7%/h over; the manual one is never picked");
            Assert.That(File.Exists(Path.Combine(marks, AgentAbort.DirName, "a1")), Is.True, "the pace gate's abort mark");
            Assert.That(Directory.GetFiles(Path.Combine(marks, AgentAbort.DirName)), Has.Length.EqualTo(1));
            Assert.That(store.LoadAssignments().Select(a => a.TicketId), Is.EqualTo(new[] { "A-T2" }), "its claim released, the other kept");
            Assert.That(AgentAbort.Requeued(store, later), Is.EquivalentTo(new[] { "A-T1" }));

            var plan = Scheduler.Plan(At(later, 118) with { Requeued = AgentAbort.Requeued(store, later) }, settings, store.LoadAssignments());
            Assert.That(plan.Queue.First().Id, Is.EqualTo("A-T1"), "first in the queue for the next round");

            var next = later.AddMinutes(1);
            Assert.That(aborter.Tick(At(next, 118), settings, next), Is.Empty, "the abort is still rolling out of the trend: nothing more yet");
            Assert.That(aborter.Tick(At(next, 118), settings with { AgentAbort = false }, next), Is.Empty, "off");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Test]
    public void The_daemon_aborts_at_once_when_already_over_the_cutoff_no_cool_off_needed_first()
    {
        var dir = Path.Combine(Path.GetTempPath(), "abort-" + Guid.NewGuid().ToString("N"));
        try
        {
            var marks = Path.Combine(dir, "session-context");
            var subagents = Path.Combine(marks, "subagents");
            Directory.CreateDirectory(subagents);
            File.WriteAllText(Path.Combine(subagents, "a1"), "");
            var store = new JsonStore(Path.Combine(dir, "store"));
            store.SaveAssignments([new Assignment("A-T1", "A", @"D:\W\A-T1", "Claude", Now, true) { Cli = 7 }]);
            var session = new TranscriptSession("s1", @"D:\W\A", Now, default, null)
            {
                TicketedSubagents = [new TicketedSubagent("a1", "A-T1", "fix", @"D:\W\A-T1", [Event(Now.AddMinutes(-1), 20_000)])], // 12%/h
            };
            var snapshot = new Snapshot(Now, [new RepoStatus("A", @"D:\W\A", RepoState.Working, [], [session], [T("A-T1")], null, default)], [])
            {
                Budget = new BudgetStatus(new UsageBlock(End.AddHours(-5), End, default, Now), 1_000_000, false, 50, default, default, null, null, 0, null, 90),
                // Already at the 5-hour stop: no CoolOffPercent at all (never went through the many-streams cool-off trend).
                Pace = new Pace(PaceMode.Over, 0, 0, 10_000, null, "5-hour", End, "Past the 5-hour limit.") { Stop = true, Subagents = 1 },
                Utilization = Trend(101),
            };
            var aborter = new AgentAborter(store, marks, Path.Combine(dir, "projects"));

            // No prior tick to let a cool-off settle in, no wait: fires on the very first tick.
            var aborted = aborter.Tick(snapshot, new OrchestratorSettings(), Now);
            Assert.That(aborted.Select(a => (a.AgentId, a.TicketId)), Is.EqualTo(new[] { ("a1", "A-T1") }), "already over 100% of the cutoff: aborted at once");
            Assert.That(AgentAbort.Requeued(store, Now), Is.EquivalentTo(new[] { "A-T1" }));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Test]
    public void Abort_marks_go_once_their_subagent_stopped_and_they_rolled_out()
    {
        var dir = Path.Combine(Path.GetTempPath(), "abort-" + Guid.NewGuid().ToString("N"));
        try
        {
            AgentAbort.WriteMark(dir, C("a1", 4), "b@example.com", 118, 98, Now);
            AgentAbort.WriteMark(dir, C("a2", 4), null, 118, 98, Now);
            var mark = AgentAbort.Marks(dir, Now).Single(m => m.AgentId == "a1");
            Assert.That((mark.AtUtc, mark.PercentPerHour), Is.EqualTo((Now, 4.0)));
            var alive = new HashSet<string>(["a2"]);
            AgentAbort.Prune(dir, alive, Now.AddMinutes(5));
            Assert.That(AgentAbort.Marks(dir, Now).Select(m => m.AgentId), Is.EquivalentTo(new[] { "a1", "a2" }), "still settling");
            AgentAbort.Prune(dir, alive, Now.AddMinutes(11));
            Assert.That(AgentAbort.Marks(dir, Now).Select(m => m.AgentId), Is.EqualTo(new[] { "a2" }), "a1 stopped and rolled out; a2 still runs");
            AgentAbort.Prune(dir, alive, Now.AddHours(7));
            Assert.That(AgentAbort.Marks(dir, Now), Is.Empty, "past its life");
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
    }

    private static UsageEvent Event(DateTime at, long fresh) => new(at, new TokenUsage(fresh, 0, 0, 0));

    private static Ticket T(string id) => new(id, "2026-10-01", "fix", "open", $"summary of {id}", "");

    // ── The memory guard's shed (M.ORCH-T1497) ─────────────────────────────

    [Test]
    public void Short_of_RAM_the_subagent_with_the_fewest_tokens_spent_not_landing_is_shed()
    {
        // a1 is the oldest but has spent the most tokens; a2 is spent the fewest, despite not being the youngest.
        var running = new[]
        {
            C("a1", 5, Now.AddMinutes(-30), tokensSpent: 9_000),
            C("a2", 1, Now.AddMinutes(-2), tokensSpent: 200),
            C("a3", 9, Now.AddMinutes(-1), landing: true, tokensSpent: 500),
        };
        Assert.That(AgentAbort.FewestTokens(running)?.AgentId, Is.EqualTo("a2"), "fewest tokens spent loses least; one landing is about to free its memory anyway");
        Assert.That(AgentAbort.FewestTokens([C("a3", 9, Now, landing: true)]), Is.Null);
        Assert.That(AgentAbort.FewestTokens([]), Is.Null);
    }

    [Test]
    public void A_memory_abort_mark_says_what_it_is_for()
    {
        var marks = Path.Combine(Path.GetTempPath(), "abort-" + Guid.NewGuid().ToString("N"));
        try
        {
            AgentAbort.WriteMark(marks, C("a1", 0), null, Now, lead: "to free memory", why: "RAM is critically low");
            var body = File.ReadAllText(Path.Combine(marks, AgentAbort.DirName, "a1"));
            Assert.That(body, Does.Contain("\"lead\":\"to free memory\"").And.Contain("RAM is critically low"));
            Assert.That(AgentAbort.Marks(marks, Now).Single().AgentId, Is.EqualTo("a1"));
        }
        finally { Directory.Delete(marks, recursive: true); }
    }

    [Test]
    public void No_subagent_is_shed_unless_RAM_is_critical()
    {
        // Neither gets as far as reading the snapshot or the store.
        var aborter = new AgentAborter(null!, Path.GetTempPath(), Path.GetTempPath());
        var tight = new MemoryState(MemoryLevel.Tight, new MemoryReading(3, 50, true), "");
        Assert.That(aborter.ShedForMemory(null!, new OrchestratorSettings(), tight, Now), Is.Null);
        var critical = tight with { Level = MemoryLevel.Critical };
        Assert.That(aborter.ShedForMemory(null!, new OrchestratorSettings { MemoryGuard = false }, critical, Now), Is.Null);
    }
}
