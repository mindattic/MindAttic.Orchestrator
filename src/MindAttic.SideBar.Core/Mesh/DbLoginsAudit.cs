using System.Diagnostics;
using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// <c>orchestrator db logins</c> (M.ORCH-T3227, part of M.ORCH-T3216): reads every <c>app_*</c> and <c>mesh_*</c> login on
/// mindattic-01 through <see cref="RemoteSqlAdmin"/> with the databases it is a user in and its roles, flags rights beyond what
/// was provisioned, and on this node opens each Vault Databases entry. Nothing here prints, logs or throws a password.
/// </summary>
public static class DbLoginsAudit
{
    public sealed record Login(string Name, bool Disabled, IReadOnlyList<string> ServerRoles, bool CreateAnyDatabase,
        IReadOnlyList<(string Database, string Roles)> Databases);

    /// <summary>One row per login: <c>name|disabled|server roles (comma list)|create-any-database</c>.</summary>
    public const string LoginsSql = """
        SELECT p.name + N'|' + CAST(p.is_disabled AS NVARCHAR(1)) + N'|'
            + ISNULL(STUFF((SELECT N',' + r.name FROM sys.server_role_members m JOIN sys.server_principals r ON r.principal_id = m.role_principal_id
                            WHERE m.member_principal_id = p.principal_id ORDER BY r.name FOR XML PATH(N'')), 1, 1, N''), N'') + N'|'
            + CASE WHEN EXISTS (SELECT 1 FROM sys.server_permissions sp WHERE sp.grantee_principal_id = p.principal_id
                                AND sp.permission_name = N'CREATE ANY DATABASE' AND sp.state IN ('G', 'W')) THEN N'1' ELSE N'0' END
        FROM sys.server_principals p
        WHERE p.type = 'S' AND (p.name LIKE N'app[_]%' OR p.name LIKE N'mesh[_]%') ORDER BY p.name;
        """;

    /// <summary>The user databases the provisioner can enter.</summary>
    public const string DatabasesSql = "SELECT name FROM sys.databases WHERE database_id > 4 AND state = 0 AND HAS_DBACCESS(name) = 1 ORDER BY name;";

    /// <summary>The login's database roles in <c>@db</c> (no row when it has no user there).</summary>
    public const string UserRolesSql = """
        DECLARE @sql NVARCHAR(MAX) = N'USE ' + QUOTENAME(@db) + N';
            SELECT ISNULL(STUFF((SELECT N'','' + r.name FROM sys.database_role_members m JOIN sys.database_principals r ON r.principal_id = m.role_principal_id
                                 WHERE m.member_principal_id = u.principal_id ORDER BY r.name FOR XML PATH(N'''')), 1, 1, N''''), N'''')
            FROM sys.database_principals u WHERE u.name = ' + QUOTENAME(@login, '''') + N' AND u.type = ''S'';';
        EXEC (@sql);
        """;

    /// <summary>Reads every audited login and where it is a user. Rows that don't parse are skipped.</summary>
    public static List<Login> Read(MeshDbShare.LocalSql sql)
    {
        var none = new Dictionary<string, object>();
        var dbs = sql.Query(DatabasesSql, none);
        var logins = new List<Login>();
        foreach (var row in sql.Query(LoginsSql, none))
        {
            var f = row.Split('|');
            if (f.Length != 4) continue;
            var users = new List<(string, string)>();
            foreach (var db in dbs)
                if (sql.Query(UserRolesSql, new Dictionary<string, object> { ["@db"] = db, ["@login"] = f[0] }) is [var roles, ..])
                    users.Add((db, roles));
            logins.Add(new Login(f[0], f[1] == "1", [.. f[2].Split(',', StringSplitOptions.RemoveEmptyEntries)], f[3] == "1", users));
        }
        return logins;
    }

    /// <summary>The shared mesh databases every node's mesh login reads and writes (MeshJoin grants it a user in each).</summary>
    public static readonly string[] SharedMeshDatabases = ["MindAttic.Mesh", "MindAttic.Tickets"];

    /// <summary>The databases a login is provisioned in, or null when that isn't known on this node: a node's own
    /// <c>mesh_&lt;machine&gt;</c> gets its store plus the shared databases every mesh login is a user in by design
    /// (<see cref="SharedMeshDatabases"/>, M.ORCH-T3250), any other login the databases of the entries that name it.</summary>
    public static IReadOnlyList<string>? Expected(string login, string? machine, IReadOnlyList<(string Name, VaultDatabasesFile.Entry Entry)> entries)
    {
        if (machine is not null && string.Equals(login, RemoteSqlAdmin.MeshLogin(machine), StringComparison.OrdinalIgnoreCase))
            return [RemoteSqlAdmin.HostStoreDatabase(machine), .. SharedMeshDatabases];
        var mine = entries.Where(e => string.Equals(e.Entry.User, login, StringComparison.OrdinalIgnoreCase))
            .Select(e => e.Entry.Database).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return mine.Count > 0 ? mine : null;
    }

