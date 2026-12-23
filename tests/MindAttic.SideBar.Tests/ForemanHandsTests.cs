using MindAttic.SideBar.Foreman;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Scheduling;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5554: what the Foreman queues while on, how often, and what it takes back.</summary>
public class ForemanHandsTests
{
    private static readonly DateTime Now = new(2026, 12, 22, 18, 0, 0, DateTimeKind.Utc);
    private static readonly OrchestratorSettings Settings = new();
    private string dir = "";
    private MeshUiReplica replica = null!;
    private readonly List<int> turnedOn = [];
    private bool admits, mayTurnOn;

    [SetUp]
    public void SetUp()
    {
        dir = Directory.CreateTempSubdirectory("foreman-hands").FullName;
        replica = new MeshUiReplica(null);
        turnedOn.Clear();
        admits = mayTurnOn = true;
    }

    [TearDown]
    public void TearDown() { try { Directory.Delete(dir, recursive: true); } catch (IOException) { } }

    private JsonStore Store => new(dir);

    private ForemanHands Hands() => new(replica, Store, (pid, _) => { if (mayTurnOn) turnedOn.Add(pid); return mayTurnOn; }, _ => { })
    { Admit = (_, _) => (admits, "no RAM") };

    private static readonly SchedulePlan Plan = new([], [], 1, 0, null, []);

    private static Snapshot At(DateTime utc) => new(utc, [], []);

    private static ForemanVerdict Idle(string id, int pid, DateTime since) => new(id, "Repo", pid, null, ForemanState.Idle, IdleSinceUtc: since);

    private static ForemanLoop.Due Due(ForemanVerdict v, string? ticket) => new(v, new TermSessionRecord { Id = v.HostSession },
        new(["Repo"], ticket is null ? [] : [ticket], false, ticket is null ? NextHold.Pace : null, null), ticket);

    private List<QueuedPrompt> Queue(string session) => [.. PromptQueue.Items(replica, session)];

    private string? Pass(ForemanHands hands, DateTime at, ForemanVerdict v, string? ticket)
    {
        hands.Follow([v], Plan, at);
        return hands.Act([Due(v, ticket)], At(at), Plan, Settings, at).TryGetValue(v.HostSession, out var wait) ? wait.Reason : null;
    }

    [Test]
    public void An_idle_CLI_with_work_gets_one_prompt_as_the_Foreman_naming_the_ticket_and_its_allocate_on()
    {
        var (hands, idle) = (Hands(), Idle("a", 1, Now.AddSeconds(-45)));
        Assert.That(Pass(hands, Now, idle, "A-T1"), Is.Null);
        Assert.That(Pass(hands, Now.AddSeconds(5), idle, "A-T1"), Is.EqualTo("Queued"));
        var item = Queue("a").Single();
        Assert.That((item.By, turnedOn.Single()), Is.EqualTo((MachinePrompts.Foreman, 1)));
        Assert.That(item.Text, Does.Contain("A-T1").And.Contain("--claim"));
    }

    [Test]
    public void Nothing_is_queued_behind_someone_elses_prompt_without_admission_or_where_allocate_was_turned_off()
    {
        var idle = Idle("a", 1, Now.AddSeconds(-45));
        admits = false;
        Assert.That(Pass(Hands(), Now, idle, "A-T1"), Is.EqualTo("Ram"));
        admits = true;
        mayTurnOn = false;
        Assert.That(Pass(Hands(), Now, idle, "A-T1"), Is.EqualTo("AllocateMark"));
        Assert.That(Queue("a"), Is.Empty);
        mayTurnOn = true;
        PromptQueue.Add(replica, "a", "mine", "someone");
        Assert.That(Pass(Hands(), Now, idle, "A-T1"), Is.EqualTo("Queued"));
        Assert.That(Queue("a").Single().By, Is.EqualTo("someone"));
    }

    [Test]
    public void No_more_start_in_a_minute_than_the_setting_says()
    {
        var hands = Hands();
        var due = Enumerable.Range(1, 3).Select(i => Due(Idle("s" + i, i, Now.AddSeconds(-45)), "A-T" + i)).ToList();
        hands.Follow([.. due.Select(d => d.Verdict)], Plan, Now);
        var waits = hands.Act(due, At(Now), Plan, Settings, Now);
        Assert.That(waits.Single(), Is.EqualTo(new KeyValuePair<string, (string, string?)>("s3", ("StartRate", "2 CLIs were set to work in the last minute"))));
        waits = hands.Act([due[2]], At(Now.AddSeconds(61)), Plan, Settings, Now.AddSeconds(61));
        Assert.That(waits, Is.Empty);
    }

    [TestCase(ForemanState.Working, null)]
    [TestCase(ForemanState.LeftAlone, ForemanReason.Asking)]
    public void Its_queued_prompt_is_withdrawn_when_the_CLI_works_or_asks(ForemanState state, ForemanReason? reason)
    {
        var (hands, idle) = (Hands(), Idle("a", 1, Now.AddSeconds(-45)));
        Pass(hands, Now, idle, "A-T1");
        hands.Follow([idle with { State = state, Reason = reason }], Plan, Now.AddSeconds(5));
        Assert.That(Queue("a"), Is.Empty);
        Assert.That(hands.Outstanding, Is.Empty);
        Assert.That(hands.With(new ForemanCli { Session = "a", Pid = 1 }).Result, Does.StartWith("withdrawn"));
    }

