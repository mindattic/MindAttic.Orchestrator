using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// Which Claude logins are signed in on which mesh machine (M.ORCH-T2593, docs/MESH_ARCHITECTURE.md b: "Claude logins stay per
/// machine"): one <c>mesh_logins</c> row per machine and login holding the login's email and a signed-in flag, nothing else. The
/// daemon's lease pass publishes this machine's rows; every dashboard reads them all into a machine x login grid. Credentials,
/// tokens and the Claude home's files never leave the machine: the flag is derived here and only the flag is sent.
/// </summary>
public sealed class MeshLogins(MeshConfig config, int connectTimeoutSeconds = 0)
{
    /// <summary>The schema version whose <c>mesh_logins</c> carries each login's display name and usage (M.ORCH-T2814).</summary>
    public const int UsageSchemaVersion = 8;

    /// <summary>One machine's word on one login. <see cref="PublishedUtc"/> is the database's clock; <see cref="Usage"/> is what that
    /// machine's dashboard last showed for it, when it published any (schema v8).</summary>
    public sealed record Row(string Machine, string Login, bool SignedIn, DateTime PublishedUtc = default, Usage? Usage = null);

    /// <summary>What a machine publishes for one login: its email and whether it's signed in there, and nothing more.</summary>
    public sealed record Local(string Login, bool SignedIn);

    /// <summary>A login's name and usage as the dashboard where it is signed in shows them on its tab (M.ORCH-T2814): weekly and
    /// 5-hour percent used and when each resets (UTC). Usage belongs to the login, and only a node holding its credentials can read it.</summary>
    public sealed record LocalUsage(string Login, string? DisplayName, double? WeeklyPercent, double? FiveHourPercent,
        DateTime? WeeklyResetsUtc, DateTime? FiveHourResetsUtc);

    /// <summary>A published <see cref="LocalUsage"/> as read back: <see cref="AgeSeconds"/> since it was written, by the database's clock.</summary>
    public sealed record Usage(string? DisplayName, double? WeeklyPercent, double? FiveHourPercent,
        DateTime? WeeklyResetsUtc, DateTime? FiveHourResetsUtc, int AgeSeconds);

    public string Machine => config.Machine;

    /// <summary>Built from this machine's mesh config; null when it isn't in a mesh.</summary>
    public static MeshLogins? For(OrchestratorSettings settings, MeshConfig? config = null) =>
        (config ?? MeshConfig.Load()) is { } c ? new MeshLogins(c, settings.MeshConnectTimeoutSeconds) : null;

    internal const string Schema = """
        IF OBJECT_ID(N'dbo.mesh_logins') IS NULL
            CREATE TABLE dbo.mesh_logins (
                machine NVARCHAR(128) NOT NULL,
                login NVARCHAR(256) NOT NULL,
                signed_in BIT NOT NULL,
                published DATETIME2 NOT NULL,
                CONSTRAINT PK_mesh_logins PRIMARY KEY (machine, login));
        """;

    /// <summary>Schema v8 (M.ORCH-T2814), an expand only: nullable usage columns no older build reads or writes.</summary>
    internal const string UsageSchema = """
        IF COL_LENGTH(N'dbo.mesh_logins', N'display_name') IS NULL
            ALTER TABLE dbo.mesh_logins ADD display_name NVARCHAR(200) NULL, weekly_pct REAL NULL, five_hour_pct REAL NULL,
                weekly_resets_at DATETIME2 NULL, five_hour_resets_at DATETIME2 NULL, usage_at DATETIME2 NULL;
        """;

