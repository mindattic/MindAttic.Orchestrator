using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5007: a member's own machine installs exactly what its keeper accepted of what the owner signed, and nothing else.</summary>
public sealed class MemberUpdateTests
{
    private const string App = "MindAttic.Orchestrator", Tickets = "MindAttic.Tickets";
    private static readonly string Old = new('a', 40), New = new('b', 40), Newer = new('c', 40);
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private string dir = "";
    private X509Certificate2 root = null!, issuer = null!;
    private NodeOwnership ownership = null!;
    private Dictionary<string, MeshBuildReport.Sidecar> installed = null!;
    private HashSet<int> running = null!;
    private List<(string App, string Version, string Commit)> started = null!;
    private bool? contains;

    [SetUp]
    public void SetUp()
    {
        Directory.CreateDirectory(dir = Path.Combine(Path.GetTempPath(), "member-updates-" + Guid.NewGuid().ToString("N")));
        root = MeshCa.CreateRoot(NodeKeys.Create(), Now.AddMinutes(-5));
        issuer = MeshCa.CreateIssuer(root, NodeKeys.Create(), "SNOWCRASH", Now.AddMinutes(-5));
        ownership = new(true, "erin@example.com");
        installed = new() { [App] = new(Old, false, null, "v500") };
        running = [];
        started = [];
        contains = false;
    }

    [TearDown]
    public void TearDown() => Directory.Delete(dir, recursive: true);

    private RosterBody Roster() => RosterBody.First(MeshCa.MeshId(root), [RosterMember.For(issuer, [RosterMember.Issuer], "owner", Now)]);

    private RosterStore Rosters(string node, RosterBody? body = null)
    {
        var store = new RosterStore(Path.Combine(dir, node + "-roster.json"));
        Assert.That(store.Offer(RevocationList.Sign(body ?? Roster(), body is null ? issuer : root), root, Now), Is.Null);
        return store;
    }

    private UpdateNotices Notices(string node = "kept") => new(Path.Combine(dir, node + "-updates.json"), Rosters(node), root);

    private SignedUpdateNotice Notice(string version, string commit, int minute = 0, string app = App, X509Certificate2? signer = null) =>
        SignedUpdateNotice.Sign(new(MeshCa.MeshId(root), app, version, commit, Now.AddMinutes(minute)), signer ?? issuer);

    private MemberUpdates Updates(UpdateNotices notices) => new(() => ownership, () => notices, app => installed.GetValueOrDefault(app),
        (_, _, _) => contains, Path.Combine(dir, "member-updates.json"), running.Contains);

    private int Start(string app, string version, string commit)
    {
        started.Add((app, version, commit));
        running.Add(started.Count);
        return started.Count;
    }

    [Test]
    public void The_keeper_is_shown_what_the_owner_signed_and_their_yes_installs_exactly_that()
    {
        var notices = Notices();
        Assert.That(notices.Offer(Notice("v510", New), Now), Is.Null);
        var updates = Updates(notices);

        Assert.That(updates.Pending(Now), Is.EqualTo(new[] { new MemberUpdate(App, "v510", New, "SNOWCRASH", "v500", false, null) }));
        Assert.That(started, Is.Empty, "nothing installs unasked");
        Assert.That(updates.Accept(App, "v510", New, Now, Start), Is.Null);
        Assert.That(started, Is.EqualTo(new[] { (App, "v510", New) }));
        Assert.That(MemberUpdates.Arguments(App, "v510", New), Is.EqualTo(new[] { "node", "update", "--app", App, "--commit", New, "--accepted", "v510" }));
        Assert.That(updates.Pending(Now).Single().Installing, Is.True);
        Assert.That(updates.Accept(App, "v510", New, Now, Start), Does.Contain("already"), "a second click starts no second install");

        Assert.That(updates.Begin(App, "v510", New, 1, Now), Is.Null);
        updates.End(App, New, null);
        installed[App] = new(New, false, null, "v510");
        Assert.That(updates.Pending(Now), Is.Empty);
    }

