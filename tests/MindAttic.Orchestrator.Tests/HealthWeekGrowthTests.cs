using System.Globalization;
using Microsoft.Data.Sqlite;
using MindAttic.Orchestrator.Activity;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3189: health --week's growth-per-day figures and leak flag, from seeded MindAttic_Log rows.</summary>
public sealed class HealthWeekGrowthTests
{
    string _db = "";
    static readonly DateTime T0 = DateTime.UtcNow.Date.AddDays(-3);

    [SetUp] public void Up()
    {
        _db = Path.Combine(Path.GetTempPath(), "hwg-" + Guid.NewGuid().ToString("N") + ".db");
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "CREATE TABLE MindAttic_Log (TimestampUtc TEXT, MachineName TEXT, MessageTemplate TEXT, PropertiesJson TEXT);";
        cmd.ExecuteNonQuery();
    }

    [TearDown] public void Down()
    {
        SqliteConnection.ClearAllPools();
        try { File.Delete(_db); } catch (IOException) { }
    }

    SqliteConnection Open() { var c = new SqliteConnection($"Data Source={_db};Pooling=False"); c.Open(); return c; }

    void Seed(DateTime at, string? json)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO MindAttic_Log VALUES ($t, $m, $x, $p);";
        cmd.Parameters.AddWithValue("$t", at.ToString("o", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$m", Environment.MachineName);
        cmd.Parameters.AddWithValue("$x", HealthRecord.SampleTemplate);
        cmd.Parameters.AddWithValue("$p", (object?)json ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    string? Value(double mb, double handles, string name) =>
        HealthWeekCommand.Read(_db, T0.AddDays(-1), mb, handles).FirstOrDefault(f => f.Name == name)?.Value;

    const string DaemonMb = "Growth per day, Daemon private MB (largest process)";
    const string DaemonHandles = "Growth per day, Daemon handles (largest process)";

    [Test]
    public void Growth_per_day_is_printed_and_flagged_past_the_threshold()
    {
        for (var h = 0; h <= 48; h += 6)
            Seed(T0.AddHours(h), $"{{\"DaemonPrivateMbMax\":{500 + h * 10},\"DaemonHandlesMax\":{2000 + h}}}"); // 240 MB/day, 24 handles/day
        Assert.That(Value(200, 5000, DaemonMb), Does.StartWith("+240 MB/day").And.Contain("LEAK"));
        Assert.That(Value(300, 5000, DaemonMb), Is.EqualTo("+240 MB/day"));
        Assert.That(Value(200, 5000, DaemonHandles), Is.EqualTo("+24 handles/day"));
        Assert.That(Value(200, 20, DaemonHandles), Does.Contain("LEAK"));
    }

    [Test]
    public void Rows_without_the_new_properties_are_skipped()
    {
        Seed(T0.AddHours(-30), "{\"DaemonMb\":900}");
        Seed(T0.AddHours(-20), null);
        for (var h = 0; h <= 24; h += 12) Seed(T0.AddHours(h), $"{{\"DaemonPrivateMbMax\":{100 + h * 10}}}");
        Assert.That(Value(200, 5000, DaemonMb), Does.StartWith("+240 MB/day"));
        Assert.That(Value(200, 5000, DaemonHandles), Is.Null);
        Assert.That(Value(200, 5000, "Growth per day, Gateway private MB (largest process)"), Is.Null);
    }

    [Test]
    public void Under_a_day_of_rows_gives_no_slope_and_no_flag()
    {
        Seed(T0, "{\"DaemonPrivateMbMax\":100}");
        Seed(T0.AddHours(2), "{\"DaemonPrivateMbMax\":9000}");
        Assert.That(Value(200, 5000, DaemonMb), Is.EqualTo("-"));
    }
}
