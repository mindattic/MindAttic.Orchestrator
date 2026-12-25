using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Mesh;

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

    /// <summary>Where the <c>--create-databases</c> prefix is recorded: the sealed file's name plus <c>.prefix</c> (not a secret).</summary>
    public static string PrefixFile(string sealedFile) => sealedFile + ".prefix";

    /// <summary>Records <paramref name="prefix"/> beside <paramref name="sealedFile"/>, or removes the record when there is none
    /// (M.ORCH-T3251), so <c>db logins</c> knows the databases the login made itself are provisioned.</summary>
    public static void WritePrefix(string sealedFile, string? prefix)
    {
        var path = PrefixFile(sealedFile);
        if (prefix is null) { if (File.Exists(path)) File.Delete(path); }
        else File.WriteAllText(path, prefix);
    }

    /// <summary>The prefix recorded beside <paramref name="sealedFile"/>, or null.</summary>
    public static string? ReadPrefix(string? sealedFile)
    {
        try { return sealedFile is not null && File.Exists(PrefixFile(sealedFile)) && File.ReadAllText(PrefixFile(sealedFile)).Trim() is { Length: > 0 } p ? p : null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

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
        var (ok, lines, _) = Make(app, databases, entries, createPrefix, host, port, passwordChars, sql, registry, sealedFile, protector);
        return (ok, lines);
    }

    private static (List<string> Databases, List<(string Name, string Database)> Named) Plan(IReadOnlyList<string> databases,
        IReadOnlyList<(string Name, string Database)> entries)
    {
        var dbs = databases.Select(d => d.Trim()).Where(d => d.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return (dbs, entries.Count > 0 ? entries.ToList() : [.. dbs.Select(d => (Name: d, Database: d))]);
    }

    private static (bool Ok, List<string> Lines, string? Password) Make(string app, IReadOnlyList<string> databases,
        IReadOnlyList<(string Name, string Database)> entries, string? createPrefix, string host, int port, int passwordChars,
        MeshDbShare.LocalSql sql, VaultDatabasesFile registry, string sealedFile, MeshSqlLogin.Protector? protector)
    {
        var lines = new List<string>();
        if (!IsValidApp(app)) return (false, ["The app name must be 1 to 60 letters, digits, - or _."], null);
        var (dbs, named) = Plan(databases, entries);
        if (dbs.Count == 0) return (false, ["Name at least one --database."], null);
        if (dbs.FirstOrDefault(d => d.Length > 128) is { } longName) return (false, [$"{longName} is longer than 128 characters."], null);
        if (named.FirstOrDefault(e => !dbs.Contains(e.Database, StringComparer.OrdinalIgnoreCase)) is { Name: not null } stray)
            return (false, [$"The entry {stray.Name} names {stray.Database}, which isn't one of the --database values; nothing was changed."], null);
        var prefix = string.IsNullOrWhiteSpace(createPrefix) ? null : createPrefix.Trim();
        var login = LoginName(app);
        string? password = null;
        try
        {
            if (dbs.Where(d => !MeshDbShare.DatabaseExists(sql, d)).ToList() is { Count: > 0 } missing)
                return (false, [$"No database named {string.Join(", ", missing)} on the server; nothing was changed."], null);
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
            WritePrefix(sealedFile, prefix);
            foreach (var (name, db) in named) registry.Set(name, RemoteSqlAdmin.DataSource(host, port), db, login, sealedFile);

            lines.Add($"Login: {login} (password reset and sealed in {sealedFile})");
            lines.Add("db_owner in: " + string.Join(", ", dbs));
            lines.Add(prefix is null ? "CREATE ANY DATABASE: no" : $"CREATE ANY DATABASE: yes (its databases start with {prefix})");
            if (removed.Count > 0) lines.Add("Its user was dropped from: " + string.Join(", ", removed));
            lines.Add("Vault Databases entries: " + string.Join(", ", named.Select(e => $"{e.Name} -> {e.Database}")) + $" ({RemoteSqlAdmin.DataSource(host, port)})");
            return (true, lines, password);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var why = password is null ? ex.Message : MeshDbShare.Redact(ex.Message, password);
            lines.Add(password is null
                ? $"The server refused it ({why}); nothing was changed."
                : $"Provisioning {login} stopped ({why}); its password may have been reset without being kept here, so run this again.");
            return (false, lines, null);
        }
    }

    /// <summary>
    /// <c>db provision</c> on a mesh node (M.ORCH-T3226): refuses, making nothing, when any of <paramref name="peers"/> doesn't
    /// answer (<paramref name="reachable"/>; no secret is ever queued), then provisions as <see cref="Provision"/> does, records each
    /// entry in <c>mesh_databases</c> (<paramref name="record"/>: name, database) and hands the credential to every peer. When the
    /// record or any peer fails, the login is dropped and this machine's entries and sealed file removed. Never shows the password.
    /// Once <paramref name="hub"/> names a hub (M.ORCH-T5176), only that machine provisions (<paramref name="machine"/> is this one)
    /// and no peer is asked or handed anything: a spoke never gets a login.
    /// </summary>
    public static (bool Ok, List<string> Lines) ProvisionEverywhere(string app, IReadOnlyList<string> databases,
        IReadOnlyList<(string Name, string Database)> entries, string? createPrefix, string host, int port, int passwordChars,
        IReadOnlyList<string> peers, Func<string, string?> reachable, Action<string, string> record, MeshDbShare.Deliver deliver,
        MeshDbShare.LocalSql sql, VaultDatabasesFile registry, string sealedFile, MeshSqlLogin.Protector? protector = null,
        MeshHubOptions? hub = null, string? machine = null)
    {
        IReadOnlyList<string> refused = [];
        if (hub?.HubMachine is not null)
        {
            if (SpokeLogins.ProvisionRefusal(hub, machine ?? "") is { } refusal) return (false, [refusal]);
            (refused, peers) = (peers, []);
        }
        var down = peers.Select(p => (Peer: p, Why: reachable(p))).Where(d => d.Why is not null).ToList();
        if (down.Count > 0)
            return (false, [.. down.Select(d => $"{d.Peer} isn't reachable ({d.Why})."),
                "Nothing was made. Secrets are never queued: provision again once every paired peer is online."]);
        var (ok, lines, password) = Make(app, databases, entries, createPrefix, host, port, passwordChars, sql, registry, sealedFile, protector);
        if (!ok || password is null) return (false, lines);

        var (dbs, named) = Plan(databases, entries);
        var login = LoginName(app);
        var source = RemoteSqlAdmin.DataSource(host, port);
        string? failure = null;
        try { foreach (var (name, db) in named) record(name, db); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { failure = $"mesh_databases refused the entries ({MeshDbShare.Redact(ex.Message, password)})"; }
        foreach (var peer in failure is null ? peers : Array.Empty<string>())
        {
            foreach (var (name, db) in named)
            {
                int code;
                string output;
                try { (code, output) = deliver(peer, new MeshDbShare.Credential(name, source, db, login, password)); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { (code, output) = (1, ex.Message); }
                if (code == 0) continue;
                failure = $"{peer} didn't keep {name} ({MeshDbShare.Redact(output, password).Trim()})";
                break;
            }
            if (failure is not null) break;
        }
        if (failure is null)
        {
            lines.Add("Recorded in mesh_databases (remote): " + string.Join(", ", named.Select(e => e.Name)));
            lines.Add(refused.Count > 0 ? $"Refused to hand it to {string.Join(", ", refused)}: only the hub holds database logins."
                : peers.Count == 0 ? "Handed to: no paired mesh peers." : "Handed to: " + string.Join(", ", peers));
            return (true, lines);
        }

        var undone = new List<string>();
        try { foreach (var db in dbs) sql.Execute(MeshDbShare.RevokeSql, new Dictionary<string, object> { ["@login"] = login, ["@db"] = db }); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { undone.Add($"dropping {login} failed ({MeshDbShare.Redact(ex.Message, password)}), so drop it by hand"); }
        try
        {
            foreach (var (name, _) in named) registry.Remove(name);
            if (File.Exists(sealedFile)) File.Delete(sealedFile);
            if (File.Exists(PrefixFile(sealedFile))) File.Delete(PrefixFile(sealedFile));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            undone.Add($"removing this machine's entries failed ({ex.Message})");
        }
        return (false, [$"{failure}; {login} was dropped and this machine's entries and sealed password removed."
            + (undone.Count > 0 ? " But " + string.Join("; ", undone) + "." : "")]);
    }

    /// <summary>The <c>mesh_databases</c> kind of an app's database on mindattic-01, whose credential any paired node may hand over.</summary>
    public const string RemoteKind = "remote";

    /// <summary>Whether <paramref name="login"/> has <see cref="LoginName"/>'s form.</summary>
    public static bool IsLogin(string? login) =>
        login is { Length: > 4 } l && l.StartsWith(LoginPrefix, StringComparison.OrdinalIgnoreCase) && IsValidApp(l[LoginPrefix.Length..]);
}
