using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Activity;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// Each mesh node's own resources (M.ORCH-T2771): one <c>mesh_resources</c> row per machine with its RAM (total and free), CPU load
/// and physical volumes (<see cref="DiskVolumes"/>: a letter mapped onto a folder is an alias of its volume, never a drive of its own),
/// measured by that machine and stamped by the database's clock. A machine writes only its own row (<see cref="MeshOwners"/>); every
/// dashboard shows each node's figures from its row. On a shared database older than <see cref="SchemaVersion"/> nothing is
/// published or read. From <see cref="AdmissionSchemaVersion"/> (M.ORCH-T3138) the row also carries the node's commit charge
/// (percent and limit), its kernel handles and its <see cref="NodeAdmission"/> level and fits count, all nullable: an older
/// database, or a node that couldn't judge itself, reads them as null.
/// </summary>
public sealed partial class MeshResources(MeshConfig config, int connectTimeoutSeconds = 0)
{
    /// <summary>The schema version that has <c>mesh_resources</c>.</summary>
    public const int SchemaVersion = 7;

    /// <summary>The schema version whose <c>mesh_resources</c> has the commit, handle and admission columns (M.ORCH-T3138).</summary>
    public const int AdmissionSchemaVersion = 12;

    /// <summary>One machine's reading: when it measured it (the database's clock, UTC) and how many seconds ago that was.
    /// <see cref="CpuPercent"/> is null on a node's first reading. The commit, handle and admission figures (schema v12) are null on
    /// an older database or when that node couldn't read them; <see cref="CommitLimit"/> is in bytes.</summary>
    public sealed record Row(string Machine, DateTime MeasuredUtc, int AgeSeconds, long RamTotal, long RamFree, double? CpuPercent,
        IReadOnlyList<DiskVolumes.Volume> Volumes, double? CommitPercent = null, long? CommitLimit = null, long? Handles = null,
        MemoryLevel? AdmissionLevel = null, int? AdmissionFits = null);

    /// <summary>A reading before it's published.</summary>
    public sealed record Reading(long RamTotal, long RamFree, double? CpuPercent, IReadOnlyList<DiskVolumes.Volume> Volumes,
        double? CommitPercent = null, long? CommitLimit = null, long? Handles = null, MemoryLevel? AdmissionLevel = null,
        int? AdmissionFits = null)
    {
        /// <summary>This reading with <paramref name="verdict"/>'s commit, handles, level and fits (unknown figures as null);
        /// unchanged when there's no verdict.</summary>
        public Reading With(NodeVerdict? verdict) => verdict is not { } v ? this : this with
        {
            CommitPercent = v.Reading.CommitLimitGb > 0 ? v.Reading.CommitPercent : null,
            CommitLimit = v.Reading.CommitLimitGb > 0 ? (long)(v.Reading.CommitLimitGb * Gb) : null,
            Handles = v.Reading.Handles > 0 ? v.Reading.Handles : null,
            AdmissionLevel = v.Level,
            AdmissionFits = v.Fits,
        };
    }

    public string Machine => config.Machine;

    /// <summary>The hub's store on a spoke, which every read and write then goes through, no SQL opened (M.ORCH-T5605); null for this
    /// machine's own SQL.</summary>
    internal IMeshStore? Hub { get; init; }

    /// <summary>Built from this machine's mesh config, through the hub on a spoke; null when it isn't in a mesh.</summary>
    public static MeshResources? For(OrchestratorSettings settings, MeshConfig? config = null) =>
        (config ?? MeshConfig.Load()) is { } c ? new MeshResources(c, settings.MeshConnectTimeoutSeconds)
            { Hub = c.Store(settings) as HubMeshStore } : null;

    /// <summary>A read of every other machine's row (M.ORCH-T3142), for a held node's <c>next</c> to name a peer with room; null when
    /// this machine isn't in a mesh. The read returns nothing when the shared database, or a spoke's hub, can't be reached.</summary>
    public static Func<IReadOnlyList<Row>>? PeersFor(OrchestratorSettings settings, MeshConfig? config = null) =>
        For(settings, config) is { } mesh ? () =>
        {
            try { return [.. mesh.Read().Where(r => !string.Equals(r.Machine, mesh.Machine, StringComparison.OrdinalIgnoreCase))]; }
            catch (Exception ex) when (ex is SqlException or InvalidOperationException or MeshStoreException) { return []; }
        } : null;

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

