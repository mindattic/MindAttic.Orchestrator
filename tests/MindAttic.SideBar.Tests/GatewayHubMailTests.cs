using System.Reflection;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Gateway;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5711: a spoke's mail goes through the hub's Gateway with no SQL on the spoke. A message sent again under its id is
/// stored once, only its recipient marks it, only its two ends see it, and a kept node takes no part.</summary>
public sealed class GatewayHubMailTests
{
    private static readonly MeshHubOptions Options = MeshHubOptions.Default with { Access = MeshHubOptions.Hub, HubMachine = "snowcrash" };
    private static readonly DateTime At = new DateTime(2026, 12, 25, 6, 30, 0, DateTimeKind.Utc).AddTicks(1234567);

    /// <summary>The store opened as one machine, over the hub's rows in memory, by the rules <see cref="MeshMail"/>'s SQL has.</summary>
    public class FakeStore : DispatchProxy
    {
        private string machine = "";
        private List<MeshMail.Message> rows = null!;

        internal static IMeshStore For(string machine, List<MeshMail.Message> rows)
        {
            var store = Create<IMeshStore, FakeStore>();
            ((FakeStore)(object)store).machine = machine;
            ((FakeStore)(object)store).rows = rows;
            return store;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method!.Name)
            {
                case nameof(IMeshStore.MailSendAsync):
                    var (id, d) = (Guid.Parse((string)args![0]!), (MeshMail.Draft)args[1]!);
                    if (rows.Find(m => m.Id == id) is { } there)
                        return d.Is(there, machine) ? Task.CompletedTask : throw new MeshStoreException(MeshStoreException.Conflict, "used");
                    rows.Add(new(id, machine, d.FromAgent, d.FromSession, d.ToMachine, d.ToAgent, d.ToSession, d.ToFolder, d.Unit, d.Body, At.AddTicks(rows.Count), null, null, null));
                    return Task.CompletedTask;
                case nameof(IMeshStore.MailUndeliveredAsync):
                    var (max, after) = ((int)args![0]!, (MeshMail.After?)args[1]);
                    var due = rows.Where(m => m.ToMachine == machine && m.DeliveredUtc is null && (after is null || m.CreatedUtc > after.CreatedUtc)).Take(max).ToList();
                    return Task.FromResult(new MeshMail.Page(due, due.Count >= max));
                case nameof(IMeshStore.MailFindAsync):
                    return Task.FromResult(rows.Find(m => m.Id == (Guid)args![0]!));
                case nameof(IMeshStore.MailDeliveredAsync):
                    return Mark((Guid)args![1]!, m => m.DeliveredUtc is null, m => m with { DeliveredUtc = At, DeliveredTo = (string)args[2]! });
                case nameof(IMeshStore.MailReadAsync):
                    return Mark((Guid)args![1]!, m => m.DeliveredUtc is not null && m.ReadUtc is null, m => m with { ReadUtc = At });
                default:
                    throw new NotSupportedException(method.Name);
            }
        }

