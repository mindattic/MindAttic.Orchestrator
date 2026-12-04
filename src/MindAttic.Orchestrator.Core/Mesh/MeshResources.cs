using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// Each mesh node's own resources (M.ORCH-T2771): one <c>mesh_resources</c> row per machine with its RAM (total and free), CPU load
/// and physical volumes (<see cref="DiskVolumes"/>: a letter mapped onto a folder is an alias of its volume, never a drive of its own),
/// measured by that machine and stamped by the database's clock. A machine writes only its own row (<see cref="MeshOwners"/>); every
/// dashboard shows each node's figures from its row. On a shared database older than <see cref="SchemaVersion"/> nothing is
/// published or read.
/// </summary>
public sealed partial class MeshResources(MeshConfig config, int connectTimeoutSeconds = 0)
{
    /// <summary>The schema version that has <c>mesh_resources</c>.</summary>
    public const int SchemaVersion = 7;

    /// <summary>One machine's reading: when it measured it (the database's clock, UTC) and how many seconds ago that was.
    /// <see cref="CpuPercent"/> is null on a node's first reading.</summary>
    public sealed record Row(string Machine, DateTime MeasuredUtc, int AgeSeconds, long RamTotal, long RamFree, double? CpuPercent,
        IReadOnlyList<DiskVolumes.Volume> Volumes);

    /// <summary>A reading before it's published.</summary>
    public sealed record Reading(long RamTotal, long RamFree, double? CpuPercent, IReadOnlyList<DiskVolumes.Volume> Volumes);

    public string Machine => config.Machine;

    /// <summary>Built from this machine's mesh config; null when it isn't in a mesh.</summary>
    public static MeshResources? For(OrchestratorSettings settings, MeshConfig? config = null) =>
        (config ?? MeshConfig.Load()) is { } c ? new MeshResources(c, settings.MeshConnectTimeoutSeconds) : null;

    internal const string Schema = """
        IF OBJECT_ID(N'dbo.mesh_resources') IS NULL
            CREATE TABLE dbo.mesh_resources (
                machine NVARCHAR(128) NOT NULL,
                measured_at DATETIME2 NOT NULL,
                ram_total BIGINT NOT NULL,
                ram_free BIGINT NOT NULL,
                cpu_percent FLOAT NULL,
                volumes NVARCHAR(MAX) NOT NULL,
                CONSTRAINT PK_mesh_resources PRIMARY KEY (machine));
        """;

    /// <summary>Processor times as GetSystemTimes reports them (100 ns ticks; kernel includes idle).</summary>
    public readonly record struct CpuTimes(long Idle, long Kernel, long User);

    /// <summary>The CPU load between two readings, 0 to 100; null when no time passed between them.</summary>
    public static double? CpuPercent(CpuTimes before, CpuTimes after)
    {
        var total = after.Kernel - before.Kernel + (after.User - before.User);
        if (total <= 0) return null;
        var busy = total - (after.Idle - before.Idle);
        return Math.Clamp(100.0 * busy / total, 0, 100);
    }

    /// <summary>This machine's processor times now; null when Windows can't say.</summary>
    public static CpuTimes? CpuNow() => GetSystemTimes(out var idle, out var kernel, out var user) ? new(idle, kernel, user) : null;

    /// <summary>This machine's RAM and volumes now, with <paramref name="cpu"/> as its CPU load.</summary>
    public static Reading Here(double? cpu)
    {
        var total = (long)((MachineHealth.TotalPhysGb() ?? 0) * Gb);
        var free = (long)((MachineHealth.Ram()?.FreeGb ?? 0) * Gb);
        return new(total, free, cpu, DiskVolumes.Here());
    }

    private const double Gb = 1024.0 * 1024 * 1024;

