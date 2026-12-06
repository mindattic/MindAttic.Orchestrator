using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3136: the daemon runs <see cref="PromptQueueDelivery"/> through a <see cref="PromptQueuePump"/>: a badge turning
/// idle (seen by <see cref="TermActivityWatch"/>) triggers one delivery pass, only the daemon holding the prompt-queue lease
/// delivers, and a failing pass is said once.</summary>
public sealed class PromptQueuePumpTests
{
    private string dir = "";
    private string BadgePath => Path.Combine(dir, "term-activity.json");

    [SetUp]
    public void SetUp()
    {
        dir = Path.Combine(Path.GetTempPath(), "mindattic-prompt-queue-pump-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(dir, recursive: true); } catch (DirectoryNotFoundException) { } catch (IOException) { }
    }

    private sealed class Node
    {
        public readonly MeshUiReplica Replica = new(null);
        public readonly List<string> Sent = [];
        public int Passes;
        public readonly PromptQueueDelivery Delivery;

        public Node(string badgePath, string machine)
        {
            Delivery = new(Replica, machine, () => TimeSpan.Zero, () => { }, () => DateTime.UtcNow,
                now => TermActivity.Read(now, badgePath),
                () => { Interlocked.Increment(ref Passes); return ["s1"]; },
                (_, text) => { lock (Sent) Sent.Add(text); return Task.CompletedTask; });
            PromptQueue.Add(Replica, "s1", "hello", machine);
        }
    }

    private void Badge(string activity) =>
        TermActivity.Write(new Dictionary<string, TermActivityEntry> { ["s1"] = new(activity, 0) }, BadgePath);

    [Test]
    public async Task A_badge_turning_idle_triggers_one_pass_and_only_the_lease_holder_delivers()
    {
        var leases = Path.Combine(dir, "leases");
        using var firstLease = new DispatchLease(leases, PromptQueuePump.LeaseName);
        using var secondLease = new DispatchLease(leases, PromptQueuePump.LeaseName);
        var first = new Node(BadgePath, "first");
        var second = new Node(BadgePath, "second");
        var firstPump = new PromptQueuePump(firstLease.TryAcquire, () => first.Delivery, () => TimeSpan.Zero);
        var secondPump = new PromptQueuePump(secondLease.TryAcquire, () => second.Delivery, () => TimeSpan.Zero);
        Assert.That(firstLease.TryAcquire(), Is.True);
        var firstWatch = new TermActivityWatch(firstPump.Poke, BadgePath);
        var secondWatch = new TermActivityWatch(secondPump.Poke, BadgePath);

        Badge(TermActivity.Busy);
        Assert.That(firstWatch.Check(DateTime.UtcNow), Is.False);
        Assert.That(secondWatch.Check(DateTime.UtcNow), Is.False);
        Assert.That(first.Passes, Is.Zero, "a busy badge, the first read: no pass");

        Badge(TermActivity.Idle);
        Assert.That(firstWatch.Check(DateTime.UtcNow), Is.True);
        Assert.That(secondWatch.Check(DateTime.UtcNow), Is.True);
        await firstPump.Pending;
        await secondPump.Pending;

        Assert.That(first.Passes, Is.EqualTo(1), "the flip to idle ran one delivery pass");
        Assert.That(first.Sent, Is.EqualTo(new[] { "hello" }));
        Assert.That(PromptQueue.Items(first.Replica, "s1"), Is.Empty);
        Assert.That(second.Passes, Is.Zero, "without the lease no pass runs");
        Assert.That(second.Sent, Is.Empty);
        Assert.That(PromptQueue.Items(second.Replica, "s1").Select(p => p.Text), Is.EqualTo(new[] { "hello" }));
    }

    [Test]
    public async Task A_failing_pass_is_contained_and_said_once()
    {
        var said = new List<string>();
        var pump = new PromptQueuePump(() => true, () => throw new InvalidOperationException("no replica"), () => TimeSpan.Zero,
            failed: said.Add);

        pump.Poke();
        await pump.Pending;
        pump.Poke();
        await pump.Pending;

        Assert.That(said, Is.EqualTo(new[] { "no replica" }));
    }
}