    /// <summary>The <c>--create-databases</c> prefixes recorded for <paramref name="login"/> (beside the sealed file of each
    /// entry that names it, M.ORCH-T3251): databases starting with one are ones the login made itself.</summary>
    public static IReadOnlyList<string> Prefixes(string login, IReadOnlyList<(string Name, VaultDatabasesFile.Entry Entry)> entries) =>
        [.. entries.Where(e => string.Equals(e.Entry.User, login, StringComparison.OrdinalIgnoreCase))
            .Select(e => AppLogins.ReadPrefix(e.Entry.PasswordFile)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>What is wrong with <paramref name="login"/>: any server role, CREATE ANY DATABASE on a mesh login, and a user in a
    /// database outside <paramref name="expected"/> (when known).</summary>
    public static List<string> Flags(Login login, IReadOnlyList<string>? expected, IReadOnlyList<string>? prefixes = null)
    {
        var flags = new List<string>();
        if (login.ServerRoles.Count > 0) flags.Add("server roles beyond its grant: " + string.Join(", ", login.ServerRoles));
        if (login.CreateAnyDatabase && login.Name.StartsWith("mesh_", StringComparison.OrdinalIgnoreCase)) flags.Add("CREATE ANY DATABASE");
        if (expected is not null && login.Databases.Where(d => !expected.Contains(d.Database, StringComparer.OrdinalIgnoreCase)
            && !(prefixes ?? []).Any(p => d.Database.StartsWith(p, StringComparison.OrdinalIgnoreCase))).Select(d => d.Database).ToList() is { Count: > 0 } extra)
            flags.Add("a user in databases it wasn't provisioned for: " + string.Join(", ", extra));
        return flags;
    }

    /// <summary>The audit's report and whether every login is clean.</summary>
    public static (bool Ok, List<string> Lines) Audit(MeshDbShare.LocalSql sql, string? machine, VaultDatabasesFile registry)
    {
        var logins = Read(sql);
        var entries = registry.Hosts().Select(h => h.Name).Select(n => (Name: n, Entry: registry.Get(n))).Where(e => e.Entry is not null).Select(e => (e.Name, e.Entry!)).ToList();
        var lines = new List<string>();
        var ok = true;
        foreach (var l in logins)
        {
            var expected = Expected(l.Name, machine, entries);
            var flags = Flags(l, expected, Prefixes(l.Name, entries));
            ok &= flags.Count == 0;
            lines.Add($"{l.Name}{(l.Disabled ? " (disabled)" : "")}: " + (flags.Count == 0 ? "ok" : "FLAGGED"));
            lines.Add("  server roles: " + (l.ServerRoles.Count == 0 ? "(none)" : string.Join(", ", l.ServerRoles)) + (l.CreateAnyDatabase ? "; CREATE ANY DATABASE" : ""));
            lines.Add("  databases: " + (l.Databases.Count == 0 ? "(none)" : string.Join("; ", l.Databases.Select(d => $"{d.Database} [{(d.Roles.Length == 0 ? "no roles" : d.Roles)}]"))));
            if (expected is null) lines.Add("  provisioned databases: unknown on this node (no Vault Databases entry names it)");
            foreach (var f in flags) lines.Add("  FLAG: " + f);
        }
        if (logins.Count == 0) lines.Add("No app_* or mesh_* logins on the server.");
        return (ok, lines);
    }

    /// <summary>Opens <paramref name="connection"/>; throws when it can't. Tests pass a fake.</summary>
    public delegate void Opener(string connection);

    public static void OpenReal(string connection)
    {
        using var c = new SqlConnection(connection);
        c.Open();
    }

    /// <summary>Opens each Vault Databases entry on this node (only those <paramref name="include"/> takes, when given) and says ok or
    /// failed with the latency; never a password.</summary>
    public static (bool Ok, List<string> Lines) Probe(VaultDatabasesFile registry, Opener open, MeshSqlLogin.Protector? protector = null, int connectTimeoutSeconds = 15,
        Func<VaultDatabasesFile.Entry, bool>? include = null)
    {
        var lines = new List<string>();
        var ok = true;
        foreach (var (name, _) in registry.Hosts())
        {
            if (registry.Get(name) is not { } e || include?.Invoke(e) == false) continue;
            var b = new SqlConnectionStringBuilder
            {
                DataSource = e.Host, InitialCatalog = e.Database, Encrypt = true, TrustServerCertificate = e.TrustServerCertificate,
                ConnectTimeout = connectTimeoutSeconds > 0 ? connectTimeoutSeconds : 15, ApplicationName = "orchestrator db logins",
            };
            string? password = null;
            if (e.User is null) b.IntegratedSecurity = true;
            else
            {
                b.UserID = e.User;
                var sealedLogin = e.PasswordFile is { } f ? MeshSqlLogin.Read(f, protector) : null;
                if (sealedLogin is not { } s || !string.Equals(s.Login, e.User, StringComparison.OrdinalIgnoreCase))
                {
                    lines.Add($"{name}: failed ({e.User} on {e.Host}/{e.Database}; its sealed password is missing or doesn't unseal here)");
                    ok = false;
                    continue;
                }
                b.Password = password = s.Password;
            }
            var watch = Stopwatch.StartNew();
            try
            {
                open(b.ConnectionString);
                lines.Add($"{name}: ok ({watch.ElapsedMilliseconds} ms; {e.User ?? "integrated"} on {e.Host}/{e.Database})");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                var why = password is null ? ex.Message : MeshDbShare.Redact(ex.Message, password);
                lines.Add($"{name}: failed ({watch.ElapsedMilliseconds} ms; {why.Trim()})");
                ok = false;
            }
        }
        if (lines.Count == 0) lines.Add(include is null ? "No Vault Databases entries on this node." : "No Vault Databases entries to open on this node.");
        return (ok, lines);
    }
}
