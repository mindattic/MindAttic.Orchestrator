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
    /// <summary>One machine's word on one login. <see cref="PublishedUtc"/> is the database's clock.</summary>
    public sealed record Row(string Machine, string Login, bool SignedIn, DateTime PublishedUtc = default);

    /// <summary>What a machine publishes for one login: its email and whether it's signed in there, and nothing more.</summary>
    public sealed record Local(string Login, bool SignedIn);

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

    /// <summary>This machine's logins: every per-CLI login folder's email and whether its own member is signed in there (one
    /// signed in as another member counts as not). Reads only what <see cref="AccountDir.SignedIn"/> reads to decide that.</summary>
    public static IReadOnlyList<Local> Here(AccountDirs dirs) =>
        [.. dirs.All().Select(d => new Local(d.Email, d.SignedIn && d.BorrowedFrom is null))];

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

    /// <summary>Replaces this machine's rows with <paramref name="mine"/>, in one transaction. Throws <see cref="SqlException"/> when
    /// the shared database can't be reached.</summary>
    public void Publish(IReadOnlyList<Local> mine)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        using (var clear = connection.CreateCommand())
        {
            clear.Transaction = tx;
            clear.CommandText = "DELETE dbo.mesh_logins WHERE machine = @m;";
            clear.Parameters.AddWithValue("@m", config.Machine);
            clear.ExecuteNonQuery();
        }
        foreach (var login in mine.DistinctBy(l => l.Login.ToLowerInvariant()))
        {
            using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText = "INSERT dbo.mesh_logins (machine, login, signed_in, published) VALUES (@m, @l, @s, SYSUTCDATETIME());";
            command.Parameters.AddWithValue("@m", config.Machine);
            command.Parameters.AddWithValue("@l", login.Login.ToLowerInvariant());
            command.Parameters.AddWithValue("@s", login.SignedIn);
            command.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>Every machine's rows.</summary>
    public IReadOnlyList<Row> Read()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT machine, login, signed_in, published FROM dbo.mesh_logins;";
        var rows = new List<Row>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            rows.Add(new(reader.GetString(0), reader.GetString(1), reader.GetBoolean(2), DateTime.SpecifyKind(reader.GetDateTime(3), DateTimeKind.Utc)));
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
