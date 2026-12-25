using MindAttic.SideBar.Mesh.Transport;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5193: the rendezvous backs off a source after repeated gate failures, refuses an oversize body, and limits
/// each source's echo answers and open connections.</summary>
public sealed class RendezvousLimitsTests
{
    private const string A = "203.0.113.9", B = "203.0.113.10";
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(60), Backoff = TimeSpan.FromSeconds(300);

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan by) => now += by;
    }

    [Test]
    public void Backoff_StartsAtTheNthFailure_ForThatSourceOnly_AndEnds()
    {
        var clock = new ManualClock();
        var backoff = new SourceBackoff(3, Window, Backoff, 100, clock);
        Assert.That(backoff.Failed(A), Is.False);
        Assert.That(backoff.Failed(A), Is.False);
        Assert.That(backoff.Blocked(A), Is.False);
        Assert.That(backoff.Failed(A), Is.True);
        Assert.That(backoff.Failed(A), Is.False, "only the failure that starts it says so");
        Assert.That(backoff.Blocked(A), Is.True);
        Assert.That(backoff.Blocked(B), Is.False);
        clock.Advance(Backoff);
        Assert.That(backoff.Blocked(A), Is.False);
        Assert.That(backoff.Failed(A), Is.False, "the count starts over");
    }

    [Test]
    public void Backoff_ForgetsFailuresPastTheWindow_AndOnceAMemberIsAdmitted()
    {
        var clock = new ManualClock();
        var backoff = new SourceBackoff(2, Window, Backoff, 100, clock);
        backoff.Failed(A);
        clock.Advance(Window);
        Assert.That(backoff.Failed(A), Is.False);
        Assert.That(backoff.Failed(A), Is.True);
        backoff.Admitted(A);
        Assert.That(backoff.Blocked(A), Is.False);
    }

    [Test]
    public void Backoff_TracksNoMoreThanItsSources_AndReusesLapsedPlaces()
    {
        var clock = new ManualClock();
        var backoff = new SourceBackoff(1, Window, Backoff, 1, clock);
        Assert.That(backoff.Failed(A), Is.True);
        Assert.That(backoff.Failed(B), Is.False);
        clock.Advance(Backoff);
        Assert.That(backoff.Failed(B), Is.True);
    }

    [Test]
    public async Task OversizeBody_IsRefused_DeclaredOrNot()
    {
        using var unread = new MemoryStream(new byte[17]);
        Assert.That(await CappedBody.ReadAsync(unread, 17, 16), Is.Null);
        Assert.That(unread.Position, Is.Zero, "a declared oversize is refused unread");
        using var chunked = new MemoryStream(new byte[17]);
        Assert.That(await CappedBody.ReadAsync(chunked, null, 16), Is.Null);
        using var fits = new MemoryStream(new byte[16]);
        Assert.That(await CappedBody.ReadAsync(fits, 16, 16), Has.Length.EqualTo(16));
    }

    [Test]
    public void Echo_IsLimitedPerSource_UntilTheNextWindow()
    {
        var clock = new ManualClock();
        var rate = new SourceRate(2, Window, 100, clock);
        Assert.That(rate.Allow(A), Is.True);
        Assert.That(rate.Allow(A), Is.True);
        Assert.That(rate.Allow(A), Is.False);
        Assert.That(rate.Allow(B), Is.True);
        clock.Advance(Window);
        Assert.That(rate.Allow(A), Is.True);
    }

    [Test]
    public void Connections_AreCappedPerSource_AndGivenBack()
    {
        var connections = new SourceConnections(2);
        Assert.That(connections.TryEnter(A), Is.True);
        Assert.That(connections.TryEnter(A), Is.True);
        Assert.That(connections.TryEnter(A), Is.False);
        Assert.That(connections.TryEnter(B), Is.True);
        connections.Leave(A);
        Assert.That(connections.TryEnter(A), Is.True);
    }
}