        private Task<bool> Mark(Guid id, Func<MeshMail.Message, bool> due, Func<MeshMail.Message, MeshMail.Message> marked)
        {
            var i = rows.FindIndex(m => m.Id == id && m.ToMachine == machine && due(m));
            if (i >= 0) rows[i] = marked(rows[i]);
            return Task.FromResult(i >= 0);
        }
    }

    private readonly List<MeshMail.Message> rows = [];
    private readonly List<string> log = [];

    [SetUp]
    public void SetUp()
    {
        rows.Clear();
        log.Clear();
    }

    private static RosterMember Member(string node, string machine, string? keeper = null) =>
        new(node, machine, [RosterMember.Node], "", DateTimeOffset.UtcNow, "test") { Keeper = keeper };

    private static readonly RosterBody Roster = new("mesh", 1,
        [Member("node-hub", "snowcrash"), Member("node-omni", "omni"), Member("node-box", "box"), Member("node-kept", "kept", "jordan@example.com")], []);

    private GatewayHubStore Gateway(MeshHubOptions? options = null) =>
        new(() => Roster, "node-hub", options ?? Options, GatewayHubMail.Ops(machine => FakeStore.For(machine, rows), () => Roster, options ?? Options), log.Add);

    private static HubMeshStore Hub(GatewayHubStore gateway, string machine, int loseAnswers = 0) =>
        new(async (method, args, cancel) =>
        {
            var answer = await gateway.CallAsync(method, "node-" + machine, args, cancel);
            return loseAnswers-- > 0 ? throw new IOException("the link dropped") : JsonNode.Parse(answer?.ToJsonString() ?? "null");
        }, Options) { ClaimRetries = 2 };

    private static MeshMail Spoke(HubMeshStore hub, string machine, NodeOwnership? ownership = null) =>
        new(new("Server=unreachable.invalid;Connect Timeout=1", machine)) { Hub = hub, Ownership = () => ownership ?? new(true, null) };

    private MeshMail Spoke(string machine) => Spoke(Hub(Gateway(), machine), machine);

    private static JsonObject Args(Guid id, string body = "hello", string to = "box") =>
        new() { ["requestId"] = id.ToString(), ["to"] = to, ["toAgent"] = "agt-1", ["fromAgent"] = "agt-2", ["body"] = body };

    private static string Refusal(GatewayHubStore gateway, string method, string node, JsonObject args) =>
        Assert.ThrowsAsync<MeshStoreException>(() => gateway.CallAsync(method, node, args, default))!.Reason;

    [Test]
    public void A_message_goes_from_the_caller_and_only_its_recipient_marks_it()
    {
        var (omni, box) = (Spoke("omni"), Spoke("box"));
        var id = omni.Send("box", "AGT-1", null, "Repo", "agt-2", null, " hello ", "m.orch-t1");
        Assert.That(rows.Single(), Is.EqualTo(new MeshMail.Message(id, "omni", "agt-2", null, "box", "agt-1", null, "Repo", "M.ORCH-T1", "hello", At, null, null, null)));

        Assert.That(omni.Undelivered(10), Is.Empty);
        Assert.That(omni.MarkDelivered(id, "agt-1"), Is.False, "the sender isn't the recipient");
        Assert.That(box.MarkRead(id), Is.False, "not delivered yet");
        Assert.That(box.Undelivered(10).Single(), Is.EqualTo(rows[0]));
        Assert.That(box.MarkDelivered(id, "agt-1"), Is.True);
        Assert.That(box.MarkDelivered(id, "agt-9"), Is.False);
        Assert.That(omni.MarkRead(id), Is.False, "the sender isn't the recipient");
        Assert.That(box.MarkRead(id), Is.True);
        Assert.That(omni.Find(id), Is.EqualTo(rows[0]), "the sender sees the receipts");
        Assert.That(rows[0].DeliveredTo, Is.EqualTo("agt-1"));
    }

    [Test]
    public void A_send_whose_answer_is_lost_is_sent_again_and_stored_once()
    {
        Assert.That(Spoke(Hub(Gateway(), "omni", loseAnswers: 2), "omni").Send("box", "agt-1", null, null, "agt-2", null, "hello"), Is.EqualTo(rows.Single().Id));
        Assert.That(log.Count(l => l.Contains("replayed")), Is.EqualTo(2));
    }

    [Test]
    public void A_send_never_confirmed_is_an_error()
    {
        var mail = Spoke(Hub(Gateway(), "omni", loseAnswers: 9), "omni");
        Assert.That(Assert.Throws<MeshStoreException>(() => mail.Send("box", "agt-1", null, null, "agt-2", null, "hello"))!.Reason, Is.EqualTo(MeshStoreException.Unavailable));
    }

    [Test]
    public async Task One_id_is_one_message_even_after_a_gateway_restart()
    {
        var id = Guid.NewGuid();
        var gateway = Gateway();
        await gateway.CallAsync(HubMeshStore.MailSend, "node-omni", Args(id), default);
        Assert.That(Refusal(gateway, HubMeshStore.MailSend, "node-omni", Args(id, "other")), Is.EqualTo(MeshStoreException.Conflict));

        var restarted = Gateway();
        Assert.That((await restarted.CallAsync(HubMeshStore.MailSend, "node-omni", Args(id), default))!["id"]!.GetValue<string>(), Is.EqualTo(id.ToString()));
        Assert.That(Refusal(Gateway(), HubMeshStore.MailSend, "node-omni", Args(id, "other")), Is.EqualTo(MeshStoreException.Conflict));
        Assert.That(Refusal(Gateway(), HubMeshStore.MailSend, "node-hub", Args(id)), Is.EqualTo(MeshStoreException.Conflict), "another sender's id");
        Assert.That(rows.Single().Body, Is.EqualTo("hello"));
    }

    [Test]
    public async Task The_sender_is_the_links_machine_whatever_the_params_say()
    {
        var args = Args(Guid.NewGuid());
        args["fromMachine"] = "snowcrash";
        await Gateway().CallAsync(HubMeshStore.MailSend, "node-omni", args, default);
        Assert.That(rows.Single().FromMachine, Is.EqualTo("omni"));
        args = Args(Guid.NewGuid());
        args["machine"] = "snowcrash";
        Assert.That(Refusal(Gateway(), HubMeshStore.MailSend, "node-omni", args), Is.EqualTo(MeshStoreException.Refused));
    }

    [Test]
    public void Mail_between_two_other_machines_reads_as_none()
    {
        var id = Spoke("omni").Send("box", "agt-1", null, null, "agt-2", null, "hello");
        Assert.That(Gateway().CallAsync(HubMeshStore.MailFind, "node-hub", new JsonObject { ["id"] = id.ToString() }, default).Result!["message"], Is.Null);
        Assert.That(Gateway().CallAsync(HubMeshStore.MailUndelivered, "node-hub", new JsonObject { ["max"] = 5 }, default).Result!["messages"]!.AsArray(), Is.Empty);
    }

    [Test]
    public void A_kept_node_is_refused_every_operation_and_no_mail_goes_to_it()
    {
        var id = Guid.NewGuid();
        var marks = new JsonObject { ["requestId"] = id.ToString(), ["id"] = id.ToString(), ["to"] = "agt-1", ["max"] = 5 };
        foreach (var method in new[] { HubMeshStore.MailUndelivered, HubMeshStore.MailFind, HubMeshStore.MailDelivered, HubMeshStore.MailRead })
            Assert.That(Refusal(Gateway(), method, "node-kept", (JsonObject)marks.DeepClone()), Is.EqualTo(MeshStoreException.Refused), method);
        Assert.That(Refusal(Gateway(), HubMeshStore.MailSend, "node-kept", Args(id)), Is.EqualTo(MeshStoreException.Refused));
        Assert.That(Refusal(Gateway(), HubMeshStore.MailSend, "node-omni", Args(id, to: "kept")), Is.EqualTo(MeshStoreException.Refused));
        Assert.That(rows, Is.Empty);
    }

    [TestCase("*")]
    [TestCase("all")]
    [TestCase("elsewhere")]
    public void A_message_goes_to_one_machine_the_roster_names(string to)
    {
        Assert.That(Refusal(Gateway(), HubMeshStore.MailSend, "node-omni", Args(Guid.NewGuid(), to: to)), Is.EqualTo(MeshStoreException.Refused));
        Assert.That(rows, Is.Empty);
    }

    [Test]
    public void With_no_roster_to_ask_every_caller_is_refused()
    {
        var gateway = new GatewayHubStore(() => Roster, "node-hub", Options, GatewayHubMail.Ops(machine => FakeStore.For(machine, rows), null, Options));
        Assert.That(Refusal(gateway, HubMeshStore.MailSend, "node-omni", Args(Guid.NewGuid())), Is.EqualTo(MeshStoreException.Unavailable));
        Assert.That(rows, Is.Empty);
    }

    [Test]
    public void A_kept_node_or_one_that_cant_say_asks_nobody()
    {
        var asked = 0;
        var hub = new HubMeshStore((_, _, _) => { asked++; return Task.FromResult<JsonNode?>(null); }, Options);
        foreach (var ownership in new NodeOwnership[] { new(true, "jordan@example.com"), new(false, null) })
        {
            var mail = Spoke(hub, "kept", ownership);
            Assert.That(Assert.Throws<MeshStoreException>(() => mail.Ready())!.Reason, Is.EqualTo(MeshStoreException.Refused));
            Assert.That(Assert.Throws<MeshStoreException>(() => mail.Send("box", "agt-1", null, null, "agt-2", null, "hello"))!.Reason, Is.EqualTo(MeshStoreException.Refused));
        }
        Assert.That(asked, Is.Zero);
    }

    [Test]
    public void A_body_over_the_limit_is_refused_and_a_full_one_of_wide_characters_goes()
    {
        Assert.That(Refusal(Gateway(), HubMeshStore.MailSend, "node-omni", Args(Guid.NewGuid(), new string('x', Mailbox.MaxBody + 1))), Is.EqualTo(MeshStoreException.Refused));
        Spoke("omni").Send("box", "agt-1", null, null, "agt-2", null, new string('é', Mailbox.MaxBody));
        Assert.That(rows.Single().Body, Has.Length.EqualTo(Mailbox.MaxBody));
    }

    [Test]
    public void More_mail_than_one_answer_holds_comes_a_page_at_a_time()
    {
        for (var i = 0; i < 30; i++) Spoke("omni").Send("box", "agt-1", null, null, "agt-2", null, i + new string('é', Mailbox.MaxBody - 2));
        Assert.That(Spoke("box").Undelivered(100).Select(m => m.Id), Is.EqualTo(rows.Select(m => m.Id)));
        Assert.That(Spoke("box").Undelivered(7).Select(m => m.Id), Is.EqualTo(rows.Take(7).Select(m => m.Id)));
    }

    [Test]
    public void The_audit_line_never_carries_the_body()
    {
        Spoke("omni").Send("box", "agt-1", null, null, "agt-2", null, "secret plans");
        Assert.That(log.Single(), Does.Contain(HubMeshStore.MailSend).And.Not.Contain("secret"));
    }

    [Test]
    public void For_uses_sql_by_default_and_the_hub_on_a_spoke()
    {
        var omni = new MeshConfig("Server=unreachable.invalid;Connect Timeout=1", "omni");
        Assert.That(MeshMail.For(new OrchestratorSettings(), omni)!.ThroughHub, Is.False);
        Assert.That(MeshMail.For(new OrchestratorSettings { MeshStoreAccess = MeshHubOptions.Hub }, omni)!.ThroughHub, Is.True);
    }
}
