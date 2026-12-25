using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Scheduling;
using MindAttic.SideBar.Settings;
using MindAttic.Tickets.Log;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>A ticket whose CLI or tab exited mid-task is seen at once and redispatched (M.ORCH-T748), in its repo's own checkout
/// on main, where it's judged by repo and ticket, never by the folder other agents share (M.ORCH-T1122).</summary>
public sealed class OrphanWatchTests
{
    private string dir = "";
    private JsonStore store = null!;
    private static readonly DateTime Now = new(2026, 10, 23, 12, 0, 0, DateTimeKind.Utc);
    private const string Repo = @"D:\W\A", Root = @"D:\WT", Tree = @"D:\WT\A\A-T1";
    private const int DeadCli = 42, Pilot = 7;
    private static readonly OrchestratorSettings Settings = new() { WorktreeRoot = Root };
    private readonly List<(QueueItem Item, string Prompt)> opened = [];
    private bool openOk = true;

    [SetUp]
    public void SetUp()
    {
        dir = Path.Combine(Path.GetTempPath(), "orphans-" + Guid.NewGuid().ToString("N"));
        store = new JsonStore(Path.Combine(dir, "store"));
        opened.Clear();
        openOk = true;
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
    }

    private static Ticket T(string id) => new(id, "2026-10-01", "fix", "open", $"summary of {id}", "");

    private static Assignment Claim(DateTime started, int cli = DeadCli, string directory = Repo) =>
        new("A-T1", "A", directory, Providers.Claude, started, true) { Cli = cli, CliSession = "dead-session" };

    private OrphanWatch Watch(params int[] alive) => new(store)
    {
        CliRunning = pid => alive.Contains(pid),
        Inspect = (_, _, _, _) => (2, ["src/Half.cs", "docs/notes.md"]),
        StillOpen = (_, _) => true,
        MainlineOf = _ => "main",
        OpenTab = (item, prompt, _) =>
        {
            opened.Add((item, prompt));
            return new Dispatcher.Result(openOk, openOk ? "Opened Claude on A-T1." : "no login of its own has room and API billing is off", null);
        },
    };

    private static Snapshot Snap(DateTime at, IReadOnlyList<HostSession>? hosts = null, IReadOnlyList<TranscriptSession>? sessions = null, params Ticket[] open) =>
        new(at, [new RepoStatus("A", Repo, RepoState.Dormant, hosts ?? [], sessions ?? [], open.Length == 0 ? [T("A-T1")] : open, null, default)], []);

    private (SchedulePlan Plan, Snapshot Snapshot) Planned(DateTime at, Snapshot? snapshot = null, OrchestratorSettings? settings = null)
    {
        var snap = snapshot ?? Snap(at);
        return (Scheduler.Plan(snap, settings ?? Settings, store.LoadAssignments()), snap);
    }

    private static Dictionary<int, IReadOnlyList<string>> Pilots(bool any) =>
        any ? new() { [Pilot] = ["A"] } : [];

    [Test]
    public void A_claim_whose_cli_exited_is_orphaned_at_once_and_handed_back_to_the_repos_allocate_cli()
    {
        store.SaveAssignments([Claim(Now.AddHours(-1))]);
        var (plan, snap) = Planned(Now);

        var events = Watch().Tick(plan, snap, Settings, Pilots(true), Now);

        Assert.That(events.Single(e => e.Alert is not null).Alert!.Value.Title, Is.EqualTo("Orphaned ticket"), "said at once, not at the next SessionStart");
        Assert.That(events.Any(e => e.Line.Contains("handed A-T1 back to the /allocate CLI 7")), Is.True);
        Assert.That(store.LoadAssignments(), Is.Empty, "the dead claim is dropped, so the /allocate CLI's next --claim takes it again");
        var rec = OrphanWatch.Load(store).Single();
        Assert.That((rec.State, rec.Deaths, rec.Redispatches, rec.Ahead), Is.EqualTo((OrphanRecord.HandedBack, 1, 1, 2)));
        Assert.That(rec.Uncommitted, Is.EqualTo(new[] { "src/Half.cs", "docs/notes.md" }));
        Assert.That(opened, Is.Empty, "nothing is typed or opened: the claim machinery does it");

        // Its next claim carries the work forward, in the same checkout.
        var (again, _) = Planned(Now.AddMinutes(1));
        var (handed, _) = Allocate.Next(again, Settings, store, ["A"], 1, claim: true, Now.AddMinutes(1),
            _ => "main", stillOpen: (_, _) => true);
        Assert.That(handed.Single().Directory, Is.EqualTo(Repo));
        Assert.That(handed.Single().Prompt, Does.StartWith("A previous agent on A-T1 died mid-task").And.Contain("redispatch 1")
            .And.Contain("src/Half.cs").And.Contain("2 commits not on the main line").And.Contain("never discard").And.Contain("Work on ticket A-T1"));
        // The carry-forward preamble is one line with no double quote; the ticket prompt after it may quote its commit step
        // (M.ORCH-T1149), which a tab's command line makes safe itself (SessionControl.SafePrompt).
        var prompt = handed.Single().Prompt!;
        Assert.That(prompt[..prompt.IndexOf("Work on ticket A-T1", StringComparison.Ordinal)], Does.Not.Contain("\""));
        Assert.That(prompt, Does.Not.Contain("\n"));
    }

