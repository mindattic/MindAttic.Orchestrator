using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Mesh;

namespace MindAttic.Orchestrator.Settings;

/// <summary>
/// Admin access to SQL Server on mindattic-01 (M.ORCH-T3219, part of M.ORCH-T3203): <c>orchestrator db admin bootstrap</c> has
/// the server make or reset <see cref="Login"/> (dbcreator and securityadmin, never sysadmin) through sqlcmd as sa, the sa
/// password read on the server from <c>/etc/gadfly/env</c> into SQLCMDPASSWORD so it never leaves the box or shows on argv. The
/// provisioner's password is made here, travels only on ssh's standard input, and is DPAPI-sealed beside the mesh config as
/// Vault Databases entry <see cref="EntryName"/>. Nothing here prints, logs or throws a password.
/// </summary>
public static class RemoteSqlAdmin
{
    /// <summary>The Vault Databases entry the provisioner's connection is kept under.</summary>
    public const string EntryName = "mindattic-01-admin";

    /// <summary>The SQL login the node provisions with.</summary>
    public const string Login = "mindattic_provisioner";

    public const string DefaultServer = "mindattic-01";
    public const string DefaultHost = "100.78.183.37";
    public const int DefaultPort = 1433;

    /// <summary>Runs <paramref name="script"/> as root on <paramref name="server"/> with <paramref name="stdin"/> on its standard
    /// input; exit code and combined output. Only the script, never a secret, may go on the command line. Tests pass a fake.</summary>
    public delegate (int ExitCode, string Output) SshRun(string server, string script, string stdin);

    /// <summary>
    /// The bash run on the server: reads the new password from the first line of standard input (letters and digits only, else
    /// it stops), takes the sa login and password from <c>ConnectionStrings__Gadfly</c> in <c>/etc/gadfly/env</c>, and pipes the
    /// T-SQL into sqlcmd on its standard input; printf is a shell builtin, so the password shows on no process's argv.
    /// </summary>
    public static string BootstrapScript => string.Join('\n',
        "set -e",
        "IFS= read -r NEWPW",
        "case \"$NEWPW\" in ''|*[!A-Za-z0-9]*) echo 'the password on standard input is empty or not letters and digits' >&2; exit 3;; esac",
        "CS=$(grep -m1 '^ConnectionStrings__Gadfly=' /etc/gadfly/env)",
        "USR=$(printf '%s' \"$CS\" | sed -E 's/.*(User ID|UID)=([^;]*).*/\\2/I')",
        "export SQLCMDPASSWORD=$(printf '%s' \"$CS\" | sed -E 's/.*Password=([^;]*).*/\\1/I')",
        "SQLCMD=$(command -v sqlcmd || ls /opt/mssql-tools18/bin/sqlcmd /opt/mssql-tools/bin/sqlcmd 2>/dev/null | head -1)",
        "printf '%s\\n' \"" + BootstrapSql("$NEWPW") + "\" 'GO' | \"$SQLCMD\" -S \"$(tailscale ip -4 | head -1),1433\" -U \"$USR\" -C -b",
        "echo ok");

    /// <summary>The T-SQL that makes or resets <see cref="Login"/> with <paramref name="password"/> (in the script, the shell
    /// variable holding it): dbcreator and securityadmin, and out of sysadmin if it was ever put there.</summary>
    public static string BootstrapSql(string password) =>
        $"IF SUSER_ID(N'{Login}') IS NULL CREATE LOGIN [{Login}] WITH PASSWORD = N'{password}', CHECK_POLICY = ON, CHECK_EXPIRATION = OFF, DEFAULT_DATABASE = [master]; " +
        $"ELSE BEGIN ALTER LOGIN [{Login}] WITH PASSWORD = N'{password}'; ALTER LOGIN [{Login}] ENABLE; END; " +
        $"ALTER SERVER ROLE [dbcreator] ADD MEMBER [{Login}]; " +
        $"ALTER SERVER ROLE [securityadmin] ADD MEMBER [{Login}]; " +
        $"IF IS_SRVROLEMEMBER(N'sysadmin', N'{Login}') = 1 ALTER SERVER ROLE [sysadmin] DROP MEMBER [{Login}];";

    /// <summary>Where the provisioner's password is sealed: <c>%APPDATA%\MindAttic\Mesh\db-mindattic-01-admin.json</c>.</summary>
    public static string SealedFile => MeshDbShare.SealedFile(EntryName);

    /// <summary>The entry's data source: the host alone on the default port, else <c>host,port</c>.</summary>
    public static string DataSource(string host, int port) => port is DefaultPort or <= 0 ? host.Trim() : $"{host.Trim()},{port}";

