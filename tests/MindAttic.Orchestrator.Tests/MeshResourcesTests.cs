using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2771: each node's own resources in mesh_resources, with drive letters mapped onto folders folded into their volume.</summary>
public sealed class MeshResourcesTests
{
    private const string VolC = @"\\?\Volume{c}\";

    private static DiskVolumes.Letter Disk(string name, string? id, long free = 100) => new(name, @"\Device\HarddiskVolume3", id, free, 1000, null);

    private static DiskVolumes.Letter Mapped(string name, string target) => new(name, @"\??\" + target, null, 100, 1000, null);

    [Test]
    public void Setup_legacy_D_and_R_folders_fold_into_C()
    {
        var volumes = DiskVolumes.Fold([Disk("C:", VolC), Mapped("D:", @"C:\MindAttic-D"), Mapped("R:", @"C:\Temp")]);
        Assert.That(volumes.Select(v => v.Letter), Is.EqualTo(new[] { "C:" }));
        Assert.That(volumes[0].Aliases, Is.EqualTo(new[] { "D:", "R:" }));
        Assert.That(volumes[0].Id, Is.EqualTo(VolC));
    }

    [Test]
    public void Mapping_of_a_mapping_follows_to_the_disk()
    {
        var volumes = DiskVolumes.Fold([Mapped("R:", @"D:\Temp"), Mapped("D:", @"E:\Stuff"), Disk("E:", @"\\?\Volume{e}\")]);
        Assert.That(volumes.Single().Letter, Is.EqualTo("E:"));
        Assert.That(volumes.Single().Aliases, Is.EquivalentTo(new[] { "D:", "R:" }));
    }

    [Test]
    public void Mapped_folder_whose_host_isnt_listed_is_dropped()
    {
        var volumes = DiskVolumes.Fold([Disk("C:", VolC), Mapped("X:", @"Z:\Gone"), Mapped("Y:", @"UNC\server\share")]);
        Assert.That(volumes.Select(v => v.Letter), Is.EqualTo(new[] { "C:" }));
        Assert.That(volumes[0].Aliases, Is.Empty);
    }

    [Test]
    public void Letters_of_the_same_volume_are_one_and_different_volumes_stay_apart()
    {
        var volumes = DiskVolumes.Fold([Disk("F:", VolC), Disk("c:\\", VolC), Disk("E:", @"\\?\Volume{e}\"), Disk("G:", null)]);
        Assert.That(volumes.Select(v => v.Letter), Is.EqualTo(new[] { "C:", "E:", "G:" }));
        Assert.That(volumes[0].Aliases, Is.EqualTo(new[] { "F:" }));
        Assert.That(volumes[2].Id, Is.EqualTo("G:"));
    }

    [TestCase(@"\??\C:\MindAttic-D", "C:")]
    [TestCase(@"\??\c:\Temp", "C:")]
    [TestCase(@"\??\UNC\server\share", null)]
    [TestCase(@"\Device\HarddiskVolume3", null)]
    [TestCase(null, null)]
    public void Host_letter_of_a_dos_target(string? target, string? host) => Assert.That(DiskVolumes.HostLetter(target), Is.EqualTo(host));

    [Test]
    public void Cpu_percent_is_busy_share_of_elapsed_time()
    {
        var before = new MeshResources.CpuTimes(0, 0, 0);
        Assert.That(MeshResources.CpuPercent(before, new(Idle: 600, Kernel: 800, User: 200)), Is.EqualTo(40).Within(1e-9));
        Assert.That(MeshResources.CpuPercent(before, before), Is.Null);
    }

    [Test]
    public void Volumes_survive_the_json_round_trip()
    {
        var volumes = DiskVolumes.Fold([Disk("C:", VolC, free: 42), Mapped("D:", @"C:\MindAttic-D")]);
        var back = MeshResources.Volumes(System.Text.Json.JsonSerializer.Serialize(volumes));
        Assert.That(back.Single().Letter, Is.EqualTo("C:"));
        Assert.That(back.Single().Free, Is.EqualTo(42));
        Assert.That(back.Single().Aliases, Is.EqualTo(new[] { "D:" }));
        Assert.That(MeshResources.Volumes("not json"), Is.Empty);
    }

    [Test]
    public void Schema_version_gates_the_table()
    {
        Assert.That(MeshSchema.Version, Is.GreaterThanOrEqualTo(MeshResources.SchemaVersion));
        Assert.That(MeshResources.SchemaVersion, Is.GreaterThan(MeshBuilds.SchemaVersion));
        Assert.That(MeshSchema.Script, Does.Contain("dbo.mesh_resources").And.Contain("PK_mesh_resources PRIMARY KEY (machine)"));
        Assert.That(MeshOwners.Schema, Does.Contain("dbo.mesh_resources_owner ON dbo.mesh_resources AFTER INSERT, UPDATE, DELETE"));
    }
}
