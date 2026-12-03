using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2570: each machine's per-login burn published to <c>mesh_burn</c> and read back by every peer, against the
/// real SQL Server this machine's mesh config names (ignored when it has none), in a throwaway database dropped after.</summary>
[Category("Mesh")]
public sealed class MeshBurnTests
{
    private MeshConfig config = null!;
    private string? throwaway;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        var c = MeshConfig.Load();
        if (c is null) Assert.Ignore("No mesh config on this machine (" + MeshConfig.FilePath + ").");
        var name = "MindAttic.Mesh.Test." + Guid.NewGuid().ToString("N")[..8];
        try
        {
            using var master = new SqlConnection(new SqlConnectionStringBuilder(c!.ConnectionString) { InitialCatalog = "master" }.ConnectionString);
            master.Open();
            using var command = master.CreateCommand();
            command.CommandText = $"CREATE DATABASE [{name}];";
            command.ExecuteNonQuery();
        }
        catch (SqlException ex) { Assert.Ignore("Can't create a throwaway mesh test database: " + ex.Message); }
        throwaway = name;
        config = c! with { ConnectionString = new SqlConnectionStringBuilder(c!.ConnectionString) { InitialCatalog = name }.ConnectionString };
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        if (throwaway is null) return;
        SqlConnection.ClearAllPools();
        using var master = new SqlConnection(new SqlConnectionStringBuilder(config.ConnectionString) { InitialCatalog = "master" }.ConnectionString);
        master.Open();
        using var command = master.CreateCommand();
        command.CommandText = $"ALTER DATABASE [{throwaway}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{throwaway}];";
        command.ExecuteNonQuery();
    }

    private MeshBurn On(string machine) => new(config with { Machine = machine });

    private static MeshBurn.Row Row(string login, double tpm, int subagents, double? five = null) =>
        new("", login, five, five is null ? null : DateTime.UtcNow.AddHours(2), null, null, five is null ? null : DateTime.UtcNow, tpm, subagents, subagents + 1);

    [Test]
    public void EveryPeerReadsEveryMachinesRows_AndAPeersDroppedLoginGoes()
    {
        On("burn-rig").PublishAndRead([Row("a@x.com", 30, 2, five: 41), Row("b@x.com", 5, 0)]);
        var read = On("burn-laptop").PublishAndRead([Row("a@x.com", 10, 1)]);
        var a = read.Rows.Where(r => r.Login == "a@x.com").OrderBy(r => r.Machine).ToList();
        Assert.That(a.Select(r => r.Machine), Is.EqualTo(new[] { "burn-laptop", "burn-rig" }));
        Assert.That(a.Sum(r => r.TokensPerMinute), Is.EqualTo(40).Within(1e-9));
        Assert.That(a.Sum(r => r.Subagents), Is.EqualTo(3));
        Assert.That(a.Single(r => r.Machine == "burn-rig").FiveHourPercent, Is.EqualTo(41));
        Assert.That(MeshPace.Fresh(read, 120).Count(), Is.EqualTo(read.Rows.Count));

        var after = On("burn-rig").PublishAndRead([Row("a@x.com", 30, 2)]);
        Assert.That(after.Rows.Any(r => r.Machine == "burn-rig" && r.Login == "b@x.com"), Is.False);
    }

    [Test]
    public void Keeper_GivesTheOtherMachinesRows_AndGoesOfflineWhenItsReadIsStale()
    {
        On("keep-laptop").PublishAndRead([Row("k@x.com", 12, 1)]);
        var keeper = new MeshBurn.Keeper(_ => On("keep-rig"));
        var settings = new OrchestratorSettings();
        keeper.Report(Row("k@x.com", 20, 2));
        keeper.Tick(settings);
        keeper.Wait();
        var view = keeper.View("k@x.com", settings, DateTime.UtcNow);
        Assert.That(view, Is.Not.Null);
        Assert.That(view!.Online, Is.True, keeper.Down);
        Assert.That(view.Others.Select(r => r.Machine), Is.EqualTo(new[] { "keep-laptop" }));
        Assert.That(view.MachinesLastSeen, Is.EqualTo(2));
        var late = keeper.View("k@x.com", settings, DateTime.UtcNow.AddSeconds(settings.MeshPaceStaleSeconds + 5));
        Assert.That(late!.Online, Is.False);
        Assert.That(late.MachinesLastSeen, Is.EqualTo(2));
    }

    [Test]
    public void Keeper_NoMeshConfig_IsNoView()
    {
        var keeper = new MeshBurn.Keeper(_ => null);
        keeper.Tick(new OrchestratorSettings());
        Assert.That(keeper.View("a@x.com", new OrchestratorSettings(), DateTime.UtcNow), Is.Null);
    }
}