    /// <summary>Schema v12 (M.ORCH-T3138): the commit, handle and admission columns, every one nullable, so an older build's
    /// publish and read keep working on it.</summary>
    internal const string AdmissionSchema = """
        IF COL_LENGTH(N'dbo.mesh_resources', N'commit_percent') IS NULL
            ALTER TABLE dbo.mesh_resources ADD commit_percent FLOAT NULL, commit_limit BIGINT NULL, handles BIGINT NULL,
                admission_level NVARCHAR(16) NULL, admission_fits INT NULL;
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
    public static CpuTimes? CpuNow() =>
        MindAttic.SideBar.Platform.Machine.MachineReadings.Current.Cpu() is { } c ? new(c.Idle, c.Kernel, c.User) : null; // M.ORCH-T3955

    /// <summary>This machine's RAM and volumes as machine care last read them (measured now when it hasn't lately), with <paramref name="cpu"/> as its CPU load.</summary>
    public static Reading Here(double? cpu)
    {
        var ram = MachineCareReadings.RamNow();
        return new((long)((ram?.TotalGb ?? 0) * Gb), (long)((ram?.FreeGb ?? 0) * Gb), cpu, MachineCareReadings.VolumesNow());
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
            config.StampCaller(connection);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Writes this machine's row; false (nothing written) while the shared schema is older than <see cref="SchemaVersion"/>.
    /// Throws <see cref="SqlException"/> when the shared database can't be reached, and on a spoke <see cref="MeshStoreException"/>
    /// when the hub refuses it or can't answer.</summary>
    public bool Publish(Reading reading)
    {
        if (Hub is { } hub) return MeshDatabases.AskHub(() => hub.ResourcesPublishAsync(Guid.NewGuid().ToString(), reading));
        using var connection = Open();
        if (!MeshSchema.Has(config.ConnectionString, SchemaVersion)) return false;
        var admission = MeshSchema.Has(config.ConnectionString, AdmissionSchemaVersion);
        using var command = connection.CreateCommand();
        command.CommandText = PublishSql(admission);
        command.Parameters.AddWithValue("@m", config.Machine);
        command.Parameters.AddWithValue("@t", reading.RamTotal);
        command.Parameters.AddWithValue("@f", reading.RamFree);
        command.Parameters.AddWithValue("@c", (object?)reading.CpuPercent ?? DBNull.Value);
        command.Parameters.AddWithValue("@v", JsonSerializer.Serialize(reading.Volumes));
        if (admission)
        {
            command.Parameters.AddWithValue("@cp", (object?)reading.CommitPercent ?? DBNull.Value);
            command.Parameters.AddWithValue("@cl", (object?)reading.CommitLimit ?? DBNull.Value);
            command.Parameters.AddWithValue("@h", (object?)reading.Handles ?? DBNull.Value);
            command.Parameters.AddWithValue("@al", (object?)reading.AdmissionLevel?.ToString() ?? DBNull.Value);
            command.Parameters.AddWithValue("@af", (object?)reading.AdmissionFits ?? DBNull.Value);
        }
        command.ExecuteNonQuery();
        return true;
    }

    /// <summary>The upsert of this machine's row; with <paramref name="admission"/> (schema v12) it also writes the commit, handle
    /// and admission columns.</summary>
    internal static string PublishSql(bool admission)
    {
        var set = admission ? ", commit_percent = @cp, commit_limit = @cl, handles = @h, admission_level = @al, admission_fits = @af" : "";
        var columns = admission ? ", commit_percent, commit_limit, handles, admission_level, admission_fits" : "";
        var values = admission ? ", @cp, @cl, @h, @al, @af" : "";
        return $"""
            UPDATE dbo.mesh_resources SET measured_at = SYSUTCDATETIME(), ram_total = @t, ram_free = @f, cpu_percent = @c, volumes = @v{set}
            WHERE machine = @m;
            IF @@ROWCOUNT = 0
            BEGIN TRY
                INSERT dbo.mesh_resources (machine, measured_at, ram_total, ram_free, cpu_percent, volumes{columns})
                VALUES (@m, SYSUTCDATETIME(), @t, @f, @c, @v{values});
            END TRY
            BEGIN CATCH
                IF ERROR_NUMBER() NOT IN (2601, 2627) THROW;
            END CATCH;
            """;
    }

    /// <summary>Every machine's row, by name; empty while the shared schema is older than <see cref="SchemaVersion"/>.</summary>
    public IReadOnlyList<Row> Read()
    {
        if (Hub is { } hub) return MeshDatabases.AskHub(() => hub.ResourcesAsync());
        using var connection = Open();
        if (!MeshSchema.Has(config.ConnectionString, SchemaVersion)) return [];
        using var command = connection.CreateCommand();
        command.CommandText = ReadSql(MeshSchema.Has(config.ConnectionString, AdmissionSchemaVersion));
        var rows = new List<Row>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) rows.Add(RowOf(reader));
        return rows;
    }

    /// <summary>The query for every row; with <paramref name="admission"/> (schema v12) it also selects the commit, handle and
    /// admission columns, after the seven older ones.</summary>
    internal static string ReadSql(bool admission) => $"""
        SELECT machine, measured_at, DATEDIFF(SECOND, measured_at, SYSUTCDATETIME()), ram_total, ram_free, cpu_percent, volumes{(admission
            ? ", commit_percent, commit_limit, handles, admission_level, admission_fits" : "")}
        FROM dbo.mesh_resources ORDER BY machine;
        """;

    /// <summary>One row as <see cref="ReadSql"/> selects it. A record with only the seven older columns (a database older than
    /// v12) reads the commit, handle and admission figures as null, as does a NULL in any of them or a level this build
    /// doesn't know.</summary>
    public static Row RowOf(System.Data.IDataRecord r)
    {
        var admission = r.FieldCount >= 12;
        double? D(int i) => admission && !r.IsDBNull(i) ? Convert.ToDouble(r.GetValue(i), System.Globalization.CultureInfo.InvariantCulture) : null;
        long? L(int i) => admission && !r.IsDBNull(i) ? Convert.ToInt64(r.GetValue(i), System.Globalization.CultureInfo.InvariantCulture) : null;
        MemoryLevel? level = admission && !r.IsDBNull(10) && Enum.TryParse<MemoryLevel>(r.GetString(10), ignoreCase: true, out var parsed)
            && Enum.IsDefined(parsed) ? parsed : null;
        return new(r.GetString(0), DateTime.SpecifyKind(r.GetDateTime(1), DateTimeKind.Utc), Math.Max(0, r.GetInt32(2)),
            r.GetInt64(3), r.GetInt64(4), r.IsDBNull(5) ? null : r.GetDouble(5), Volumes(r.GetString(6)),
            D(7), L(8), L(9), level, L(11) is { } fits ? (int)fits : null);
    }

    /// <summary>A row's volumes JSON; empty when it can't be read.</summary>
    public static IReadOnlyList<DiskVolumes.Volume> Volumes(string json)
    {
        try { return JsonSerializer.Deserialize<List<DiskVolumes.Volume>>(json) ?? []; }
        catch (JsonException) { return []; }
    }

    /// <summary>The daemon's side: every <c>MeshResourcePublishSeconds</c> (Vault) a background task measures this machine and
    /// publishes its row, so the tick never waits on the shared database. The CPU load is over the time since the last pass. A schema
    /// older than v7 or an unreachable database writes nothing, quietly, and the next pass tries again. Each pass also judges the node
    /// (<see cref="NodeAdmission.Now"/>, M.ORCH-T3138) and publishes its commit, handles, level and fits with the reading.</summary>
    public sealed class Keeper(Func<OrchestratorSettings, Func<Reading, bool>?>? publisherFor = null,
        Func<double?, Reading>? here = null, Func<CpuTimes?>? cpuNow = null, Func<OrchestratorSettings, NodeVerdict?>? verdictFor = null)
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
                pass = Task.Run(() => Pass(publish, settings));
            }
        }

        /// <summary>Waits for a running pass (tests and shutdown).</summary>
        public void Wait() => pass?.Wait();

        /// <summary>One pass, run synchronously; with <paramref name="settings"/> the reading carries the node's admission verdict.</summary>
        public void Pass(Func<Reading, bool> publish, OrchestratorSettings? settings = null)
        {
            var now = (cpuNow ?? CpuNow)();
            var cpu = cpuBefore is { } before && now is { } after ? CpuPercent(before, after) : null;
            cpuBefore = now;
            try { publish((here ?? Here)(cpu).With(settings is null ? null : (verdictFor ?? NodeAdmission.Now)(settings))); }
            catch (Exception ex) when (ex is SqlException or InvalidOperationException or IOException or UnauthorizedAccessException) { }
        }

        /// <summary>Writes the reading to this machine's <see cref="Transport.CapacityBook"/> first (M.ORCH-T3800), for the Gateway to
        /// publish over its links even when the shared database can't be reached, then publishes the row.</summary>
        private static Func<Reading, bool>? Default(OrchestratorSettings settings) => For(settings) is { } mesh ? reading =>
        {
            try { Transport.CapacityBook.Default.WriteSelf(Transport.CapacityReading.Of(mesh.Machine, reading, settings.MeshResourcePublishSeconds, DateTime.UtcNow)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return mesh.Publish(reading);
        } : null;
    }

}
