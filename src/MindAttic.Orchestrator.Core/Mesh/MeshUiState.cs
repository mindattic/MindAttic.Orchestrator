namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// The mesh-wide dashboard UI state (docs/MESH_ARCHITECTURE.md j, M.ORCH-T2912): one <c>mesh_ui_state</c> row per shared field,
/// its value as JSON, ordered by the <c>mesh_ui_rev</c> sequence and written only through <c>dbo.mesh_ui_set</c>, a last-writer-wins
/// register per key (mode <c>lww</c>) or, for a replayed offline edit, a write only when nobody changed the field since the writer
/// last saw it (mode <c>if-unchanged</c>). Every write carries the writer's <c>op_id</c>; a retried op returns the revision it
/// already got, from the row itself or from <c>mesh_ui_ops_seen</c> once a later write superseded it. Writers are serialised by an
/// application lock taken before the revision, so revisions commit in order and a reader that has seen revision N has seen every
/// revision below it. No owner trigger (any machine may set any field, like <c>mesh_pins</c>); a trigger stamps <c>set_by</c> with
/// the caller's machine so it can't be forged. On a shared database older than <see cref="SchemaVersion"/> there is no shared UI state.
/// </summary>
public static class MeshUiState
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
}
