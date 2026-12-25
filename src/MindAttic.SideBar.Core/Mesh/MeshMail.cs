using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// Mail between machines (M.ORCH-T2716, docs/plans/mesh-collaboration-plan.md F2): the <c>mesh_mail</c> table, one row per message
/// with its sender's machine, agent and session, its recipient's machine and agent, session or folder, and receipts. The sender writes
/// the row as itself; only the recipient's machine sets <c>delivered_at</c>, <c>delivered_to</c> and <c>read_at</c>
/// (<see cref="MeshOwners"/>). Exactly once: the recipient's relay takes each <see cref="Undelivered"/> row into its local mailbox
/// keyed by the row's id (so taking it twice keeps one copy), then <see cref="MarkDelivered"/>, which only the first relay wins,
/// since it changes a row only while <c>delivered_at</c> is null. On a shared database older than
/// <see cref="MeshAgents.SchemaVersion"/> nothing is sent or read. A spoke asks its hub for all of it, no SQL opened, and a kept node
/// takes no part (M.ORCH-T5711).
/// </summary>
public sealed class MeshMail(MeshConfig config, int connectTimeoutSeconds = 0) : MeshMail.IStore
{
    /// <summary>One message. Times are the database's clock, in UTC.</summary>
    public sealed record Message(Guid Id, string FromMachine, string FromAgent, string? FromSession, string ToMachine, string? ToAgent,
        string? ToSession, string? ToFolder, string? Unit, string Body, DateTime CreatedUtc, DateTime? DeliveredUtc, string? DeliveredTo,
        DateTime? ReadUtc);

    /// <summary>What a sender says of one message, as it is stored: trimmed, blanks null, the agent id in lower case and the unit in
    /// upper. <see cref="Checked"/> makes it.</summary>
    public sealed record Draft(string ToMachine, string? ToAgent, string? ToSession, string? ToFolder, string FromAgent, string? FromSession,
        string Body, string? Unit)
    {
        /// <summary>Throws <see cref="ArgumentException"/> for a blank sender, machine or body, no address, or a body over
        /// <see cref="Mailbox.MaxBody"/>.</summary>
        public static Draft Checked(string toMachine, string? toAgent, string? toSession, string? toFolder, string fromAgent, string? fromSession,
            string body, string? unit)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(toMachine);
            ArgumentException.ThrowIfNullOrWhiteSpace(fromAgent);
            ArgumentException.ThrowIfNullOrWhiteSpace(body);
            if (string.IsNullOrWhiteSpace(toAgent) && string.IsNullOrWhiteSpace(toSession) && string.IsNullOrWhiteSpace(toFolder))
                throw new ArgumentException("Mesh mail needs an agent, a session or a folder to go to.");
            if (body.Length > Mailbox.MaxBody) throw new ArgumentException($"A message holds at most {Mailbox.MaxBody} characters; this one has {body.Length}.");
            return new(toMachine.Trim(), Text(toAgent)?.ToLowerInvariant(), Text(toSession), Text(toFolder), fromAgent.Trim(), Text(fromSession),
                body.Trim(), Text(unit)?.ToUpperInvariant());
        }

        /// <summary>Whether <paramref name="m"/> is this draft as <paramref name="machine"/> sent it.</summary>
        internal bool Is(Message m, string machine) => string.Equals(m.FromMachine, machine, StringComparison.OrdinalIgnoreCase)
            && string.Equals(m.ToMachine, ToMachine, StringComparison.OrdinalIgnoreCase)
            && this == new Draft(ToMachine, m.ToAgent, m.ToSession, m.ToFolder, m.FromAgent, m.FromSession, m.Body, m.Unit);

        private static string? Text(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }

    /// <summary>Where a page of <see cref="Undelivered"/> goes on: after the message with this time and id.</summary>
    public sealed record After(DateTime CreatedUtc, Guid Id);

    /// <summary>Some undelivered messages, oldest first, and whether there may be more after them.</summary>
    public sealed record Page(IReadOnlyList<Message> Messages, bool More);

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

    /// <summary>The hub's store on a spoke, which every read and write then goes through, no SQL opened (M.ORCH-T5711); null for this
    /// machine's own SQL.</summary>
    internal IMeshStore? Hub { get; init; }

    /// <summary>Whether this machine is the owner's own, asked before each call; null (the hub, running a call it has judged itself)
    /// asks nothing.</summary>
    internal Func<NodeOwnership>? Ownership { get; init; }

    /// <summary>Whether this machine's mail goes through the hub.</summary>
    public bool ThroughHub => Hub is not null;

    /// <summary>Built from this machine's mesh config, through the hub on a spoke; null when it isn't in a mesh. On a kept node, or one
    /// that can't say whose it is, every call is refused.</summary>
    public static MeshMail? For(OrchestratorSettings settings, MeshConfig? config = null) =>
        (config ?? MeshConfig.Load()) is { } c ? new MeshMail(c, settings.MeshConnectTimeoutSeconds)
            { Hub = c.Store(settings) as HubMeshStore, Ownership = NodeOwnership.Here } : null;

    /// <summary>Why the machine <paramref name="here"/> describes sends and takes no mail between machines, or null on the owner's own:
    /// a message names an agent, a session or a folder, never a repo, so nothing ties one to a keeper's org.</summary>
    public static string? Refusal(NodeOwnership here) => here.OwnersOwn ? null
        : here.Known ? $"this machine is {here.Keeper}'s own, and mail between machines is for the owner's machines only"
        : "this machine's mesh certificate doesn't say whose machine it is, so it sends and takes no mail between machines";

    /// <summary>The store to ask, null for this machine's own SQL; throws <see cref="MeshStoreException.Refused"/> on a kept node.</summary>
    private IMeshStore? Through() =>
        Ownership is { } ask && Refusal(ask()) is { } why ? throw new MeshStoreException(MeshStoreException.Refused, why) : Hub;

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

