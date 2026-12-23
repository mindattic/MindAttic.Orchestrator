using MindAttic.SideBar.Foreman;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5548: a hosted CLI is working, idle since a time, or left alone for one named reason.</summary>
public sealed class ForemanVerdictTests
{
    private static readonly DateTime Now = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
    private static readonly TermSessionRecord Session = new() { Id = "host", HostPid = 10, Repo = "Repo", StartedUtc = Now.AddHours(-2) };
    private static readonly BusyClis.State Idle = new("s1", 7, Now.AddMinutes(-5), "idle", Now.AddMinutes(-5), null, null, null);

    private static ForemanReadings Readings(params BusyClis.State[] states) => new([Session],
        new Dictionary<string, BusyClis.Proc> { ["host"] = new(7, Now.AddHours(-2), null, 10) }, states, [], new Dictionary<int, int>(),
        new HashSet<int>(), new HashSet<int>(), new Dictionary<int, IReadOnlyList<PendingWake>?> { [7] = [] });

    private static ForemanVerdict Judge(ForemanReadings r) =>
        ForemanVerdict.Judge(r, TimeSpan.FromSeconds(300), TimeSpan.FromMinutes(2), Now).Single();

    [Test]
    public void It_is_idle_from_its_turns_end_or_from_the_last_work_seen()
    {
        Assert.That(Judge(Readings(Idle)), Is.EqualTo(new ForemanVerdict("host", "Repo", 7, "s1", ForemanState.Idle, null, Now.AddMinutes(-5))));
        Assert.That(Judge(Readings(Idle) with { LastWorkingUtc = new Dictionary<int, DateTime> { [7] = Now.AddSeconds(-10) } }).IdleSinceUtc, Is.EqualTo(Now.AddSeconds(-10)));
    }

    [Test]
    public void With_no_turn_yet_it_is_idle_from_its_hosts_start()
    {
        Assert.That((Judge(Readings()).State, Judge(Readings()).IdleSinceUtc), Is.EqualTo((ForemanState.Idle, (DateTime?)Now.AddHours(-2))));
        Assert.That(Judge(Readings(Idle with { Turn = null, AtUtc = null })).State, Is.EqualTo(ForemanState.Idle), "only its start is recorded");
    }

    [Test]
    public void A_turn_a_subagent_or_a_background_job_is_working()
    {
        Assert.That(Judge(Readings(Idle with { Turn = "busy" })).State, Is.EqualTo(ForemanState.Working));
        Assert.That(Judge(Readings(Idle) with { Subagents = [new("a", 7, "")] }).State, Is.EqualTo(ForemanState.Working));
        Assert.That(Judge(Readings(Idle) with { Background = new Dictionary<int, int> { [7] = 1 } }).State, Is.EqualTo(ForemanState.Working));
    }

    [Test]
    public void Each_reason_to_leave_it_alone_is_named()
    {
        ForemanReason? Why(ForemanReadings r) => Judge(r) is { State: ForemanState.LeftAlone } v ? v.Reason : null;
        Assert.Multiple(() =>
        {
            Assert.That(Why(Readings(Idle with { Turn = "busy", AskingSinceUtc = Now })), Is.EqualTo(ForemanReason.Asking));
            Assert.That(Why(Readings(Idle with { EndedAskingUtc = Now })), Is.EqualTo(ForemanReason.Asking));
            Assert.That(Why(Readings(Idle with { Goal = "ship it" })), Is.EqualTo(ForemanReason.Goal));
            Assert.That(Why(Readings(Idle with { LimitStop = new("5-hour", Now.AddHours(1), Now) })), Is.EqualTo(ForemanReason.WindowStop));
            Assert.That(Why(Readings(Idle) with { Moving = new HashSet<int> { 7 } }), Is.EqualTo(ForemanReason.MovingLogin));
            Assert.That(Why(Readings(Idle) with { AllocateOff = new HashSet<int> { 7 } }), Is.EqualTo(ForemanReason.AllocateOff));
            Assert.That(Why(Readings(Idle) with { AllocateOff = null }), Is.EqualTo(ForemanReason.Unreadable));
            Assert.That(Why(Readings(Idle) with { Wakes = new Dictionary<int, IReadOnlyList<PendingWake>?> { [7] = null } }), Is.EqualTo(ForemanReason.Unreadable));
            Assert.That(Why(Readings(new BusyClis.State("x", null, Now, null, null, null, null, null, Unreadable: true))), Is.EqualTo(ForemanReason.Unreadable));
            Assert.That(Why(Readings(Idle) with { Sessions = [Session with { IsMenu = true }] }), Is.EqualTo(ForemanReason.Menu));
            Assert.That(Why(Readings(Idle) with { Clis = new Dictionary<string, BusyClis.Proc>() }), Is.EqualTo(ForemanReason.NotClaude));
        });
    }

