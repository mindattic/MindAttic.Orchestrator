using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T2739: <c>orchestrator mesh deploy</c>'s planner (which nodes, which skipped and why) and its per-node result lines.</summary>
[Category("Mesh")]
public sealed class MeshDeployTests
{
    private static readonly DateTime Now = new(2026, 12, 4, 18, 0, 0, DateTimeKind.Utc);

    private static MeshMembers.Member Member(string machine, int secondsAgo, string? display = null) =>
        new(machine, 1, null, null, null, Now.AddSeconds(-secondsAgo), null, display);

    private static MeshDeployCommand.Settings Settings(string app = "MindAttic.Tickets", string commit = "", string? user = null, string? transport = null) =>
        transport is null ? new() { App = app, Commit = commit, User = user } : new() { App = app, Commit = commit, User = user, Transport = transport };

    [Test]
    public void TargetsOnlineOthersAndSkipsOfflineOnes()
    {
        var plan = MeshDeployPlan.Build("SNOWCRASH", [Member("SNOWCRASH", 0), Member("OMNI", 10, "Omni"), Member("ATTIC", 900)], Now, 120);

        Assert.That(plan.Targets, Is.EqualTo(new[] { "Omni" }));
        Assert.That(plan.Skipped, Has.Count.EqualTo(1));
        Assert.That(plan.Skipped[0].Node, Is.EqualTo("ATTIC"));
        Assert.That(plan.Skipped[0].Reason, Does.Contain("offline, catches up when it returns"));
    }

    [Test]
    public void AMembersOwnMachineIsSkippedAsWaitingForItsKeeper()
    {
        var kept = new RosterMember("k", "ERIN-PC", [RosterMember.Node], "", DateTimeOffset.UnixEpoch, "test", Keeper: "erin@example.com");
        var nodes = new KeptNodes(new RosterBody("mesh", 1, [kept, kept with { NodeId = "o", Machine = "OMNI", Keeper = null }], []));

        var plan = MeshDeployPlan.Build("SNOWCRASH", [Member("OMNI", 10), Member("ERIN-PC", 10), Member("erin-pc", 900)], Now, 120, keeperOf: nodes.KeeperOf);

        Assert.That(plan.Targets, Is.EqualTo(new[] { "OMNI" }));
        Assert.That(plan.Skipped, Has.Count.EqualTo(2), "online or not");
        Assert.That(plan.Skipped.Select(s => s.Reason), Is.All.Contains("waiting for its keeper (erin@example.com)"));
        Assert.That(nodes.KeeperOf("erin-pc.tail1234.ts.net"), Is.EqualTo("erin@example.com"));
        Assert.That(new KeptNodes(null).KeeperOf("ERIN-PC"), Is.Null, "no roster: no kept nodes");
    }

    [Test]
    public void SelfIsNeverATargetWhateverItsCase() =>
        Assert.That(MeshDeployPlan.Build("snowcrash", [Member("SNOWCRASH", 0)], Now, 120).Targets, Is.Empty);

    [Test]
    public void ANameSshCantTakeIsSkipped()
    {
        var plan = MeshDeployPlan.Build("SNOWCRASH", [Member("OMNI", 0, "omni;calc")], Now, 120);
        Assert.That(plan.Targets, Is.Empty);
        Assert.That(plan.Skipped.Single().Reason, Does.Contain("tailnet"));
    }

    [Test]
    public void ArgumentsAreChecked()
    {
        Assert.That(MeshDeployPlan.Validate(Settings()), Is.Null);
        Assert.That(MeshDeployPlan.Validate(Settings("MindAttic.Tickets, MindAttic.Vault")), Is.Null);
        Assert.That(MeshDeployPlan.Validate(Settings("MindAttic.Tickets", "1a2b3c4d")), Is.Null);
        Assert.That(MeshDeployPlan.Validate(Settings("")), Is.Not.Null);
        Assert.That(MeshDeployPlan.Validate(Settings("MindAttic.Web")), Is.Not.Null);
        Assert.That(MeshDeployPlan.Validate(Settings(commit: "main")), Is.Not.Null);
        Assert.That(MeshDeployPlan.Validate(Settings("MindAttic.Tickets,MindAttic.Vault", "1a2b3c4d")), Is.Not.Null);
        Assert.That(MeshDeployPlan.Validate(Settings(user: "x'y")), Is.Not.Null);
    }

    [Test]
    public void AnOkNodeNamesItsNewCommit()
    {
        var r = MeshDeployPlan.Result("omni", "MindAttic.Tickets", "1a2b3c4d5e6f", 0, false, "", "x.log");
        Assert.That(r.Ok, Is.True);
        Assert.That(r.Line, Is.EqualTo("omni: MindAttic.Tickets ok over SSH, now at 1a2b3c4d"));
    }

    [Test]
    public void AFailedUpdateNamesTheStepAndTheLog()
    {
        const string log = "Running update-node-app.ps1 there; its log follows.\nupdate-node-app.ps1 stopped on omni (exit 6: the commit\nisn't on origin/main); its log there is ...";
        var r = MeshDeployPlan.Result("omni", "MindAttic.Tickets", "1a2b3c4d", 4, false, log, @"C:\t\x.log");
        Assert.That(r.Ok, Is.False);
        Assert.That(r.Line, Is.EqualTo(@"omni: MindAttic.Tickets failed over SSH: exit 6, the commit isn't on origin/main; log C:\t\x.log"));
    }

