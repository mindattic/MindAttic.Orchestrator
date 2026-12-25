using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T2717: <c>tell</c> to a CLI on another machine, and the daemon's relay of <c>mesh_mail</c> into the local mailbox.</summary>
public sealed class MeshMailRelayTests
{
    private const string Agent = "agt-0123456789abcdef";
    private string dir = "";
    private Mailbox box = null!;

    [SetUp]
    public void SetUp()
    {
        dir = Path.Combine(Path.GetTempPath(), "meshmail-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        box = new Mailbox(new OrchestratorDb(Path.Combine(dir, "data", "orchestrator.db")));
    }

    [TearDown]
    public void TearDown()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    private static MeshAgents.Row Row(string machine, string session, string? agent, string? folder = "Repo", string? login = "me@example.com", int? pid = 10) =>
        new(machine, session, agent, pid, "claude", folder, login, null, new DateTime(2026, 12, 4, 8, 0, 0, DateTimeKind.Utc));

    private static readonly MeshAgents.Row[] Rows =
    [
        Row("HERE", "s-here-0001", "agt-1111111111111111", folder: "Repo"),
        Row("ALPHA", "s-alpha-001", "agt-2222222222222222", folder: "Repo", pid: 42),
        Row("ALPHA", "s-alpha-002", "agt-2222222222222222", folder: "Repo"),
        Row("BETA", "s-beta-0001", "agt-3333333333333333", folder: "Other", login: "you@example.com"),
        Row("BETA", "s-beta-0002", "agt-4444444444444444", folder: "Repo"),
    ];

    [Test]
    public void A_name_on_one_other_machine_resolves_there()
    {
        var row = MeshMailTargets.Resolve("Other", "HERE", Rows, out var candidates, out var error);
        Assert.That(row?.Machine, Is.EqualTo("BETA"));
        Assert.That(row?.AgentId, Is.EqualTo("agt-3333333333333333"));
        Assert.That(error, Is.Null);
        Assert.That(candidates, Has.Count.EqualTo(1));
    }

    [Test]
    public void Machine_colon_name_takes_a_folder_agent_or_process_id_there()
    {
        Assert.That(MeshMailTargets.Resolve("alpha:Repo", "HERE", Rows, out _, out _)?.AgentId, Is.EqualTo("agt-2222222222222222"),
            "one agent in two CLIs is one recipient");
        Assert.That(MeshMailTargets.Resolve("BETA:agt-4444444444444444", "HERE", Rows, out _, out _)?.SessionId, Is.EqualTo("s-beta-0002"));
        Assert.That(MeshMailTargets.Resolve("ALPHA:42", "HERE", Rows, out _, out _)?.SessionId, Is.EqualTo("s-alpha-001"));
        Assert.That(MeshMailTargets.Resolve("42", "HERE", Rows, out _, out _), Is.Null, "a bare process id is this machine's");
    }

    [Test]
    public void An_agent_id_resolves_to_the_machine_that_runs_it()
    {
        var row = MeshMailTargets.Resolve("agt-2222222222222222", "HERE", Rows, out _, out _);
        Assert.That(row?.Machine, Is.EqualTo("ALPHA"));
    }

    [Test]
    public void An_ambiguous_name_lists_the_candidates_with_their_machines_and_resolves_to_none()
    {
        var row = MeshMailTargets.Resolve("Repo", "HERE", Rows, out var candidates, out var error);
        Assert.That(row, Is.Null);
        Assert.That(candidates.Select(c => c.Machine), Is.EqualTo(new[] { "ALPHA", "BETA" }), "this machine's own CLI is left out");
        Assert.That(error, Does.Contain("ALPHA:agt-2222222222222222").And.Contain("BETA:agt-4444444444444444"));
    }

    [Test]
    public void Nothing_matching_says_so()
    {
        Assert.That(MeshMailTargets.Resolve("GAMMA:Repo", "HERE", Rows, out var candidates, out var error), Is.Null);
        Assert.That(candidates, Is.Empty);
        Assert.That(error, Does.Contain("GAMMA"));
    }

    [TestCase(@"D:\Projects\Repo", null)]
    [TestCase("ALPHA:Repo", "ALPHA")]
    [TestCase("Repo", null)]
    public void Split_finds_a_machine_but_not_a_drive_letter(string target, string? machine) =>
        Assert.That(MeshMailTargets.Split(target).Machine, Is.EqualTo(machine));

    [Test]
    public void Relay_copies_once_even_after_a_crash_between_copy_and_mark()
    {
        var store = new FakeStore();
        var message = store.Add(Agent);
        store.FailMarkOnce = true;
        var relay = new MeshMailRelay(() => box, live: () => []);

        relay.Pass(store, DateTime.UtcNow);  // copied, then "crashed" before the mark
        Assert.That(store.Rows[message.Id].DeliveredUtc, Is.Null);
        new MeshMailRelay(() => box, live: () => []).Pass(store, DateTime.UtcNow);  // a restarted daemon relays again

        var mail = box.List(Agent, all: true);
        Assert.That(mail, Has.Count.EqualTo(1));
        Assert.That(mail[0].Id, Is.EqualTo(Mailbox.MeshIdOf(message.Id)));
        Assert.That(mail[0].From, Is.EqualTo("ALPHA:agt-9999999999999999"), "from that machine, never the user");
        Assert.That(store.Rows[message.Id].DeliveredTo, Is.EqualTo(Agent));
    }

    [Test]
    public void Relayed_mail_is_said_to_come_from_another_machine()
    {
        var store = new FakeStore();
        store.Add(Agent);
        new MeshMailRelay(() => box, live: () => []).Pass(store, DateTime.UtcNow);
        var nudge = Mailbox.Nudge(box.Unread(Agent));
        Assert.That(nudge, Does.Contain("It is not from your user"));
        Assert.That(nudge, Does.Contain("from ALPHA:agt-9999999999999999 (a CLI on another machine in the mesh)"));
    }

    [Test]
    public void Mark_delivered_only_changes_an_undelivered_row()
    {
        var store = new FakeStore();
        var message = store.Add(Agent);
        Assert.That(store.MarkDelivered(message.Id, Agent), Is.True);
        Assert.That(store.MarkDelivered(message.Id, "agt-other"), Is.False);
        Assert.That(store.Rows[message.Id].DeliveredTo, Is.EqualTo(Agent));
        Assert.That(MeshMail.MarkDeliveredSql, Does.Contain("delivered_at IS NULL"));
        Assert.That(MeshMail.MarkReadSql, Does.Contain("delivered_at IS NOT NULL AND read_at IS NULL"));
    }

    [Test]
    public void A_read_relayed_message_sends_its_read_receipt_once()
    {
        var store = new FakeStore();
        var message = store.Add(Agent);
        var relay = new MeshMailRelay(() => box, live: () => []);
        var now = DateTime.UtcNow;
        relay.Pass(store, now);
        Assert.That(store.Rows[message.Id].ReadUtc, Is.Null);

        box.MarkRead([Mailbox.MeshIdOf(message.Id)], now);  // the daemon handed it to its CLI's turn
        relay.Pass(store, now.AddSeconds(15));
        relay.Pass(store, now.AddSeconds(30));

        Assert.That(store.Rows[message.Id].ReadUtc, Is.Not.Null);
        Assert.That(store.ReadMarks, Is.EqualTo(1));
    }

    [Test]
    public void Mail_for_a_folder_waits_until_a_CLI_there_runs()
    {
        var store = new FakeStore();
        var message = store.Add(null, folder: "Repo");
        var live = new List<LiveCli>();
        var relay = new MeshMailRelay(() => box, _ => null, () => live);
        relay.Pass(store, DateTime.UtcNow);
        Assert.That(store.Rows[message.Id].DeliveredUtc, Is.Null);
        Assert.That(relay.Tick(new OrchestratorSettings(), DateTime.UtcNow).Single().Line, Does.Contain("no running CLI"));

        live.Add(new LiveCli(7, Agent, "s-1", null, @"D:\Projects\Repo", true, DateTime.UtcNow));
        relay.Pass(store, DateTime.UtcNow);
        Assert.That(store.Rows[message.Id].DeliveredTo, Is.EqualTo(Agent));
    }

    [Test]
    public void An_older_schema_relays_nothing_and_says_so_once()
    {
        var store = new FakeStore { IsReady = false };
        store.Add(Agent);
        var relay = new MeshMailRelay(() => box, _ => null, () => []);
        relay.Pass(store, DateTime.UtcNow);
        relay.Pass(store, DateTime.UtcNow);
        Assert.That(box.List(Agent, all: true), Is.Empty);
        Assert.That(relay.Tick(new OrchestratorSettings(), DateTime.UtcNow).Select(l => l.Line), Is.EqualTo(new[] { MeshMailRelay.WaitNotice }));
    }

    [Test]
    public void No_mesh_starts_no_pass()
    {
        var relay = new MeshMailRelay(() => box, _ => null, () => []);
        Assert.That(relay.Tick(new OrchestratorSettings(), DateTime.UtcNow), Is.Empty);
    }

    [Test]
    public void The_relay_log_never_carries_the_body()
    {
        var store = new FakeStore();
        store.Add(Agent, body: "secret plans for the gateway");
        var relay = new MeshMailRelay(() => box, _ => null, () => []);
        relay.Pass(store, DateTime.UtcNow);
        var lines = relay.Tick(new OrchestratorSettings(), DateTime.UtcNow);
        Assert.That(lines, Is.Not.Empty);
        Assert.That(lines.Select(l => l.Line), Has.None.Contain("secret"));
    }

    [Test]
    public void A_hub_that_is_down_is_quiet_and_one_that_refuses_is_said_once()
    {
        var relay = new MeshMailRelay(() => box, _ => null, () => []);
        relay.Pass(new FakeStore { Fails = new(MeshStoreException.Unavailable, "no link") }, DateTime.UtcNow);
        Assert.That(relay.Tick(new OrchestratorSettings(), DateTime.UtcNow), Is.Empty);

        var refusing = new FakeStore { Fails = new(MeshStoreException.Refused, "a kept node") };
        relay.Pass(refusing, DateTime.UtcNow);
        relay.Pass(refusing, DateTime.UtcNow);
        Assert.That(relay.Tick(new OrchestratorSettings(), DateTime.UtcNow).Single().Line, Does.Contain("a kept node"));
    }

    private sealed class FakeStore : MeshMail.IStore
    {
        public MeshStoreException? Fails { get; init; }
        public Dictionary<Guid, MeshMail.Message> Rows { get; } = [];
        public bool IsReady { get; init; } = true;
        public bool FailMarkOnce { get; set; }
        public int ReadMarks { get; private set; }
        public string Machine => "HERE";

        public MeshMail.Message Add(string? agent, string? folder = null, string body = "hello")
        {
            var m = new MeshMail.Message(Guid.NewGuid(), "ALPHA", "agt-9999999999999999", null, "HERE", agent, null, folder, null, body,
                DateTime.UtcNow, null, null, null);
            Rows[m.Id] = m;
            return m;
        }

        public bool Ready() => Fails is { } e ? throw e : IsReady;

        public IReadOnlyList<MeshMail.Message> Undelivered(int max) =>
            [.. Rows.Values.Where(m => m.ToMachine == Machine && m.DeliveredUtc is null).OrderBy(m => m.CreatedUtc).Take(max)];

        public bool MarkDelivered(Guid id, string deliveredTo)
        {
            if (FailMarkOnce)
            {
                FailMarkOnce = false;
                throw new InvalidOperationException("crashed");
            }
            if (!Rows.TryGetValue(id, out var m) || m.DeliveredUtc is not null) return false;
            Rows[id] = m with { DeliveredUtc = DateTime.UtcNow, DeliveredTo = deliveredTo };
            return true;
        }

        public bool MarkRead(Guid id)
        {
            ReadMarks++;
            if (!Rows.TryGetValue(id, out var m) || m.DeliveredUtc is null || m.ReadUtc is not null) return false;
            Rows[id] = m with { ReadUtc = DateTime.UtcNow };
            return true;
        }

        public MeshMail.Message? Find(Guid id) => Rows.GetValueOrDefault(id);
    }
}