    [Test]
    public void A_newer_version_asks_again_and_the_older_yes_installs_nothing()
    {
        var notices = Notices();
        notices.Offer(Notice("v510", New), Now);
        var updates = Updates(notices);
        Assert.That(notices.Offer(Notice("v511", Newer, 1), Now), Is.Null);

        Assert.That(updates.Accept(App, "v510", New, Now, Start), Does.Contain("v511"));
        Assert.That(updates.Begin(App, "v510", New, 7, Now), Does.Contain("v511"), "accepted before, and checked again right before the install");
        Assert.That(updates.Accept(App, "v511", New, Now, Start), Is.Not.Null, "the version of one and the commit of the other");
        Assert.That(started, Is.Empty);
        Assert.That(updates.Pending(Now).Single().Version, Is.EqualTo("v511"));
        Assert.That(notices.Offer(Notice("v510", New), Now), Is.EqualTo(UpdateNotices.OlderThanHeld), "an old notice sent again changes nothing");
    }

    [Test]
    public void A_no_keeps_this_version_and_the_next_one_is_asked_about()
    {
        var notices = Notices();
        notices.Offer(Notice("v510", New), Now);
        var updates = Updates(notices);

        Assert.That(updates.Decline(App, "v510", New, Now), Is.Null);
        Assert.That(updates.Pending(Now), Is.Empty);
        Assert.That(updates.Auto(Now, Start), Is.Null, "nor does the setting install what was declined");
        notices.Offer(Notice("v511", Newer, 1), Now);
        Assert.That(updates.Pending(Now).Single().Commit, Is.EqualTo(Newer));
        Assert.That(started, Is.Empty);
    }

    [Test]
    public void A_notice_the_owner_didnt_sign_is_never_kept_or_installed()
    {
        var notices = Notices();
        var strangerRoot = MeshCa.CreateRoot(NodeKeys.Create(), Now.AddMinutes(-5));
        var stranger = MeshCa.CreateIssuer(strangerRoot, NodeKeys.Create(), "SNOWCRASH", Now.AddMinutes(-5));
        var unlisted = MeshCa.CreateIssuer(root, NodeKeys.Create(), "OLD", Now.AddMinutes(-5));
        using var key = NodeKeys.Create();
        using var node = NodeCertificate.WithKey(NodeCertificate.Issue(issuer, new PublicKey(key), "ERIN-PC", MeshCa.MeshId(root), Now, TimeSpan.FromDays(1)), key);
        var good = Notice("v510", New);

        foreach (var signer in new[] { stranger, unlisted, node }) Assert.That(notices.Offer(Notice("v510", New, signer: signer), Now), Is.Not.Null, signer.Subject);
        Assert.That(notices.Offer(good with { Body = good.Body.Replace(New, Newer) }, Now), Is.EqualTo("the update notice's signature isn't valid"));
        var roster = RevocationList.Sign(Roster(), issuer);
        Assert.That(notices.Offer(good with { Signature = roster.Signature }, Now), Is.Not.Null);
        Assert.That(notices.Holding(Now), Is.Empty);
        Assert.That(Updates(notices).Begin(App, "v510", New, 7, Now), Is.Not.Null);
        Assert.Throws<ArgumentException>(() => Notice("v510", New[..8]));
        Assert.Throws<ArgumentException>(() => Notice("v510", New, app: "Somebody.Else"));
    }

    [Test]
    public void A_signer_revoked_after_the_yes_stops_the_install()
    {
        var file = Path.Combine(dir, "kept-updates.json");
        var before = new UpdateNotices(file, Rosters("before"), root);
        before.Offer(Notice("v510", New), Now);
        Assert.That(Updates(before).Accept(App, "v510", New, Now, Start), Is.Null);

        var revoked = Roster() with { Version = 2, Revoked = [new(NodeKeys.NodeId(issuer), "lost", Now, "owner")] };
        Assert.That(Updates(new UpdateNotices(file, Rosters("after", revoked), root)).Begin(App, "v510", New, 1, Now), Is.Not.Null);
    }

