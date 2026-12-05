using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Tickets;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The keyed static caches in Scheduling, Mesh and Tickets stay under <see cref="CacheBound.Max"/> (M.ORCH-T3188).</summary>
[TestFixture]
public class StaticCacheBoundTests
{
    [Test]
    public void Trim_BoundsAPlainDictionary()
    {
        var cache = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < 6; i++) cache["k" + i] = i;
        CacheBound.Trim(cache, "K5", max: 5);
        Assert.That(cache.Keys, Is.EqualTo(new[] { "k5" }));
    }

    [Test]
    public void GitRefsMainlines_StayBounded()
    {
        for (var i = 0; i < CacheBound.Max + 20; i++) GitRefs.Remember("repo" + i, "s", "main");
        Assert.That(GitRefs.CachedCount, Is.LessThanOrEqualTo(CacheBound.Max));
    }

    [Test]
    public void MeshOrgTablesReady_StaysBounded()
    {
        for (var i = 0; i < CacheBound.Max + 20; i++) MeshOrgTables.MarkReady("conn" + i);
        Assert.That(MeshOrgTables.ReadyCount, Is.LessThanOrEqualTo(CacheBound.Max));
    }

    [Test]
    public void MeshSchemaFound_StaysBounded()
    {
        for (var i = 0; i < CacheBound.Max + 20; i++) MeshSchema.Record("server" + i, MeshSchema.Version);
        Assert.That(MeshSchema.FoundCount, Is.LessThanOrEqualTo(CacheBound.Max));
        Assert.That(MeshSchema.Has("server" + (CacheBound.Max + 19), MeshSchema.Version), Is.True);
    }

    [Test]
    public void OpenTicketSourceFiled_StaysBounded()
    {
        for (var i = 0; i < CacheBound.Max + 20; i++) OpenTicketSource.KnownFor("db" + i);
        Assert.That(OpenTicketSource.FiledCount, Is.LessThanOrEqualTo(CacheBound.Max));
    }
}
