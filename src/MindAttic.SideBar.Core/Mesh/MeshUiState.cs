using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// The mesh-wide dashboard UI state (docs/MESH_ARCHITECTURE.md j, M.ORCH-T2912): one <c>mesh_ui_state</c> row per shared field,
/// its value as JSON, ordered by the <c>mesh_ui_rev</c> sequence and written only through <c>dbo.mesh_ui_set</c>, a last-writer-wins
/// register per key (mode <c>lww</c>) or, for a replayed offline edit, a write only when nobody changed the field since the writer
/// last saw it (mode <c>if-unchanged</c>). Every write carries the writer's <c>op_id</c>; a retried op returns the revision it
/// already got, from the row itself or from <c>mesh_ui_ops_seen</c> once a later write superseded it. Writers are serialised by an
/// application lock taken before the revision, so revisions commit in order and a reader that has seen revision N has seen every
/// revision below it. No owner trigger (any machine may set any field, like <c>mesh_pins</c>); a trigger stamps <c>set_by</c> with
/// the caller's machine so it can't be forged. On a shared database older than <see cref="SchemaVersion"/> there is no shared UI state.
/// A replica merges what it reads with <see cref="Apply(IDictionary{string, Row}, Row)"/>: keep a key's row only when its revision
/// is higher, so the order, the number of times and the path rows arrive by never change the result (M.ORCH-T3019).
/// </summary>
public sealed class MeshUiState(MeshConfig config, int connectTimeoutSeconds = 0, int opsSeenDays = 7)
{
    /// <summary>The schema version that has <c>mesh_ui_state</c> (M.ORCH-T3018).</summary>
    public const int SchemaVersion = 10;

    private const string Tables = """
        IF OBJECT_ID(N'dbo.mesh_ui_rev', N'SO') IS NULL
            CREATE SEQUENCE dbo.mesh_ui_rev AS BIGINT START WITH 1 INCREMENT BY 1 CACHE 50;
        IF OBJECT_ID(N'dbo.mesh_ui_state') IS NULL
        BEGIN
            CREATE TABLE dbo.mesh_ui_state (
                scope NVARCHAR(32) NOT NULL,
                k NVARCHAR(400) NOT NULL,
                v NVARCHAR(MAX) NULL,
                deleted BIT NOT NULL CONSTRAINT DF_mesh_ui_state_deleted DEFAULT 0,
                rev BIGINT NOT NULL,
                op_id UNIQUEIDENTIFIER NOT NULL,
                set_by NVARCHAR(64) NOT NULL,
                set_by_ui NVARCHAR(128) NULL,
                set_at DATETIME2(3) NOT NULL CONSTRAINT DF_mesh_ui_state_set_at DEFAULT SYSUTCDATETIME(),
                CONSTRAINT PK_mesh_ui_state PRIMARY KEY (scope, k));
            CREATE UNIQUE INDEX UX_mesh_ui_state_op ON dbo.mesh_ui_state (op_id);
            CREATE INDEX IX_mesh_ui_state_rev ON dbo.mesh_ui_state (rev) INCLUDE (scope, k);
        END
        IF OBJECT_ID(N'dbo.mesh_ui_ops_seen') IS NULL
        BEGIN
            CREATE TABLE dbo.mesh_ui_ops_seen (
                op_id UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_mesh_ui_ops_seen PRIMARY KEY,
                rev BIGINT NOT NULL,
                at DATETIME2(3) NOT NULL);
            CREATE INDEX IX_mesh_ui_ops_seen_at ON dbo.mesh_ui_ops_seen (at);
        END
        """;

