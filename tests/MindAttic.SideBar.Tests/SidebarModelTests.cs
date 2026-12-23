using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Term;
using LoginCard = MindAttic.SideBar.Ui.Dashboard.Logins.LoginCard;
using MindAttic.SideBar.Ui.Dashboard.Sidebar;
using MindAttic.SideBar.Ui.Dashboard.Tabs;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>The sidebar tree and its mesh rules in Core (M.ORCH-T3683): machines > logins > CLIs as <see cref="SidebarModel"/>
/// builds the slice, with every MeshSidebar / M.ORCH-T3556 rule.</summary>
[TestFixture]
public sealed class SidebarModelTests
{
    private static MeshLogins.Usage Stated(string name, string? status) => new(name, null, null, null, null, 10, status);
    private static MeshLogins.Usage Figures(string name, string? status) => new(name, 40, 10, null, null, 10, status);

    private static WallSession Cli(string gateway, string id, string? login, string? activity = null, bool menu = false, int minute = 0) => new()
    {
        Key = TeamWall.KeyOf(gateway, id), Gateway = gateway, Person = gateway, Id = id, Title = id, Login = login, Activity = activity,
        IsMenu = menu, Protocol = 2, StartedUtc = new DateTime(2026, 12, 2, 10, minute, 0, DateTimeKind.Utc),
    };

    private static IReadOnlyList<SidebarMachine> Remotes(IReadOnlyList<string> members, IReadOnlyList<MeshLogins.Row> rows,
        IReadOnlyList<WallSource>? sources = null, IReadOnlyList<MeshPeers.Peer>? peers = null, IReadOnlyDictionary<string, string>? said = null) =>
        [.. SidebarModel.Read(new SidebarRead("snowcrash", "SnowCrash", members, rows, peers ?? [], sources ?? []), _ => null)
            .Select(m => SidebarModel.Remote(m, _ => null, said: said))];

    private static WallSource Online(string machine, params WallSession[] sessions) => new(machine, machine, true, null, sessions);

    [Test]
    public void A_peer_no_longer_reached_is_offline_with_why_and_lists_no_cli()
    {
        var read = new[] { Online("omni", Cli("omni", "s1", "amy@x.com", TermActivity.Asking)) };
        MeshLogins.Row[] rows = [new("omni", "amy@x.com", true)];
        var lost = Remotes(["omni"], rows, SidebarRules.StillReached(read, _ => false)).Single();
        Assert.That((lost.Online, lost.Problem), Is.EqualTo((false, "Omni's gateway isn't answering: its mesh link is down")));
        Assert.That(lost.Logins.Single().Clis, Is.Empty);
        Assert.That(lost.Logins.Single().CanAdd, Is.False);
        Assert.That(Remotes(["omni"], rows, SidebarRules.StillReached(read, _ => true)).Single().Logins.Single().Clis, Has.Count.EqualTo(1));
    }

    [Test]
    public void Machines_are_named_with_this_one_in_its_own_casing_and_a_lower_case_key_raised()
    {
        Assert.That(SidebarRules.Name("snowcrash", "snowcrash", "SnowCrash"), Is.EqualTo("SnowCrash"));
        Assert.That(SidebarRules.Name("omni", "snowcrash", "SnowCrash"), Is.EqualTo("Omni"));
        Assert.That(SidebarRules.Name("OmniBook", "snowcrash", "SnowCrash"), Is.EqualTo("OmniBook"));
        Assert.That(SidebarRules.Name("omni", "snowcrash", "SnowCrash", new Dictionary<string, string?> { ["OMNI"] = " Omni Desk " }), Is.EqualTo("Omni Desk"));
    }

    [Test]
    public void Every_other_machine_gets_a_section_in_name_order_and_never_this_one()
    {
        var machines = Remotes(["snowcrash", "omni", "attic"], [new("kiosk", "jordan@x.com", true)]);
        Assert.That(machines.Select(m => m.NodeId), Is.EqualTo(new[] { "attic", "kiosk", "omni" }));
        Assert.That(machines.Select(m => m.IsThis), Is.All.False);
        Assert.That(machines.Select(m => m.Online), Is.All.False, "no gateway is paired");
        Assert.That(machines[0].Note, Does.Contain("No gateway to Attic is paired"));
    }

