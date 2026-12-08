using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3892: mesh compare, versions, join and deploy name the path each peer is reached over (lan, direct, punched,
/// relay, tailscale) and its latency under each <c>mesh.transport</c> mode, from fake links and pings.</summary>
[Category("Mesh")]
public sealed class MeshCommandPathTests
{
    private static readonly MeshDoctor.Pong Pong = new("100.64.0.7", "192.0.2.4:41641", 7);

    private static MeshPaths.Link Link(string machine, string path, double ms, bool open = true) => new("NODE-" + machine, machine, path, ms, open);

    /// <summary>omni on a relayed link, rig with no link; both answer a Tailscale ping.</summary>
    private static Func<string, MeshPaths.PeerPath> Reader(string? transport, List<string>? pinged = null, Action? linksRead = null) =>
        MeshPaths.Reader(transport, () => { linksRead?.Invoke(); return [Link("omni", PeerPaths.Relay, 42)]; }, machine => { pinged?.Add(machine); return Pong; });

    [Test]
    public void Under_mindattic_a_peer_is_named_by_its_links_path_and_one_without_a_link_is_unreachable()
    {
        var pinged = new List<string>();
        var reader = Reader(MeshTransportChoice.MindAttic, pinged);

        Assert.That(reader("OMNI").Over, Is.EqualTo("over relay in 42 ms"));
        Assert.That(reader("rig").Over, Is.EqualTo("unreachable"));
        Assert.That(pinged, Is.Empty, "Tailscale isn't asked when the setting doesn't select it");
    }

    [Test]
    public void Under_both_the_link_goes_first_and_tailscale_names_the_rest()
    {
        var pinged = new List<string>();
        var read = 0;
        var reader = Reader(MeshTransportChoice.Both, pinged, () => read++);

        Assert.That(reader("omni").Over, Is.EqualTo("over relay in 42 ms"));
        Assert.That(reader("rig").Over, Is.EqualTo("over tailscale in 7 ms"));
        Assert.That(pinged, Is.EqualTo(new[] { "rig" }));
        Assert.That(read, Is.EqualTo(1), "the gateway's links are read once for every peer");
    }

    [Test]
    public void Under_tailscale_the_gateway_isnt_asked()
    {
        var read = 0;
        var reader = Reader(MeshTransportChoice.Tailscale, linksRead: () => read++);

        Assert.That(reader("omni").Over, Is.EqualTo("over tailscale in 7 ms"));
        Assert.That(MeshPaths.Reader(null, () => null, _ => null)("omni").Over, Is.EqualTo("unreachable"));
        Assert.That(read, Is.Zero);
    }

    [TestCase(PeerPaths.Lan)]
    [TestCase(PeerPaths.Direct)]
    [TestCase(PeerPaths.Punched)]
    [TestCase(PeerPaths.Relay)]
    public void Compare_names_the_peers_path(string path)
    {
        var reader = MeshPaths.Reader(MeshTransportChoice.MindAttic, () => [Link("omni", path, 12.4)], _ => null);

        Assert.That(MeshCompareCommand.PathLine(reader("omni")), Is.EqualTo($"Path to omni: {path} in 12 ms."));
        Assert.That(MeshCompareCommand.PathLine(Reader(MeshTransportChoice.Tailscale)("omni")), Is.EqualTo("Path to omni: tailscale in 7 ms."));
        Assert.That(MeshCompareCommand.PathLine(Reader(MeshTransportChoice.MindAttic)("rig")), Is.EqualTo("Path to rig: unreachable."));
    }

    [TestCase(MeshTransportChoice.MindAttic, "relay in 42 ms", "[red]unreachable[/]")]
    [TestCase(MeshTransportChoice.Both, "relay in 42 ms", "tailscale in 7 ms")]
    [TestCase(MeshTransportChoice.Tailscale, "tailscale in 7 ms", "tailscale in 7 ms")]
    public void Versions_lists_each_other_nodes_path_and_none_for_this_machine(string transport, string omni, string rig)
    {
        var paths = MeshVersionsCommand.Paths(["pc", "omni", "OMNI", "rig"], "PC", Reader(transport));

        Assert.That(paths.Keys, Is.EquivalentTo(new[] { "omni", "rig" }));
        Assert.That(MeshVersionsCommand.PathCell(paths["Omni"]), Is.EqualTo(omni));
        Assert.That(MeshVersionsCommand.PathCell(paths["rig"]), Is.EqualTo(rig));
        Assert.That(MeshVersionsCommand.PathCell(paths.GetValueOrDefault("pc")), Is.EqualTo("[grey]here[/]"));
    }

    [TestCase(MeshTransportChoice.MindAttic, "over relay in 42 ms")]
    [TestCase(MeshTransportChoice.Both, "over relay in 42 ms")]
    [TestCase(MeshTransportChoice.Tailscale, "over tailscale in 7 ms")]
    public void Join_names_the_path_of_each_member_it_paired_or_couldnt(string transport, string over)
    {
        var path = Reader(transport)("omni");

        Assert.That(MeshJoinCommand.PairedLine(new("omni", true, null), path), Is.EqualTo($"[green]Paired[/] with omni ({over})."));
        Assert.That(MeshJoinCommand.PairedLine(new("omni", false, "it didn't answer"), path),
            Is.EqualTo($"[yellow]omni refused or didn't answer ({over}):[/] it didn't answer"));
    }

    [TestCase(MeshTransportChoice.MindAttic, "over relay in 42 ms")]
    [TestCase(MeshTransportChoice.Both, "over relay in 42 ms")]
    [TestCase(MeshTransportChoice.Tailscale, "over tailscale in 7 ms")]
    public void Deploy_names_the_path_on_each_nodes_result_line(string transport, string over)
    {
        var path = Reader(transport)("omni");
        var shipped = MeshDeployPlan.LinkResult("omni", "MindAttic.Orchestrator", "0123456789abcdef", new DeployResult(true, 0, null, true), null, MeshDeployPlan.Auto)!;

        var named = MeshDeployPlan.WithPath(shipped, path);

        Assert.That(named.Ok, Is.True);
        Assert.That(named.Line, Is.EqualTo($"{shipped.Line} ({over})"));
        Assert.That(MeshDeployPlan.WithPath(new(false, "rig: failed"), Reader(MeshTransportChoice.MindAttic)("rig")).Line, Is.EqualTo("rig: failed (unreachable)"));
    }
}
