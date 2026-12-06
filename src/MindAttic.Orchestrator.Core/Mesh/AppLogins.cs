using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// One SQL login per app on mindattic-01 (M.ORCH-T3225, part of M.ORCH-T3216): <c>orchestrator db provision</c> makes or resets
/// <c>app_&lt;app&gt;</c> through <see cref="RemoteSqlAdmin"/>, its password made here (<see cref="MeshDbShare.NewPassword"/>) and
/// passed to the server only as a parameter, a db_owner user in only the named databases, and CREATE ANY DATABASE only when
/// asked. The password is sealed beside the mesh config and each ConnectionStrings name gets a Vault Databases entry naming
/// that sealed file. Nothing here prints, logs or throws the password.
/// </summary>
public static class AppLogins
{
    public const string LoginPrefix = "app_";

    /// <summary><c>app_&lt;app&gt;</c>, lowercase, every character that isn't a letter or digit made <c>_</c>.</summary>
    public static string LoginName(string app) =>
        LoginPrefix + new string([.. app.Trim().ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_')]);

    /// <summary>Whether <paramref name="app"/> makes a login: 1 to 60 letters, digits, <c>-</c> or <c>_</c>.</summary>
    public static bool IsValidApp(string? app) =>
        app?.Trim() is { Length: > 0 and <= 60 } a && a.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>Where the app's password is sealed: <c>%APPDATA%\MindAttic\Mesh\db-app-&lt;app&gt;.json</c>.</summary>
    public static string SealedFile(string app) => MeshDbShare.SealedFile("app-" + app);

    /// <summary>An <c>--entry</c> value, <c>&lt;ConnectionStringsName&gt;=&lt;database&gt;</c>, or null when it isn't one.</summary>
    public static (string Name, string Database)? ParseEntry(string? value)
    {
        var i = value?.IndexOf('=') ?? -1;
        if (i <= 0) return null;
        var (name, db) = (value![..i].Trim(), value[(i + 1)..].Trim());
        return name.Length > 0 && db.Length > 0 ? (name, db) : null;
    }

    /// <summary>Makes the login or resets its password (CHECK_POLICY ON either way), then grants CREATE ANY DATABASE when
    /// <c>@createAny</c> is 1 and revokes it otherwise. Every name goes through QUOTENAME; the password is a parameter.</summary>
    public const string LoginSql = """
        DECLARE @sql NVARCHAR(MAX);
        IF SUSER_ID(@login) IS NULL
            SET @sql = N'CREATE LOGIN ' + QUOTENAME(@login) + N' WITH PASSWORD = ' + QUOTENAME(@password, '''') + N', CHECK_POLICY = ON, CHECK_EXPIRATION = OFF, DEFAULT_DATABASE = ' + QUOTENAME(@db) + N';';
        ELSE
            SET @sql = N'ALTER LOGIN ' + QUOTENAME(@login) + N' WITH PASSWORD = ' + QUOTENAME(@password, '''') + N', CHECK_POLICY = ON; ALTER LOGIN ' + QUOTENAME(@login) + N' ENABLE;';
        EXEC (@sql);
        IF @createAny = 1
            SET @sql = N'GRANT CREATE ANY DATABASE TO ' + QUOTENAME(@login) + N';';
        ELSE
            SET @sql = N'REVOKE CREATE ANY DATABASE FROM ' + QUOTENAME(@login) + N';';
        EXEC (@sql);
        """;

    /// <summary>The login's user in <c>@db</c> (made, or remapped to the login when it was left orphaned) in db_owner.</summary>
    public const string OwnerSql = """
        DECLARE @sql NVARCHAR(MAX) = N'USE ' + QUOTENAME(@db) + N';
            IF USER_ID(' + QUOTENAME(@login, '''') + N') IS NULL CREATE USER ' + QUOTENAME(@login) + N' FOR LOGIN ' + QUOTENAME(@login) + N';
            ELSE ALTER USER ' + QUOTENAME(@login) + N' WITH LOGIN = ' + QUOTENAME(@login) + N';
            ALTER ROLE [db_owner] ADD MEMBER ' + QUOTENAME(@login) + N';';
        EXEC (@sql);
        """;

    /// <summary>The user databases the provisioner can enter, to take the login's user out of the ones not named.</summary>
    public const string DatabasesSql = "SELECT name FROM sys.databases WHERE database_id > 4 AND state = 0 AND HAS_DBACCESS(name) = 1 ORDER BY name;";

    /// <summary>Drops the login's user from <c>@db</c> when it has one; returns 1 when it dropped one, else 0.</summary>
    public const string DropUserSql = """
        DECLARE @sql NVARCHAR(MAX) = N'USE ' + QUOTENAME(@db) + N'; IF USER_ID(' + QUOTENAME(@login, '''') + N') IS NOT NULL BEGIN DROP USER ' + QUOTENAME(@login) + N'; SELECT 1; END ELSE SELECT 0;';
        EXEC (@sql);
        """;

    /// <summary>
    /// <c>db provision</c>'s work: refuses when a named database is missing or an entry names a database not in
    /// <paramref name="databases"/> (nothing changed), then makes or resets the login with a new password, makes it db_owner in
    /// each named database and takes its user out of every other one (but databases starting with
    /// <paramref name="createPrefix"/>, which it made itself), seals the password in <paramref name="sealedFile"/> and writes one
    /// entry per ConnectionStrings name (each database under its own name when <paramref name="entries"/> is empty). Returns
    /// what to print (never the password) and whether it worked.
    /// </summary>
    public static (bool Ok, List<string> Lines) Provision(string app, IReadOnlyList<string> databases,
        IReadOnlyList<(string Name, string Database)> entries, string? createPrefix, string host, int port, int passwordChars,
        MeshDbShare.LocalSql sql, VaultDatabasesFile registry, string sealedFile, MeshSqlLogin.Protector? protector = null)
    {
        var lines = new List<string>();
        if (!IsValidApp(app)) return (false, ["The app name must be 1 to 60 letters, digits, - or _."]);
        var dbs = databases.Select(d => d.Trim()).Where(d => d.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (dbs.Count == 0) return (false, ["Name at least one --database."]);
        if (dbs.FirstOrDefault(d => d.Length > 128) is { } longName) return (false, [$"{longName} is longer than 128 characters."]);
        var named = entries.Count > 0 ? entries.ToList() : [.. dbs.Select(d => (Name: d, Database: d))];
        if (named.FirstOrDefault(e => !dbs.Contains(e.Database, StringComparer.OrdinalIgnoreCase)) is { Name: not null } stray)
            return (false, [$"The entry {stray.Name} names {stray.Database}, which isn't one of the --database values; nothing was changed."]);
        var prefix = string.IsNullOrWhiteSpace(createPrefix) ? null : createPrefix.Trim();
        var login = LoginName(app);
        string? password = null;
        try
        {
            if (dbs.Where(d => !MeshDbShare.DatabaseExists(sql, d)).ToList() is { Count: > 0 } missing)
                return (false, [$"No database named {string.Join(", ", missing)} on the server; nothing was changed."]);
            password = MeshDbShare.NewPassword(passwordChars);
            sql.Execute(LoginSql, new Dictionary<string, object>
            {
                ["@login"] = login, ["@password"] = password, ["@db"] = dbs[0], ["@createAny"] = prefix is null ? 0 : 1,
            });
            foreach (var db in dbs) sql.Execute(OwnerSql, new Dictionary<string, object> { ["@login"] = login, ["@db"] = db });
            var removed = new List<string>();
            foreach (var db in sql.Query(DatabasesSql, new Dictionary<string, object>()))
            {
                if (dbs.Contains(db, StringComparer.OrdinalIgnoreCase)) continue;
                if (prefix is not null && db.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (sql.Query(DropUserSql, new Dictionary<string, object> { ["@login"] = login, ["@db"] = db }) is ["1"]) removed.Add(db);
            }
            MeshSqlLogin.Write(login, password, sealedFile, protector);
            foreach (var (name, db) in named) registry.Set(name, RemoteSqlAdmin.DataSource(host, port), db, login, sealedFile);

            lines.Add($"Login: {login} (password reset and sealed in {sealedFile})");
            lines.Add("db_owner in: " + string.Join(", ", dbs));
            lines.Add(prefix is null ? "CREATE ANY DATABASE: no" : $"CREATE ANY DATABASE: yes (its databases start with {prefix})");
            if (removed.Count > 0) lines.Add("Its user was dropped from: " + string.Join(", ", removed));
            lines.Add("Vault Databases entries: " + string.Join(", ", named.Select(e => $"{e.Name} -> {e.Database}")) + $" ({RemoteSqlAdmin.DataSource(host, port)})");
            return (true, lines);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var why = password is null ? ex.Message : MeshDbShare.Redact(ex.Message, password);
            lines.Add(password is null
                ? $"The server refused it ({why}); nothing was changed."
                : $"Provisioning {login} stopped ({why}); its password may have been reset without being kept here, so run this again.");
            return (false, lines);
        }
    }
}