    /// <summary>The caller's machine: its login less the <c>mesh_</c> prefix node logins carry, or the whole login otherwise.</summary>
    private const string SetByTrigger = """
        CREATE TRIGGER dbo.mesh_ui_state_set_by ON dbo.mesh_ui_state AFTER INSERT, UPDATE AS
        BEGIN
            SET NOCOUNT ON;
            IF TRIGGER_NESTLEVEL(@@PROCID) > 1 RETURN;
            DECLARE @login NVARCHAR(128) = ISNULL(dbo.mesh_caller(), N'');
            DECLARE @me NVARCHAR(64) = LEFT(CASE WHEN @login LIKE N'mesh[_]%' THEN SUBSTRING(@login, 6, 128) ELSE @login END, 64);
            UPDATE s SET set_by = @me
            FROM dbo.mesh_ui_state s JOIN inserted i ON i.scope = s.scope AND i.k = s.k
            WHERE s.set_by <> @me;
        END
        """;

    /// <summary>One write, in one transaction: an op already seen returns <c>duplicate</c> and its revision; mode <c>if-unchanged</c>
    /// returns <c>conflict</c> when the row's revision is above <c>@base_rev</c>; otherwise the next revision is taken and written
    /// (<c>applied</c>). Every call answers one row: the status, the op's revision (the row's on a conflict), and the key's row as it
    /// stands after the call (null columns when it has none). Op ids older than <c>@keep_days</c> are pruned a batch at a time.</summary>
    private const string SetProcedure = """
        CREATE PROCEDURE dbo.mesh_ui_set
            @scope NVARCHAR(32), @k NVARCHAR(400), @v NVARCHAR(MAX), @deleted BIT, @op_id UNIQUEIDENTIFIER,
            @base_rev BIGINT = NULL, @mode NVARCHAR(16) = N'lww', @set_by_ui NVARCHAR(128) = NULL, @keep_days INT = 7
        AS
        BEGIN
            SET NOCOUNT ON;
            SET XACT_ABORT ON;
            IF @mode NOT IN (N'lww', N'if-unchanged') THROW 51001, N'mesh_ui_set: mode is lww or if-unchanged', 1;
            DECLARE @status NVARCHAR(16), @rev BIGINT, @current BIGINT, @exists BIT = 0;
            BEGIN TRANSACTION;
            EXEC sp_getapplock @Resource = N'mesh_ui_set', @LockMode = N'Exclusive', @LockOwner = N'Transaction';
            SELECT @rev = rev FROM dbo.mesh_ui_ops_seen WHERE op_id = @op_id;
            IF @rev IS NULL SELECT @rev = rev FROM dbo.mesh_ui_state WHERE op_id = @op_id;
            IF @rev IS NOT NULL SET @status = N'duplicate';
            ELSE
            BEGIN
                SELECT @current = rev, @exists = 1 FROM dbo.mesh_ui_state WHERE scope = @scope AND k = @k;
                IF @mode = N'if-unchanged' AND @exists = 1 AND @current > ISNULL(@base_rev, 0)
                    SELECT @status = N'conflict', @rev = @current;
                ELSE
                BEGIN
                    SET @rev = NEXT VALUE FOR dbo.mesh_ui_rev;
                    IF @exists = 1
                        UPDATE dbo.mesh_ui_state SET v = CASE WHEN @deleted = 1 THEN NULL ELSE @v END, deleted = @deleted, rev = @rev,
                            op_id = @op_id, set_by = N'', set_by_ui = @set_by_ui, set_at = SYSUTCDATETIME()
                        WHERE scope = @scope AND k = @k;
                    ELSE
                        INSERT dbo.mesh_ui_state (scope, k, v, deleted, rev, op_id, set_by, set_by_ui, set_at)
                        VALUES (@scope, @k, CASE WHEN @deleted = 1 THEN NULL ELSE @v END, @deleted, @rev, @op_id, N'', @set_by_ui, SYSUTCDATETIME());
                    INSERT dbo.mesh_ui_ops_seen (op_id, rev, at) VALUES (@op_id, @rev, SYSUTCDATETIME());
                    DELETE TOP (100) dbo.mesh_ui_ops_seen WHERE at < DATEADD(DAY, -@keep_days, SYSUTCDATETIME());
                    SET @status = N'applied';
                END
            END
            COMMIT TRANSACTION;
            SELECT @status AS status, @rev AS rev, s.v, s.deleted, s.rev AS row_rev, s.op_id, s.set_by, s.set_by_ui, s.set_at
            FROM (SELECT 1 AS one) o LEFT JOIN dbo.mesh_ui_state s ON s.scope = @scope AND s.k = @k;
        END
        """;

