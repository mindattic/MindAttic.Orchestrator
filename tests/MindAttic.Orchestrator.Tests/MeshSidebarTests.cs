using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Ui.Dashboard.Sidebar;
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
    public void Panes_are_titled_with_the_machines_name()
    {
        Assert.That(SidebarRules.Name("snowcrash", "snowcrash", "SnowCrash"), Is.EqualTo("SnowCrash"), "this machine keeps its own casing");
        Assert.That(SidebarRules.Name("omni", "snowcrash", "SnowCrash"), Is.EqualTo("Omni"), "a lower-case mesh key is raised");
        Assert.That(SidebarRules.Name("OmniBook", "snowcrash", "SnowCrash"), Is.EqualTo("OmniBook"), "a key kept in casing stays");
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
        Assert.That(omni.Name, Is.EqualTo("Omni"), "one pane per machine, titled with its name (M.ORCH-T2674)");
        Assert.That(omni.Logins.Select(l => l.Login), Is.EqualTo(new[] { "amy@x.com", "ryan@x.com" }), "every login on its roster (M.ORCH-T3541)");
        Assert.That(omni.Logins.Select(l => l.CanAdd), Is.EqualTo(new[] { false, false }), "no gateway is paired, so nothing to start on");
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
    public void A_remote_login_with_clis_expands_and_collapses_like_a_local_one_and_keeps_it_across_rebuilds()
    {
        var expansion = new MeshNodeExpansion();
        IReadOnlyList<MeshSidebarMachine> Build() => MeshSidebar.Remotes("snowcrash", "SnowCrash", ["omni"], [new("omni", "ryan@x.com", true)], [],
            [new("omni", "Omni", true, null, [Cli("omni", "a", "ryan@x.com")])], _ => null, _ => null, expansion: expansion);

        var login = Build().Single().Logins.Single();
        Assert.That(login.Clis, Has.Count.EqualTo(1));
        Assert.That(login, Is.InstanceOf<IExpandableNode>(), "the same node interface this machine's own logins toggle through (M.ORCH-T2908)");
        Assert.That(login.IsExpanded, Is.True, "a remote node starts expanded, showing its CLIs");

        var raised = new List<string?>();
        login.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        ((IExpandableNode)login).IsExpanded = false;
        Assert.That(login.IsExpanded, Is.False);
        Assert.That(raised, Is.EqualTo(new[] { nameof(IExpandableNode.IsExpanded) }), "the chevron rebinds");

        Assert.That(Build().Single().Logins.Single().IsExpanded, Is.False, "the next read's rebuild keeps it collapsed");
        Assert.That(new MeshSidebarLogin("amy@x.com", null, []).IsExpanded, Is.True, "a node with no store still toggles on its own");
    }

    [Test]
    public void A_collapse_on_one_node_is_written_to_the_shared_state_and_shows_on_another_without_a_rebuild()
    {
        var (a, b) = (new MeshUiReplica(null), new MeshUiReplica(null));
        var (onA, onB) = (new MeshNodeExpansion(a), new MeshNodeExpansion(b));
        var changed = new List<(string, string?)>();
        onB.Changed += (_, node) => changed.Add(node);

        onA.Set("Omni", "Ryan@x.com", false);
        onA.SetNode("Omni", false);
        Assert.That(a.Outbox.Select(o => (o.Key, o.Value)), Is.EquivalentTo(new[]
        {
            (MeshUiKeys.SidebarExpand("omni", "ryan@x.com"), (string?)"false"), (MeshUiKeys.SidebarExpandNode("omni"), "false"),
        }), "lower-cased keys from the shared families (M.ORCH-T2937)");
        Assert.That(onA.IsExpanded("omni", "ryan@x.com"), Is.False, "shown at once on the node that toggled");

        var rev = 1L;
        foreach (var op in a.Outbox)
            b.Apply(new MeshUiState.Row(MeshUiState.OwnerScope, op.Key, op.Value, false, ++rev, op.OpId, "omni", null, DateTime.UtcNow));
        Assert.That(onB.IsExpanded("OMNI", "ryan@x.com"), Is.False);
        Assert.That(onB.IsNodeExpanded("omni"), Is.False);
        Assert.That(changed, Is.EquivalentTo(new (string, string?)[] { ("omni", "ryan@x.com"), ("omni", null) }), "each pushed row names its node");
        Assert.That(onB.Shared("omni", "amy@x.com"), Is.Null, "a node no one toggled has no shared state");
        Assert.That(onB.IsExpanded("omni", "amy@x.com"), Is.True);
    }

    [Test]
    public void A_pane_reads_and_writes_its_expanded_state_through_the_store()
    {
        var expansion = new MeshNodeExpansion(new MeshUiReplica(null));
        var pane = MeshSidebar.Remotes("snowcrash", "SnowCrash", ["omni"], [new("omni", "ryan@x.com", true)], [], [], _ => null, _ => null,
            expansion: expansion).Single();
        Assert.That(pane.IsExpanded, Is.True);
        pane.IsExpanded = false;
        Assert.That(expansion.IsNodeExpanded("omni"), Is.False);
        Assert.That(MeshNodeExpansion.Node("sidebar/panel/orgs/order"), Is.Null);
    }

    [Test]
    public void A_lost_or_outdated_machine_is_greyed_with_why()
    {
        var seen = new DateTime(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc);
        var groups = Group(["omni", "attic"], [],
            peers: [new("omni", 3, seen, Lost: true, NeedsUpdate: false), new("attic", 2, seen, Lost: false, NeedsUpdate: true)],
            sources: [new("omni", "Omni", false, "down", []), new("attic", "Attic", true, null, [])]);

        Assert.That(groups.Single(g => g.Machine == "omni").Problem, Does.StartWith("OMNI unreachable since"));
        Assert.That(groups.Single(g => g.Machine == "attic").Problem, Is.EqualTo(MeshCompat.NeedsUpdate("attic")));
        Assert.That(groups.All(g => g.IsDimmed && g.Opacity < 1), Is.True);
    }

    [Test]
    public void A_stale_heartbeat_with_a_gateway_that_answers_is_cut_off_not_lost()
    {
        var seen = new DateTime(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc);
        var omni = Group(["omni"], [], peers: [new("omni", 3, seen, Lost: true, NeedsUpdate: false)],
            sources: [new("omni", "Omni", true, null, [])]).Single();
        Assert.That(omni.Problem, Is.EqualTo(MeshPeers.CutOff("omni", seen)));
        Assert.That(omni.Problem, Does.Not.Contain("unreachable"));
    }

    [Test]
    public void No_peer_is_marked_lost_while_this_machines_own_heartbeat_is_late()
    {
        var seen = new DateTime(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc);
        var omni = MeshSidebar.Remotes("snowcrash", "SnowCrash", ["omni"], [], [new("omni", 3, seen, Lost: true, NeedsUpdate: false)],
            [new("omni", "Omni", false, "down", [])], _ => null, _ => null, selfLate: true).Single();
        Assert.That(omni.Problem ?? "", Does.Not.Contain("unreachable"), "unsure, not lost: no problem is raised for a peer that is only late");
        Assert.That(omni.Why, Does.Contain("own"));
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

    private static readonly MeshStats.Row OmniPc = new("omni", [new("C:", 50L << 30, 200L << 30, "System")], 8L << 30, 32L << 30, 10);

    private static IReadOnlyList<MeshSidebarMachine> Named(IReadOnlyDictionary<string, string?>? names, IReadOnlyList<MeshStats.Row>? stats, int staleSeconds = 600) =>
        MeshSidebar.Remotes("snowcrash", "SnowCrash", ["snowcrash", "omni"], [], [], [], _ => null, _ => null, names, stats, staleSeconds);

    [Test]
    public void A_published_display_name_titles_the_machine_and_its_this_pc()
    {
        var omni = Named(new Dictionary<string, string?> { ["omni"] = "OmNi" }, [OmniPc]).Single();
        Assert.That(omni.Name, Is.EqualTo("OmNi"));
        Assert.That(omni.HasPc, Is.True);
    }

    [Test]
    public void Without_a_display_name_the_key_is_title_cased()
    {
        Assert.That(Named(new Dictionary<string, string?> { ["omni"] = null }, null).Single().Name, Is.EqualTo("Omni"));
        Assert.That(Named(null, null).Single().Name, Is.EqualTo("Omni"));
    }

    [Test]
    public void A_machine_with_no_stats_row_has_no_this_pc()
    {
        var omni = Named(null, []).Single();
        Assert.That(omni.HasPc, Is.False);
        Assert.That(omni.Pc, Is.Null);
    }

    [Test]
    public void A_fresh_reading_shows_its_ram_and_is_not_greyed()
    {
        var pc = Named(null, [OmniPc]).Single().Pc!;
        Assert.That(pc.IsStale, Is.False);
        Assert.That(pc.Opacity, Is.EqualTo(1.0));
        Assert.That(pc.RamUsedPercent, Is.EqualTo(25.0).Within(0.01));
        Assert.That(pc.RamText, Is.EqualTo("24.0 GB (75%) Free"));
    }

    [Test]
    public void The_ram_row_reads_free_gb_and_free_percent()
    {
        Assert.That(MainViewModel.RamFreeLine(31.34, 5), Is.EqualTo("31.3 GB (5%) Free"));
        Assert.That(MainViewModel.RamFreeLine(-1, 120), Is.EqualTo("0.0 GB (100%) Free"));
    }

    [Test]
    public void A_reading_older_than_the_stale_window_is_greyed_with_its_age()
    {
        var pc = Named(null, [OmniPc with { AgeSeconds = 720 }], staleSeconds: 600).Single().Pc!;
        Assert.That(pc.IsStale, Is.True);
        Assert.That(pc.Opacity, Is.LessThan(1.0));
        Assert.That(pc.Why, Is.EqualTo("Omni's Resources reading is 12 min old"));
        Assert.That(SidebarRules.Stale("Omni", 30, 600), Is.Null);
        Assert.That(SidebarRules.Stale("Omni", 99999, 0), Is.Null, "0 never greys");
    }

    [Test]
    public void A_changed_reading_redraws()
    {
        Assert.That(MeshSidebar.Same(Named(null, [OmniPc]), Named(null, [OmniPc])), Is.True);
        Assert.That(MeshSidebar.Same(Named(null, [OmniPc]), Named(null, [OmniPc with { RamUsed = 9L << 30 }])), Is.False);
        Assert.That(MeshSidebar.Same(Named(null, [OmniPc]), Named(new Dictionary<string, string?> { ["omni"] = "OMNI" }, [OmniPc])), Is.False);
    }

    // ── Each node's own resources (M.ORCH-T2813) ─────────────────────────────

    private static readonly MeshResources.Row OmniResources = new("omni", DateTime.UtcNow, 30, 32L << 30, 16L << 30, 42.4,
        [new("C:", "vol-c", ["D:", "R:"], 50L << 30, 200L << 30, "System")]);

    private static MeshSidebarMachine Resourced(IReadOnlyList<MeshResources.Row>? resources, IReadOnlyList<MeshStats.Row>? stats, int staleSeconds = 600) =>
        MeshSidebar.Remotes("snowcrash", "SnowCrash", ["snowcrash", "omni"], [], [], [], _ => null, _ => null, null, stats, staleSeconds,
            resources: resources).Single();

    [Test]
    public void A_mesh_resources_row_is_preferred_over_the_older_stats_row()
    {
        var pc = Resourced([OmniResources], [OmniPc]).Pc!;
        Assert.That(pc.RamUsedPercent, Is.EqualTo(50.0).Within(0.01));
        Assert.That(pc.HasCpu, Is.True);
        Assert.That(pc.CpuText, Is.EqualTo("42% busy"));
        Assert.That(pc.Why, Is.EqualTo(""));
    }

    [Test]
    public void Aliases_fold_into_their_volume_and_never_show_as_drives()
    {
        var drive = Resourced([OmniResources], null).Pc!.Drives.Single();
        Assert.That(drive.Label, Is.EqualTo("C:"));
        Assert.That(drive.ToolTip, Does.Contain("D:, R:"));
    }

    [Test]
    public void Without_a_mesh_resources_row_the_stats_row_shows_without_cpu()
    {
        var pc = Resourced([], [OmniPc]).Pc!;
        Assert.That(pc.HasCpu, Is.False);
        Assert.That(pc.RamUsedPercent, Is.EqualTo(25.0).Within(0.01));
    }

    [Test]
    public void A_stale_resources_reading_is_greyed_and_a_fresh_one_shows_no_age()
    {
        Assert.That(Resourced([OmniResources with { AgeSeconds = 720 }], null).Pc!.IsStale, Is.True);
        Assert.That(Resourced([OmniResources with { AgeSeconds = 300 }], null).Pc!.Why, Is.EqualTo(""));
    }

    [Test]
    public void No_remote_pane_takes_this_machines_own_reading()
    {
        Assert.That(MeshSidebar.Pc("snowcrash", "SnowCrash", "snowcrash", "SnowCrash", [OmniResources with { Machine = "snowcrash" }], null, 600), Is.Null);
        Assert.That(MeshSidebar.Pc("SNOWCRASH", "SnowCrash", null, "SnowCrash", [OmniResources with { Machine = "SNOWCRASH" }], null, 600), Is.Null);
        Assert.That(MeshSidebar.Pc("omni", "Omni", "snowcrash", "SnowCrash", [OmniResources with { Machine = "snowcrash" }], null, 600), Is.Null);
    }

    [Test]
    public void A_changed_cpu_or_volume_redraws()
    {
        Assert.That(MeshSidebar.Same([Resourced([OmniResources], null)], [Resourced([OmniResources], null)]), Is.True);
        Assert.That(MeshSidebar.Same([Resourced([OmniResources], null)], [Resourced([OmniResources with { CpuPercent = 90 }], null)]), Is.False);
    }

    // ── Remote controls (M.ORCH-T2627) ──────────────────────────────────────

    private static readonly System.Windows.Input.ICommand Noop = new MindAttic.Components.Wpf.Mvvm.RelayCommand(() => { });

    private static IReadOnlyList<MeshSidebarMachine> Controlled(bool online, IReadOnlyDictionary<string, string>? said = null) =>
        MeshSidebar.Remotes("snowcrash", "SnowCrash", ["omni"], [new("omni", "ryan@x.com", true)], [],
            [new("omni", "Omni", online, online ? null : "down", online ? [Cli("omni", "a", "ryan@x.com"), Cli("omni", "b", "amy@x.com")] : [])],
            _ => null, _ => null, add: (_, _) => Noop, stop: _ => Noop, said: said);

    [Test]
    public void Add_is_offered_for_a_login_signed_in_there_and_stop_for_each_cli_while_its_gateway_answers()
    {
        var omni = Controlled(online: true).Single();
        var ryan = omni.Logins.Single(l => l.Login == "ryan@x.com");
        var amy = omni.Logins.Single(l => l.Login == "amy@x.com");
        Assert.That(ryan.CanAdd, Is.True);
        Assert.That(amy.CanAdd, Is.False, "amy only has a CLI there, she isn't signed in");
        Assert.That(omni.Logins.SelectMany(l => l.Clis).All(c => c.CanStop), Is.True);
    }

    [Test]
    public void No_remote_controls_while_its_gateway_is_down()
    {
        var omni = Controlled(online: false).Single();
        Assert.That(omni.Logins.Single().CanAdd, Is.False);
    }

    [Test]
    public void A_logins_last_answer_shows_under_it_and_a_new_one_redraws()
    {
        var said = new Dictionary<string, string> { [SidebarRules.SaidKey("Omni", "Ryan@x.com")] = "Couldn't start Foo: pinned to Attic" };
        var omni = Controlled(online: true, said).Single();
        Assert.That(omni.Logins.Single(l => l.Login == "ryan@x.com").SaidText, Is.EqualTo("Couldn't start Foo: pinned to Attic"));
        Assert.That(omni.Logins.Single(l => l.Login == "amy@x.com").SaidText, Is.Empty);
        Assert.That(MeshSidebar.Same(Controlled(true, said), Controlled(true)), Is.False);
        Assert.That(MeshSidebar.Same(Controlled(true, said), Controlled(true, said)), Is.True);
    }

    [Test]
    public void Said_lines_say_what_was_done_or_the_machines_reason()
    {
        Assert.That(SidebarRules.SaidLine(false, "Foo", 0, "started"), Is.EqualTo("Started Foo."));
        Assert.That(SidebarRules.SaidLine(true, "Foo", 0, ""), Is.EqualTo("Stopped Foo."));
        Assert.That(SidebarRules.SaidLine(false, "Foo", 1, "The host refused it:\n login not signed in.\n"),
            Is.EqualTo("Couldn't start Foo: The host refused it: login not signed in."));
        Assert.That(SidebarRules.SaidLine(true, "Foo", 1, ""), Is.EqualTo("Couldn't stop Foo."));
    }

    // ── Stale mirror labels (M.ORCH-T2655) ──────────────────────────────────

    [Test]
    public void The_view_of_other_machines_is_labelled_stale_with_its_age_past_the_setting()
    {
        var read = new DateTime(2026, 12, 3, 9, 0, 0, DateTimeKind.Utc);
        Assert.That(SidebarRules.Mirror(read, read.AddSeconds(120), 120), Is.Null);
        Assert.That(SidebarRules.Mirror(read, read.AddMinutes(4), 120), Is.EqualTo($"Stale: as last read at {read.ToLocalTime():HH:mm}, 4 min ago"));
        Assert.That(SidebarRules.Mirror(read, read.AddHours(1), 0), Is.Null, "0 never labels it");
        Assert.That(SidebarRules.Mirror(null, read, 120), Is.Null);
        var stale = MeshSidebar.Remotes("snowcrash", "SnowCrash", ["omni"], [], [], [], _ => null, _ => null, mirror: "Stale").Single();
        Assert.That(stale.IsMirrorStale && stale.Opacity < 1, Is.True);
        Assert.That(MeshSidebar.Same([stale], MeshSidebar.Remotes("snowcrash", "SnowCrash", ["omni"], [], [], [], _ => null, _ => null)), Is.False);
    }

    // ── Open as a tab here (M.ORCH-T2656) ───────────────────────────────────

    private static IReadOnlyList<MeshSidebarMachine> Openable(bool online, int protocol = 2) =>
        MeshSidebar.Remotes("snowcrash", "SnowCrash", ["omni"], [new("omni", "ryan@x.com", true)], [],
            [new("omni", "Omni", online, online ? null : "down", online ? [Cli("omni", "a", "ryan@x.com") with { Protocol = protocol }] : [])],
            _ => null, _ => null, openHere: _ => Noop);

    [Test]
    public void Open_here_is_offered_for_a_streamable_cli_while_its_gateway_answers()
    {
        Assert.That(Openable(online: true).Single().Logins.Single().Clis.Single().CanOpenHere, Is.True);
        Assert.That(Openable(online: true, protocol: 1).Single().Logins.Single().Clis.Single().CanOpenHere, Is.False,
            "a one-viewer host would be taken from its owner's own tab");
        Assert.That(Openable(online: false).Single().Logins.Single().Clis, Is.Empty);
        Assert.That(MeshSidebar.Same(Openable(true), Openable(true, protocol: 1)), Is.False);
    }

    [Test]
    public void A_remote_tab_is_named_for_its_machine_and_runs_in_no_folder_here()
    {
        var request = SidebarRules.TabRequest(Cli("omni", "a", "Ryan@x.com") with { Repo = "MindAttic.Tickets" }, "Omni");
        Assert.That(request.Title, Is.EqualTo("Omni: MindAttic.Tickets"));
        Assert.That(request.CustomName, Is.EqualTo("Omni: MindAttic.Tickets"));
        Assert.That(request.Login, Is.EqualTo("ryan@x.com"), "it goes on its login's page here");
        Assert.That(System.IO.Directory.Exists(request.Directory), Is.False);
        Assert.That(SidebarRules.TabRequest(Cli("omni", "a", null) with { Title = null }, "Omni").Repo, Is.EqualTo("a"));
    }

    [Test]
    public void A_remote_cli_is_labelled_as_its_own_machines_tree_labels_it()
    {
        // M.ORCH-T3551: Omni's tree showed a peer-started CLI as "Orchestrator" while SnowCrash's section of Omni showed "Claude Code".
        var saved = SessionControl.KnownRepoNames;
        try
        {
            SessionControl.KnownRepoNames = ["MindAttic.Orchestrator", "MindAttic.Tickets"];
            var cli = Cli("omni", "f406db7b83d6", "ryan@x.com") with { Title = "Claude Code", Repo = "MindAttic.Orchestrator" };
            string Label(WallSession s) => new MeshSidebarCli(s, null) { MachineName = "Omni" }.Title;
            Assert.That(Label(cli), Is.EqualTo("Orchestrator"), "its repo as a tab shows it, not the CLI's window title");
            Assert.That(Label(cli with { Provider = "Codex" }), Is.EqualTo("Orchestrator [Codex]"), "with its provider's tag");
            Assert.That(Label(cli with { Provider = "Claude" }), Is.EqualTo("Orchestrator"));
            Assert.That(Label(cli with { TabName = "Hotfix" }), Is.EqualTo("Hotfix"), "the name its tab was given wins");
            Assert.That(Label(cli with { TabName = "Omni: General" }), Is.EqualTo("General"), "without the machine the section names");
            Assert.That(Label(cli with { Repo = null }), Is.EqualTo("Claude Code"), "no repo: its title");
            Assert.That(Label(cli with { Repo = null, Title = null }), Is.EqualTo("f406db7b83d6"));
        }
        finally { SessionControl.KnownRepoNames = saved; }
    }

    [Test]
    public void A_gateway_listing_carries_the_tab_name_and_provider_and_an_older_one_reads_as_claude()
    {
        var remote = new MindAttic.Orchestrator.Settings.GatewayRemote { Name = "omni", Url = "https://omni" };
        var listed = System.Text.Json.JsonSerializer.Deserialize<RemoteSessionInfo>("""{"id":"a","repo":"R","tabName":"Hotfix","provider":"Codex"}""")!;
        var session = TeamWall.FromRemote(remote, listed);
        Assert.That((session.TabName, session.Provider), Is.EqualTo(("Hotfix", "Codex")));
        var older = TeamWall.FromRemote(remote, System.Text.Json.JsonSerializer.Deserialize<RemoteSessionInfo>("""{"id":"a","repo":"R"}""")!);
        Assert.That((older.TabName, older.Provider, older.TabLabel), Is.EqualTo(((string?)null, (string?)null, "R")));
    }

    [Test]
    public void Each_machine_gets_one_tint_hue_on_every_node_and_two_machines_differ()
    {
        // M.ORCH-T2773: a machine's pane is tinted the same on every node, whatever order a node reads the members in.
        var onSnowCrash = SidebarRules.TintHue("omni", ["snowcrash", "omni"]);
        var onOmni = SidebarRules.TintHue("omni", ["omni", "SnowCrash"]);
        Assert.That(onOmni, Is.EqualTo(onSnowCrash));
        var other = SidebarRules.TintHue("snowcrash", ["omni", "snowcrash"]);
        var apart = Math.Abs(other - onOmni) % 360;
        Assert.That(Math.Min(apart, 360 - apart), Is.GreaterThan(90), "two machines' tints must be easy to tell apart");
    }

    [Test]
    public void A_remote_login_with_no_tab_here_shows_its_email_local_part_not_the_raw_email()
    {
        var login = new MeshSidebarLogin("ryandebraal@mindattic.com", null, []);
        Assert.That(login.Name, Is.EqualTo("ryandebraal"));
    }

    private static MeshLogins.Usage Titled(string name, double? weekly = null, int age = 10) => new(name, weekly, weekly, null, null, age);

    [Test]
    public void A_remote_machines_logins_are_listed_by_the_name_its_node_published_as_its_own_section_lists_them()
    {
        var groups = Group(["omni"],
        [
            new("omni", "ohleo199@x.com", true, default, Titled("Erin")),
            new("omni", "pdftransferjr@x.com", true, default, Titled("Jordan")),
            new("omni", "ultra@x.com", true, default, Titled("Ultra")),
            new("omni", "ryandebraal@x.com", true, default, Titled("Ryan")),
            new("omni", "shampoo1232@x.com", true, default, Titled("Amy")),
        ]);

        var omni = groups.Single();
        Assert.That(omni.Logins.Select(l => l.Name), Is.EqualTo(new[] { "Amy", "Erin", "Jordan", "Ryan", "Ultra" }), "by name, not by email (M.ORCH-T3540)");
    }

    [Test]
    public void The_api_key_sorts_after_every_login_and_a_cli_with_no_login_last()
    {
        var order = SidebarRules.LoginOrder(["", Billing.ApiKeyPerson.Email, "zed@x.com", "amy@x.com"], l => l.Length == 0 ? "Unknown login" : l == "zed@x.com" ? "Aaron" : "Amy");
        Assert.That(order, Is.EqualTo(new[] { "zed@x.com", "amy@x.com", Billing.ApiKeyPerson.Email, "" }));
    }

    [Test]
    public void A_name_published_before_any_usage_names_the_login_and_draws_no_bars()
    {
        var login = Group(["omni"], [new("omni", "ryandebraal@x.com", true, default, Titled("Ryan"))]).Single().Logins.Single();
        Assert.That(login.Name, Is.EqualTo("Ryan"));
        Assert.That(login.HasPublished, Is.False, "no figures were published, so no empty bars");
    }

    [Test]
    public void Published_figures_win_over_a_name_only_row_and_keep_its_name()
    {
        var rows = new List<MeshLogins.Row>
        {
            new("omni", "ryan@x.com", true, default, new MeshLogins.Usage(null, null, null, null, null, 5)),
            new("attic", "ryan@x.com", true, default, Titled("Ryan", weekly: 40, age: 30)),
        };
        var usage = SidebarRules.Published("ryan@x.com", "omni", rows);
        Assert.That(usage?.WeeklyPercent, Is.EqualTo(40));
        Assert.That(usage?.DisplayName, Is.EqualTo("Ryan"));
        Assert.That(SidebarRules.Published("ryan@x.com", "omni", [rows[0], new("omni", "ryan@x.com", true, default, Titled("Ryan"))])?.DisplayName,
            Is.EqualTo("Ryan"), "a name from any row fills a row without one");
    }

    [Test]
    public void The_shared_manual_order_still_wins_over_the_name_order()
    {
        var expansion = new MeshNodeExpansion();
        SidebarRules.MoveLogin("omni", ["ultra@x.com", "amy@x.com"], "ultra@x.com", expansion);
        var logins = MeshSidebar.Remotes("snowcrash", "SnowCrash", ["omni"],
            [new("omni", "amy@x.com", true, default, Titled("Amy")), new("omni", "ultra@x.com", true, default, Titled("Ultra"))],
            [], [], _ => null, _ => null, expansion: expansion).Single().Logins;
        Assert.That(logins.Select(l => l.Name), Is.EqualTo(new[] { "Ultra", "Amy" }));
    }

    [Test]
    public void The_global_logins_tab_is_ordered_by_its_email_on_its_own_node_as_on_every_other()
    {
        // M.ORCH-T3552: its own node keyed it with no email while other nodes key it by its email.
        var expansion = new MeshNodeExpansion();
        var keys = FractionalIndex.Sequence(2);
        expansion.SetLoginOrder("omni", "", keys[1]);
        expansion.SetLoginOrder("omni", "amy@x.com", keys[0]);
        Assert.That(expansion.LoginOrder("omni", "Ryan@x.com", "ryan@x.com"), Is.EqualTo(keys[1]), "the old key with no email still holds");
        Assert.That(expansion.LoginOrder("omni", "ryan@x.com", null), Is.Null, "only for the global login");
        Assert.That(expansion.LoginOrder("omni", "amy@x.com", "ryan@x.com"), Is.EqualTo(keys[0]));

        SidebarRules.MoveLogin("omni", ["ryan@x.com", "amy@x.com"], "ryan@x.com", expansion, "ryan@x.com");
        Assert.That(expansion.LoginOrder("omni", "ryan@x.com"), Is.Not.Null, "written under its email");
        Assert.That(SidebarRules.ArrangeLogins("omni", ["amy@x.com", "ryan@x.com"], expansion), Is.EqualTo(new[] { "ryan@x.com", "amy@x.com" }),
            "another node's section, which lists it by its email, puts it where its own node moved it");
    }

    [Test]
    public void A_logins_expanded_state_is_one_value_for_its_own_tree_and_every_other_nodes_section()
    {
        // M.ORCH-T3555: the global tab's old key had no email; its email's row is the one every section reads.
        var expansion = new MeshNodeExpansion();
        expansion.Set("omni", "", false);
        Assert.That(expansion.Shared("omni", "Ryan@x.com", "ryan@x.com"), Is.False, "the old key with no email still holds");
        Assert.That(expansion.Shared("omni", "ryan@x.com", null), Is.Null, "only for the global login");

        expansion.Set("omni", "amy@x.com", false);
        var row = new MeshSidebarLogin("amy@x.com", null, [], Machine: "Omni", Expansion: expansion);
        Assert.That(row.IsExpanded, Is.False, "another node's section reads the row its own tree wrote");
        row.IsExpanded = true;
        Assert.That(expansion.Shared("omni", "amy@x.com"), Is.True, "and its own tree reads the row that section wrote");
    }

    private static MeshLogins.Usage Stated(string name, string status) => new(name, null, null, null, null, 10, status);

    [Test]
    public void A_node_publishes_the_status_its_own_row_shows()
    {
        Assert.That(MeshLogins.StatusOf(locked: true, disabled: true, signedIn: true), Is.EqualTo(MeshLogins.StatusLocked), "the lock wins");
        Assert.That(MeshLogins.StatusOf(locked: false, disabled: false, signedIn: true), Is.EqualTo(MeshLogins.StatusUsable));
        Assert.That(MeshLogins.StatusOf(locked: false, disabled: true, signedIn: true), Is.EqualTo(MeshLogins.StatusPastCutoff));
        Assert.That(MeshLogins.StatusOf(locked: false, disabled: true, signedIn: false), Is.EqualTo(MeshLogins.StatusSignedOut));
    }

    [Test]
    public void A_remote_section_lists_the_whole_roster_with_each_logins_icon_and_the_api_key_last()
    {
        var logins = Group(["omni"],
        [
            new("omni", Billing.ApiKeyPerson.Email, false, default, Stated("API key", MeshLogins.StatusSignedOut)),
            new("omni", "ultra@x.com", true, default, Stated("Ultra", MeshLogins.StatusUsable)),
            new("omni", "ohleo199@x.com", false, default, Stated("Erin", MeshLogins.StatusSignedOut)),
            new("omni", "shampoo1232@x.com", true, default, Stated("Amy", MeshLogins.StatusLocked)),
            new("omni", "ryan@x.com", true, default, Stated("Ryan", MeshLogins.StatusPastCutoff)),
        ]).Single().Logins;

        Assert.That(logins.Select(l => l.Name), Is.EqualTo(new[] { "Amy", "Erin", "Ryan", "Ultra", "API key" }));
        var amy = logins[0];
        Assert.That((amy.ShowsLockedBadge, amy.ShowsDisabledIcon, amy.StatusWord), Is.EqualTo((true, false, "Locked")));
        var erin = logins[1];
        Assert.That((erin.ShowsLockedBadge, erin.ShowsDisabledIcon, erin.DisabledGlyph), Is.EqualTo((false, true, MainViewModel.DisabledGlyphOf(false))));
        var ryan = logins[2];
        Assert.That((ryan.ShowsDisabledIcon, ryan.DisabledGlyph), Is.EqualTo((true, MainViewModel.DisabledGlyphOf(true))));
        var ultra = logins[3];
        Assert.That((ultra.ShowsLockedBadge, ultra.ShowsDisabledIcon), Is.EqualTo((false, false)), "the plain person icon");
        Assert.That(logins[4].StatusWord, Is.EqualTo("Disabled: no key in the Vault"));
    }

    [Test]
    public void An_older_node_with_no_status_reads_as_unknown_or_signed_out_from_its_row()
    {
        var logins = Group(["omni"], [new("omni", "amy@x.com", true), new("omni", "erin@x.com", false)]).Single().Logins;
        Assert.That(logins.Select(l => l.Status), Is.EqualTo(new[] { null, MeshLogins.StatusSignedOut }));
        Assert.That(logins[0].ShowsDisabledIcon || logins[0].ShowsLockedBadge, Is.False, "unknown draws the person icon alone");
        Assert.That(SidebarRules.StatusOf("nobody@x.com", [new("omni", "amy@x.com", true)]), Is.Null, "a CLI's login with no row there");
    }

    [Test]
    public void A_remote_section_lists_the_roster_rows_by_their_published_names_with_add_only_for_signed_in_logins()
    {
        static MeshLogins.Usage Named(string name) => new(name, null, null, null, null, 10);
        var roster = MeshLogins.RosterPublished;
        var logins = MeshSidebar.Remotes("snowcrash", "SnowCrash", ["omni"],
        [
            new("omni", "ryandebraal@x.com", true, default, Named("Ryan")),
            new("omni", "ultra@x.com", true, default, Named("Ultra")),
            new("omni", "shampoo1232@x.com", false, roster, Named("Amy")),
            new("omni", "ohleo199@x.com", false, roster, Named("Erin")),
            new("omni", "pdftransferjr@x.com", false, roster, Named("Jordan")),
            new("omni", Billing.ApiKeyPerson.Email, false, roster, Named("API key (none)")),
        ], [], [new("omni", "Omni", true, null, [])], _ => null, _ => null, add: (_, _) => new MindAttic.Components.Wpf.Mvvm.RelayCommand(() => { })).Single().Logins;

        Assert.That(logins.Select(l => l.Name), Is.EqualTo(new[] { "Amy", "Erin", "Jordan", "Ryan", "Ultra", "API key (none)" }),
            "the same users, names and order as Omni's own section (M.ORCH-T3548)");
        Assert.That(logins.Select(l => l.CanAdd), Is.EqualTo(new[] { false, false, false, true, true, false }), "+ Add only for a signed-in login");
        Assert.That(logins.Take(3).Select(l => l.Status), Is.All.Null, "a roster row with no status (schema before v15) is unknown, not signed out");
    }

    [Test]
    public void A_remote_locked_or_signed_out_row_draws_no_bars_and_a_disabled_add_as_its_own_nodes_row_does()
    {
        // M.ORCH-T3556: SnowCrash published figures for amy, but on Omni she's locked with no login folder.
        static MeshLogins.Usage Figures(string? status) => new("Amy", 40, 10, null, null, 10, status);
        var roster = MeshLogins.RosterPublished;
        var add = (string _, string _) => (System.Windows.Input.ICommand)new MindAttic.Components.Wpf.Mvvm.RelayCommand(() => { });
        IReadOnlyList<MeshSidebarLogin> Omni(params MeshLogins.Row[] omni) => MeshSidebar.Remotes("snowcrash", "SnowCrash", ["omni"],
            [.. omni, new("snowcrash", "amy@x.com", true, default, Figures(MeshLogins.StatusUsable))], [],
            [new("omni", "Omni", true, null, [])], _ => null, _ => null, add: add).Single(m => m.Machine == "omni").Logins;

        var locked = Omni(new MeshLogins.Row("omni", "amy@x.com", false, roster, Stated("Amy", MeshLogins.StatusLocked))).Single();
        Assert.That(locked.HasPublished || locked.ShowsTabUsage, Is.False, "no bars, though another node published figures");
        Assert.That(locked.CanAdd, Is.False);

        var lockedSignedIn = Omni(new MeshLogins.Row("omni", "amy@x.com", true, default, Figures(MeshLogins.StatusLocked))).Single();
        Assert.That(lockedSignedIn.HasPublished, Is.True, "signed in there: its own node draws its bars while locked");
        Assert.That(lockedSignedIn.CanAdd, Is.False, "but its + Add is disabled");
        Assert.That(lockedSignedIn.AddOpacity, Is.LessThan(1.0));

        var pastCutoff = Omni(new MeshLogins.Row("omni", "amy@x.com", true, default, Figures(MeshLogins.StatusPastCutoff))).Single();
        Assert.That(pastCutoff.HasPublished && pastCutoff.CanAdd, Is.True, "past a cutoff, as its own node's row");

        var unknownRoster = Omni(new MeshLogins.Row("omni", "amy@x.com", false, roster, Stated("Amy", null!))).Single();
        Assert.That(unknownRoster.Status, Is.Null);
        Assert.That(unknownRoster.HasPublished || unknownRoster.ShowsTabUsage, Is.False, "a roster row with no status draws no bars");
        Assert.That(unknownRoster.CanAdd, Is.False);
    }

    [Test]
    public void A_status_change_redraws()
    {
        IReadOnlyList<MeshSidebarMachine> Build(string status) => Group(["omni"], [new("omni", "amy@x.com", true, default, Stated("Amy", status))]);
        Assert.That(MeshSidebar.Same(Build(MeshLogins.StatusUsable), Build(MeshLogins.StatusUsable)), Is.True);
        Assert.That(MeshSidebar.Same(Build(MeshLogins.StatusUsable), Build(MeshLogins.StatusLocked)), Is.False);
    }

    [Test]
    public void The_api_key_with_no_published_name_is_still_named_as_its_own_section_names_it()
    {
        Assert.That(new MeshSidebarLogin(Billing.ApiKeyPerson.Email, null, []).Name, Is.EqualTo(Billing.ApiKeyPerson.Name));
    }
}