    /// <summary><see cref="UndeliveredSql"/>, only those after the message (<c>@at</c>, <c>@after</c>).</summary>
    internal const string UndeliveredAfterSql = $"SELECT TOP (@n) {Columns} FROM dbo.mesh_mail WHERE to_machine = @me AND delivered_at IS NULL AND (created_at > @at OR (created_at = @at AND id > @after)) ORDER BY created_at, id;";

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
            config.StampCaller(connection);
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
    /// <see cref="MeshSchemaException"/> on an older schema; <see cref="SqlException"/> when the database can't be reached. On a spoke
    /// <see cref="MeshStoreException"/> when the hub refuses it or, after sending it again under its one id, hasn't said it is stored.
    /// </summary>
    public Guid Send(string toMachine, string? toAgent, string? toSession, string? toFolder, string fromAgent, string? fromSession, string body,
        string? unit = null)
    {
        var draft = Draft.Checked(toMachine, toAgent, toSession, toFolder, fromAgent, fromSession, body, unit);
        var id = Guid.NewGuid();
        if (Through() is { } hub)
            return MeshDatabases.AskHub(async () =>
            {
                await hub.MailSendAsync(id.ToString(), draft).ConfigureAwait(false);
                return id;
            });
        Insert(id, draft);
        return id;
    }

    /// <summary>Stores <paramref name="draft"/> from this machine as message <paramref name="id"/>: true when it now is, false when it
    /// already was. Throws <see cref="MeshStoreException.Conflict"/> when the id is another message's, whoever's that is.</summary>
    internal bool Insert(Guid id, Draft draft)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = InsertSql;
        command.Parameters.AddWithValue("@id", id);
        command.Parameters.AddWithValue("@fm", config.Machine);
        command.Parameters.AddWithValue("@fa", draft.FromAgent);
        command.Parameters.AddWithValue("@fs", Value(draft.FromSession));
        command.Parameters.AddWithValue("@tm", draft.ToMachine);
        command.Parameters.AddWithValue("@ta", Value(draft.ToAgent));
        command.Parameters.AddWithValue("@ts", Value(draft.ToSession));
        command.Parameters.AddWithValue("@tf", Value(draft.ToFolder));
        command.Parameters.AddWithValue("@u", Value(draft.Unit));
        command.Parameters.AddWithValue("@b", draft.Body);
        try
        {
            command.ExecuteNonQuery();
            return true;
        }
        catch (SqlException e) when (e.Number is 2627 or 2601)
        {
            if (Row(connection, id) is not { } there) throw;
            return draft.Is(there, config.Machine) ? false
                : throw new MeshStoreException(MeshStoreException.Conflict, "that message id was used for another message");
        }
    }

    /// <summary>Up to <paramref name="max"/> messages to this machine not yet delivered, oldest first. A spoke takes them a page at a
    /// time, as many as the hub puts in one answer.</summary>
    public IReadOnlyList<Message> Undelivered(int max)
    {
        if (Through() is not { } hub) return Undelivered(max, null);
        var messages = new List<Message>();
        for (After? after = null; ;)
        {
            var (left, from) = (Math.Max(1, max) - messages.Count, after);
            var page = MeshDatabases.AskHub(() => hub.MailUndeliveredAsync(left, from));
            messages.AddRange(page.Messages);
            if (!page.More || page.Messages.Count == 0 || messages.Count >= max) return messages;
            after = new(messages[^1].CreatedUtc, messages[^1].Id);
        }
    }

    /// <summary><see cref="Undelivered(int)"/> from this machine's own SQL, only those after <paramref name="after"/> when given.</summary>
    internal IReadOnlyList<Message> Undelivered(int max, After? after)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = after is null ? UndeliveredSql : UndeliveredAfterSql;
        command.Parameters.AddWithValue("@n", Math.Max(1, max));
        command.Parameters.AddWithValue("@me", config.Machine);
        if (after is not null)
        {
            // DATETIME2, since a DATETIME would round the time and miss or repeat a message.
            command.Parameters.Add("@at", System.Data.SqlDbType.DateTime2).Value = after.CreatedUtc;
            command.Parameters.AddWithValue("@after", after.Id);
        }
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
        if (Through() is { } hub) return MeshDatabases.AskHub(() => hub.MailDeliveredAsync(Guid.NewGuid().ToString(), id, deliveredTo.Trim()));
        return Execute(MarkDeliveredSql, id, ("@to", deliveredTo.Trim())) == 1;
    }

    /// <summary>Marks delivered message <paramref name="id"/> to this machine read; false when it already was, isn't delivered yet, or
    /// isn't this machine's.</summary>
    public bool MarkRead(Guid id) => Through() is { } hub
        ? MeshDatabases.AskHub(() => hub.MailReadAsync(Guid.NewGuid().ToString(), id))
        : Execute(MarkReadSql, id) == 1;

    public bool Ready()
    {
        try
        {
            if (Through() is { } hub)
            {
                MeshSchema.EnsureHub(hub, config.ConnectionString);
                return MeshSchema.Has(config.ConnectionString, MeshAgents.SchemaVersion);
            }
            using var connection = Open();
            return true;
        }
        catch (MeshSchemaException) { return false; }
    }

    /// <summary>Message <paramref name="id"/>, or null; on a spoke only one this machine sent or is sent, any other being null too.</summary>
    public Message? Find(Guid id)
    {
        if (Through() is { } hub) return MeshDatabases.AskHub(() => hub.MailFindAsync(id));
        using var connection = Open();
        return Row(connection, id);
    }

    private static Message? Row(SqlConnection connection, Guid id)
    {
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
