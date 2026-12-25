using Microsoft.Data.SqlClient;

namespace MindAttic.SideBar.Mesh;

/// <summary>What a finished hub store write answered (its JSON, null when it answered nothing), and the node and operation it was for.</summary>
public sealed record MeshHubAnswer(string NodeId, string Op, string? Answer);

/// <summary>Where the hub's Gateway keeps the answers of the writes that must outlive its restart.</summary>
public interface IMeshHubRequests
{
    /// <summary>What <paramref name="requestId"/> was answered within the keep time, or null.</summary>
    Task<MeshHubAnswer?> FindAsync(Guid requestId);

    /// <summary>Keeps <paramref name="answer"/> for <paramref name="requestId"/>, and drops every row past the keep time.</summary>
    Task KeepAsync(Guid requestId, MeshHubAnswer answer);
}

/// <summary>
/// The hub's request ids and their answers as <c>mesh_hub_requests</c> rows (M.ORCH-T5597, docs/contracts/HUB_STORE.md decision 4).
/// Only the hub's own Gateway writes here, as the server's administrator with no <see cref="MeshConfig.Caller"/>: a trigger refuses
/// every node's login, so none can plant another's answer. Ages are the database clock's. On a schema older than
/// <see cref="SchemaVersion"/> both calls throw <see cref="MeshSchemaException"/>, since a write whose answer can't be kept must not run.
/// </summary>
public sealed class MeshHubRequests(MeshConfig config, int keepMinutes) : IMeshHubRequests
{
    /// <summary>The schema version that has <c>mesh_hub_requests</c>.</summary>
    public const int SchemaVersion = 20;

    /// <summary>The table and its trigger; runs after <see cref="MeshOwners.Schema"/>, whose caller function the trigger asks.</summary>
    internal const string Schema = """
        IF OBJECT_ID(N'dbo.mesh_hub_requests') IS NULL
            CREATE TABLE dbo.mesh_hub_requests (
                request_id UNIQUEIDENTIFIER NOT NULL,
                node_id NVARCHAR(128) NOT NULL,
                op NVARCHAR(128) NOT NULL,
                answer NVARCHAR(MAX) NULL,
                at DATETIME2 NOT NULL CONSTRAINT DF_mesh_hub_requests_at DEFAULT SYSUTCDATETIME(),
                CONSTRAINT PK_mesh_hub_requests PRIMARY KEY (request_id));
        IF OBJECT_ID(N'dbo.mesh_hub_requests_owner') IS NULL
        BEGIN TRY EXEC(N'
            CREATE TRIGGER dbo.mesh_hub_requests_owner ON dbo.mesh_hub_requests AFTER INSERT, UPDATE, DELETE AS
            BEGIN
                SET NOCOUNT ON;
                IF dbo.mesh_caller_is_admin() = 1 RETURN;
                THROW 51000, N''only the hub itself writes its request ids'', 1;
            END'); END TRY
        BEGIN CATCH IF ERROR_NUMBER() <> 2714 THROW; END CATCH;
        """;

    public async Task<MeshHubAnswer?> FindAsync(Guid requestId)
    {
        await using var connection = Open();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT node_id, op, answer FROM dbo.mesh_hub_requests WHERE request_id = @id AND at >= DATEADD(MINUTE, -@keep, SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@id", requestId);
        command.Parameters.AddWithValue("@keep", keepMinutes);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        return await reader.ReadAsync().ConfigureAwait(false)
            ? new(reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)) : null;
    }

    public async Task KeepAsync(Guid requestId, MeshHubAnswer answer)
    {
        await using var connection = Open();
        await using var command = connection.CreateCommand();
        // The prune comes first, so an id used again after its keep time finds its old row gone.
        command.CommandText = """
            DELETE dbo.mesh_hub_requests WHERE at < DATEADD(MINUTE, -@keep, SYSUTCDATETIME());
            INSERT dbo.mesh_hub_requests (request_id, node_id, op, answer) VALUES (@id, @node, @op, @answer);
            """;
        command.Parameters.AddWithValue("@keep", keepMinutes);
        command.Parameters.AddWithValue("@id", requestId);
        command.Parameters.AddWithValue("@node", answer.NodeId);
        command.Parameters.AddWithValue("@op", answer.Op);
        command.Parameters.Add("@answer", System.Data.SqlDbType.NVarChar, -1).Value = (object?)answer.Answer ?? DBNull.Value;
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    /// <summary>Keeps <paramref name="answer"/> in the write's own transaction (M.ORCH-T5712), so the write and its answer are there
    /// together or not at all. An id already kept is <see cref="MeshStoreException.Unavailable"/>: the same request ran at the same time,
    /// this one is undone, and asked again it gets that one's answer.</summary>
    internal static void Keep(SqlConnection connection, SqlTransaction transaction, Guid requestId, MeshHubAnswer answer)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT dbo.mesh_hub_requests (request_id, node_id, op, answer) VALUES (@id, @node, @op, @answer);";
        command.Parameters.AddWithValue("@id", requestId);
        command.Parameters.AddWithValue("@node", answer.NodeId);
        command.Parameters.AddWithValue("@op", answer.Op);
        command.Parameters.Add("@answer", System.Data.SqlDbType.NVarChar, -1).Value = (object?)answer.Answer ?? DBNull.Value;
        try { command.ExecuteNonQuery(); }
        catch (SqlException e) when (e.Number is 2627 or 2601)
        {
            throw new MeshStoreException(MeshStoreException.Unavailable, "the same request is being answered; ask again");
        }
    }

    private SqlConnection Open()
    {
        var connection = new SqlConnection(config.ConnectionString);
        try
        {
            connection.Open();
            MeshSchema.Ensure(connection, config.ConnectionString);
            if (!MeshSchema.Has(config.ConnectionString, SchemaVersion))
                throw new MeshSchemaException(MeshSchema.Behind(config.ConnectionString) + "; the hub's kept answers need schema version " + SchemaVersion);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}
