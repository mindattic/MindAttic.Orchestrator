using MindAttic.Orchestrator.Sessions;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The daemon's liveness jobs share one process scan (M.ORCH-T2976).</summary>
public sealed class SessionLivenessScanCacheTests
{
    private static readonly DateTime T0 = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
    // Per test: NUnit shares one fixture instance across the tests (which may run at once), so a field would add up their scans.
    private int scans;

    [SetUp]
    public void ResetScans() => scans = 0;

    private IReadOnlyList<SessionLiveness.Proc>? Scan()
    {
        var n = Interlocked.Increment(ref scans);
        return [new SessionLiveness.Proc(10, "claude.exe", $"claude --resume scan{n}")];
    }

    [Test]
    public void Jobs_within_the_cache_share_one_scan()
    {
        var cache = new SessionLiveness.ScanCache();
        var first = cache.Get(new HashSet<int> { 10 }, 45, T0, Scan);
        var second = cache.Get(new HashSet<int> { 10 }, 45, T0.AddSeconds(30), Scan);

        Assert.That(scans, Is.EqualTo(1));
        Assert.That(second, Is.SameAs(first));
    }

    [Test]
    public void A_scan_older_than_the_cache_is_run_again()
    {
        var cache = new SessionLiveness.ScanCache();
        cache.Get(new HashSet<int> { 10 }, 45, T0, Scan);
        cache.Get(new HashSet<int> { 10 }, 45, T0.AddSeconds(45), Scan);

        Assert.That(scans, Is.EqualTo(2));
    }

    [Test]
    public void A_Claude_CLI_starting_or_exiting_forces_a_new_scan()
    {
        var cache = new SessionLiveness.ScanCache();
        cache.Get(new HashSet<int> { 10 }, 45, T0, Scan);
        cache.Get(new HashSet<int> { 10, 11 }, 45, T0.AddSeconds(1), Scan);
        cache.Get(new HashSet<int>(), 45, T0.AddSeconds(2), Scan);

        Assert.That(scans, Is.EqualTo(3));
    }

    [Test]
    public void Zero_seconds_scans_for_each_job_and_a_failed_scan_is_not_kept()
    {
        var cache = new SessionLiveness.ScanCache();
        cache.Get(new HashSet<int>(), 0, T0, Scan);
        cache.Get(new HashSet<int>(), 0, T0, Scan);
        Assert.That(scans, Is.EqualTo(2));

        // A fresh cache: the zero-second scans above were kept at T0, so a 45-second call on this cache would be served by them
        // and never run the failing scan (M.ORCH-T3174).
        var empty = new SessionLiveness.ScanCache();
        var failed = 0;
        Assert.That(empty.Get(new HashSet<int>(), 45, T0, () => { failed++; return null; }), Is.Null);
        Assert.That(empty.Get(new HashSet<int>(), 45, T0, () => { failed++; return null; }), Is.Null);
        Assert.That(failed, Is.EqualTo(2));
    }

    [Test]
    public void A_clock_that_went_back_scans_again()
    {
        var cache = new SessionLiveness.ScanCache();
        cache.Get(new HashSet<int> { 10 }, 45, T0, Scan);
        cache.Get(new HashSet<int> { 10 }, 45, T0.AddSeconds(-5), Scan);

        Assert.That(scans, Is.EqualTo(2));
    }

    [Test]
    public void The_shared_scan_keeps_the_rules_a_resumed_CLI_still_counts_as_running()
    {
        var cache = new SessionLiveness.ScanCache();
        var procs = cache.Get(new HashSet<int> { 10 }, 45, T0, Scan);
        var states = new Dictionary<string, List<SessionLiveness.State>>(StringComparer.OrdinalIgnoreCase);

        var l = SessionLiveness.Decide(states, new HashSet<int> { 10 }, procs, () => new Dictionary<string, string>());

        Assert.That(l.Running("scan1").Running, Is.True);
        Assert.That(l.Running("other").Running, Is.Null);
    }
}
