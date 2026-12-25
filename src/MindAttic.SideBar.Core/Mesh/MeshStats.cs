using System.Text.Json;
using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Activity;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// Each mesh machine's Resources reading (M.ORCH-T2615): one <c>mesh_machine_stats</c> row per machine with its local drives (letter,
/// free, size, label, as JSON) and its RAM in use and installed, stamped by the database's clock. The daemon publishes its own row;
/// every dashboard reads them all into each other machine's Resources panel. A machine writes only its own row (<see cref="MeshOwners"/>).
/// On a shared database older than <see cref="SchemaVersion"/> nothing is published or read, and <see cref="MeshSchema.Behind"/> says so.
/// </summary>
public sealed class MeshStats(MeshConfig config, int connectTimeoutSeconds = 0)
{
    /// <summary>The schema version that has <c>mesh_machine_stats</c>.</summary>
    public const int SchemaVersion = 2;

    /// <summary>One local drive (fixed or removable): its letter ("C:"), free and total bytes, and its volume label.</summary>
    public sealed record Drive(string Letter, long Free, long Size, string? Label);

    /// <summary>One machine's reading and how many seconds ago (the database's clock) it published it.</summary>
    public sealed record Row(string Machine, IReadOnlyList<Drive> Drives, long RamUsed, long RamTotal, int AgeSeconds);

    public string Machine => config.Machine;

    /// <summary>Why the shared schema is behind this build, or null (<see cref="MeshSchema.Behind"/>); a spoke asks its hub, whose
    /// version it notes, until that is current.</summary>
    internal string? Behind()
    {
        if (Hub is { } hub) MeshSchema.EnsureHub(hub, config.ConnectionString);
        return MeshSchema.Behind(config.ConnectionString);
    }

    /// <summary>The hub's store on a spoke, which every read and write then goes through, no SQL opened (M.ORCH-T5605); null for this
    /// machine's own SQL.</summary>
    internal IMeshStore? Hub { get; init; }

    /// <summary>Built from this machine's mesh config, through the hub on a spoke; null when it isn't in a mesh.</summary>
    public static MeshStats? For(OrchestratorSettings settings, MeshConfig? config = null) =>
        (config ?? MeshConfig.Load()) is { } c ? new MeshStats(c, settings.MeshConnectTimeoutSeconds)
            { Hub = c.Store(settings) as HubMeshStore } : null;

    internal const string Schema = """
        IF OBJECT_ID(N'dbo.mesh_machine_stats') IS NULL
            CREATE TABLE dbo.mesh_machine_stats (
                machine NVARCHAR(128) NOT NULL PRIMARY KEY,
                drives NVARCHAR(MAX) NOT NULL,
                ram_used BIGINT NOT NULL,
                ram_total BIGINT NOT NULL,
                updated_at DATETIME2 NOT NULL);
        """;

    private const double Gb = 1024.0 * 1024 * 1024;