    [TestCase(1, "install key")]
    [TestCase(2, "SSH check")]
    [TestCase(3, "copy the setup scripts")]
    [TestCase(4, "update-node-app.ps1 failed")]
    [TestCase(139, "exit 139")]
    public void NodeUpdatesOwnFailuresAreNamed(int exit, string words) =>
        Assert.That(MeshDeployPlan.Result("omni", "MindAttic.Vault", "1a2b3c4d", exit, false, "", "x.log").Line, Does.Contain(words));

    [Test]
    public void ATimeoutFailsTheNode()
    {
        var r = MeshDeployPlan.Result("omni", "MindAttic.Vault", "1a2b3c4d", -1, true, "", "x.log");
        Assert.That(r.Ok, Is.False);
        Assert.That(r.Line, Does.Contain("timed out"));
    }

    [Test]
    public void OriginMainIsFoundInBranchOutput()
    {
        Assert.That(MeshDeployPlan.OnOriginMain("  origin/HEAD -> origin/main\n  origin/main\n"), Is.True);
        Assert.That(MeshDeployPlan.OnOriginMain("  origin/feature\n"), Is.False);
        Assert.That(MeshDeployPlan.OnOriginMain(""), Is.False);
    }

    [Test]
    public void ADirtyOrMissingSidecarIsReported()
    {
        var dir = Path.Combine(Path.GetTempPath(), "MeshDeployTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, ".publish.json");
            Assert.That(MeshDeployPlan.ReadSidecar(file).Error, Is.Not.Null);
            File.WriteAllText(file, """{"commit":"1a2b3c4d5e","dirty":true,"publishedAt":"2026-12-04T17:00:00Z"}""");
            Assert.That(MeshDeployPlan.ReadSidecar(file), Is.EqualTo(("1a2b3c4d5e", true, (string?)null)));
            File.WriteAllText(file, """{"commit":"1a2b3c4d5e","dirty":false}""");
            Assert.That(MeshDeployPlan.ReadSidecar(file), Is.EqualTo(("1a2b3c4d5e", false, (string?)null)));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Test]
    public void TransportIsAutoMeshOrSshAndAutoByDefault()
    {
        Assert.That(Settings().Transport, Is.EqualTo(MeshDeployPlan.Auto));
        foreach (var transport in new[] { "auto", "mesh", "ssh" })
            Assert.That(MeshDeployPlan.Validate(Settings(transport: transport)), Is.Null, transport);
        foreach (var transport in new[] { "", "quic", "SSH", "tailscale" })
            Assert.That(MeshDeployPlan.Validate(Settings(transport: transport)), Does.Contain("--transport"), transport);
    }

    [Test]
    public void ABuildShippedOverTheLinkSaysSoWhateverTheTransport()
    {
        foreach (var transport in new[] { MeshDeployPlan.Auto, MeshDeployPlan.Mesh })
        {
            var ok = MeshDeployPlan.LinkResult("omni", "MindAttic.Tickets", "1a2b3c4d5e6f", new(true, 0, null), null, transport);
            Assert.That(ok, Is.EqualTo(new MeshDeployPlan.NodeResult(true, "omni: MindAttic.Tickets ok over the mesh link, now at 1a2b3c4d")));
            var failed = MeshDeployPlan.LinkResult("omni", "MindAttic.Tickets", "1a2b3c4d", new(false, 6, "the update path stopped with exit 6"), null, transport);
            Assert.That(failed, Is.EqualTo(new MeshDeployPlan.NodeResult(false, "omni: MindAttic.Tickets failed over the mesh link: the update path stopped with exit 6")));
        }
    }

    [Test]
    public void WithNoLinkAutoLeavesTheNodeToSshAndMeshFailsIt()
    {
        var noLink = new MindAttic.SideBar.Mesh.Transport.DeployResult(false, 0, "no link", OverLink: false);

        Assert.That(MeshDeployPlan.LinkResult("omni", "MindAttic.Tickets", "1a2b3c4d", noLink, null, MeshDeployPlan.Auto), Is.Null);
        Assert.That(MeshDeployPlan.LinkResult("omni", "MindAttic.Tickets", "1a2b3c4d", null, "this machine's gateway isn't running", MeshDeployPlan.Auto), Is.Null);

        var failed = MeshDeployPlan.LinkResult("omni", "MindAttic.Tickets", "1a2b3c4d", noLink, null, MeshDeployPlan.Mesh);
        Assert.That(failed, Is.EqualTo(new MeshDeployPlan.NodeResult(false, "omni: MindAttic.Tickets failed: no mesh link to it (--transport mesh)")));
        var unreachable = MeshDeployPlan.LinkResult("omni", "MindAttic.Tickets", "1a2b3c4d", null, "this machine's gateway isn't running", MeshDeployPlan.Mesh);
        Assert.That(unreachable!.Ok, Is.False);
        Assert.That(unreachable.Line, Does.Contain("this machine's gateway isn't running"));
    }

    [Test]
    public void OnlyTheDeployedCommitCountsAsTheSameWhenAbbreviated()
    {
        Assert.That(MeshDeployPlan.SameCommit("1a2b3c4d5e6f7a8b", "1A2B3C4D"), Is.True);
        Assert.That(MeshDeployPlan.SameCommit("1a2b3c4d", "1a2b3c4d5e6f7a8b"), Is.True);
        Assert.That(MeshDeployPlan.SameCommit("1a2b3c4d5e6f7a8b", "1a2b3c4e"), Is.False);
    }
}