    private static string Create(string name, string sql) => $"""
        IF OBJECT_ID(N'dbo.{name}') IS NULL
        BEGIN TRY EXEC(N'{sql.Replace("'", "''", StringComparison.Ordinal)}'); END TRY
        BEGIN CATCH IF ERROR_NUMBER() <> 2714 THROW; END CATCH;
        """;

    /// <summary>The sequence, both tables, the <c>set_by</c> trigger and <c>mesh_ui_set</c>, each made only when missing.</summary>
    internal static readonly string Schema = string.Join("\n", Tables, Create("mesh_ui_state_set_by", SetByTrigger), Create("mesh_ui_set", SetProcedure));

    /// <summary>The scope every key lives in until hub-and-spoke gives each organization its own.</summary>
    public const string OwnerScope = "owner";

    /// <summary>One shared field as the store holds it and the wire carries it: its JSON value (null on a tombstone), the revision
    /// that ordered it, the op that wrote it, the machine and person who did, and the store's time it was written (display only).</summary>
    public sealed record Row(string Scope, string Key, string? Value, bool Deleted, long Rev, Guid OpId, string SetBy, string? SetByUser, DateTime SetAt);

    /// <summary>The rows above <see cref="From"/> up to <see cref="To"/> in restore epoch <see cref="Epoch"/>; <see cref="From"/> 0 is a
    /// whole snapshot, which replaces a replica rather than merging into it.</summary>
    public sealed record Batch(long Epoch, long From, long To, IReadOnlyList<Row> Rows)
    {
        public bool IsSnapshot => From == 0;
    }

    public enum Status { Applied, Duplicate, Conflict }

    /// <summary>What a write did: its revision (the newer row's on a <see cref="Status.Conflict"/>, the first one's on a
    /// <see cref="Status.Duplicate"/>) and the key's row as it stands after it.</summary>
    public sealed record Result(Status Status, long Rev, Row? Current);

    /// <summary>One write as the hub's <c>store.ui.flush</c> takes it: a null <paramref name="Value"/> deletes, and
    /// <paramref name="Rev"/> is the revision an <c>ifUnchanged</c> one was made on.</summary>
    public sealed record Edit(string Key, string? Value, string Mode, long? Rev, Guid OpId, string? By)
    {
        public const string Lww = "lww", IfUnchanged = "ifUnchanged";
    }

    /// <summary>The hub's store on a spoke, which every read and write then goes through, no SQL opened (M.ORCH-T5171); null for this
    /// machine's own SQL.</summary>
    internal IMeshStore? Hub { get; init; }

    /// <summary>What this machine may publish when it is a member's own (M.ORCH-T5006); null on the owner's, where every row goes.</summary>
    internal KeptNode? Kept { get; init; }

    /// <summary>Built from this machine's mesh config, through the hub on a spoke; null when it isn't in a mesh.</summary>
    public static MeshUiState? For(OrchestratorSettings settings, MeshConfig? config = null) =>
        (config ?? MeshConfig.Load()) is { } c ? new MeshUiState(c, settings.MeshConnectTimeoutSeconds, settings.MeshUiOpsSeenDays)
            { Hub = c.Store(settings) as HubMeshStore, Kept = KeptNode.Here() } : null;

    /// <summary>Whether <paramref name="have"/> gives way to <paramref name="incoming"/>: nothing held yet, or a higher revision.</summary>
    public static bool Keeps(Row? have, Row incoming) => have is null || incoming.Rev > have.Rev;

    /// <summary>Merges <paramref name="row"/> into <paramref name="rows"/> (one scope, keyed by <see cref="Row.Key"/>) when it is
    /// newer than what is held; true when it changed anything.</summary>
    public static bool Apply(IDictionary<string, Row> rows, Row row)
    {
        if (!Keeps(rows.TryGetValue(row.Key, out var have) ? have : null, row)) return false;
        rows[row.Key] = row;
        return true;
    }