    [Test]
    public void A_section_lists_the_whole_roster_with_each_logins_icons_and_the_api_key_last()
    {
        var logins = Remotes(["omni"],
        [
            new("omni", Billing.ApiKeyPerson.Email, false, default, Stated("API key", MeshLogins.StatusSignedOut)),
            new("omni", "ultra@x.com", true, default, Stated("Ultra", MeshLogins.StatusUsable)),
            new("omni", "ohleo199@x.com", false, default, Stated("Erin", MeshLogins.StatusSignedOut)),
            new("omni", "shampoo1232@x.com", true, default, Stated("Amy", MeshLogins.StatusLocked)),
            new("omni", "ryan@x.com", true, default, Stated("Ryan", MeshLogins.StatusPastCutoff)),
        ]).Single().Logins;

        Assert.That(logins.Select(l => l.Name), Is.EqualTo(new[] { "Amy", "Erin", "Ryan", "Ultra", "API key" }));
        Assert.That((logins[0].Locked, logins[0].Off, logins[0].StatusWord), Is.EqualTo((true, false, "Locked")));
        Assert.That((logins[1].Locked, logins[1].Off, logins[1].StatusWord), Is.EqualTo((false, true, "Disabled: signed out")));
        Assert.That((logins[2].Off, logins[2].StatusWord), Is.EqualTo((true, "Disabled: past its cutoff")));
        Assert.That((logins[3].Locked, logins[3].Off, logins[3].StatusWord), Is.EqualTo((false, false, "Ultra")));
        Assert.That(logins[4].StatusWord, Is.EqualTo("Disabled: no key in the Vault"));
    }

    [Test]
    public void An_older_node_with_no_status_reads_as_unknown_or_signed_out_from_its_row()
    {
        var roster = new MeshLogins.Row[] { new("omni", "amy@x.com", true), new("omni", "erin@x.com", false) };
        Assert.That(SidebarRules.StatusOf("amy@x.com", roster), Is.Null);
        Assert.That(SidebarRules.StatusOf("erin@x.com", roster), Is.EqualTo(MeshLogins.StatusSignedOut));
        Assert.That(SidebarRules.StatusOf("nobody@x.com", roster), Is.Null, "a CLI's login with no row there");
        var amy = Remotes(["omni"], roster).Single().Logins[0];
        Assert.That(amy.Locked || amy.Off, Is.False, "unknown draws the person icon alone");
    }

    [Test]
    public void Add_is_offered_only_for_a_login_signed_in_where_the_gateway_answers()
    {
        var roster = MeshLogins.RosterPublished;
        var rows = new MeshLogins.Row[]
        {
            new("omni", "ryandebraal@x.com", true, default, Stated("Ryan", null)),
            new("omni", "shampoo1232@x.com", false, roster, Stated("Amy", null)),
            new("omni", Billing.ApiKeyPerson.Email, false, roster, Stated("API key (none)", null)),
        };
        var logins = Remotes(["omni"], rows, [Online("omni")]).Single().Logins;
        Assert.That(logins.Select(l => l.Name), Is.EqualTo(new[] { "Amy", "Ryan", "API key (none)" }));
        Assert.That(logins.Select(l => l.CanAdd), Is.EqualTo(new[] { false, true, false }));
        Assert.That(logins.Select(l => l.AddDimmed), Is.EqualTo(new[] { true, false, true }));
        Assert.That(Remotes(["omni"], rows).Single().Logins.Select(l => l.CanAdd), Is.All.False, "no gateway answers");
    }