    [Test]
    public void Only_a_known_keepers_machine_is_offered_anything()
    {
        var notices = Notices();
        notices.Offer(Notice("v510", New), Now);
        foreach (var other in new NodeOwnership[] { new(true, null), new(false, null) })
        {
            ownership = other;
            var updates = Updates(notices);
            Assert.That(updates.Pending(Now), Is.Empty);
            Assert.That(updates.Accept(App, "v510", New, Now, Start), Is.Not.Null);
            Assert.That(updates.Begin(App, "v510", New, 7, Now), Is.Not.Null);
            Assert.That(updates.Auto(Now, Start), Is.Null);
        }
        Assert.That(started, Is.Empty);
    }

    [Test]
    public void No_notice_takes_a_machine_back_or_installs_an_app_it_lacks()
    {
        var notices = Notices();
        notices.Offer(Notice("v510", New), Now);
        notices.Offer(Notice("1.2.3", New, app: Tickets), Now);
        contains = true;
        Assert.That(Updates(notices).Pending(Now), Is.Empty);
        Assert.That(Updates(notices).Begin(App, "v510", New, 7, Now), Does.Contain("past it"));
        contains = null;
        Assert.That(Updates(notices).Pending(Now).Select(p => p.App), Is.EqualTo(new[] { App }), "a commit git doesn't have yet is a newer one");
    }

    [Test]
    public void A_failed_install_says_so_waits_for_the_keeper_and_can_be_tried_again()
    {
        var notices = Notices();
        notices.Offer(Notice("v510", New), Now);
        var updates = Updates(notices);

        Assert.That(updates.Auto(Now, Start), Does.Contain("installing"));
        Assert.That(updates.Auto(Now, Start), Is.Null, "one at a time");
        Assert.That(updates.Begin(App, "v510", New, 9, Now), Does.Contain("already"), "another process's install is running");
        updates.End(App, New, "The update stopped: git fetch failed.");
        Assert.That(updates.Pending(Now).Single().Problem, Does.Contain("git fetch failed"));
        Assert.That(updates.Auto(Now, Start), Is.Null, "it isn't tried over and over");
        Assert.That(updates.Accept(App, "v510", New, Now, Start), Is.Null);

        running.Clear();
        Assert.That(updates.Pending(Now).Single().Problem, Does.Contain("stopped"), "killed before it could say how it ended");
        Assert.That(updates.Accept(App, "v510", New, Now, (_, _, _) => throw new InvalidOperationException("there is no orchestrator.exe")), Does.Contain("didn't start"));
        Assert.That(updates.Pending(Now).Single().Problem, Does.Contain("didn't start"));
    }

    [Test]
    public async Task The_roster_hello_carries_a_notice_to_the_other_side_whichever_opens()
    {
        foreach (var holderOpens in new[] { true, false })
        {
            var name = holderOpens ? "opens" : "answers";
            RosterStore ownerRoster = Rosters("owner-" + name), keptRoster = Rosters("kept-" + name);
            var ownerNotices = new UpdateNotices(Path.Combine(dir, "owner-" + name + ".json"), ownerRoster, root);
            var keptNotices = new UpdateNotices(Path.Combine(dir, "kept-" + name + ".json"), keptRoster, root);
            ownerNotices.Offer(Notice("v510", New), Now);
            var owner = new RosterGossip(ownerRoster, root, updates: ownerNotices);
            var kept = new RosterGossip(keptRoster, root, updates: keptNotices);

            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            using var client = new TcpClient();
            var accepting = listener.AcceptTcpClientAsync();
            await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint);
            using var server = await accepting;
            var (opener, answerer) = holderOpens ? (owner, kept) : (kept, owner);
            var opening = opener.ExchangeAsync(client.GetStream());
            var hello = await RosterGossip.ReadAsync(server.GetStream());
            await answerer.AnswerAsync(server.GetStream(), hello!);
            await opening;

            Assert.That(keptNotices.For(App, Now)?.Notice.Commit, Is.EqualTo(New), name);
            Assert.That(keptNotices.For(App, Now)?.SignedBy, Is.EqualTo("SNOWCRASH"));
        }
    }

    [Test]
    public void The_setting_is_off_and_no_other_machine_can_turn_it_on()
    {
        Assert.That(new Settings.OrchestratorSettings().MemberAutoUpdate, Is.False);
        Assert.That(Settings.SettingScope.IsMachineLocal(nameof(Settings.OrchestratorSettings.MemberAutoUpdate)), Is.True);
    }
}
