using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// Mail between machines (M.ORCH-T2716, docs/plans/mesh-collaboration-plan.md F2): the <c>mesh_mail</c> table, one row per message
/// with its sender's machine, agent and session, its recipient's machine and agent, session or folder, and receipts. The sender writes
/// the row as itself; only the recipient's machine sets <c>delivered_at</c>, <c>delivered_to</c> and <c>read_at</c>
/// (<see cref="MeshOwners"/>). Exactly once: the recipient's relay takes each <see cref="Undelivered"/> row into its local mailbox
/// keyed by the row's id (so taking it twice keeps one copy), then <see cref="MarkDelivered"/>, which only the first relay wins,
/// since it changes a row only while <c>delivered_at</c> is null. On a shared database older than
/// <see cref="MeshAgents.SchemaVersion"/> nothing is sent or read.
/// </summary>
public sealed class MeshMail(MeshConfig config, int connectTimeoutSeconds = 0) : MeshMail.IStore
{
    /// <summary>One message. Times are the database's clock, in UTC.</summary>
    public sealed record Message(Guid Id, string FromMachine, string FromAgent, string? FromSession, string ToMachine, string? ToAgent,
        string? ToSession, string? ToFolder, string? Unit, string Body, DateTime CreatedUtc, DateTime? DeliveredUtc, string? DeliveredTo,
        DateTime? ReadUtc);

    /// <summary>What the relay and <c>tell --wait</c> need of the table, so they run against a fake in tests (M.ORCH-T2717).</summary>
    public interface IStore
    {
        /// <summary>This machine's mesh name.</summary>
        string Machine { get; }

        /// <summary>Whether the shared schema has <c>mesh_mail</c> (<see cref="MeshAgents.SchemaVersion"/>).</summary>
        bool Ready();

        IReadOnlyList<Message> Undelivered(int max);

        bool MarkDelivered(Guid id, string deliveredTo);

        bool MarkRead(Guid id);

        /// <summary>Message <paramref name="id"/>, or null.</summary>
        Message? Find(Guid id);
    }

    public string Machine => config.Machine;

    /// <summary>Built from this machine's mesh config; null when it isn't in a mesh.</summary>
    public static MeshMail? For(OrchestratorSettings settings, MeshConfig? config = null) =>
        (config ?? MeshConfig.Load()) is { } c ? new MeshMail(c, settings.MeshConnectTimeoutSeconds) : null;

    internal const string Schema = """
        IF OBJECT_ID(N'dbo.mesh_mail') IS NULL
        BEGIN
            CREATE TABLE dbo.mesh_mail (
                id UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_mesh_mail PRIMARY KEY,
                from_machine NVARCHAR(128) NOT NULL,
                from_agent NVARCHAR(256) NOT NULL,
                from_session NVARCHAR(128) NULL,
                to_machine NVARCHAR(128) NOT NULL,
                to_agent NVARCHAR(64) NULL,
                to_session NVARCHAR(128) NULL,
                to_folder NVARCHAR(260) NULL,
                unit NVARCHAR(64) NULL,
                body NVARCHAR(MAX) NOT NULL,
                created_at DATETIME2 NOT NULL,
                delivered_at DATETIME2 NULL,
                delivered_to NVARCHAR(256) NULL,
                read_at DATETIME2 NULL);
            CREATE INDEX IX_mesh_mail_undelivered ON dbo.mesh_mail (to_machine, delivered_at, created_at);
            CREATE INDEX IX_mesh_mail_sent ON dbo.mesh_mail (from_machine, created_at);
        END
        """;

    private const string Columns =
        "id, from_machine, from_agent, from_session, to_machine, to_agent, to_session, to_folder, unit, body, created_at, delivered_at, delivered_to, read_at";

    internal const string InsertSql = """
        INSERT dbo.mesh_mail (id, from_machine, from_agent, from_session, to_machine, to_agent, to_session, to_folder, unit, body, created_at)
        VALUES (@id, @fm, @fa, @fs, @tm, @ta, @ts, @tf, @u, @b, SYSUTCDATETIME());
        """;

    internal const string UndeliveredSql = $"SELECT TOP (@n) {Columns} FROM dbo.mesh_mail WHERE to_machine = @me AND delivered_at IS NULL ORDER BY created_at, id;";

    /// <summary>Changes the row only while it's undelivered, so of two relays taking the same message only one marks it.</summary>
    internal const string MarkDeliveredSql =
        "UPDATE dbo.mesh_mail SET delivered_at = SYSUTCDATETIME(), delivered_to = @to WHERE id = @id AND to_machine = @me AND delivered_at IS NULL;";

    internal const string MarkReadSql =
        "UPDATE dbo.mesh_mail SET read_at = SYSUTCDATETIME() WHERE id = @id AND to_machine = @me AND delivered_at IS NOT NULL AND read_at IS NULL;";

