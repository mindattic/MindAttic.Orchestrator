using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// The pushes GitHub's webhook reported, as rows in the shared mesh database (M.ORCH-T3436, after M.ORCH-T3360): one
/// <c>mesh_repo_pushes</c> row per event (its id GitHub's delivery id), written by the node whose gateway took the delivery
/// (<c>machine</c>, the owner trigger's key: a machine writes only its own rows, <see cref="MeshOwners"/>). The repo-push catch-up
/// (<see cref="RepoPushFanOut"/>) reads each repo and branch's newest row besides the peers' repo-heads, so a node that was offline
/// while the poke went out, and whose peers are offline now too, still finds the push. On a shared database older than
/// <see cref="SchemaVersion"/> nothing is written or read.
/// A spoke asks its hub for both, no SQL opened (M.ORCH-T5713). There a kept node reads only its keeper's org's repos' pushes and records
/// none: the owner's machines pull on a recorded push, and one dated later than the real ones would hide them.
/// </summary>
public sealed class MeshRepoPushes(MeshConfig config, int connectTimeoutSeconds = 0)
{
    /// <summary>The schema version that has <c>mesh_repo_pushes</c>.</summary>
    public const int SchemaVersion = 14;

    /// <summary>How far back the catch-up reads: a branch with no webhook push in this long has nothing here to catch up on.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromDays(30);

    /// <summary>The hub's store on a spoke, which both the write and the read then go through, no SQL opened (M.ORCH-T5713); null for
    /// this machine's own SQL.</summary>
    internal IMeshStore? Hub { get; init; }

    /// <summary>Whose machine this is, asked before a spoke records a push.</summary>
    internal Func<NodeOwnership> Ownership { get; init; } = NodeOwnership.Here;

    /// <summary>Built from this machine's mesh config, through the hub on a spoke; null when it isn't in a mesh.</summary>
    public static MeshRepoPushes? For(OrchestratorSettings settings, MeshConfig? config = null) =>
        (config ?? MeshConfig.Load()) is { } c ? new MeshRepoPushes(c, settings.MeshConnectTimeoutSeconds) { Hub = c.Store(settings) as HubMeshStore } : null;

    internal const string Schema = """
        IF OBJECT_ID(N'dbo.mesh_repo_pushes') IS NULL
            CREATE TABLE dbo.mesh_repo_pushes (
                event_id UNIQUEIDENTIFIER NOT NULL,
                repo NVARCHAR(256) NOT NULL,
                branch NVARCHAR(256) NOT NULL,
                before_sha NVARCHAR(64) NOT NULL,
                after_sha NVARCHAR(64) NOT NULL,
                source NVARCHAR(32) NOT NULL,
                source_node NVARCHAR(128) NULL,
                source_login NVARCHAR(256) NULL,
                pushed_at DATETIME2 NOT NULL,
                machine NVARCHAR(128) NOT NULL,
                CONSTRAINT PK_mesh_repo_pushes PRIMARY KEY (event_id));
        IF OBJECT_ID(N'dbo.mesh_repo_pushes') IS NOT NULL
                AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_mesh_repo_pushes_branch' AND object_id = OBJECT_ID(N'dbo.mesh_repo_pushes'))
            CREATE INDEX IX_mesh_repo_pushes_branch ON dbo.mesh_repo_pushes (repo, branch, pushed_at DESC);
        """;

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

    /// <summary>Writes <paramref name="e"/> as this machine's row; a repeat of an event id already there is a no-op. False (nothing
    /// written) while the shared schema is older than <see cref="SchemaVersion"/>. Throws <see cref="SqlException"/> when the shared
    /// database can't be reached, and on a spoke <see cref="MeshStoreException"/> when the hub refuses it or can't answer.</summary>
    public bool Record(RepoPushedEvent e)
    {
        if (Hub is { } hub)
        {
            if (Ownership().Refusal("repo pushes recorded from it, since the owner's machines pull on them") is { } why) throw new MeshStoreException(MeshStoreException.Refused, why);
            return MeshDatabases.AskHub(() => hub.PushRecordAsync(Guid.NewGuid().ToString(), e));
        }
        using var connection = Open();
        if (!MeshSchema.Has(config.ConnectionString, SchemaVersion)) return false;
        using var command = connection.CreateCommand();
        command.CommandText = """
            IF NOT EXISTS (SELECT 1 FROM dbo.mesh_repo_pushes WHERE event_id = @id)
            BEGIN TRY
                INSERT dbo.mesh_repo_pushes (event_id, repo, branch, before_sha, after_sha, source, source_node, source_login, pushed_at, machine)
                VALUES (@id, @r, @b, @before, @after, @s, @n, @l, @at, @m);
            END TRY
            BEGIN CATCH
                IF ERROR_NUMBER() NOT IN (2601, 2627) THROW;
            END CATCH;
            """;
        command.Parameters.AddWithValue("@id", e.EventId);
        command.Parameters.AddWithValue("@r", e.Repo);
        command.Parameters.AddWithValue("@b", e.Branch);
        command.Parameters.AddWithValue("@before", e.Before);
        command.Parameters.AddWithValue("@after", e.After);
        command.Parameters.AddWithValue("@s", e.Source.Kind);
        command.Parameters.AddWithValue("@n", (object?)e.Source.Node ?? DBNull.Value);
        command.Parameters.AddWithValue("@l", (object?)e.Source.Login ?? DBNull.Value);
        command.Parameters.AddWithValue("@at", e.PushedUtc);
        command.Parameters.AddWithValue("@m", config.Machine);
        command.ExecuteNonQuery();
        return true;
    }

    /// <summary>Each repo and branch's newest recorded push within <see cref="Window"/>, any machine's; a row that isn't a valid
    /// event is skipped. Empty while the shared schema is older than <see cref="SchemaVersion"/>. On a kept node only those of its
    /// keeper's org's repos.</summary>
    public IReadOnlyList<RepoPushedEvent> Latest()
    {
        if (Hub is { } hub) return MeshDatabases.AskHub(() => hub.PushesAsync());
        using var connection = Open();
        if (!MeshSchema.Has(config.ConnectionString, SchemaVersion)) return [];
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT event_id, repo, branch, before_sha, after_sha, source, source_node, source_login, pushed_at
            FROM (SELECT *, ROW_NUMBER() OVER (PARTITION BY repo, branch ORDER BY pushed_at DESC, event_id) AS n
                  FROM dbo.mesh_repo_pushes WHERE pushed_at >= @since) p
            WHERE n = 1;
            """;
        command.Parameters.AddWithValue("@since", DateTime.UtcNow - Window);
        var rows = new List<RepoPushedEvent>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var e = new RepoPushedEvent(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                new RepoPushSource(reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetString(7)),
                DateTime.SpecifyKind(reader.GetDateTime(8), DateTimeKind.Utc));
            if (e.IsValid) rows.Add(e);
        }
        return rows;
    }
}
