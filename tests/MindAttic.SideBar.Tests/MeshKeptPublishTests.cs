using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5006: a member's own machine lets out only its CLIs in its org's repos and its lent logins; the owner's lets out everything.</summary>
public class MeshKeptPublishTests
{
    private const string Keeper = "jr@example.com", Org = "org-cli", Personal = "own-cli", Lost = "lost-cli";

    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private static KeptNode Node(string? keeper = Keeper, bool orgsRead = true)
    {
        var orgs = new OrgDirectory([Organization.Default, new("sales", "Sales", 1)], [new("sales", "JR", Keeper)]);
        var map = new Dictionary<string, string> { ["CRM"] = "sales", ["Core"] = Organization.DefaultId, ["Gone"] = "no-such-org" };
        var clis = new[]
        {
            new TermSessionRecord { Id = Org, Cwd = @"D:\Work\CRM", Repo = "CRM" },
            new TermSessionRecord { Id = Personal, Cwd = @"D:\Home\Novel", Repo = "Novel" },
            new TermSessionRecord { Id = Lost },
        };
        return new(keeper, () => orgsRead ? new OrgRouting(orgs, map) : null, id => clis.FirstOrDefault(c => c.Id == id));
    }

    [Test]
    public void Only_a_repo_mapped_to_the_keepers_org_is_let_out()
    {
        Assert.That(new[] { "CRM", "crm", "Core", "Gone", "Novel", "", null }.Select(r => Node().Repo(r)),
            Is.EqualTo(new[] { true, true, false, false, false, false, false }));
        Assert.That(Node(keeper: null).Repo("CRM"), Is.False, "nobody knows whose machine this is");
        Assert.That(Node(orgsRead: false).Repo("CRM"), Is.False, "the orgs can't be read");
    }

    [Test]
    public void The_agent_directory_gets_the_orgs_clis_without_a_login_that_isnt_lent()
    {
        MeshAgents.Local Cli(string session, string? folder) => new(session, "agt-" + session, 1, "claude", folder, Keeper, null);
        IReadOnlyList<MeshAgents.Local> live = [Cli(Org, "CRM"), Cli(Personal, "Novel"), Cli(Lost, null)];
        Assert.That(MeshAgents.Shared(null, live), Is.SameAs(live), "the owner's machine publishes all of it");
        Assert.That(MeshAgents.Shared(Node(), live), Is.EqualTo(new[] { live[0] with { Login = null } }));
    }

    [Test]
    public void A_personal_clis_edit_shows_here_and_is_never_queued_for_the_mesh()
    {
        var store = new JsonStore(temps.New());
        var replica = new MeshUiReplica(store) { Kept = () => Node() };
        string shared = MeshUiKeys.QueueItem(Org, "a"), own = MeshUiKeys.QueueItem(Personal, "b"), login = MeshUiKeys.LoginColor(Keeper);
        foreach (var key in new[] { shared, own, login, MeshUiKeys.QueueItem(Lost, "c"), MeshUiKeys.BannerKey("n") }) replica.Edit(key, "\"x\"");
        Assert.That(replica.Dump().Outbox!.Select(o => o.Key), Is.EqualTo(new[] { shared }));
        Assert.That((replica.Value(own), replica.Value(login)), Is.EqualTo(("\"x\"", "\"x\"")));

        var other = new MeshUiReplica(store) { Kept = () => Node() };
        Assert.That(other.Value(own), Is.EqualTo("\"x\""), "another process on this machine sees it");
        other.Edit(own, null);
        replica.Sync();
        Assert.That(replica.Value(own), Is.Null);
        Assert.That(replica.Outbox.Select(o => o.Key), Is.EqualTo(new[] { shared }), "its delete stays too");
    }

    [Test]
    public void An_edit_whose_cli_left_the_orgs_repo_before_it_was_sent_is_held_back()
    {
        var kept = false;
        var replica = new MeshUiReplica(null) { Kept = () => kept ? Node() : null };
        var key = MeshUiKeys.QueueItem(Personal, "a");
        replica.Edit(key, "\"x\"");
        kept = true;
        var sent = 0;
        replica.Flush(_ => { sent++; throw new InvalidOperationException(); }, 1, 1);
        Assert.That((sent, replica.Outbox.Count, replica.Value(key)), Is.EqualTo((0, 0, "\"x\"")));
    }

    [Test]
    public void Presence_names_only_the_orgs_clis()
    {
        var replica = new MeshUiReplica(null) { Kept = () => Node() };
        var publisher = new MeshPresence.Publisher(replica, "jr-pc");
        var now = DateTime.UtcNow;
        Assert.That(publisher.Publish(Personal, [Personal], false, now, 60), Is.False);
        Assert.That(publisher.Publish(Personal, [Org, Personal], false, now, 60, [Personal, Org]), Is.True);
        var seen = MeshPresence.Parse("jr-pc", replica.Value(publisher.Key))!;
        Assert.That((seen.Focused, seen.Open.Single(), seen.Shown.Single()), Is.EqualTo(((string?)null, Org, Org)));
        Assert.That(replica.Outbox.Select(o => o.Key), Is.EqualTo(new[] { publisher.Key }));
    }
}