    [TestCase(200, true)]
    [TestCase(400, false)]
    [TestCase(-60, true, Description = "just past due, not fired yet")]
    [TestCase(-180, false, Description = "past its grace: it never came")]
    [TestCase(-600, false, Description = "its turn has come and gone")]
    public void Its_own_wake_counts_while_it_is_due_soon(int seconds, bool soon) =>
        Assert.That(ForemanVerdict.DueSoon(new("w", Now.AddSeconds(seconds)), Now.AddMinutes(-5), TimeSpan.FromSeconds(300), TimeSpan.FromMinutes(2), Now), Is.EqualTo(soon));

    [TestCase("*/5 * * * *", true)]
    [TestCase("7 9 * * *", false)]
    [TestCase("0-20/10 9,10 * * *", true)]
    [TestCase("10 10 1 * 2", true, Description = "either day will do")]
    [TestCase("10 10 1 * 3", false)]
    [TestCase("10 10 * * 1-5", true)]
    [TestCase("not a cron", null)]
    [TestCase("61 * * * *", null)]
    public void A_cron_schedule_is_matched_by_the_minute(string cron, bool? runs) =>
        Assert.That(ForemanVerdict.CronMatches(cron, new DateTime(2026, 12, 22, 10, 10, 0)), Is.EqualTo(runs));

    [Test]
    public void A_transcript_is_read_on_from_where_it_was()
    {
        var path = Path.Combine(TestContext.CurrentContext.WorkDirectory, Guid.NewGuid() + ".jsonl");
        string Use(string id, string name, string input) => "{\"type\":\"assistant\",\"timestamp\":\"" + Now.ToString("O") + "\",\"message\":{\"content\":[{\"type\":\"tool_use\",\"id\":\""
            + id + "\",\"name\":\"" + name + "\",\"input\":" + input + "}]}}";
        try
        {
            var log = new ForemanReads.WakeLog(path);
            var settings = new OrchestratorSettings();
            Assert.That(log.Pending(Now, settings), Is.Empty, "no transcript yet");
            File.WriteAllText(path, "{\"type\":\"user\"}\n" + Use("a", "ScheduleWakeup", "{\"delaySeconds\":120}") + "\n" + Use("b", "CronCreate", "{\"cron\":\"*/5 * * * *\"}"));
            Assert.That(log.Pending(Now, settings)!.Single().DueUtc, Is.EqualTo(Now.AddSeconds(120)), "the half-written line waits");
            File.WriteAllText(path, "{\"type\":\"user\"}\n" + Use("a", "ScheduleWakeup", "{\"delaySeconds\":120}") + "\n" + Use("b", "CronCreate", "{\"cron\":\"*/5 * * * *\"}") + "\n");
            Assert.That(log.Pending(Now, settings)!.Select(w => w.Cron), Is.EqualTo(new[] { null, "*/5 * * * *" }));
        }
        finally { File.Delete(path); }
    }
}
