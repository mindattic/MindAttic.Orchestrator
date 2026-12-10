using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Tickets.Log;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>ChatAllocate (M.ORCH-T4685, M.ORCH-T4687): which idle chat gets a repo's next ticket, against a fake chat.send.</summary>
[TestFixture]
public class ChatAllocateTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

    private string dir = "";
    private string repoPath = "";
    private JsonStore store = null!;
    private List<(string ChatId, string Text)> sent = null!;

    [SetUp]
    public void SetUp()
    {
        dir = Path.Combine(Path.GetTempPath(), "orch-chat-allocate-" + Guid.NewGuid().ToString("N"));
        repoPath = Path.Combine(dir, "Repo");
        Directory.CreateDirectory(repoPath);
        store = new JsonStore(Path.Combine(dir, "store"));
        sent = [];
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    [Test]
    public async Task An_idle_chat_in_an_allocate_repo_gets_the_next_ticket()
    {
        var allocate = Allocator(Chat("c-1"));

        var lines = await allocate.TickAsync(Plan(Item("R-T1"), Item("R-T2")), Snap(), new OrchestratorSettings(), Now);

        Assert.That(sent, Is.EqualTo(new[] { ("c-1", Scheduler.PromptFor(Item("R-T1"))) }));
        Assert.That(lines, Has.Count.EqualTo(1).And.Some.Contains("R-T1"));
        var claim = store.LoadAssignments().Single();
        Assert.That((claim.TicketId, claim.CliSession), Is.EqualTo(("R-T1", "c-1")));
    }

    [Test]
    public async Task Each_idle_chat_gets_its_own_ticket()
    {
        var allocate = Allocator(Chat("c-1"), Chat("c-2"));

        await allocate.TickAsync(Plan(Item("R-T1"), Item("R-T2"), Item("R-T3")), Snap(), new OrchestratorSettings(), Now);

        Assert.That(sent.Select(s => s.ChatId), Is.EquivalentTo(new[] { "c-1", "c-2" }));
        Assert.That(store.LoadAssignments().Select(a => a.TicketId), Is.EquivalentTo(new[] { "R-T1", "R-T2" }));
    }

    [Test]
    public async Task A_busy_or_asking_chat_is_skipped()
    {
        var allocate = Allocator(Chat("c-1", ChatStatus.Busy), Chat("c-2", ChatStatus.Asking));

        var lines = await allocate.TickAsync(Plan(Item("R-T1")), Snap(), new OrchestratorSettings(), Now);

        Assert.That(sent, Is.Empty);
        Assert.That(lines, Is.Empty);
    }

    [Test]
    public async Task A_chat_holding_a_claim_is_working_and_skipped_though_idle()
    {
        var allocate = Allocator(Chat("c-1"), Chat("c-2"));
        var held = Item("R-T0") with { Assignment = new Assignment("R-T0", "Repo", repoPath, Providers.Claude, Now, true) { CliSession = "c-1" } };

        await allocate.TickAsync(Plan(held, Item("R-T1")), Snap(), new OrchestratorSettings(), Now);

        Assert.That(sent, Is.EqualTo(new[] { ("c-2", Scheduler.PromptFor(Item("R-T1"))) }));
    }

    [Test]
    public async Task A_ticket_assigned_to_another_login_goes_only_to_a_chat_on_that_login()
    {
        var bob = Item("R-T1") with { Assignee = "bob@x.com" };

        await Allocator(Chat("c-1")).TickAsync(Plan(bob), Snap(), new OrchestratorSettings(), Now);
        Assert.That(sent, Is.Empty, "ann's chat never gets bob's ticket");

        await Allocator(Chat("c-1"), Chat("c-2", login: "bob@x.com")).TickAsync(Plan(bob), Snap(), new OrchestratorSettings(), Now);
        Assert.That(sent.Select(s => s.ChatId), Is.EqualTo(new[] { "c-2" }));
    }

    [Test]
    public async Task A_repo_allocate_is_off_for_or_a_closed_ticket_sends_nothing()
    {
        await Allocator(Chat("c-1"), pilots: ["Other"]).TickAsync(Plan(Item("R-T1")), Snap(), new OrchestratorSettings(), Now);
        await Allocator(Chat("c-1"), pilots: []).TickAsync(Plan(Item("R-T1")), Snap(), new OrchestratorSettings(), Now);
        await Allocator(Chat("c-1"), open: false).TickAsync(Plan(Item("R-T1")), Snap(), new OrchestratorSettings(), Now);

        Assert.That(sent, Is.Empty);
    }

    [Test]
    public async Task Nothing_is_sent_while_Allocate_is_off()
    {
        await Allocator(Chat("c-1")).TickAsync(Plan(Item("R-T1")), Snap(), new OrchestratorSettings { Allocate = false }, Now);

        Assert.That(sent, Is.Empty);
    }

    [Test]
    public async Task Nothing_is_sent_in_quiet_hours()
    {
        var local = Now.ToLocalTime();
        var settings = new OrchestratorSettings { QuietHours = [$"{local.AddHours(-1):HH:mm}-{local.AddHours(1):HH:mm}"] };

        await Allocator(Chat("c-1")).TickAsync(Plan(Item("R-T1")), Snap(), settings, Now);

        Assert.That(sent, Is.Empty);
    }

    [Test]
    public async Task Nothing_is_sent_while_the_plan_is_stopped()
    {
        await Allocator(Chat("c-1")).TickAsync(Plan(Item("R-T1")) with { Stop = true }, Snap(), new OrchestratorSettings(), Now);

        Assert.That(sent, Is.Empty);
    }

    [Test]
    public async Task A_chat_whose_login_is_at_its_pace_stop_is_skipped()
    {
        var stop = new Pace(PaceMode.Over, 0, 0, 0, null, "5-hour", Now.AddHours(1), "At the 5-hour limit.") { Stop = true };

        await Allocator(Chat("c-1")).TickAsync(Plan(Item("R-T1")), Snap() with { Pace = stop }, new OrchestratorSettings(), Now);
        Assert.That(sent, Is.Empty);

        await Allocator(Chat("c-1"), Chat("c-2", login: "bob@x.com")).TickAsync(Plan(Item("R-T1")), Snap() with { Pace = stop }, new OrchestratorSettings(), Now);
        Assert.That(sent.Select(s => s.ChatId), Is.EqualTo(new[] { "c-2" }), "another login's chat still gets it");
    }

    [Test]
    public async Task A_failed_send_rolls_back_and_is_said_once()
    {
        var allocate = Allocator([Chat("c-1")], fail: true);

        var first = await allocate.TickAsync(Plan(Item("R-T1")), Snap(), new OrchestratorSettings(), Now);
        var second = await allocate.TickAsync(Plan(Item("R-T1")), Snap(), new OrchestratorSettings(), Now);

        Assert.That(first, Has.Count.EqualTo(1).And.Some.Contains("waits"));
        Assert.That(second, Is.Empty);
        Assert.That(store.LoadAssignments(), Is.Empty);
    }

    private ChatAllocate Allocator(params ChatRow[] chats) => Allocator(chats, ["Repo"]);

    private ChatAllocate Allocator(ChatRow chat, IReadOnlyList<string>? pilots = null, bool open = true) => Allocator([chat], pilots ?? ["Repo"], open);

    private ChatAllocate Allocator(ChatRow[] chats, IReadOnlyList<string>? pilots = null, bool open = true, bool fail = false)
    {
        var sessions = new ChatSessions();
        sessions.Sync(new ChatsSlice(true, chats));
        var dispatch = new ChatDispatch(store, (chatId, text, _) =>
        {
            if (fail) throw new InvalidOperationException("ChatHost isn't connected.");
            sent.Add((chatId, text));
            return Task.FromResult("m-" + sent.Count);
        });
        var repos = pilots ?? ["Repo"];
        return new ChatAllocate(store, sessions, dispatch)
        {
            Pilots = () => repos.Count == 0 ? new Dictionary<int, IReadOnlyList<string>>() : new Dictionary<int, IReadOnlyList<string>> { [1] = repos },
            StillOpen = (_, _) => open,
        };
    }

    private ChatRow Chat(string id, ChatStatus status = ChatStatus.Idle, string login = "ann@x.com") =>
        new(id, login, repoPath, $"Chat {id}", status, null, null, null, null, null);

    private QueueItem Item(string id) =>
        new QueueItem("Repo", repoPath, new Ticket(id, "2026-12-10", "chore", "open", $"ticket {id}", ""), 0, null, false) { Approved = true };

    private static SchedulePlan Plan(params QueueItem[] queue) => new(queue, [], 1, 0, null, []);

    private static Snapshot Snap() => new(Now, [], []) { GlobalEmail = "ann@x.com" };
}
