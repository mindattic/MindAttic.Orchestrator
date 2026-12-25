using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// Each mesh machine's build of each core app (M.ORCH-T2736, part of M.ORCH-T2735's synchronized deploy): one <c>mesh_builds</c>
/// row per machine and app holding the commit it runs, its display label (the Orchestrator's <c>vN</c>), whether it was built
/// from a dirty tree and when it was published, as the app's <c>.publish.json</c> says, stamped by the database's clock when
/// reported. "Same build" is the commit hash; the label is never compared. <see cref="Targets"/> and <see cref="Behind"/> are the
/// one rule every caller (doctor, dashboard, catch-up) shares. A machine writes only its own rows (<see cref="MeshOwners"/>).
/// On a shared database older than <see cref="SchemaVersion"/> nothing is reported or read.
/// </summary>
public sealed class MeshBuilds(MeshConfig config, int connectTimeoutSeconds = 0)
{
    /// <summary>The schema version that has <c>mesh_builds</c>.</summary>
    public const int SchemaVersion = 6;

    /// <summary>One machine's build of one app. Times are UTC; <see cref="ReportedUtc"/> is the database's clock.</summary>
    public sealed record Row(string Machine, string App, string Commit, string? VersionLabel, bool Dirty, DateTime? PublishedUtc, DateTime ReportedUtc);

    public string Machine => config.Machine;

    /// <summary>The hub's store on a spoke, which every read and write then goes through, no SQL opened (M.ORCH-T5604); null for this
    /// machine's own SQL.</summary>
    internal IMeshStore? Hub { get; init; }

    /// <summary>Built from this machine's mesh config, through the hub on a spoke; null when it isn't in a mesh.</summary>
    public static MeshBuilds? For(OrchestratorSettings settings, MeshConfig? config = null) =>
        (config ?? MeshConfig.Load()) is { } c ? new MeshBuilds(c, settings.MeshConnectTimeoutSeconds)
            { Hub = c.Store(settings) as HubMeshStore } : null;

    internal const string Schema = """
        IF OBJECT_ID(N'dbo.mesh_builds') IS NULL
            CREATE TABLE dbo.mesh_builds (
                machine NVARCHAR(128) NOT NULL,
                app NVARCHAR(128) NOT NULL,
                commit_sha NVARCHAR(64) NOT NULL,
                version_label NVARCHAR(64) NULL,
                dirty BIT NOT NULL,
                published_at DATETIME2 NULL,
                reported_at DATETIME2 NOT NULL,
                CONSTRAINT PK_mesh_builds PRIMARY KEY (machine, app));
        """;

    /// <summary>Each app's mesh target: among <paramref name="rows"/>, the non-dirty build with the newest publish time (a dirty
    /// build is never a target, since no other node can build an uncommitted tree), keyed by <see cref="MeshBuildReport.CoreApp"/>, so an older
    /// node's row under this repo's earlier name counts as this repo's. An app whose every build is dirty has none.</summary>
    public static IReadOnlyDictionary<string, Row> Targets(IEnumerable<Row> rows) =>
        rows.Where(r => !r.Dirty && !string.IsNullOrWhiteSpace(r.Commit))
            .GroupBy(r => MeshBuildReport.CoreApp(r.App), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(r => r.PublishedUtc ?? DateTime.MinValue).ThenByDescending(r => r.ReportedUtc).First(),
                StringComparer.OrdinalIgnoreCase);

    /// <summary>The rows whose commit isn't their app's target (<see cref="Targets"/>). A machine with no row for an app isn't behind
    /// on it, and neither is anyone on an app with no target.</summary>
    public static IReadOnlyList<Row> Behind(IEnumerable<Row> rows)
    {
        var all = rows.ToList();
        var targets = Targets(all);
        return [.. all.Where(r => targets.TryGetValue(MeshBuildReport.CoreApp(r.App), out var t) && !string.Equals(r.Commit, t.Commit, StringComparison.OrdinalIgnoreCase))];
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

    /// <summary>Writes or refreshes this machine's row for <paramref name="app"/>; false (nothing written) while the shared schema is
    /// older than <see cref="SchemaVersion"/>. Throws <see cref="SqlException"/> when the shared database can't be reached,
    /// and on a spoke <see cref="MeshStoreException"/> when the hub refuses it or can't answer.</summary>
    public bool Report(string app, string commit, string? label, bool dirty, DateTime? publishedAt)
    {
        if (Hub is { } hub) return MeshDatabases.AskHub(() => hub.BuildReportAsync(Guid.NewGuid().ToString(), app, commit, label, dirty, publishedAt));
        using var connection = Open();
        if (!MeshSchema.Has(config.ConnectionString, SchemaVersion)) return false;
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE dbo.mesh_builds SET commit_sha = @c, version_label = @l, dirty = @d, published_at = @p, reported_at = SYSUTCDATETIME()
            WHERE machine = @m AND app = @a;
            IF @@ROWCOUNT = 0
            BEGIN TRY
                INSERT dbo.mesh_builds (machine, app, commit_sha, version_label, dirty, published_at, reported_at)
                VALUES (@m, @a, @c, @l, @d, @p, SYSUTCDATETIME());
            END TRY
            BEGIN CATCH
                IF ERROR_NUMBER() NOT IN (2601, 2627) THROW;
            END CATCH;
            """;
        command.Parameters.AddWithValue("@m", config.Machine);
        command.Parameters.AddWithValue("@a", app);
        command.Parameters.AddWithValue("@c", commit);
        command.Parameters.AddWithValue("@l", (object?)label ?? DBNull.Value);
        command.Parameters.AddWithValue("@d", dirty);
        command.Parameters.AddWithValue("@p", (object?)publishedAt?.ToUniversalTime() ?? DBNull.Value);
        command.ExecuteNonQuery();
        return true;
    }

    /// <summary>Every machine's builds, by app and machine; empty while the shared schema is older than <see cref="SchemaVersion"/>.</summary>
    public IReadOnlyList<Row> List()
    {
        if (Hub is { } hub) return MeshDatabases.AskHub(() => hub.BuildsAsync());
        using var connection = Open();
        if (!MeshSchema.Has(config.ConnectionString, SchemaVersion)) return [];
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT machine, app, commit_sha, version_label, dirty, published_at, reported_at
            FROM dbo.mesh_builds ORDER BY app, machine;
            """;
        var rows = new List<Row>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            rows.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetBoolean(4),
                reader.IsDBNull(5) ? null : DateTime.SpecifyKind(reader.GetDateTime(5), DateTimeKind.Utc),
                DateTime.SpecifyKind(reader.GetDateTime(6), DateTimeKind.Utc)));
        return rows;
    }
}
