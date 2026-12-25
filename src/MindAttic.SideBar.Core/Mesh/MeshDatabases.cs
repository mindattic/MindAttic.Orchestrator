using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// Where each named database lives (M.ORCH-T2716, docs/plans/mesh-collaboration-plan.md section 3): the <c>mesh_databases</c> table,
/// one row per name with the machine hosting it, its database name there and its kind. Credentials never go here (they stay in each
/// node's Vault). A machine sets only the rows of databases it hosts (<see cref="MeshOwners"/>), so moving one to another host takes
/// the old host's delete or the owner. On a shared database older than <see cref="MeshAgents.SchemaVersion"/> nothing is read or set.
/// </summary>
public sealed class MeshDatabases(MeshConfig config, int connectTimeoutSeconds = 0)
{
    /// <summary>One named database. <see cref="UpdatedUtc"/> is the database's clock.</summary>
    public sealed record Row(string Name, string HostMachine, string DatabaseName, string Kind, string UpdatedBy, DateTime UpdatedUtc);

    public string Machine => config.Machine;

    /// <summary>The hub's store on a spoke, which every read and write then goes through, no SQL opened (M.ORCH-T5645); null for this
    /// machine's own SQL.</summary>
    internal IMeshStore? Hub { get; init; }

    /// <summary>Built from this machine's mesh config, through the hub on a spoke; null when it isn't in a mesh.</summary>
    public static MeshDatabases? For(OrchestratorSettings settings, MeshConfig? config = null) =>
        (config ?? MeshConfig.Load()) is { } c ? new MeshDatabases(c, settings.MeshConnectTimeoutSeconds)
            { Hub = c.Store(settings) as HubMeshStore } : null;

    /// <summary>Asks the hub off the caller's own context; its <c>schema</c> refusal is the <see cref="MeshSchemaException"/> this
    /// machine's own SQL would throw.</summary>
    internal static T AskHub<T>(Func<Task<T>> ask)
    {
        try { return Task.Run(ask).GetAwaiter().GetResult(); }
        catch (MeshStoreException e) when (e.Reason == MeshStoreException.Schema) { throw new MeshSchemaException(e.Message); }
    }

    internal const string Schema = """
        IF OBJECT_ID(N'dbo.mesh_databases') IS NULL
            CREATE TABLE dbo.mesh_databases (
                name NVARCHAR(128) NOT NULL CONSTRAINT PK_mesh_databases PRIMARY KEY,
                host_machine NVARCHAR(128) NOT NULL,
                database_name NVARCHAR(128) NOT NULL,
                kind NVARCHAR(32) NOT NULL,
                updated_by NVARCHAR(128) NOT NULL,
                updated_at DATETIME2 NOT NULL);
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

    /// <summary>Records that this machine hosts <paramref name="name"/> as <paramref name="databaseName"/> of
    /// <paramref name="kind"/>, or that <paramref name="hostMachine"/> does (an app's database on mindattic-01, M.ORCH-T3226; the
    /// owner trigger lets any paired machine write a remote row no mesh machine hosts, M.ORCH-T3236). Throws <see cref="MeshSchemaException"/> on an
    /// older schema, <see cref="SqlException"/> when the database can't be reached or the name is hosted by another machine, and
    /// on a spoke <see cref="MeshStoreException"/> when the hub refuses it or can't answer.</summary>
    public void Upsert(string name, string databaseName, string kind, string? hostMachine = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        if (Hub is { } hub)
        {
            AskHub(async () =>
            {
                await hub.DatabaseUpsertAsync(Guid.NewGuid().ToString(), name.Trim(), databaseName.Trim(), kind.Trim(),
                    string.IsNullOrWhiteSpace(hostMachine) ? null : hostMachine.Trim()).ConfigureAwait(false);
                return true;
            });
            return;
        }
        using var connection = Open();
        if (!MeshSchema.Has(config.ConnectionString, MeshAgents.SchemaVersion))
            throw new MeshSchemaException(MeshSchema.Behind(config.ConnectionString) + "; the database registry needs schema version " + MeshAgents.SchemaVersion);
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE dbo.mesh_databases SET host_machine = @h, database_name = @d, kind = @k, updated_by = @by, updated_at = SYSUTCDATETIME() WHERE name = @n;
            IF @@ROWCOUNT = 0
            BEGIN TRY
                INSERT dbo.mesh_databases (name, host_machine, database_name, kind, updated_by, updated_at) VALUES (@n, @h, @d, @k, @by, SYSUTCDATETIME());
            END TRY
            BEGIN CATCH
                IF ERROR_NUMBER() NOT IN (2601, 2627) THROW;
            END CATCH;
            """;
        command.Parameters.AddWithValue("@n", name.Trim());
        command.Parameters.AddWithValue("@h", string.IsNullOrWhiteSpace(hostMachine) ? config.Machine : hostMachine.Trim());
        command.Parameters.AddWithValue("@by", config.Machine);
        command.Parameters.AddWithValue("@d", databaseName.Trim());
        command.Parameters.AddWithValue("@k", kind.Trim().ToLowerInvariant());
        command.ExecuteNonQuery();
    }

    /// <summary>Every named database, by name; empty while the shared schema is older than <see cref="MeshAgents.SchemaVersion"/>,
    /// or a <see cref="MeshSchemaException"/> then when <paramref name="requireSchema"/>.</summary>
    public IReadOnlyList<Row> List(bool requireSchema = false)
    {
        if (Hub is { } hub) return AskHub(() => hub.DatabasesAsync(requireSchema));
        using var connection = Open();
        if (!MeshSchema.Has(config.ConnectionString, MeshAgents.SchemaVersion))
            return requireSchema
                ? throw new MeshSchemaException(MeshSchema.Behind(config.ConnectionString) + "; the database registry needs schema version " + MeshAgents.SchemaVersion)
                : [];
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name, host_machine, database_name, kind, updated_by, updated_at FROM dbo.mesh_databases ORDER BY name;";
        var rows = new List<Row>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            rows.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                DateTime.SpecifyKind(reader.GetDateTime(5), DateTimeKind.Utc)));
        return rows;
    }
}