    [Test]
    public void With_no_allocate_cli_it_starts_again_in_a_new_tab_in_its_checkout_and_waits_when_no_login_has_room()
    {
        store.SaveAssignments([Claim(Now.AddHours(-1))]);
        var watch = Watch();
        openOk = false;
        var (plan, snap) = Planned(Now);
        var first = watch.Tick(plan, snap, Settings, Pilots(false), Now);
        Assert.That(first.Any(e => e.Line.Contains("waits: no login of its own has room")), Is.True);
        Assert.That(OrphanWatch.Load(store).Single().State, Is.EqualTo(OrphanRecord.Orphaned), "it waits: never the global login");
        Assert.That(store.LoadAssignments(), Has.Count.EqualTo(1), "the claim stays until it's redispatched");
        Assert.That(watch.Tick(plan, snap, Settings, Pilots(false), Now.AddMinutes(1)), Is.Empty, "the same wait isn't said every tick");

        openOk = true;
        watch.Tick(plan, snap, Settings, Pilots(false), Now.AddMinutes(2));
        var (item, prompt) = opened.Last();
        Assert.That(item.Id, Is.EqualTo("A-T1"));
        Assert.That(prompt, Does.StartWith("A previous agent on A-T1 died mid-task").And.Contain(Repo).And.Contain("git push origin HEAD:main")
            .And.Not.Contain(Tree), "restarted in the repo's checkout, never a worktree");
        var rec = OrphanWatch.Load(store).Single();
        Assert.That((rec.State, rec.Redispatches), Is.EqualTo((OrphanRecord.Reopened, 1)));
        Assert.That(rec.Open, Is.False, "running again: no longer listed as orphaned");
    }

    [Test]
    public void A_live_cli_recent_work_on_its_ticket_or_a_fresh_claim_is_not_orphaned()
    {
        store.SaveAssignments([Claim(Now.AddHours(-1))]);
        var (plan, snap) = Planned(Now);
        Assert.That(Watch(DeadCli).Tick(plan, snap, Settings, Pilots(true), Now), Is.Empty, "its CLI still runs");

        var working = new TranscriptSession("other", Repo, Now.AddMinutes(-2), default, null)
        {
            TicketedSubagents = [new TicketedSubagent("agent", "A-T1", "fix", Tree, [new UsageEvent(Now.AddMinutes(-2), default)])],
        };
        var busy = Snap(Now, sessions: [working]);
        Assert.That(Watch().Tick(Scheduler.Plan(busy, Settings, store.LoadAssignments()), busy, Settings, Pilots(true), Now), Is.Empty,
            "a subagent on its ticket wrote two minutes ago");

        store.SaveAssignments([Claim(Now.AddMinutes(-3))]);
        (plan, snap) = Planned(Now);
        Assert.That(Watch().Tick(plan, snap, Settings, Pilots(true), Now), Is.Empty, "claimed three minutes ago: its subagent may not be up yet");
        Assert.That(OrphanWatch.Load(store), Is.Empty);
    }

    [Test]
    public void At_the_windows_target_or_with_allocate_paused_it_waits_with_its_claim_kept()
    {
        store.SaveAssignments([Claim(Now.AddHours(-1))]);
        var (plan, snap) = Planned(Now);
        var events = Watch().Tick(plan with { Stop = true }, snap, Settings, Pilots(true), Now);
        Assert.That(events.Any(e => e.Line.Contains("window is at its target")), Is.True);
        Assert.That(store.LoadAssignments(), Has.Count.EqualTo(1));

        var paused = Settings with { Allocate = false };
        Watch().Tick(plan, snap, paused, Pilots(true), Now.AddMinutes(1));
        Assert.That(OrphanWatch.Load(store).Single().Why, Is.EqualTo("allocate is paused"));
        Assert.That(store.LoadAssignments(), Has.Count.EqualTo(1));
    }