    [Test]
    public void A_prompt_that_led_to_no_claim_backs_off_twice_as_long_each_time()
    {
        var hands = Hands();
        Pass(hands, Now, Idle("a", 1, Now.AddSeconds(-45)), "A-T1");
        PromptQueue.Remove(replica, "a", Queue("a").Single().Id); // typed
        hands.Follow([Idle("a", 1, Now) with { State = ForemanState.Working, IdleSinceUtc = null }], Plan, Now.AddSeconds(5));
        var idle = Idle("a", 1, Now.AddSeconds(60));
        Assert.That(Pass(hands, Now.AddSeconds(150), idle, "A-T1"), Is.EqualTo("BackOff"));
        Assert.That(Pass(hands, Now.AddSeconds(599), idle, "A-T1"), Is.EqualTo("BackOff"));
        Assert.That(Pass(hands, Now.AddSeconds(601), idle, "A-T1"), Is.Null);
        Assert.That(ForemanHands.BackOff(2, Settings), Is.EqualTo(TimeSpan.FromSeconds(1200)));
        Assert.That(ForemanHands.BackOff(9, Settings), Is.EqualTo(TimeSpan.FromSeconds(3600)));
    }

    [Test]
    public void A_prompt_that_led_to_a_claim_does_not_back_off()
    {
        var hands = Hands();
        Pass(hands, Now, Idle("a", 1, Now.AddSeconds(-45)), "A-T1");
        PromptQueue.Remove(replica, "a", Queue("a").Single().Id);
        hands.Follow([Idle("a", 1, Now) with { State = ForemanState.Working, IdleSinceUtc = null }], Plan, Now.AddSeconds(5));
        Store.SaveAssignments([new Assignment("A-T1", "Repo", dir, "claude", Now.AddSeconds(20), Worktree: true) { Cli = 1 }]);
        Assert.That(Pass(hands, Now.AddSeconds(150), Idle("a", 1, Now.AddSeconds(60)), "A-T2"), Is.Null);
    }

    [Test]
    public void A_restarted_daemon_keeps_the_cool_down()
    {
        Store.Save(ForemanLoop.StateName, new ForemanStatus { Mode = ForemanModes.On, Clis = [new() { Session = "a", Pid = 1, PromptedUtc = Now.AddSeconds(-60) }] });
        Assert.That(Pass(Hands(), Now, Idle("a", 1, Now.AddSeconds(-45)), "A-T1"), Is.EqualTo("CoolDown"));
    }

    [Test]
    public void Its_wind_down_is_not_taken_for_an_off_you_typed_and_yours_is_never_overridden()
    {
        var live = CliMarks.Db;
        CliMarks.Db = () => new OrchestratorDb(Path.Combine(dir, "orchestrator.db"));
        try
        {
            CliMarks.Db().Open().Dispose();
            Assert.That(CliMarks.SetAllocateAsForeman(dir, 7, ["Repo"]), Is.True);
            Assert.That(CliMarks.SetAllocateAsForeman(dir, 7, null), Is.True);
            Assert.That(CliMarks.Read(dir, CliMarks.NoAllocate).ContainsKey(7), Is.True);
            Assert.That(CliMarks.OwnerOff(dir), Is.Empty);
            Assert.That(CliMarks.SetAllocateAsForeman(dir, 7, ["Repo"]), Is.True);

            CliMarks.SetAllocate(dir, 7, null);
            Assert.That(CliMarks.OwnerOff(dir), Is.EquivalentTo(new[] { 7 }));
            Assert.That(CliMarks.SetAllocateAsForeman(dir, 7, ["Repo"]), Is.False);
            Assert.That(CliMarks.Read(dir, CliMarks.Allocate).ContainsKey(7), Is.False);
        }
        finally { CliMarks.Db = live; }
    }

    [Test]
    public void Switched_off_it_takes_back_its_queued_prompts_and_winds_down_only_the_CLIs_it_turned_on()
    {
        var live = CliMarks.Db;
        CliMarks.Db = () => new OrchestratorDb(Path.Combine(dir, "orchestrator.db"));
        try
        {
            CliMarks.Db().Open().Dispose();
            CliMarks.SetAllocateAsForeman(dir, 7, ["Repo"]);
            CliMarks.SetAllocate(dir, 8, ["Repo"]);
            PromptQueue.Add(replica, "a", "its", MachinePrompts.Foreman);
            PromptQueue.Add(replica, "a", "yours", "someone");
            Assert.That(ForemanHands.StandDown(replica, ["a"], new ContextCycler(dir), _ => { }), Is.True);
            Assert.That(Queue("a").Single().By, Is.EqualTo("someone"));
            Assert.That(CliMarks.Read(dir, CliMarks.Allocate).Keys, Is.EquivalentTo(new[] { 8 }));
        }
        finally { CliMarks.Db = live; }
    }
}