    /// <summary>
    /// <c>db admin bootstrap</c>'s work: a new password made here, the server's login made or reset with it over ssh, then the
    /// password sealed in <paramref name="sealedFile"/> and the entry written to <paramref name="registry"/>. When ssh fails
    /// nothing is written. Returns what to print (never the password) and whether it worked.
    /// </summary>
    public static (bool Ok, string Message) Bootstrap(string server, string host, int port, int passwordChars, SshRun ssh,
        VaultDatabasesFile registry, string sealedFile, MeshSqlLogin.Protector? protector = null, Action<string>? log = null)
    {
        var password = MeshDbShare.NewPassword(passwordChars);
        log?.Invoke($"Making or resetting {Login} on {server} over ssh (sqlcmd as sa, its password read on the server).");
        int code;
        string output;
        try { (code, output) = ssh(server, BootstrapScript, password + "\n"); }
        catch (Exception ex) { return (false, $"ssh to {server} failed ({MeshDbShare.Redact(ex.Message, password)}); nothing was written."); }
        if (code != 0) return (false, $"{server} didn't make {Login} (exit {code}: {MeshDbShare.Redact(output, password).Trim()}); nothing was written.");
        MeshSqlLogin.Write(Login, password, sealedFile, protector);
        registry.Set(EntryName, DataSource(host, port), "master", Login, sealedFile);
        log?.Invoke($"Sealed {Login}'s password in {sealedFile}.");
        return (true, $"{Login} is ready on {server} (dbcreator, securityadmin), kept as Vault Databases entry {EntryName} ({DataSource(host, port)}).");
    }

    /// <summary>The provisioner's connection string from its entry and sealed file, or null with why.</summary>
    public static (string? Connection, string? Problem) Connection(VaultDatabasesFile? registry = null, MeshSqlLogin.Protector? protector = null,
        int connectTimeoutSeconds = 15)
    {
        if ((registry ?? VaultDatabasesFile.Default).Get(EntryName) is not { } e) return (null, $"there's no Vault Databases entry {EntryName}; run orchestrator db admin bootstrap");
        if (e.User is null || e.PasswordFile is null) return (null, $"the entry {EntryName} names no login or sealed password file");
        if (MeshSqlLogin.Read(e.PasswordFile, protector) is not { } s || !string.Equals(s.Login, e.User, StringComparison.OrdinalIgnoreCase))
            return (null, $"{e.PasswordFile} is missing or doesn't unseal for this user; run orchestrator db admin bootstrap again");
        return (new SqlConnectionStringBuilder
        {
            DataSource = e.Host,
            InitialCatalog = e.Database,
            UserID = e.User,
            Password = s.Password,
            Encrypt = true,
            TrustServerCertificate = e.TrustServerCertificate,
            ConnectTimeout = connectTimeoutSeconds > 0 ? connectTimeoutSeconds : 15,
            ApplicationName = "orchestrator db admin",
        }.ConnectionString, null);
    }

    /// <summary>The server as the provisioner, or null with why.</summary>
    public static (MeshDbShare.LocalSql? Sql, string? Problem) Sql(VaultDatabasesFile? registry = null, MeshSqlLogin.Protector? protector = null,
        int connectTimeoutSeconds = 15)
    {
        var (connection, problem) = Connection(registry, protector, connectTimeoutSeconds);
        return connection is null ? (null, problem) : (MeshDbShare.Sql(connection), null);
    }

    public const string VersionSql = "SELECT @@VERSION;";

    public const string RolesSql = """
        SELECT r.name FROM sys.server_role_members m
        JOIN sys.server_principals r ON r.principal_id = m.role_principal_id
        JOIN sys.server_principals p ON p.principal_id = m.member_principal_id
        WHERE p.name = SUSER_SNAME() ORDER BY r.name;
        """;

    /// <summary><c>db admin check</c>'s work: the server's version (first line) and the login's server roles; not ok when it is
    /// sysadmin or lacks dbcreator or securityadmin.</summary>
    public static (bool Ok, List<string> Lines) Check(MeshDbShare.LocalSql sql)
    {
        var none = new Dictionary<string, object>();
        var version = sql.Query(VersionSql, none).FirstOrDefault() ?? "";
        var roles = sql.Query(RolesSql, none);
        var lines = new List<string>
        {
            "Server: " + version.Split('\n')[0].Trim(),
            $"{Login} roles: " + (roles.Count == 0 ? "(none)" : string.Join(", ", roles)),
        };
        var has = (string r) => roles.Contains(r, StringComparer.OrdinalIgnoreCase);
        var ok = has("dbcreator") && has("securityadmin") && !has("sysadmin");
        if (has("sysadmin")) lines.Add($"{Login} is sysadmin; run orchestrator db admin bootstrap again to take it out.");
        else if (!ok) lines.Add($"{Login} lacks dbcreator or securityadmin; run orchestrator db admin bootstrap again.");
        return (ok, lines);
    }
}