    [Test]
    public void A_ticket_that_keeps_dying_is_redispatched_only_up_to_the_cap_then_left_for_you_and_not_handed_out()
    {
        var once = Settings with { OrphanRedispatches = 1 };
        store.SaveAssignments([Claim(Now.AddHours(-2))]);
        var (plan, snap) = Planned(Now, settings: once);
        Watch().Tick(plan, snap, once, Pilots(true), Now);
        Assert.That(OrphanWatch.Load(store).Single().State, Is.EqualTo(OrphanRecord.HandedBack));

        // Claimed again by another CLI, which dies too.
        store.SaveAssignments([Claim(Now.AddHours(-1), cli: 43)]);
        (plan, snap) = Planned(Now, settings: once);
        var events = Watch().Tick(plan, snap, once, Pilots(true), Now);
        var alert = events.Single(e => e.Alert is { Title: "Needs you" }).Alert!.Value;
        Assert.That(alert.Urgent, Is.True);
        Assert.That(alert.Text, Does.Contain("went dark twice").And.Contain("isn't redispatched again"));
        var rec = OrphanWatch.Load(store).Single();
        Assert.That((rec.State, rec.Deaths, rec.Redispatches), Is.EqualTo((OrphanRecord.NeedsYou, 2, 1)));
        Assert.That(store.LoadAssignments(), Has.Count.EqualTo(1), "no loop: it stays put");
        Assert.That(Watch().Tick(plan, snap, once, Pilots(true), Now.AddMinutes(1)), Is.Empty, "said once");

        // Even once its claim goes stale, next --claim doesn't hand it out again.
        var stale = Planned(Now.AddDays(1), Snap(Now.AddDays(1)), once).Plan;
        Assert.That(stale.Stale, Has.Count.EqualTo(1));
        var (handed, _) = Allocate.Next(stale, once, store, ["A"], 1, claim: false, Now.AddDays(1), stillOpen: (_, _) => true);
        Assert.That(handed, Is.Empty);
    }

    [Test]
    public void Work_left_where_a_redispatch_wouldnt_start_is_never_left_behind()
    {
        // An old worktree of its own (made before M.ORCH-T1122): a redispatch starts in the checkout and would leave it there.
        store.SaveAssignments([Claim(Now.AddHours(-1), directory: @"D:\Elsewhere\A-T1")]);
        var (plan, snap) = Planned(Now);
        var events = Watch().Tick(plan, snap, Settings, Pilots(true), Now);
        Assert.That(events.Any(e => e.Alert is { Title: "Needs you" } a && a.Text.Contains(@"D:\Elsewhere\A-T1")), Is.True);
        Assert.That(store.LoadAssignments(), Has.Count.EqualTo(1), "not handed back: its uncommitted work would stay behind");
        Assert.That(OrphanWatch.Load(store).Single().State, Is.EqualTo(OrphanRecord.NeedsYou));
    }

    [Test]
    public void A_closed_tickets_record_is_dropped_and_release_forgets_one()
    {
        store.SaveAssignments([Claim(Now.AddHours(-1))]);
        var (plan, snap) = Planned(Now);
        Watch().Tick(plan, snap, Settings with { OrphanRedispatches = 0 }, Pilots(true), Now);
        Assert.That(OrphanWatch.Load(store).Single().Why, Does.Contain("--orphan-redispatches"));
        Assert.That(store.LoadAssignments(), Has.Count.EqualTo(1), "0 only shows it");

        var closed = Snap(Now.AddMinutes(5), open: [T("A-T2")]);
        var events = Watch().Tick(Scheduler.Plan(closed, Settings, store.LoadAssignments()), closed, Settings, Pilots(true), Now.AddMinutes(5));
        Assert.That(events.Any(e => e.Line.Contains("A-T1 is closed now")), Is.True);
        Assert.That(OrphanWatch.Load(store), Is.Empty);

        Watch().Tick(plan, snap, Settings with { OrphanRedispatches = 0 }, Pilots(true), Now);
        Assert.That(OrphanWatch.Forget(store, "a-t1"), Is.True);
        Assert.That(OrphanWatch.Load(store), Is.Empty);
    }

    [Test]
    public void A_ticket_whose_cli_runs_in_a_live_clihost_is_not_dark_when_the_dashboard_has_no_tab_for_it()
    {
        store.SaveAssignments([Claim(Now.AddHours(-1)) with { Cli = null }]);
        var (plan, snap) = Planned(Now);
        Assert.That(OrphanWatch.Dark(plan, snap, _ => false, TimeSpan.FromMinutes(5)), Has.Count.EqualTo(1), "no tab and no host: dark");
        Assert.That(OrphanWatch.Dark(plan, snap, _ => false, TimeSpan.FromMinutes(5), (d, t) => d == Repo && t == "A-T1"), Is.Empty, "a live host runs it: not dark");
        Assert.That(OrphanWatch.Dark(plan, snap, _ => false, TimeSpan.FromMinutes(5), (d, t) => d == Repo && t is null), Has.Count.EqualTo(1),
            "in the shared checkout a host counts only for the ticket it's titled for");
    }

