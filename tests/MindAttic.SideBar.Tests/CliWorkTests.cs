using System.Text.Json;
using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Scheduling;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.Tickets.Log;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5552: what a CLI would be handed next, or why nothing as a kind, from its own repo or its /allocate list.</summary>
public sealed class CliWorkTests
{
    private const int Cli = 4242;
    private static readonly DateTime Now = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
    private static readonly OrchestratorSettings Settings = new() { WorktreeRoot = @"D:\W\.trees", MemoryGuard = false, DiskHoldGb = 0 };

    private string dir = null!;
    private ContextCycler cycler = null!;
    private JsonStore store = null!;

    [SetUp]
    public void SetUp()
    {
        dir = Path.Combine(Path.GetTempPath(), "cli-work-" + Guid.NewGuid().ToString("N"));
        cycler = new ContextCycler(Path.Combine(dir, "session-context"));
        store = new JsonStore(Path.Combine(dir, "store"));
        Directory.CreateDirectory(cycler.Directory);
        File.WriteAllText(Path.Combine(cycler.Directory, "s1.state.json"), JsonSerializer.Serialize(new { state = "idle", at = Now.AddHours(-1), pid = Cli, cwd = @"D:\W\A\src" }));
    }

    [TearDown]
    public void TearDown() => Directory.Delete(dir, recursive: true);

    private static RepoStatus Repo(string name, params string[] open) =>
        new(name, @"D:\W\" + name, RepoState.Dormant, [], [], [.. open.Select(id => new Ticket(id, "2026-10-01", "fix", "open", $"summary of {id}", ""))], null, default);

    private CliWork Work(OrchestratorSettings settings, int running = 0, IReadOnlyList<string>? allocate = null, Func<QueueItem, bool>? pinned = null, params RepoStatus[] repos)
    {
        var snapshot = new Snapshot(Now, repos, []);
        var plan = Scheduler.Plan(snapshot, settings, []) with
        {
            Pace = new Pace(PaceMode.Open, 6, 10_000, 0, 1_000, "5-hour", Now.AddHours(3), "On pace.") { SubagentAllowance = 4, Subagents = running },
        };
        return new CliWork(cycler, store, plan, settings, Now, snapshot)
        {
            Pilots = allocate is null ? new Dictionary<int, IReadOnlyList<string>>() : new Dictionary<int, IReadOnlyList<string>> { [Cli] = allocate },
            Since = new Dictionary<int, DateTime>(),
            OwnLogins = () => new Dictionary<string, string>(),
            PinnedElsewhere = (_, _) => pinned,
        };
    }

    [Test]
    public void It_is_the_repo_the_cli_runs_in_or_its_allocate_list_and_nothing_is_claimed()
    {
        Assert.That(Work(Settings, repos: [Repo("A", "A-T1"), Repo("B", "B-T1")]).For(Cli).Tickets, Is.EqualTo(new[] { "A-T1" }));
        Assert.That(Work(Settings, allocate: ["B"], repos: [Repo("A", "A-T1"), Repo("B", "B-T1")]).For(Cli).Tickets, Is.EqualTo(new[] { "B-T1" }));
        Assert.That(Work(Settings, repos: [Repo("B", "B-T1")]).For(Cli).Hold, Is.EqualTo(NextHold.Unknown), "never another repo's");
        Assert.That(store.LoadAssignments(), Is.Empty);
    }

    [Test]
    public void A_ticket_the_cli_released_itself_is_held_back_from_it_alone_until_the_hold_ends_or_the_ticket_changes()
    {
        var repo = Repo("A", "A-T1", "A-T2");
        var claim = new Assignment("A-T1", "A", @"D:\W\A", "Claude", Now.AddMinutes(-5), true) { Cli = Cli, CliSession = "s1" };
        ReleasedTickets.Record(store, Settings, claim, cli: 7, session: "other", changes: 3, Now);
        Assert.That(ReleasedTickets.By(store, 7, "other"), Is.Empty, "not that CLI's own claim");
        ReleasedTickets.Record(store, Settings, claim, Cli, "s1", changes: 3, Now);
        Assert.That(Work(Settings, repos: [repo]).For(Cli).Tickets, Is.EqualTo(new[] { "A-T2" }));
        Assert.That(Work(Settings with { ReleasedHoldHours = 0 }, repos: [repo]).For(Cli).Tickets, Is.EqualTo(new[] { "A-T1", "A-T2" }));

        var none = Work(Settings, repos: [Repo("A", "A-T1")]).For(Cli);
        Assert.That(none.Hold, Is.EqualTo(NextHold.Released));
        Assert.That(none.Why, Does.Contain("A-T1"));

        var items = Scheduler.Plan(new Snapshot(Now, [repo], []), Settings, []).Queue;
        IEnumerable<string> Held(int? cli, string? session, DateTime at, int? changes) => ReleasedTickets.Held(store, Settings, items, cli, session, at, (_, _) => changes).Keys;
        Assert.That(Held(Cli, "s1", Now, 3), Is.EqualTo(new[] { "A-T1" }));
        Assert.That(Held(Cli, "s1", Now, 4), Is.Empty, "the ticket changed");
        Assert.That(Held(Cli, "s1", Now.AddHours(Settings.ReleasedHoldHours), 3), Is.Empty, "the hold ended");
        Assert.That(Held(7, "other", Now, 3), Is.Empty, "another CLI still gets it");
    }

    [Test]
    public void Nothing_comes_with_its_kind_and_nexts_own_words()
    {
        NextHold? Hold(CliWork work)
        {
            var answer = work.For(Cli);
            Assert.That((answer.Tickets.Count, string.IsNullOrEmpty(answer.Why)), Is.EqualTo((0, false)));
            return answer.Hold;
        }
        var one = Repo("A", "A-T1");
        Assert.That(Hold(Work(Settings, repos: [Repo("A")])), Is.EqualTo(NextHold.NoApprovedWork));
        Assert.That(Hold(Work(Settings, running: 4, repos: [one])), Is.EqualTo(NextHold.Pace));
        Assert.That(Hold(Work(Settings with { Allocate = false }, repos: [one])), Is.EqualTo(NextHold.Paused));
        Assert.That(Hold(Work(Settings with { AllocateSkip = ["A"] }, repos: [one])), Is.EqualTo(NextHold.Skipped));
        Assert.That(Hold(Work(Settings, pinned: _ => true, repos: [one])), Is.EqualTo(NextHold.Elsewhere));
    }
}
