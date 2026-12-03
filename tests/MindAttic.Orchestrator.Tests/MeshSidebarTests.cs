using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Wpf.ViewModels;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The sidebar's per-machine Users groups (M.ORCH-T2613).</summary>
[TestFixture]
public sealed class MeshSidebarTests
{
    private static WallSession Cli(string gateway, string id, string? login, bool menu = false, int minute = 0) => new()
    {
        Key = TeamWall.KeyOf(gateway, id), Gateway = gateway, Person = gateway, Id = id, Title = id, Login = login,
        IsMenu = menu, Protocol = 2, StartedUtc = new DateTime(2026, 12, 2, 10, minute, 0, DateTimeKind.Utc),
    };

    private static IReadOnlyList<MeshSidebarMachine> Group(IEnumerable<string> members, IReadOnlyList<MeshLogins.Row> rows,
        IReadOnlyList<MeshPeers.Peer>? peers = null, IReadOnlyList<WallSource>? sources = null) =>
        MeshSidebar.Remotes("snowcrash", "SnowCrash", members, rows, peers ?? [], sources ?? [], _ => null, _ => null);

    [Test]
    public void Titles_name_the_machine_over_its_users()
    {
        Assert.That(MeshSidebar.UsersTitle("SnowCrash"), Is.EqualTo("SnowCrash\\Users"));
        Assert.That(MeshSidebar.Name("snowcrash", "snowcrash", "SnowCrash"), Is.EqualTo("SnowCrash"), "this machine keeps its own casing");
        Assert.That(MeshSidebar.Name("omni", "snowcrash", "SnowCrash"), Is.EqualTo("Omni"), "a lower-case mesh key is raised");
        Assert.That(MeshSidebar.Name("OmniBook", "snowcrash", "SnowCrash"), Is.EqualTo("OmniBook"), "a key kept in casing stays");
    }

    [Test]
    public void Every_other_machine_gets_a_group_by_name_with_its_signed_in_logins()
    {
        var groups = Group(["snowcrash", "omni", "attic"],
        [
            new("snowcrash", "ryan@x.com", true),
            new("omni", "ryan@x.com", true),
            new("omni", "amy@x.com", false),
            new("attic", "erin@x.com", true),
            new("kiosk", "jordan@x.com", true),
        ]);

        Assert.That(groups.Select(g => g.Name), Is.EqualTo(new[] { "Attic", "Kiosk", "Omni" }), "this machine is the dashboard's own tree");
        var omni = groups.Single(g => g.Machine == "omni");
        Assert.That(omni.UsersTitle, Is.EqualTo("Omni\\Users"));
        Assert.That(omni.Logins.Select(l => l.Login), Is.EqualTo(new[] { "ryan@x.com" }), "only the logins signed in there");
    }

    [Test]
    public void A_login_signed_in_on_two_machines_shows_under_both()
    {
        var groups = Group(["omni", "attic"], [new("omni", "ryan@x.com", true), new("attic", "ryan@x.com", true)]);
        Assert.That(groups.All(g => g.Logins.Any(l => l.Login == "ryan@x.com")), Is.True);
    }

    [Test]
    public void Each_login_lists_its_clis_from_that_machines_gateway_oldest_first_without_menus()
    {
        var groups = Group(["omni"], [new("omni", "ryan@x.com", true)], sources:
        [
            new("omni", "Omni", true, null,
            [
                Cli("omni", "b", "Ryan@X.com", minute: 5),
                Cli("omni", "a", "ryan@x.com", minute: 1),
                Cli("omni", "menu", "ryan@x.com", menu: true),
                Cli("omni", "c", null),
            ]),
            new("attic", "Attic", true, null, [Cli("attic", "z", "ryan@x.com")]),
        ]);

        var omni = groups.Single();
        Assert.That(omni.Problem, Is.Null);
        Assert.That(omni.Note, Is.Null);
        Assert.That(omni.Logins.Select(l => l.Login), Is.EqualTo(new[] { "ryan@x.com", "" }), "a CLI with no login goes last, under Unknown login");
        Assert.That(omni.Logins[0].Clis.Select(c => c.Session.Id), Is.EqualTo(new[] { "a", "b" }));
        Assert.That(omni.Logins[1].Name, Is.EqualTo("Unknown login"));
    }

    [Test]
    public void A_lost_or_outdated_machine_is_greyed_with_why()
    {
        var seen = new DateTime(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc);
        var groups = Group(["omni", "attic"], [],
            peers: [new("omni", 3, seen, Lost: true, NeedsUpdate: false), new("attic", 2, seen, Lost: false, NeedsUpdate: true)],
            sources: [new("omni", "Omni", true, null, []), new("attic", "Attic", true, null, [])]);

        Assert.That(groups.Single(g => g.Machine == "omni").Problem, Does.StartWith("OMNI unreachable since"));
        Assert.That(groups.Single(g => g.Machine == "attic").Problem, Is.EqualTo(MeshCompat.NeedsUpdate("attic")));
        Assert.That(groups.All(g => g.IsDimmed && g.Opacity < 1), Is.True);
    }

    [Test]
    public void An_offline_gateway_greys_the_machine_and_an_unpaired_one_only_explains()
    {
        var groups = Group(["omni", "attic"], [new("omni", "ryan@x.com", true), new("attic", "ryan@x.com", true)],
            sources: [new("omni", "Omni", false, "refused", [Cli("omni", "a", "ryan@x.com")])]);

        var omni = groups.Single(g => g.Machine == "omni");
        Assert.That(omni.IsDimmed, Is.True);
        Assert.That(omni.Why, Does.Contain("refused"));
        Assert.That(omni.Logins.Single().Clis, Is.Empty, "an offline gateway lists nothing");
        var attic = groups.Single(g => g.Machine == "attic");
        Assert.That(attic.IsDimmed, Is.False);
        Assert.That(attic.Note, Does.Contain("No gateway to Attic"));
    }

    [Test]
    public void Same_reads_compare_equal()
    {
        IReadOnlyList<MeshLogins.Row> rows = [new("omni", "ryan@x.com", true)];
        Assert.That(MeshSidebar.Same(Group(["omni"], rows), Group(["omni"], rows)), Is.True);
        Assert.That(MeshSidebar.Same(Group(["omni"], rows), Group(["omni"], [])), Is.False);
    }
}
