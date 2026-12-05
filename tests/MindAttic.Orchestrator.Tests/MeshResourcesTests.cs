using System.Data;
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

    private static DataTable Table(bool admission)
    {
        var t = new DataTable();
        t.Columns.Add("machine", typeof(string));
        t.Columns.Add("measured_at", typeof(DateTime));
        t.Columns.Add("age", typeof(int));
        t.Columns.Add("ram_total", typeof(long));
        t.Columns.Add("ram_free", typeof(long));
        t.Columns.Add("cpu_percent", typeof(double));
        t.Columns.Add("volumes", typeof(string));
        if (admission)
        {
            t.Columns.Add("commit_percent", typeof(double));
            t.Columns.Add("commit_limit", typeof(long));
            t.Columns.Add("handles", typeof(long));
            t.Columns.Add("admission_level", typeof(string));
            t.Columns.Add("admission_fits", typeof(int));
        }
        return t;
    }

    private static MeshResources.Row ReadBack(DataTable t)
    {
        using var reader = t.CreateDataReader();
        Assert.That(reader.Read(), Is.True);
        return MeshResources.RowOf(reader);
    }

    private static readonly DateTime Measured = new(2026, 12, 5, 10, 0, 0);

    [Test]
    public void Admission_figures_survive_the_row_round_trip()
    {
        var reading = new MeshResources.Reading(32L << 30, 8L << 30, 12.5, [], CommitPercent: 71.25, CommitLimit: 48L << 30,
            Handles: 123_456, AdmissionLevel: MemoryLevel.Tight, AdmissionFits: 0);
        var t = Table(admission: true);
        t.Rows.Add("omni", Measured, 4, reading.RamTotal, reading.RamFree, reading.CpuPercent, "[]", reading.CommitPercent,
            reading.CommitLimit, reading.Handles, reading.AdmissionLevel.ToString(), reading.AdmissionFits);
        var row = ReadBack(t);
        Assert.That(row.Machine, Is.EqualTo("omni"));
        Assert.That(row.MeasuredUtc.Kind, Is.EqualTo(DateTimeKind.Utc));
        Assert.That(row.CpuPercent, Is.EqualTo(12.5));
        Assert.That(row.CommitPercent, Is.EqualTo(71.25));
        Assert.That(row.CommitLimit, Is.EqualTo(48L << 30));
        Assert.That(row.Handles, Is.EqualTo(123_456));
        Assert.That(row.AdmissionLevel, Is.EqualTo(MemoryLevel.Tight));
        Assert.That(row.AdmissionFits, Is.EqualTo(0));
    }

    [Test]
    public void Nulls_and_an_unknown_level_read_as_null()
    {
        var t = Table(admission: true);
        t.Rows.Add("snowcrash", Measured, -3, 1L, 1L, DBNull.Value, "[]", DBNull.Value, DBNull.Value, DBNull.Value, "Meltdown", DBNull.Value);
        var row = ReadBack(t);
        Assert.That(row.AgeSeconds, Is.Zero);
        Assert.That(row.CpuPercent, Is.Null);
        Assert.That(new object?[] { row.CommitPercent, row.CommitLimit, row.Handles, row.AdmissionLevel, row.AdmissionFits }, Has.All.Null);
    }

    [Test]
    public void Old_schema_row_reads_admission_figures_as_null()
    {
        var t = Table(admission: false);
        t.Rows.Add("snowcrash", Measured, 7, 16L << 30, 4L << 30, 33.0, "[]");
        var row = ReadBack(t);
        Assert.That(row.RamTotal, Is.EqualTo(16L << 30));
        Assert.That(row.CpuPercent, Is.EqualTo(33.0));
        Assert.That(new object?[] { row.CommitPercent, row.CommitLimit, row.Handles, row.AdmissionLevel, row.AdmissionFits }, Has.All.Null);
    }

    [Test]
    public void Queries_name_the_admission_columns_only_on_v12()
    {
        string[] columns = ["commit_percent", "commit_limit", "handles", "admission_level", "admission_fits"];
        foreach (var c in columns)
        {
            Assert.That(MeshResources.ReadSql(true), Does.Contain(c));
            Assert.That(MeshResources.ReadSql(false), Does.Not.Contain(c));
            Assert.That(MeshResources.PublishSql(true), Does.Contain(c));
            Assert.That(MeshResources.PublishSql(false), Does.Not.Contain(c));
        }
    }

    [Test]
    public void Reading_takes_the_verdicts_figures()
    {
        var verdict = new NodeVerdict(MemoryLevel.Ok, 7, "fine", new MemoryReading(10, 60, false, CommitGb: 30, CommitLimitGb: 50, Handles: 90_000));
        var reading = new MeshResources.Reading(1, 1, null, []).With(verdict);
        Assert.That(reading.CommitPercent, Is.EqualTo(60));
        Assert.That(reading.CommitLimit, Is.EqualTo(50L << 30));
        Assert.That(reading.Handles, Is.EqualTo(90_000));
        Assert.That(reading.AdmissionLevel, Is.EqualTo(MemoryLevel.Ok));
        Assert.That(reading.AdmissionFits, Is.EqualTo(7));

        var unknown = new MeshResources.Reading(1, 1, null, []).With(new NodeVerdict(MemoryLevel.Ok, 3, "sim", new MemoryReading(10, 0, false)));
        Assert.That(new object?[] { unknown.CommitPercent, unknown.CommitLimit, unknown.Handles }, Has.All.Null);
        Assert.That(new MeshResources.Reading(1, 1, null, []).With(null).AdmissionLevel, Is.Null);
    }

    [Test]
    public void Schema_v12_adds_the_admission_columns()
    {
        Assert.That(MeshSchema.Version, Is.GreaterThanOrEqualTo(MeshResources.AdmissionSchemaVersion));
        Assert.That(MeshResources.AdmissionSchemaVersion, Is.GreaterThan(MeshOrgTables.AgentsVersion));
        Assert.That(MeshSchema.Script, Does.Contain("COL_LENGTH(N''dbo.mesh_resources'', N''commit_percent'')"));
    }
}
