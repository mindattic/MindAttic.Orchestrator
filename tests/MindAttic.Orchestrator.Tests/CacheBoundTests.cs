using System.Collections.Concurrent;
using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Settings;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The keyed static caches in Budget and Settings stay under <see cref="CacheBound.Max"/> (M.ORCH-T3186).</summary>
[TestFixture]
public class CacheBoundTests
{
    [Test]
    public void Trim_KeepsTheEntryJustAdded_OnceOverTheCeiling()
    {
        var cache = new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < 6; i++) cache["k" + i] = i;
        CacheBound.Trim(cache, "K5", max: 5);
        Assert.That(cache.Keys, Is.EqualTo(new[] { "k5" }));
    }

    [Test]
    public void Trim_LeavesACacheAtTheCeilingAlone()
    {
        var cache = new ConcurrentDictionary<string, int>();
        for (var i = 0; i < 5; i++) cache["k" + i] = i;
        CacheBound.Trim(cache, "k4", max: 5);
        Assert.That(cache.Count, Is.EqualTo(5));
    }

    [Test]
    public void Trim_BoundsAHashSet()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "a", "b", "c" };
        CacheBound.Trim(set, "C", max: 2);
        Assert.That(set, Is.EqualTo(new[] { "c" }));
    }

    [Test]
    public void SignInAge_CacheStaysBounded()
    {
        var dir = Path.Combine(Path.GetTempPath(), "signin-bound-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            for (var i = 0; i < CacheBound.Max + 20; i++) SignInAge.Of(Path.Combine(dir, $"c{i}.json"), DateTime.UtcNow);
            Assert.That(SignInAge.CachedCount, Is.LessThanOrEqualTo(CacheBound.Max));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Test]
    public void SettingsCache_StaysBounded()
    {
        JsonStore.ForgetSettings();
        for (var i = 0; i < CacheBound.Max + 20; i++) JsonStore.CacheSettingsForTest("db" + i + "|vault", "{}");
        Assert.That(JsonStore.CachedSettingsCount, Is.LessThanOrEqualTo(CacheBound.Max));
        JsonStore.ForgetSettings();
    }

    [Test]
    public void ServerCache_StaysBounded()
    {
        for (var i = 0; i < CacheBound.Max + 20; i++) OrchestratorDb.ServerFor("Server=bound" + i + ";");
        Assert.That(OrchestratorDb.CachedCounts.Servers, Is.LessThanOrEqualTo(CacheBound.Max));
    }
}