    /// <summary>This machine's logins: every per-CLI login folder's email and whether its own member is signed in there (one
    /// signed in as another member counts as not). Reads only what <see cref="AccountDir.SignedIn"/> reads to decide that. The global
    /// login (<c>~/.claude</c>) counts as its email's, signed in while it is (M.ORCH-T3542): the dashboard shows that login's tab
    /// from it, whatever its own folder says, so the other nodes list it as signed in too.</summary>
    public static IReadOnlyList<Local> Here(AccountDirs dirs)
    {
        var global = dirs.GlobalSignedIn ? AccountDirs.Normalize(LoginLook.GlobalEmail(dirs)) : null;
        var own = dirs.All().Select(d => new Local(d.Email, d.SignedIn && d.BorrowedFrom is null || d.Email == global)).ToList();
        return global is null || own.Any(l => l.Login == global) ? own : [.. own, new Local(global, true)];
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
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Makes this machine's rows <paramref name="mine"/>, in one transaction: a login no longer listed is removed, one still
    /// listed is updated in place, so the usage its dashboard published (<see cref="PublishUsage"/>) stays. Throws
    /// <see cref="SqlException"/> when the shared database can't be reached.</summary>
    public void Publish(IReadOnlyList<Local> mine)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        DateTime start;
        using (var now = connection.CreateCommand())
        {
            now.Transaction = tx;
            now.CommandText = "SELECT SYSUTCDATETIME();";
            start = (DateTime)now.ExecuteScalar()!;
        }
        foreach (var login in mine.DistinctBy(l => l.Login.ToLowerInvariant()))
        {
            using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText = """
                UPDATE dbo.mesh_logins SET signed_in = @s, published = SYSUTCDATETIME() WHERE machine = @m AND login = @l;
                IF @@ROWCOUNT = 0 INSERT dbo.mesh_logins (machine, login, signed_in, published) VALUES (@m, @l, @s, SYSUTCDATETIME());
                """;
            command.Parameters.AddWithValue("@m", config.Machine);
            command.Parameters.AddWithValue("@l", login.Login.ToLowerInvariant());
            command.Parameters.AddWithValue("@s", login.SignedIn);
            command.ExecuteNonQuery();
        }
        using (var clear = connection.CreateCommand())
        {
            clear.Transaction = tx;
            clear.CommandText = "DELETE dbo.mesh_logins WHERE machine = @m AND published < @t;";
            clear.Parameters.AddWithValue("@m", config.Machine);
            clear.Parameters.Add("@t", System.Data.SqlDbType.DateTime2).Value = start;
            clear.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>Writes <paramref name="usage"/> onto this machine's rows for those logins while they're signed in here (M.ORCH-T2814);
    /// a login with no signed-in row here is skipped. False (nothing written) while the shared schema is older than
    /// <see cref="UsageSchemaVersion"/>. Throws <see cref="SqlException"/> when the shared database can't be reached.</summary>
    public bool PublishUsage(IReadOnlyList<LocalUsage> usage)
    {
        using var connection = Open();
        if (!MeshSchema.Has(config.ConnectionString, UsageSchemaVersion)) return false;
        foreach (var u in usage.DistinctBy(u => u.Login.ToLowerInvariant()))
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE dbo.mesh_logins SET display_name = @n, weekly_pct = @w, five_hour_pct = @f, weekly_resets_at = @wr,
                    five_hour_resets_at = @fr, usage_at = SYSUTCDATETIME()
                WHERE machine = @m AND login = @l AND signed_in = 1;
                """;
            command.Parameters.AddWithValue("@m", config.Machine);
            command.Parameters.AddWithValue("@l", u.Login.ToLowerInvariant());
            var name = u.DisplayName?.Trim() ?? "";
            command.Parameters.Add("@n", System.Data.SqlDbType.NVarChar, 200).Value = name.Length == 0 ? DBNull.Value : name.Length > 200 ? name[..200] : name;
            command.Parameters.Add("@w", System.Data.SqlDbType.Real).Value = u.WeeklyPercent is { } w ? (float)w : DBNull.Value;
            command.Parameters.Add("@f", System.Data.SqlDbType.Real).Value = u.FiveHourPercent is { } f ? (float)f : DBNull.Value;
            command.Parameters.Add("@wr", System.Data.SqlDbType.DateTime2).Value = u.WeeklyResetsUtc is { } wr ? wr.ToUniversalTime() : DBNull.Value;
            command.Parameters.Add("@fr", System.Data.SqlDbType.DateTime2).Value = u.FiveHourResetsUtc is { } fr ? fr.ToUniversalTime() : DBNull.Value;
            command.ExecuteNonQuery();
        }
        return true;
    }

    /// <summary>Every machine's rows, with each login's published usage from schema v8 on.</summary>
    public IReadOnlyList<Row> Read()
    {
        using var connection = Open();
        var usage = MeshSchema.Has(config.ConnectionString, UsageSchemaVersion);
        using var command = connection.CreateCommand();
        command.CommandText = usage
            ? """
              SELECT machine, login, signed_in, published, display_name, weekly_pct, five_hour_pct, weekly_resets_at, five_hour_resets_at,
                  DATEDIFF(SECOND, usage_at, SYSUTCDATETIME())
              FROM dbo.mesh_logins;
              """
            : "SELECT machine, login, signed_in, published FROM dbo.mesh_logins;";
        var rows = new List<Row>();
        using var reader = command.ExecuteReader();
        static DateTime? Utc(SqlDataReader r, int i) => r.IsDBNull(i) ? null : DateTime.SpecifyKind(r.GetDateTime(i), DateTimeKind.Utc);
        while (reader.Read())
            rows.Add(new(reader.GetString(0), reader.GetString(1), reader.GetBoolean(2), DateTime.SpecifyKind(reader.GetDateTime(3), DateTimeKind.Utc),
                usage && !reader.IsDBNull(9)
                    ? new Usage(reader.IsDBNull(4) ? null : reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetFloat(5),
                        reader.IsDBNull(6) ? null : reader.GetFloat(6), Utc(reader, 7), Utc(reader, 8), Math.Max(0, reader.GetInt32(9)))
                    : null));
        return rows;
    }

    /// <summary>The daemon's side: every <c>ClaimLeaseMinutes / 3</c>, as the lease pass, a background task publishes this machine's
    /// logins, so the tick never waits on the shared database. An unreachable database is left to the lease pass to report.</summary>
    public sealed class Keeper(Func<OrchestratorSettings, MeshLogins?>? meshFor = null, Func<IReadOnlyList<Local>>? here = null)
    {
        private Task? pass;
        private DateTime last = DateTime.MinValue;

        /// <summary>Why the last publish failed, or null when it landed.</summary>
        public string? Down { get; private set; }

        /// <summary>Starts a publish when one is due and none is running. Never waits on the shared database.</summary>
        public void Tick(OrchestratorSettings settings, DateTime nowUtc)
        {
            if ((meshFor ?? (s => For(s)))(settings) is not { } mesh || (pass is not null && !pass.IsCompleted)
                || nowUtc - last < TimeSpan.FromMinutes(Math.Max(1, settings.ClaimLeaseMinutes) / 3.0)) return;
            last = nowUtc;
            pass = Task.Run(() => Pass(mesh));
        }

        /// <summary>Waits for a running publish (tests and shutdown).</summary>
        public void Wait() => pass?.Wait();

        /// <summary>One publish, run synchronously.</summary>
        public void Pass(MeshLogins mesh)
        {
            try
            {
                mesh.Publish((here ?? (() => Here(new AccountDirs())))());
                Down = null;
            }
            catch (Exception ex) when (ex is SqlException or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                Down = ex.Message.Split('\n')[0].Trim();
            }
        }
    }

    /// <summary>The machine x login grid: every machine (the members' and those with rows) and every login any machine has, both
    /// sorted; a cell is true when that login is signed in on that machine, false when it isn't or the machine never said.</summary>
    public sealed record Grid(IReadOnlyList<string> Machines, IReadOnlyList<string> Logins, IReadOnlySet<string> SignedIn)
    {
        public bool IsSignedIn(string machine, string login) => SignedIn.Contains(Key(machine, login));

        internal static string Key(string machine, string login) => $"{machine.ToLowerInvariant()}|{login.ToLowerInvariant()}";

        public static Grid From(IEnumerable<Row> rows, IEnumerable<string> members)
        {
            var list = rows.ToList();
            var machines = members.Concat(list.Select(r => r.Machine)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
            var logins = list.Select(r => r.Login).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
            var signedIn = list.Where(r => r.SignedIn).Select(r => Key(r.Machine, r.Login)).ToHashSet(StringComparer.Ordinal);
            return new(machines, logins, signedIn);
        }
    }
}