    [Test]
    public void A_locked_or_signed_out_row_draws_no_bars_and_a_disabled_add_as_its_own_nodes_row_does()
    {
        var roster = MeshLogins.RosterPublished;
        SidebarLogin Omni(MeshLogins.Row omni) => Remotes(["omni"],
            [omni, new("snowcrash", "amy@x.com", true, default, Figures("Amy", MeshLogins.StatusUsable))], [Online("omni")]).Single().Logins.Single();

        var locked = Omni(new("omni", "amy@x.com", false, roster, Stated("Amy", MeshLogins.StatusLocked)));
        Assert.That((locked.SignedInThere, locked.ShowBars, locked.CanAdd, locked.Locked), Is.EqualTo((false, false, false, true)));

        var lockedSignedIn = Omni(new("omni", "amy@x.com", true, default, Figures("Amy", MeshLogins.StatusLocked)));
        Assert.That(lockedSignedIn.ShowBars, Is.True, "signed in there: its own node draws its bars while locked");
        Assert.That((lockedSignedIn.CanAdd, lockedSignedIn.AddDimmed), Is.EqualTo((false, true)));

        var pastCutoff = Omni(new("omni", "amy@x.com", true, default, Figures("Amy", MeshLogins.StatusPastCutoff)));
        Assert.That((pastCutoff.ShowBars, pastCutoff.CanAdd), Is.EqualTo((true, true)), "past a cutoff, as its own node's row");

        var unknownRoster = Omni(new("omni", "amy@x.com", false, roster, Stated("Amy", null)));
        Assert.That((unknownRoster.ShowBars, unknownRoster.CanAdd), Is.EqualTo((false, false)), "a roster row with no status");
    }

    [Test]
    public void The_api_key_never_draws_bars()
    {
        Assert.That(SidebarRules.ShowsBars(Billing.ApiKeyPerson.Email, signedInThere: true), Is.False);
        Assert.That(SidebarRules.ShowsBars("amy@x.com", signedInThere: true), Is.True);
        Assert.That(SidebarRules.HasPublished(true, Stated("Amy", null)), Is.False, "a name alone is no figures");
        Assert.That(SidebarRules.HasPublished(true, Figures("Amy", null)), Is.True);
        Assert.That(SidebarRules.HasPublished(false, Figures("Amy", null)), Is.False);
        Assert.That(SidebarRules.LoginName(Billing.ApiKeyPerson.Email, null, null), Is.EqualTo(Billing.ApiKeyPerson.Name));
        Assert.That(SidebarRules.LoginName("", null, null), Is.EqualTo("Unknown login"));
    }

    [Test]
    public void A_machines_clis_are_listed_under_their_logins_without_the_machine_prefix_and_with_their_status()
    {
        var sources = new[]
        {
            Online("omni", Cli("omni", "b", "amy@x.com", TermActivity.Paced, minute: 2), Cli("omni", "a", "amy@x.com", TermActivity.Asking, minute: 1),
                Cli("omni", "menu", "amy@x.com", menu: true), Cli("omni", "c", null)),
        };
        var omni = Remotes(["omni"], [new("omni", "amy@x.com", true)], sources, said: new Dictionary<string, string> { [SidebarRules.SaidKey("omni", "amy@x.com")] = "Started REA." }).Single();
        Assert.That(omni.Online, Is.True);
        Assert.That(omni.Logins.Select(l => l.Email), Is.EqualTo(new[] { "amy@x.com", "" }), "a CLI with no login goes last");
        var amy = omni.Logins[0];
        Assert.That(amy.Clis.Select(c => c.TabId), Is.EqualTo(new[] { TeamWall.KeyOf("omni", "a"), TeamWall.KeyOf("omni", "b") }), "the menu is never listed");
        Assert.That(amy.Clis.Select(c => c.Status), Is.EqualTo(new TabState?[] { TabState.Asking, TabState.Busy }), "paced is still busy");
        Assert.That(amy.Said, Is.EqualTo("Started REA."));
        Assert.That(SidebarRules.DropMachinePrefix("Omni: General", "Omni"), Is.EqualTo("General"));
        Assert.That(SidebarRules.CliStatus(null), Is.Null);
    }

    [Test]
    public void A_cut_off_or_silent_machine_is_greyed_with_why()
    {
        var silent = Remotes(["omni"], [], [new("omni", "omni", false, "timed out", [])]).Single();
        Assert.That(silent.Problem, Is.EqualTo("Omni's gateway isn't answering: timed out"));
        Assert.That(silent.Online, Is.False);
    }

