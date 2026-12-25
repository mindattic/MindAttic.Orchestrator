using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// Each mesh node's roster readings (M.ORCH-T2812): one <c>mesh_accounts</c> row per machine and Claude account holding that
/// machine's last reading of the account's meter (5-hour and weekly percent used, their resets, and when it was read), as its
/// <see cref="AccountRoster"/> keeps it. A machine writes only its own rows (<see cref="MeshOwners"/>), so no node overwrites
/// another's reading; every node reads them all and <see cref="AccountRoster.Merge"/> takes the latest reading for each account
/// ahead of its own possibly stale local row, so a login's bars agree on every node's dashboard. On a shared database older than
/// <see cref="SchemaVersion"/> nothing is published or read.
/// </summary>
public sealed class MeshAccounts(MeshConfig config, int connectTimeoutSeconds = 0)
{
    /// <summary>The schema version that has <c>mesh_accounts</c>.</summary>
    public const int SchemaVersion = 9;

    /// <summary>One machine's reading of one account: <see cref="AccountRow"/> carrying only the account, its email and the reading.</summary>
    public sealed record Row(string Machine, AccountRow Reading);

    public string Machine => config.Machine;

    /// <summary>The hub's store on a spoke, which every read and write then goes through, no SQL opened (M.ORCH-T5604); null for this
    /// machine's own SQL.</summary>
    internal IMeshStore? Hub { get; init; }

    /// <summary>What this machine may publish when it is a member's own (M.ORCH-T5006); null on the owner's, where every row goes.</summary>
    internal KeptNode? Kept { get; init; }

    /// <summary>Built from this machine's mesh config, through the hub on a spoke; null when it isn't in a mesh.</summary>
    public static MeshAccounts? For(OrchestratorSettings settings, MeshConfig? config = null) =>
        (config ?? MeshConfig.Load()) is { } c ? new MeshAccounts(c, settings.MeshConnectTimeoutSeconds)
            { Hub = c.Store(settings) as HubMeshStore, Kept = KeptNode.Here() } : null;

    internal const string Schema = """
        IF OBJECT_ID(N'dbo.mesh_accounts') IS NULL
            CREATE TABLE dbo.mesh_accounts (
                machine NVARCHAR(128) NOT NULL,
                account NVARCHAR(200) NOT NULL,
                email NVARCHAR(256) NULL,
                five_hour_percent FLOAT NULL,
                five_hour_reset DATETIME2 NULL,
                week_percent FLOAT NULL,
                week_reset DATETIME2 NULL,
                read_at DATETIME2 NOT NULL,
                published DATETIME2 NOT NULL,
                CONSTRAINT PK_mesh_accounts PRIMARY KEY (machine, account));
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

    /// <summary>Writes this machine's reading of every row in <paramref name="local"/> that has one (its own roster, never a merged
    /// one), in one transaction; a row is only moved forward, never back to an older reading. False (nothing written) while the
    /// shared schema is older than <see cref="SchemaVersion"/>. Throws <see cref="SqlException"/> when the database can't be reached,
    /// and on a spoke <see cref="MeshStoreException"/> when the hub refuses it or can't answer.</summary>
    public bool Publish(IEnumerable<AccountRow> local)
    {
        if (Kept is { } kept && (local = [.. local.Where(r => kept.Lent(r.Email))]).Any() is false) return true;
        List<AccountRow> read = [.. local.Where(r => r.ReadUtc is not null && r.Account.Length > 0).GroupBy(r => r.Account).Select(g => g.MaxBy(r => r.ReadUtc)!)];
        if (Hub is { } hub)
            return MeshDatabases.AskHub(() => hub.AccountsPublishAsync(Guid.NewGuid().ToString(),
                [.. read.Select(r => r with { Org = null, Plan = null, SignedInUtc = null })]));
        using var connection = Open();
        if (!MeshSchema.Has(config.ConnectionString, SchemaVersion)) return false;
        using var tx = connection.BeginTransaction();
        foreach (var row in read)
        {
            using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText = """
                UPDATE dbo.mesh_accounts SET email = @e, five_hour_percent = @fp, five_hour_reset = @fr, week_percent = @wp, week_reset = @wr,
                    read_at = @r, published = SYSUTCDATETIME()
                WHERE machine = @m AND account = @a AND read_at <= @r;
                IF @@ROWCOUNT = 0 AND NOT EXISTS (SELECT 1 FROM dbo.mesh_accounts WHERE machine = @m AND account = @a)
                    INSERT dbo.mesh_accounts (machine, account, email, five_hour_percent, five_hour_reset, week_percent, week_reset, read_at, published)
                    VALUES (@m, @a, @e, @fp, @fr, @wp, @wr, @r, SYSUTCDATETIME());
                """;
            command.Parameters.AddWithValue("@m", config.Machine);
            command.Parameters.AddWithValue("@a", row.Account);
            command.Parameters.Add("@e", System.Data.SqlDbType.NVarChar, 256).Value = (object?)row.Email ?? DBNull.Value;
            command.Parameters.Add("@fp", System.Data.SqlDbType.Float).Value = (object?)row.FiveHourPercent ?? DBNull.Value;
            command.Parameters.Add("@fr", System.Data.SqlDbType.DateTime2).Value = (object?)row.FiveHourResetUtc ?? DBNull.Value;
            command.Parameters.Add("@wp", System.Data.SqlDbType.Float).Value = (object?)row.WeekPercent ?? DBNull.Value;
            command.Parameters.Add("@wr", System.Data.SqlDbType.DateTime2).Value = (object?)row.WeekResetUtc ?? DBNull.Value;
            command.Parameters.Add("@r", System.Data.SqlDbType.DateTime2).Value = row.ReadUtc!.Value;
            command.ExecuteNonQuery();
        }
        tx.Commit();
        return true;
    }

    /// <summary>Every machine's readings; empty while the shared schema is older than <see cref="SchemaVersion"/>.</summary>
    public IReadOnlyList<Row> Read()
    {
        if (Hub is { } hub) return MeshDatabases.AskHub(() => hub.AccountsAsync());
        using var connection = Open();
        if (!MeshSchema.Has(config.ConnectionString, SchemaVersion)) return [];
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT machine, account, email, five_hour_percent, five_hour_reset, week_percent, week_reset, read_at FROM dbo.mesh_accounts;
            """;
        var rows = new List<Row>();
        using var r = command.ExecuteReader();
        static DateTime? Utc(SqlDataReader r, int i) => r.IsDBNull(i) ? null : DateTime.SpecifyKind(r.GetDateTime(i), DateTimeKind.Utc);
        while (r.Read())
            rows.Add(new(r.GetString(0), new AccountRow
            {
                Account = r.GetString(1),
                Email = r.IsDBNull(2) ? null : r.GetString(2),
                FiveHourPercent = r.IsDBNull(3) ? null : r.GetDouble(3),
                FiveHourResetUtc = Utc(r, 4),
                WeekPercent = r.IsDBNull(5) ? null : r.GetDouble(5),
                WeekResetUtc = Utc(r, 6),
                ReadUtc = Utc(r, 7),
            }));
        return rows;
    }
}
