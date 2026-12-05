using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests.MeshEmulator;

/// <summary>M.ORCH-T2994 against a real shared database (a throwaway one, ignored on a machine with no mesh config): a node's
/// selection, published through its shared UI replica, shows as presence on the other node in its colour; it clears when the node
/// closes the CLI, goes idle, stops renewing or leaves the mesh; and it never changes the other node's own selection.</summary>
[Category("Mesh")]
[NonParallelizable]
public sealed class MeshEmulatorPresenceTests
{
    private MeshLab lab = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        var made = MeshLab.Create(out var why);
        if (made is null) Assert.Ignore(why!);
        lab = made!;
    }

    [OneTimeTearDown]
    public void OneTimeTearDown() => lab?.Dispose();

    /// <summary>One dashboard: its replica, its presence publisher and the store it flushes to and catches up from.</summary>
    private sealed class Node(SimMachine machine)
    {
        public SimMachine Machine { get; } = machine;
        public MeshUiReplica Replica { get; } = new(null);
        public MeshUiState State { get; } = new(machine.Config);
        public MeshPresence.Publisher Presence => presence ??= new(Replica, Machine.Name);
        private MeshPresence.Publisher? presence;

        public bool Publish(string? shown, bool idle = false, int expiry = 60)
        {
            var wrote = Presence.Publish(shown, shown is null ? [] : [shown], idle, Machine.Clock.UtcNow, expiry);
            Replica.Flush(State, Machine.Settings);
            return wrote;
        }

        public void Clear()
        {
            Presence.Clear();
            Replica.Flush(State, Machine.Settings);
        }

        public IReadOnlyList<MeshPresence.Entry> Sees(IEnumerable<string> members, DateTime? now = null, int expiry = 60)
        {
            Replica.CatchUp(State);
            return MeshPresence.Others(Replica.Rows, Machine.Name, now ?? Machine.Clock.UtcNow, expiry, members);
        }

        public string? Own => MeshPresence.Parse(Machine.Name, Replica.Value(Presence.Key))?.Focused;
    }

    private (Node A, Node B, string[] Members) Pair(string tag)
    {
        var a = new Node(lab.Machine($"emu-pr-{tag}-a"));
        var b = new Node(lab.Machine($"emu-pr-{tag}-b"));
        return (a, b, [a.Machine.Name, b.Machine.Name]);
    }

    [Test]
    public void A_selection_shows_on_the_other_node_in_its_colour_and_never_as_its_selection()
    {
        var (a, b, members) = Pair("show");
        Assert.That(b.Publish("emu/b-own"), Is.True);
        Assert.That(a.Publish($"{a.Machine.Name}/1"), Is.True);

        var seen = b.Sees(members);
        Assert.That(seen.Select(e => (e.Machine, e.Focused)), Is.EqualTo(new[] { (a.Machine.Name, (string?)$"{a.Machine.Name}/1") }));
        var marks = MeshPresence.Viewers(seen);
        Assert.That(marks[$"{a.Machine.Name}/1"], Is.EqualTo(new[] { a.Machine.Name }));
        Assert.That(MeshNodeColours.IsColour(MeshNodeColours.Assign(members).GetValueOrDefault(a.Machine.Name)), Is.True, "the mark has the node's colour");

        Assert.That(b.Own, Is.EqualTo("emu/b-own"), "the other node's own selection is untouched");
        Assert.That(a.Sees(members).Select(e => e.Focused), Is.EqualTo(new[] { "emu/b-own" }), "each sees only the other");
    }

    [Test]
    public void Closing_the_cli_clears_it()
    {
        var (a, b, members) = Pair("close");
        a.Publish($"{a.Machine.Name}/1");
        Assert.That(b.Sees(members), Has.Count.EqualTo(1));
        Assert.That(a.Publish(null), Is.True, "showing no CLI clears the row");
        Assert.That(b.Sees(members), Is.Empty);

        a.Publish($"{a.Machine.Name}/2");
        Assert.That(b.Sees(members), Has.Count.EqualTo(1));
        a.Clear();
        Assert.That(b.Sees(members), Is.Empty, "the dashboard closing clears it");
    }

    [Test]
    public void Going_idle_clears_it_and_input_shows_it_again()
    {
        var (a, b, members) = Pair("idle");
        a.Publish($"{a.Machine.Name}/1");
        Assert.That(b.Sees(members), Has.Count.EqualTo(1));
        Assert.That(a.Publish($"{a.Machine.Name}/1", idle: true), Is.True);
        Assert.That(b.Sees(members), Is.Empty);
        Assert.That(a.Publish($"{a.Machine.Name}/1"), Is.True);
        Assert.That(b.Sees(members), Has.Count.EqualTo(1));
    }

    [Test]
    public void A_row_not_renewed_or_of_a_node_that_left_is_dropped()
    {
        var (a, b, members) = Pair("leave");
        a.Publish($"{a.Machine.Name}/1");
        Assert.That(b.Sees(members), Has.Count.EqualTo(1));
        Assert.That(b.Sees(members, a.Machine.Clock.UtcNow.AddSeconds(61)), Is.Empty, "past the expiry without a renewal");
        Assert.That(b.Sees([b.Machine.Name]), Is.Empty, "no longer a member");

        a.State.Delete(MeshUiKeys.PresenceKey(a.Machine.Name), Guid.NewGuid());
        Assert.That(b.Sees(members), Is.Empty, "mesh remove deletes its row");
    }
}