    private SqlConnection Open()
    {
        var connection = new SqlConnection(connectTimeoutSeconds > 0
            ? new SqlConnectionStringBuilder(config.ConnectionString) { ConnectTimeout = connectTimeoutSeconds }.ConnectionString
            : config.ConnectionString);
        try
        {
            connection.Open();
            MeshSchema.Ensure(connection, config.ConnectionString);
            if (!MeshSchema.Has(config.ConnectionString, MeshAgents.SchemaVersion))
                throw new MeshSchemaException(MeshSchema.Behind(config.ConnectionString) + "; mesh mail needs schema version " + MeshAgents.SchemaVersion);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Sends <paramref name="body"/> from <paramref name="fromAgent"/> (an agent id, a login or a name) here to
    /// <paramref name="toMachine"/>, addressed to an agent, a session or a folder there (at least one), and returns its id. Throws
    /// <see cref="ArgumentException"/> for a blank sender, machine or body, no address, or a body over <see cref="Mailbox.MaxBody"/>;
    /// <see cref="MeshSchemaException"/> on an older schema; <see cref="SqlException"/> when the database can't be reached.
    /// </summary>
    public Guid Send(string toMachine, string? toAgent, string? toSession, string? toFolder, string fromAgent, string? fromSession, string body,
        string? unit = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toMachine);
        ArgumentException.ThrowIfNullOrWhiteSpace(fromAgent);
        ArgumentException.ThrowIfNullOrWhiteSpace(body);
        if (string.IsNullOrWhiteSpace(toAgent) && string.IsNullOrWhiteSpace(toSession) && string.IsNullOrWhiteSpace(toFolder))
            throw new ArgumentException("Mesh mail needs an agent, a session or a folder to go to.");
        if (body.Length > Mailbox.MaxBody) throw new ArgumentException($"A message holds at most {Mailbox.MaxBody} characters; this one has {body.Length}.");
        var id = Guid.NewGuid();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = InsertSql;
        command.Parameters.AddWithValue("@id", id);
        command.Parameters.AddWithValue("@fm", config.Machine);
        command.Parameters.AddWithValue("@fa", fromAgent.Trim());
        command.Parameters.AddWithValue("@fs", Value(fromSession));
        command.Parameters.AddWithValue("@tm", toMachine.Trim());
        command.Parameters.AddWithValue("@ta", Value(toAgent?.ToLowerInvariant()));
        command.Parameters.AddWithValue("@ts", Value(toSession));
        command.Parameters.AddWithValue("@tf", Value(toFolder));
        command.Parameters.AddWithValue("@u", Value(unit?.ToUpperInvariant()));
        command.Parameters.AddWithValue("@b", body.Trim());
        command.ExecuteNonQuery();
        return id;
    }

    /// <summary>Up to <paramref name="max"/> messages to this machine not yet delivered, oldest first.</summary>
    public IReadOnlyList<Message> Undelivered(int max)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = UndeliveredSql;
        command.Parameters.AddWithValue("@n", Math.Max(1, max));
        command.Parameters.AddWithValue("@me", config.Machine);
        var messages = new List<Message>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) messages.Add(Read(reader));
        return messages;
    }

    /// <summary>Marks message <paramref name="id"/> to this machine delivered to <paramref name="deliveredTo"/> (the local agent or
    /// message it became); false when it already was (another relay won) or isn't this machine's.</summary>
    public bool MarkDelivered(Guid id, string deliveredTo)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deliveredTo);
        return Execute(MarkDeliveredSql, id, ("@to", deliveredTo.Trim())) == 1;
    }

    /// <summary>Marks delivered message <paramref name="id"/> to this machine read; false when it already was, isn't delivered yet, or
    /// isn't this machine's.</summary>
    public bool MarkRead(Guid id) => Execute(MarkReadSql, id) == 1;

    public bool Ready()
    {
        try
        {
            using var connection = Open();
            return true;
        }
        catch (MeshSchemaException) { return false; }
    }

    public Message? Find(Guid id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM dbo.mesh_mail WHERE id = @id;";
        command.Parameters.AddWithValue("@id", id);
        using var reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    private int Execute(string sql, Guid id, params (string Name, object Value)[] extra)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("@id", id);
        command.Parameters.AddWithValue("@me", config.Machine);
        foreach (var (name, value) in extra) command.Parameters.AddWithValue(name, value);
        return command.ExecuteNonQuery();
    }

    private static object Value(string? s) => string.IsNullOrWhiteSpace(s) ? DBNull.Value : s.Trim();

    private static string? Text(SqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    private static DateTime? Time(SqlDataReader r, int i) => r.IsDBNull(i) ? null : DateTime.SpecifyKind(r.GetDateTime(i), DateTimeKind.Utc);

    private static Message Read(SqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), Text(r, 3), r.GetString(4), Text(r, 5),
        Text(r, 6), Text(r, 7), Text(r, 8), r.GetString(9), DateTime.SpecifyKind(r.GetDateTime(10), DateTimeKind.Utc), Time(r, 11), Text(r, 12),
        Time(r, 13));
}
