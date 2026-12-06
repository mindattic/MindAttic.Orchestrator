using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Term;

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
        "printf '%s\\n' \"" + BootstrapSql("$NEWPW") + "\" 'GO' | \"$SQLCMD\" -S \"$(" + MeshOverlays.Current.RemoteSelfAddressCommand + "),1433\" -U \"$USR\" -C -b",
        "echo ok");

    /// <summary>The T-SQL that makes or resets <see cref="Login"/> with <paramref name="password"/> (in the script, the shell
    /// variable holding it): dbcreator and securityadmin, out of sysadmin if it was ever put there, and a db_owner user in every
    /// user database (<see cref="UserDatabasesSql"/>) it doesn't already own (M.ORCH-T3238).</summary>
    public static string BootstrapSql(string password) =>
        $"IF SUSER_ID(N'{Login}') IS NULL CREATE LOGIN [{Login}] WITH PASSWORD = N'{password}', CHECK_POLICY = ON, CHECK_EXPIRATION = OFF, DEFAULT_DATABASE = [master]; " +
        $"ELSE BEGIN ALTER LOGIN [{Login}] WITH PASSWORD = N'{password}'; ALTER LOGIN [{Login}] ENABLE; END; " +
        $"ALTER SERVER ROLE [dbcreator] ADD MEMBER [{Login}]; " +
        $"ALTER SERVER ROLE [securityadmin] ADD MEMBER [{Login}]; " +
        $"IF IS_SRVROLEMEMBER(N'sysadmin', N'{Login}') = 1 ALTER SERVER ROLE [sysadmin] DROP MEMBER [{Login}]; " +
        DbOwnerEverywhereSql;

    /// <summary>The user databases on the server: past master, tempdb, model and msdb, online, writable, and not a
    /// <c>model_*</c> template.</summary>
    public const string UserDatabasesSql =
        "SELECT name FROM sys.databases WHERE database_id > 4 AND state_desc = N'ONLINE' AND is_read_only = 0 AND name NOT LIKE N'model[_]%'";

    /// <summary>In each of <see cref="UserDatabasesSql"/> not owned by <see cref="Login"/>, makes its user (or re-maps it) and puts it
    /// in db_owner; every name through QUOTENAME, safe to run again. One line with no <c>$</c>, backquote, double quote or backslash,
    /// so it sits inside the bootstrap script's double-quoted printf as is.</summary>
    public static string DbOwnerEverywhereSql =>
        $"DECLARE @l SYSNAME = N'{Login}', @d SYSNAME, @s NVARCHAR(MAX); " +
        $"DECLARE dbs CURSOR LOCAL FAST_FORWARD FOR {UserDatabasesSql} AND owner_sid <> SUSER_SID(@l) ORDER BY name; " +
        "OPEN dbs; FETCH NEXT FROM dbs INTO @d; " +
        "WHILE @@FETCH_STATUS = 0 BEGIN " +
        "SET @s = N'USE ' + QUOTENAME(@d) + N'; IF USER_ID(' + QUOTENAME(@l, '''') + N') IS NULL CREATE USER ' + QUOTENAME(@l) + N' FOR LOGIN ' + QUOTENAME(@l) + " +
        "N'; ELSE ALTER USER ' + QUOTENAME(@l) + N' WITH LOGIN = ' + QUOTENAME(@l) + N'; ALTER ROLE [db_owner] ADD MEMBER ' + QUOTENAME(@l) + N';'; " +
        "EXEC (@s); FETCH NEXT FROM dbs INTO @d; END; " +
        "CLOSE dbs; DEALLOCATE dbs;";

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

    /// <summary>The user databases the login can't enter.</summary>
    public static string NoAccessSql => UserDatabasesSql + " AND HAS_DBACCESS(name) = 0 ORDER BY name;";

    /// <summary><c>db admin check</c>'s work: the server's version (first line), the login's server roles and the user databases
    /// it can't enter; not ok when it is sysadmin, lacks dbcreator or securityadmin, or can't enter one.</summary>
    public static (bool Ok, List<string> Lines) Check(MeshDbShare.LocalSql sql)
    {
        var none = new Dictionary<string, object>();
        var version = sql.Query(VersionSql, none).FirstOrDefault() ?? "";
        var roles = sql.Query(RolesSql, none);
        var noAccess = sql.Query(NoAccessSql, none);
        var lines = new List<string>
        {
            "Server: " + version.Split('\n')[0].Trim(),
            $"{Login} roles: " + (roles.Count == 0 ? "(none)" : string.Join(", ", roles)),
        };
        var has = (string r) => roles.Contains(r, StringComparer.OrdinalIgnoreCase);
        var ok = has("dbcreator") && has("securityadmin") && !has("sysadmin");
        if (has("sysadmin")) lines.Add($"{Login} is sysadmin; run orchestrator db admin bootstrap again to take it out.");
        else if (!ok) lines.Add($"{Login} lacks dbcreator or securityadmin; run orchestrator db admin bootstrap again.");
        if (noAccess.Count > 0)
        {
            ok = false;
            lines.Add($"{Login} can't enter: {string.Join(", ", noAccess)}; run orchestrator db admin bootstrap again.");
        }
        return (ok, lines);
    }

    /// <summary>The collation every node store on mindattic-01 is made with (M.ORCH-T3220).</summary>
    public const string HostStoreCollation = "Latin1_General_100_BIN2";

    /// <summary>A node's store on mindattic-01: <c>MindAttic.Orchestrator.&lt;machine&gt;</c>.</summary>
    public static string HostStoreDatabase(string machine) => "MindAttic.Orchestrator." + machine.Trim();

    /// <summary>A node's own mesh login, <c>mesh_&lt;machine&gt;</c>.</summary>
    public static string MeshLogin(string machine) => "mesh_" + machine.Trim();

    /// <summary>Data and log file paths for <paramref name="database"/> under <paramref name="folder"/> on the Linux server.</summary>
    public static (string Data, string Log) HostStoreFiles(string folder, string database)
    {
        var f = folder.Trim().TrimEnd('/');
        return ($"{f}/{database}.mdf", $"{f}/{database}_log.ldf");
    }

    /// <summary>Creates the database (when missing) with its data and log files at @data and @log and collation
    /// <see cref="HostStoreCollation"/>, then makes @login's user in it (or re-maps it) and puts it in db_owner. Every name goes
    /// through QUOTENAME and arrives as a parameter; no other database is named.</summary>
    public const string HostStoreSql = """
        DECLARE @sql NVARCHAR(MAX);
        IF DB_ID(@db) IS NULL
        BEGIN
            SET @sql = N'CREATE DATABASE ' + QUOTENAME(@db)
                + N' ON PRIMARY (NAME = ' + QUOTENAME(@db + N'_data') + N', FILENAME = ' + QUOTENAME(@data, '''') + N')'
                + N' LOG ON (NAME = ' + QUOTENAME(@db + N'_log') + N', FILENAME = ' + QUOTENAME(@log, '''') + N')'
                + N' COLLATE Latin1_General_100_BIN2;';
            EXEC (@sql);
        END;
        SET @sql = N'USE ' + QUOTENAME(@db) + N';
            IF USER_ID(' + QUOTENAME(@login, '''') + N') IS NULL CREATE USER ' + QUOTENAME(@login) + N' FOR LOGIN ' + QUOTENAME(@login) + N';
            ELSE ALTER USER ' + QUOTENAME(@login) + N' WITH LOGIN = ' + QUOTENAME(@login) + N';
            ALTER ROLE [db_owner] ADD MEMBER ' + QUOTENAME(@login) + N';';
        EXEC (@sql);
        """;

    public const string LoginExistsSql = "SELECT CASE WHEN SUSER_ID(@login) IS NULL THEN 0 ELSE 1 END;";

    public const string CollationSql = "SELECT CONVERT(NVARCHAR(128), DATABASEPROPERTYEX(@db, 'Collation'));";

    /// <summary>Why <paramref name="folder"/> can't hold a node store's files, or null: an absolute Linux path of letters, digits,
    /// <c>/ . _ -</c>, whose file paths fit QUOTENAME's 128 characters.</summary>
    public static string? HostStoreFolderProblem(string folder, string database)
    {
        var f = folder.Trim();
        if (!f.StartsWith('/') || f.Contains("..", StringComparison.Ordinal)
            || !f.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '.' or '_' or '-'))
            return $"OrchestratorRemoteDataPath ({f}) isn't an absolute Linux folder of letters, digits, / . _ and -";
        var (data, log) = HostStoreFiles(f, database);
        return Math.Max(data.Length, log.Length) > 128 ? $"the file paths under {f} are longer than 128 characters" : null;
    }

    /// <summary>
    /// <c>db host-store</c>'s work (M.ORCH-T3220): <c>MindAttic.Orchestrator.&lt;machine&gt;</c> made on the server when missing,
    /// with its files under <paramref name="folder"/> and collation <see cref="HostStoreCollation"/>, and <c>mesh_&lt;machine&gt;</c>
    /// db_owner of that database only. Safe to run again. Returns whether it worked and what to print.
    /// </summary>
    public static (bool Ok, string Message) HostStore(MeshDbShare.LocalSql sql, string machine, string folder)
    {
        if (!GatewayRemotes.IsValidName(machine)) return (false, $"{machine} isn't a machine name.");
        var db = HostStoreDatabase(machine);
        var login = MeshLogin(machine);
        if (HostStoreFolderProblem(folder, db) is { } problem) return (false, problem + ".");
        if (sql.Query(LoginExistsSql, new Dictionary<string, object> { ["@login"] = login }) is not ["1"])
            return (false, $"the server has no login {login}; {machine} must join the mesh first. Nothing was made.");
        var (data, log) = HostStoreFiles(folder, db);
        sql.Execute(HostStoreSql, new Dictionary<string, object> { ["@db"] = db, ["@data"] = data, ["@log"] = log, ["@login"] = login });
        var collation = sql.Query(CollationSql, new Dictionary<string, object> { ["@db"] = db }).FirstOrDefault() ?? "";
        if (!string.Equals(collation, HostStoreCollation, StringComparison.OrdinalIgnoreCase))
            return (false, $"{db} is ready but its collation is {(collation.Length == 0 ? "unknown" : collation)}, not {HostStoreCollation}; {login} is db_owner of it.");
        return (true, $"{db} is ready ({HostStoreCollation}, files under {folder.Trim().TrimEnd('/')}); {login} is db_owner of it.");
    }
}