    [Test]
    public void This_machine_is_first_with_its_tabs_and_cards()
    {
        var tabs = new TabsSlice([new("amy@x.com", [new TabEntry("t1", TabKind.Terminal, "REA", TabState.Busy, null, "a")])], []);
        static LoginCard Card(string email, bool signedIn, bool locked, bool off) =>
            new(email, email[..email.IndexOf('@')], null, signedIn, locked, off, new(null, null), new(null, null), null, null);
        var here = SidebarModel.Here("snowcrash", "SnowCrash", "#112233", tabs,
            [Card("amy@x.com", true, false, false), Card("erin@x.com", false, false, true), Card(Billing.ApiKeyPerson.Email, true, false, false),
             Card("ryan@x.com", true, true, false)]);

        Assert.That((here.IsThis, here.Online, here.NodeId, here.Colour), Is.EqualTo((true, true, "snowcrash", "#112233")));
        Assert.That(here.Logins.Select(l => l.Email).First(), Is.EqualTo("amy@x.com"), "the tab strip's order first");
        var amy = here.Logins[0];
        Assert.That((amy.ShowBars, amy.CanAdd, amy.Clis.Single().Title, amy.Clis.Single().Status), Is.EqualTo((true, true, "REA", (TabState?)TabState.Busy)));
        var erin = here.Logins.Single(l => l.Email == "erin@x.com");
        Assert.That((erin.ShowBars, erin.CanAdd, erin.Off, erin.StatusWord), Is.EqualTo((false, false, true, "Disabled: signed out")));
        Assert.That(here.Logins.Single(l => l.Email == Billing.ApiKeyPerson.Email).ShowBars, Is.False, "the API key never draws bars");
        var ryan = here.Logins.Single(l => l.Email == "ryan@x.com");
        Assert.That((ryan.Locked, ryan.CanAdd, ryan.AddDimmed), Is.EqualTo((true, false, true)));

        var model = new SidebarModel();
        var changed = 0;
        model.Changed += (_, _) => changed++;
        Assert.That(model.Update(here, Remotes(["omni"], [])), Is.True);
        Assert.That(model.Update(here, Remotes(["omni"], [])), Is.False, "the same tree doesn't change");
        Assert.That(changed, Is.EqualTo(1));
        Assert.That(model.Slice.Machines.Select(m => m.NodeId), Is.EqualTo(new[] { "snowcrash", "omni" }));
    }

    [Test]
    public void The_published_slice_follows_the_fed_cards_and_tabs()
    {
        var tabs = new TabsSlice([new("amy@x.com", [new TabEntry("t1", TabKind.Terminal, "REA", TabState.Idle, null, "a")]), new("erin@x.com", [])], []);
        static LoginCard Card(string email, bool locked) =>
            new(email, email[..email.IndexOf('@')], null, true, locked, false, new(20, null), new(30, null), null, null);
        var model = new SidebarModel();
        var source = (MindAttic.SideBar.Ui.IUiSliceSource)model;
        var published = 0;
        source.Changed += () => published++;

        model.Update(SidebarModel.Here("snowcrash", "SnowCrash", null, tabs, [Card("amy@x.com", false), Card("erin@x.com", false)]), []);
        var slice = (SidebarSlice)source.Slice();
        Assert.That(slice.Machines.Single().Logins.Select(l => (l.Email, l.Locked, l.Clis.Count)),
            Is.EqualTo(new[] { ("amy@x.com", false, 1), ("erin@x.com", false, 0) }), "the strip's order, each login's tabs");

        model.Update(SidebarModel.Here("snowcrash", "SnowCrash", null, tabs, [Card("amy@x.com", false), Card("erin@x.com", true)]), []);
        slice = (SidebarSlice)source.Slice();
        Assert.That(published, Is.EqualTo(2));
        Assert.That(slice.Machines.Single().Logins[1] is { Locked: true, CanAdd: false }, Is.True, "a card locked since shows locked");
    }

    [Test]
    public void Stale_and_mirror_lines()
    {
        Assert.That(SidebarRules.Age(30), Is.EqualTo("30 s"));
        Assert.That(SidebarRules.Age(600), Is.EqualTo("10 min"));
        Assert.That(SidebarRules.Age(7200), Is.EqualTo("2 h"));
        Assert.That(SidebarRules.UsageStale(Stated("Amy", null) with { AgeSeconds = 600 }, 300), Is.EqualTo("Published 10 min ago"));
        Assert.That(SidebarRules.UsageStale(Stated("Amy", null), 0), Is.Null);
        var now = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        Assert.That(SidebarRules.Mirror(now.AddMinutes(-1), now, 300), Is.Null);
        Assert.That(SidebarRules.Mirror(now.AddMinutes(-10), now, 300), Does.Contain("10 min ago"));
    }
}