    /// <summary>Takes <paramref name="value"/> (JSON) as <paramref name="key"/>'s value, last writer wins; a retry with the same
    /// <paramref name="opId"/> changes nothing and answers the first revision. Throws <see cref="MeshSchemaException"/> on a shared
    /// database older than <see cref="SchemaVersion"/>, <see cref="SqlException"/> when it can't be reached, and, before touching the
    /// store, <see cref="ArgumentException"/> for a key outside <see cref="MeshUiKeys"/> (so do <see cref="Delete"/> and
    /// <see cref="SetIfUnchanged"/>).</summary>
    public Result Set(string key, string value, Guid opId, string? byUser = null, string scope = OwnerScope) =>
        Write(scope, key, value, false, opId, null, "lww", byUser);

    /// <summary>Removes <paramref name="key"/>, leaving a tombstone that carries the revision, last writer wins.</summary>
    public Result Delete(string key, Guid opId, string? byUser = null, string scope = OwnerScope) =>
        Write(scope, key, null, true, opId, null, "lww", byUser);

    /// <summary>A replayed offline edit: written only when <paramref name="key"/> has not changed since revision
    /// <paramref name="baseRev"/> (0: the writer saw no row), otherwise <see cref="Status.Conflict"/> with the newer row, which stands.
    /// A null <paramref name="value"/> deletes.</summary>
    public Result SetIfUnchanged(string key, string? value, long baseRev, Guid opId, string? byUser = null, string scope = OwnerScope) =>
        Write(scope, key, value, value is null, opId, baseRev, "if-unchanged", byUser);

    /// <summary>The current restore epoch (<see cref="MeshClaims"/>'s <c>mesh_meta</c> row; 0 when never bumped).</summary>
    public long Epoch()
    {
        if (Hub is not null) return AskHub(hub => hub.UiEpochAsync());
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = EpochSql + "SELECT @epoch;";
        return Convert.ToInt64(command.ExecuteScalar());
    }

    /// <summary>Every row of <paramref name="scope"/>, tombstones included, as a snapshot.</summary>
    public Batch Snapshot(string scope = OwnerScope) => Since(-1, 0, scope);

    /// <summary>The rows of <paramref name="scope"/> above <paramref name="watermark"/>, when <paramref name="epoch"/> is still the
    /// store's restore epoch and the store knows the watermark; otherwise (a restore or a move rewound the revisions) a whole
    /// snapshot. <see cref="Batch.To"/> is the highest revision returned, or the watermark when nothing is newer.</summary>
    public Batch Since(long epoch, long watermark, string scope = OwnerScope)
    {
        if (Hub is not null)
        {
            OwnerOnly(scope);
            return AskHub(hub => hub.UiSinceAsync(epoch, watermark));
        }
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = EpochSql + """
            DECLARE @top BIGINT = ISNULL((SELECT MAX(rev) FROM dbo.mesh_ui_state WHERE scope = @scope), 0);
            DECLARE @from BIGINT = CASE WHEN @epoch = @e AND @w > 0 AND @w <= @top THEN @w ELSE 0 END;
            SELECT @epoch, @from;
            SELECT scope, k, v, deleted, rev, op_id, set_by, set_by_ui, set_at FROM dbo.mesh_ui_state
            WHERE scope = @scope AND rev > @from ORDER BY rev;
            """;
        command.Parameters.AddWithValue("@scope", scope);
        command.Parameters.AddWithValue("@e", epoch);
        command.Parameters.AddWithValue("@w", watermark);
        using var reader = command.ExecuteReader();
        reader.Read();
        var (storeEpoch, from) = (reader.GetInt64(0), reader.GetInt64(1));
        reader.NextResult();
        var rows = new List<Row>();
        while (reader.Read()) rows.Add(ReadRow(reader));
        return new(storeEpoch, from, rows.Count > 0 ? rows[^1].Rev : from, rows);
    }

    private const string EpochSql = $"DECLARE @epoch BIGINT = ISNULL((SELECT value FROM dbo.mesh_meta WHERE name = N'{MeshClaims.EpochRow}'), 0);\n";