    private SqlConnection Open()
    {
        var connection = new SqlConnection(connectTimeoutSeconds > 0
            ? new SqlConnectionStringBuilder(config.ConnectionString) { ConnectTimeout = connectTimeoutSeconds }.ConnectionString
            : config.ConnectionString);
        try
        {
            connection.Open();
            MeshSchema.Ensure(connection, config.ConnectionString);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Writes this machine's row; false (nothing written) while the shared schema is older than <see cref="SchemaVersion"/>.
    /// Throws <see cref="SqlException"/> when the shared database can't be reached.</summary>
    public bool Publish(Reading reading)
    {
        using var connection = Open();
        if (!MeshSchema.Has(config.ConnectionString, SchemaVersion)) return false;
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE dbo.mesh_resources SET measured_at = SYSUTCDATETIME(), ram_total = @t, ram_free = @f, cpu_percent = @c, volumes = @v
            WHERE machine = @m;
            IF @@ROWCOUNT = 0
            BEGIN TRY
                INSERT dbo.mesh_resources (machine, measured_at, ram_total, ram_free, cpu_percent, volumes)
                VALUES (@m, SYSUTCDATETIME(), @t, @f, @c, @v);
            END TRY
            BEGIN CATCH
                IF ERROR_NUMBER() NOT IN (2601, 2627) THROW;
            END CATCH;
            """;
        command.Parameters.AddWithValue("@m", config.Machine);
        command.Parameters.AddWithValue("@t", reading.RamTotal);
        command.Parameters.AddWithValue("@f", reading.RamFree);
        command.Parameters.AddWithValue("@c", (object?)reading.CpuPercent ?? DBNull.Value);
        command.Parameters.AddWithValue("@v", JsonSerializer.Serialize(reading.Volumes));
        command.ExecuteNonQuery();
        return true;
    }

    /// <summary>Every machine's row, by name; empty while the shared schema is older than <see cref="SchemaVersion"/>.</summary>
    public IReadOnlyList<Row> Read()
    {
        using var connection = Open();
        if (!MeshSchema.Has(config.ConnectionString, SchemaVersion)) return [];
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT machine, measured_at, DATEDIFF(SECOND, measured_at, SYSUTCDATETIME()), ram_total, ram_free, cpu_percent, volumes
            FROM dbo.mesh_resources ORDER BY machine;
            """;
        var rows = new List<Row>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            rows.Add(new(reader.GetString(0), DateTime.SpecifyKind(reader.GetDateTime(1), DateTimeKind.Utc), Math.Max(0, reader.GetInt32(2)),
                reader.GetInt64(3), reader.GetInt64(4), reader.IsDBNull(5) ? null : reader.GetDouble(5), Volumes(reader.GetString(6))));
        return rows;
    }

    /// <summary>A row's volumes JSON; empty when it can't be read.</summary>
    public static IReadOnlyList<DiskVolumes.Volume> Volumes(string json)
    {
        try { return JsonSerializer.Deserialize<List<DiskVolumes.Volume>>(json) ?? []; }
        catch (JsonException) { return []; }
    }

    /// <summary>The daemon's side: every <c>MeshResourcePublishSeconds</c> (Vault) a background task measures this machine and
    /// publishes its row, so the tick never waits on the shared database. The CPU load is over the time since the last pass. A schema
    /// older than v7 or an unreachable database writes nothing, quietly, and the next pass tries again.</summary>
    public sealed class Keeper(Func<OrchestratorSettings, Func<Reading, bool>?>? publisherFor = null,
        Func<double?, Reading>? here = null, Func<CpuTimes?>? cpuNow = null)
    {
        private Task? pass;
        private DateTime last = DateTime.MinValue;
        private CpuTimes? cpuBefore;

        /// <summary>Starts a pass when one is due and none is running. Never waits on the shared database.</summary>
        public void Tick(OrchestratorSettings settings, DateTime nowUtc)
        {
            if ((pass is null || pass.IsCompleted) && nowUtc - last >= TimeSpan.FromSeconds(Math.Max(1, settings.MeshResourcePublishSeconds))
                && (publisherFor ?? Default)(settings) is { } publish)
            {
                last = nowUtc;
                pass = Task.Run(() => Pass(publish));
            }
        }

        /// <summary>Waits for a running pass (tests and shutdown).</summary>
        public void Wait() => pass?.Wait();

        /// <summary>One pass, run synchronously.</summary>
        public void Pass(Func<Reading, bool> publish)
        {
            var now = (cpuNow ?? CpuNow)();
            var cpu = cpuBefore is { } before && now is { } after ? CpuPercent(before, after) : null;
            cpuBefore = now;
            try { publish((here ?? Here)(cpu)); }
            catch (Exception ex) when (ex is SqlException or InvalidOperationException or IOException or UnauthorizedAccessException) { }
        }

        private static Func<Reading, bool>? Default(OrchestratorSettings settings) => For(settings) is { } mesh ? mesh.Publish : null;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemTimes(out long idle, out long kernel, out long user);
}