    /// <summary>This machine's reading: every ready local drive (fixed or removable, M.ORCH-T2687) and its RAM, as the local Resources panel reads them.</summary>
    public static (IReadOnlyList<Drive> Drives, long RamUsed, long RamTotal) Here()
    {
        var drives = new List<Drive>();
        foreach (var root in DiskWatch.LocalRoots())
        {
            try
            {
                var d = new DriveInfo(root);
                drives.Add(new(root.TrimEnd('\\', '/'), d.AvailableFreeSpace, d.TotalSize, string.IsNullOrWhiteSpace(d.VolumeLabel) ? null : d.VolumeLabel));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        var total = (long)((MachineHealth.TotalPhysGb() ?? 0) * Gb);
        var used = (long)(total * (MachineHealth.RamUtilizationPercent() ?? 0) / 100.0);
        return (drives, used, total);
    }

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
    public bool Publish(IReadOnlyList<Drive> drives, long ramUsed, long ramTotal)
    {
        if (Hub is { } hub) return MeshDatabases.AskHub(() => hub.StatsPublishAsync(Guid.NewGuid().ToString(), drives, ramUsed, ramTotal));
        using var connection = Open();
        if (!MeshSchema.Has(config.ConnectionString, SchemaVersion)) return false;
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE dbo.mesh_machine_stats SET drives = @d, ram_used = @u, ram_total = @t, updated_at = SYSUTCDATETIME() WHERE machine = @m;
            IF @@ROWCOUNT = 0
            BEGIN TRY
                INSERT dbo.mesh_machine_stats (machine, drives, ram_used, ram_total, updated_at) VALUES (@m, @d, @u, @t, SYSUTCDATETIME());
            END TRY
            BEGIN CATCH
                IF ERROR_NUMBER() NOT IN (2601, 2627) THROW;
            END CATCH;
            """;
        command.Parameters.AddWithValue("@m", config.Machine);
        command.Parameters.AddWithValue("@d", JsonSerializer.Serialize(drives));
        command.Parameters.AddWithValue("@u", ramUsed);
        command.Parameters.AddWithValue("@t", ramTotal);
        command.ExecuteNonQuery();
        return true;
    }

    /// <summary>Every machine's row, by name; empty while the shared schema is older than <see cref="SchemaVersion"/>.</summary>
    public IReadOnlyList<Row> Read()
    {
        if (Hub is { } hub) return MeshDatabases.AskHub(() => hub.StatsAsync());
        using var connection = Open();
        if (!MeshSchema.Has(config.ConnectionString, SchemaVersion)) return [];
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT machine, drives, ram_used, ram_total, DATEDIFF(SECOND, updated_at, SYSUTCDATETIME())
            FROM dbo.mesh_machine_stats ORDER BY machine;
            """;
        var rows = new List<Row>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            rows.Add(new(reader.GetString(0), Drives(reader.GetString(1)), reader.GetInt64(2), reader.GetInt64(3), Math.Max(0, reader.GetInt32(4))));
        return rows;
    }

    /// <summary>A row's drives JSON; empty when it can't be read.</summary>
    public static IReadOnlyList<Drive> Drives(string json)
    {
        try { return JsonSerializer.Deserialize<List<Drive>>(json) ?? []; }
        catch (JsonException) { return []; }
    }

    /// <summary>The daemon's side: every <c>MeshDashboardReadSeconds</c> (Vault) a background task publishes this machine's reading,
    /// so the tick never waits on the shared database. An unreachable database is left to the lease pass to report; a shared schema
    /// that's behind is said once, as <see cref="MeshSchema.UpdateNotice"/>.</summary>
    public sealed class Keeper(Func<OrchestratorSettings, MeshStats?>? meshFor = null,
        Func<(IReadOnlyList<Drive> Drives, long RamUsed, long RamTotal)>? here = null)
    {
        private readonly object gate = new();
        private readonly List<(bool, string)> pending = [];
        private Task? pass;
        private DateTime last = DateTime.MinValue;
        private string? said;

        /// <summary>Starts a publish when one is due and none is running, and hands back the lines finished ones left. Never waits on
        /// the shared database.</summary>
        public IReadOnlyList<(bool Warn, string Line)> Tick(OrchestratorSettings settings, DateTime nowUtc)
        {
            if ((meshFor ?? (s => For(s)))(settings) is { } mesh && (pass is null || pass.IsCompleted)
                && nowUtc - last >= TimeSpan.FromSeconds(Math.Max(1, settings.MeshDashboardReadSeconds)))
            {
                last = nowUtc;
                pass = Task.Run(() => Pass(mesh));
            }
            lock (gate)
            {
                var lines = pending.ToList();
                pending.Clear();
                return lines;
            }
        }

        /// <summary>Waits for a running publish (tests and shutdown).</summary>
        public void Wait() => pass?.Wait();

        /// <summary>One publish, run synchronously.</summary>
        public void Pass(MeshStats mesh)
        {
            try
            {
                var (drives, used, total) = (here ?? Here)();
                var published = mesh.Publish(drives, used, total);
                var behind = mesh.Behind();
                if (behind == said) return;
                said = behind;
                if (behind is not null) lock (gate) pending.Add((true, $"mesh: {behind}; " + (published
                    ? "repo and ticket pins (M.ORCH-T2624) aren't set or enforced until then"
                    : "this machine's name, Resources and pins aren't shared until then")));
            }
            catch (Exception ex) when (ex is SqlException or InvalidOperationException or IOException or UnauthorizedAccessException) { }
        }
    }
}
