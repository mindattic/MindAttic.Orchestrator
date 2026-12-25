using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5652: a spoke's changes to the organization tables are the hub's <c>store.org.write</c>. The mesh config names a
/// SQL Server that isn't there, so a write that opened SQL would fail.</summary>
public sealed class SpokeOrgWriteTests
{
    private static readonly DateTime Now = new(2026, 12, 25, 8, 0, 0, DateTimeKind.Utc);
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private string dir = null!;
    private List<(string Verb, JsonObject Row)> writes = null!;

    [SetUp]
    public void SetUp()
    {
        dir = Directory.CreateTempSubdirectory("spoke-org-write-").FullName;
        writes = [];
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    private static JsonObject Member(string email, string? name, string status = "active") => new()
    {
        ["email"] = email, ["name"] = name, ["role"] = "member", ["tier"] = "standard", ["status"] = status, ["joined_at"] = 1d, ["updated_at"] = 1d,
        ["alias"] = null, ["seat"] = 1L,
    };

    private static JsonObject Agent(string state) => new()
    {
        ["id"] = "agt-0000000000000001", ["role"] = "reviewer", ["owner"] = "ann@example.com", ["runtime"] = "claude", ["state"] = state,
        ["heartbeat_utc"] = null, ["unit"] = null, ["created_utc"] = "2026-12-25T08:00:00Z", ["state_utc"] = "2026-12-25T08:00:00Z",
    };

    /// <summary>A spoke whose hub answers each write with <paramref name="written"/>, noting it in <see cref="writes"/>.</summary>
    private OrchestratorDb Spoke(Func<JsonNode?> written, bool agents = true, params JsonObject[] members) => new(Path.Combine(dir, "orchestrator.db"))
    {
        TestMesh = new MeshConfig("Server=tcp:127.0.0.1,1;Database=none;Connect Timeout=1;Encrypt=false", "spoke"),
        TestHub = new HubMeshStore((method, args, _) =>
        {
            if (method == HubMeshStore.OrgSnapshot)
                return Task.FromResult(JsonSerializer.SerializeToNode(new MeshOrgSnapshot(agents ? MeshSchema.Version : MeshOrgTables.AgentsVersion - 1,
                    members, [], [], agents ? [] : null, []), Web));
            Assert.That(method, Is.EqualTo(HubMeshStore.OrgWrite));
            Assert.That(Guid.TryParse(args!["requestId"]!.GetValue<string>(), out var _), Is.True);
            writes.Add((args["verb"]!.GetValue<string>(), (JsonObject)args["row"]!.DeepClone()));
            return Task.FromResult(written());
        }, MeshHubOptions.Default with { Access = MeshHubOptions.Hub, HubMachine = "hub" }),
    };

    private static JsonObject Written(JsonObject? row, bool changed = true) => new() { ["ok"] = true, ["changed"] = changed, ["row"] = row };

    private static JsonNode Refuse(string why) => throw new MeshStoreException(MeshStoreException.Refused, why);

    [Test]
    public void A_member_is_added_set_and_removed_by_the_hub()
    {
        var spoke = Spoke(() => Written(Member("ann@example.com", "Ann")));
        Assert.That(MemberRoster.Add(spoke, "Ann@Example.com", "Ann", "member", "standard", null, Now).JoinedUtc, Is.EqualTo(DateTime.UnixEpoch.AddSeconds(1)));
        Assert.That(MemberRoster.Set(spoke, "ann@example.com", "Ann", null, null, null, Now, unique: true, seat: true).Name, Is.EqualTo("Ann"));
        Assert.That(MemberRoster.Remove(Spoke(() => Written(null)), "ann@example.com"), Is.True);
        Assert.That(MemberRoster.Remove(Spoke(() => Written(null, changed: false)), "ann@example.com"), Is.False);

        Assert.That(writes.Select(w => w.Verb), Is.EqualTo(new[] { MeshOrgWrites.MemberAdd, MeshOrgWrites.MemberSet, MeshOrgWrites.MemberRemove, MeshOrgWrites.MemberRemove }));
        Assert.That(writes[0].Row["email"]!.GetValue<string>(), Is.EqualTo("ann@example.com"));
        Assert.That(writes[1].Row["seat"]!.GetValue<bool>() && writes[1].Row["unique"]!.GetValue<bool>(), Is.True);
        Assert.That(writes[1].Row["role"], Is.Null);
    }

    [Test]
    public void The_orgs_and_their_logins_are_changed_by_the_hub()
    {
        var spoke = Spoke(() => Written(new JsonObject()));
        spoke.SaveOrg(new Organization("sales", "Sales", 2));
        spoke.SetMember(new OrgMember("sales", "Ann", "ann@example.com"));
        Assert.That(spoke.RemoveMember("Claude", "ann@example.com"), Is.True);
        Assert.That(spoke.RemoveOrg("sales"), Is.True);
        Assert.That(writes.Select(w => w.Verb), Is.EqualTo(new[] { MeshOrgWrites.OrgSet, MeshOrgWrites.OrgMemberSet, MeshOrgWrites.OrgMemberRemove, MeshOrgWrites.OrgRemove }));
    }

    [Test]
    public void An_agent_is_added_and_moved_by_the_hub()
    {
        Assert.That(new AgentBook(Spoke(() => Written(Agent("idle")))).New("reviewer", "ann@example.com", Now).Id, Is.EqualTo("agt-0000000000000001"));
        var (agent, problem) = new AgentBook(Spoke(() => Written(Agent("paused")))).SetState("agt-0000000000000001", AgentBook.Paused, Now);
        Assert.That((agent?.State, problem), Is.EqualTo((AgentBook.Paused, (string?)null)));
        Assert.That(writes.Select(w => w.Verb), Is.All.EqualTo(MeshOrgWrites.AgentSet));
        Assert.That(writes[0].Row["state"], Is.Null);
    }

    [Test]
    public void The_agents_are_changed_in_the_machines_own_store_while_the_hub_shares_none()
    {
        var book = new AgentBook(Spoke(() => Refuse("no"), agents: false));
        var added = book.New("reviewer", "ann@example.com", Now);
        Assert.That(book.SetState(added.Id, AgentBook.Paused, Now).Agent?.State, Is.EqualTo(AgentBook.Paused));
        Assert.That(book.All().Select(a => a.Id), Is.EqualTo(new[] { added.Id }));
        Assert.That(writes, Is.Empty);
    }

    [Test]
    public void A_refused_write_is_sent_once_and_says_the_hubs_words()
    {
        var spoke = Spoke(() => Refuse("the hub's words"));
        Assert.That(Assert.Throws<InvalidOperationException>(() => MemberRoster.Add(spoke, "ann@example.com", "Ann", "member", "standard", null, Now))!.Message, Is.EqualTo("the hub's words"));
        Assert.Throws<InvalidOperationException>(() => MemberRoster.Set(spoke, "ann@example.com", "Ann", null, null, null, Now));
        Assert.Throws<MeshStoreException>(() => MemberRoster.Remove(spoke, "ann@example.com"));
        Assert.Throws<MeshStoreException>(() => spoke.SaveOrg(new Organization("sales", "Sales", 2)));
        Assert.That(new AgentBook(spoke).SetState("agt-0000000000000001", AgentBook.Paused, Now), Is.EqualTo(((Agent?)null, "the hub's words")));
        Assert.That(writes, Has.Count.EqualTo(5));
    }

    [Test]
    public void What_the_hub_answered_is_never_retried_as_a_busy_lock()
    {
        var tries = 0;
        Assert.Throws<MeshStoreException>(() => OrchestratorDb.WithBusyRetry<bool>(() => { tries++; throw new MeshStoreException(MeshStoreException.Busy, "busy"); }));
        Assert.That(tries, Is.EqualTo(1));
    }

    [Test]
    public void A_spokes_sql_write_is_refused_before_any_sql()
    {
        var spoke = Spoke(() => Written(null));
        Assert.Throws<MeshStoreException>(() => spoke.WriteShared((_, _) => Assert.Fail("SQL was opened")));
        Assert.Throws<MeshStoreException>(() => spoke.WriteAgentsIf((_, _) => { Assert.Fail("SQL was opened"); return true; }));
    }

    [Test]
    public void A_profile_is_sent_only_when_it_changes_a_member_that_is_not_disabled()
    {
        var spoke = Spoke(() => Written(Member("ann@example.com", "Ann")), true, Member("ann@example.com", "Ann"), Member("old@example.com", "Old", "disabled"));
        Assert.That(MemberRoster.Sync(spoke, new ClaudeProfile("ann@example.com", "Ann", null), Now), Is.False);
        Assert.That(MemberRoster.Sync(spoke, new ClaudeProfile("old@example.com", "New", null), Now), Is.False);
        Assert.That(MemberRoster.Sync(spoke, new ClaudeProfile("nobody@example.com", "No", null), Now), Is.False);
        Assert.That(writes, Is.Empty);
        Assert.That(MemberRoster.Sync(spoke, new ClaudeProfile("ann@example.com", "Ann B", null), Now), Is.True);
        Assert.That(writes.Single().Row["name"]!.GetValue<string>(), Is.EqualTo("Ann B"));
    }
}