    [Test]
    public void A_live_codex_session_or_open_codex_chat_keeps_its_ticket_worked_and_never_dark()
    {
        // M.ORCH-T5630.
        var quiet = TimeSpan.FromMinutes(5);
        var claim = new Assignment("A-T1", "A", Repo, Providers.Codex, Now.AddHours(-1), true);
        (IReadOnlyList<WorkedTicket> Worked, int Dark) Look(Snapshot s, params Assignment[] claims)
        {
            var plan = Scheduler.Plan(s, Settings, claims);
            return (plan.Worked, OrphanWatch.Dark(plan, s, _ => false, quiet).Count);
        }
        Snapshot With(params Chats.OpenChatEntry[] chats) => Snap(Now) with { CodexChats = chats };
        Chats.OpenChatEntry Chat(string id, string? agent) => new(id, Repo, "a chat", agent) { Provider = Providers.Codex };

        var session = new TranscriptSession("thread", Repo, Now.AddMinutes(-10), default, null) { Provider = Providers.Codex, TicketId = "A-T1" };
        var live = Look(Snap(Now, sessions: [session]), claim);
        Assert.That((live.Worked.Single().SessionId, live.Dark), Is.EqualTo(("thread", 0)), "a Codex session started on it");
        Assert.That(Look(Snap(Now, sessions: [session with { LastWriteUtc = Now.AddMinutes(-40) }]), claim).Dark, Is.EqualTo(1), "a quiet one with no chat is dark");

        Assert.That(Look(With(Chat("c1", "agent-1")), claim with { AgentId = "agent-1" }).Dark, Is.Zero, "the chat opened for the claim");
        var sent = claim with { CliSession = "c1" };
        Assert.That(Look(With(Chat("c1", null)), sent).Dark, Is.Zero, "the open chat the ticket was sent to");
        Assert.That(Look(With(Chat("c2", null)), sent).Dark, Is.EqualTo(1), "another chat isn't its own");
        Assert.That(Look(With(Chat("c1", null)), sent with { StartedUtc = Now.AddDays(-2) }).Worked, Is.Empty, "a stale claim isn't held by an idle chat");

        var two = Snap(Now, null, null, T("A-T1"), T("A-T2")) with { CodexChats = [Chat("c1", null)] };
        Assert.That(Look(two, sent, sent with { TicketId = "A-T2", StartedUtc = Now.AddMinutes(-20) }).Worked.Single().TicketId, Is.EqualTo("A-T2"),
            "a chat works only the ticket it was sent last");
    }

    [Test]
    public void In_the_shared_checkout_only_what_works_its_own_ticket_keeps_it_from_going_dark()
    {
        // M.ORCH-T1122: other agents, and you, work in the same checkout; their tabs and sessions say nothing about A-T1.
        store.SaveAssignments([Claim(Now.AddHours(-1)) with { Cli = null }]);
        var quiet = TimeSpan.FromMinutes(5);
        Snapshot With(IReadOnlyList<HostSession>? hosts = null, IReadOnlyList<TranscriptSession>? sessions = null) => Snap(Now, hosts, sessions);
        IReadOnlyList<QueueItem> Dark(Snapshot s) => OrphanWatch.Dark(Scheduler.Plan(s, Settings, store.LoadAssignments()), s, _ => false, quiet);

        var others = With(
            hosts: [new HostSession("Claude", 9, "pipe", Repo) { Title = "A A-T2" }, new HostSession("Claude", 10, "pipe", Repo)],
            sessions: [new TranscriptSession("you", Repo, Now.AddMinutes(-1), default, null), new TranscriptSession("other", Repo, Now.AddMinutes(-1), default, null) { TicketId = "A-T2" }]);
        Assert.That(Dark(others), Has.Count.EqualTo(1), "another ticket's tab and sessions in the same checkout don't keep A-T1 alive");

        Assert.That(Dark(With(hosts: [new HostSession("Claude", 9, "pipe", Repo) { Title = "A A-T1" }])), Is.Empty, "its own tab, titled for it, does");
        Assert.That(Dark(With(sessions: [new TranscriptSession("mine", Repo, Now.AddMinutes(-1), default, null) { TicketId = "A-T1" }])), Is.Empty,
            "a session started on it does");
        Assert.That(Dark(With(hosts: [new HostSession("Claude", 9, "pipe", Repo) { Title = "A A-T12" }])), Has.Count.EqualTo(1), "A-T12 isn't A-T1");
    }
}