    private Result Write(string scope, string key, string? value, bool deleted, Guid opId, long? baseRev, string mode, string? byUser)
    {
        MeshUiKeys.Require(key);
        if (!deleted && Kept is { } kept && !kept.Shares(key, value))
            throw new MeshStoreException(MeshStoreException.Refused, $"{key} stays on this machine: it isn't its org's work or a lent login");
        if (Hub is not null)
        {
            OwnerOnly(scope);
            var edit = new Edit(key, deleted ? null : value, baseRev is null ? Edit.Lww : Edit.IfUnchanged, baseRev, opId, byUser);
            return AskHub(hub => hub.UiFlushAsync(Guid.NewGuid().ToString(), [edit])) is [var result] ? result
                : throw new MeshStoreException(MeshStoreException.Unavailable, "the hub didn't answer the shared UI write");
        }
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "EXEC dbo.mesh_ui_set @scope = @scope, @k = @k, @v = @v, @deleted = @d, @op_id = @op, @base_rev = @b, " +
            "@mode = @m, @set_by_ui = @u, @keep_days = @keep;";
        command.Parameters.AddWithValue("@scope", scope);
        command.Parameters.AddWithValue("@k", key);
        command.Parameters.AddWithValue("@v", (object?)value ?? DBNull.Value);
        command.Parameters.AddWithValue("@d", deleted);
        command.Parameters.AddWithValue("@op", opId);
        command.Parameters.AddWithValue("@b", (object?)baseRev ?? DBNull.Value);
        command.Parameters.AddWithValue("@m", mode);
        command.Parameters.AddWithValue("@u", (object?)byUser ?? DBNull.Value);
        command.Parameters.AddWithValue("@keep", Math.Max(1, opsSeenDays));
        using var reader = command.ExecuteReader();
        reader.Read();
        var status = reader.GetString(0) switch { "applied" => Status.Applied, "duplicate" => Status.Duplicate, _ => Status.Conflict };
        Row? current = reader.IsDBNull(4) ? null : new(scope, key, reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetBoolean(3),
            reader.GetInt64(4), reader.GetGuid(5), reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetString(7), reader.GetDateTime(8));
        return new(status, reader.GetInt64(1), current);
    }

    /// <summary>Asks the hub off the caller's own context, once its schema is known to have the shared UI state; its <c>schema</c>
    /// refusal is the <see cref="MeshSchemaException"/> this machine's own SQL would throw.</summary>
    private T AskHub<T>(Func<IMeshStore, Task<T>> ask)
    {
        var hub = Hub!;
        try
        {
            MeshSchema.EnsureHub(hub, config.ConnectionString);
            RequireSchema();
            return Task.Run(() => ask(hub)).GetAwaiter().GetResult();
        }
        catch (MeshStoreException e) when (e.Reason == MeshStoreException.Schema) { throw new MeshSchemaException(e.Message); }
    }

    private static void OwnerOnly(string scope)
    {
        if (scope != OwnerScope) throw new InvalidOperationException($"the hub serves only the {OwnerScope} scope of the shared UI state");
    }

    private void RequireSchema()
    {
        if (!MeshSchema.Has(config.ConnectionString, SchemaVersion))
            throw new MeshSchemaException(MeshSchema.Behind(config.ConnectionString) + "; shared UI state needs schema version " + SchemaVersion);
    }

    private static Row ReadRow(SqlDataReader r) => new(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetBoolean(3),
        r.GetInt64(4), r.GetGuid(5), r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7), r.GetDateTime(8));

    private SqlConnection Open()
    {
        var connection = new SqlConnection(connectTimeoutSeconds > 0
            ? new SqlConnectionStringBuilder(config.ConnectionString) { ConnectTimeout = connectTimeoutSeconds }.ConnectionString
            : config.ConnectionString);
        try
        {
            connection.Open();
            MeshSchema.Ensure(connection, config.ConnectionString);
            RequireSchema();
            config.StampCaller(connection);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}
