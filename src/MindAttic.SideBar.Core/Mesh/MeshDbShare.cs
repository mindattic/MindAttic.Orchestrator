using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// Sharing a node's own database with a peer (M.ORCH-T2718, docs/MESH_OPERATIONS.md "Sharing a node's own database"): the host
/// makes one SQL login per peer and database (<see cref="LoginName"/>), with data rights only, its random password made here and
/// never printed or logged, and hands it to the peer through the peer's gateway. The peer accepts it only from the machine
/// <c>mesh_databases</c> names as that database's host, and keeps it in its Vault Databases file with the password sealed
/// beside it (<see cref="VaultDatabasesFile"/>).
/// </summary>
public static class MeshDbShare
{
    /// <summary>What the host hands the peer. <see cref="ToString"/> never shows <see cref="Password"/>.</summary>
    public sealed record Credential(string Name, string Host, string Database, string Login, string Password)
    {
        public override string ToString() => $"Credential {{ Name = {Name}, Host = {Host}, Database = {Database}, Login = {Login}, Password = *** }}";
    }

    /// <summary>The host's local SQL Server, as its Windows user (the admin); tests pass fakes. Parameters are name/value pairs.</summary>
    public sealed record LocalSql(Action<string, IReadOnlyDictionary<string, object>> Execute,
        Func<string, IReadOnlyDictionary<string, object>, IReadOnlyList<string>> Query);

    /// <summary>The login prefix for granted peers, apart from each machine's own <c>mesh_&lt;machine&gt;</c> login.</summary>
    public const string LoginPrefix = "meshdb_";

    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";

    /// <summary><c>meshdb_&lt;peer&gt;_&lt;name&gt;</c>, lowercase, every character that isn't a letter or digit made <c>-</c>.</summary>
    public static string LoginName(string peer, string name) => LoginPrefix + Part(peer) + "_" + Part(name);

    private static string Part(string s) => new([.. s.Trim().ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')]);

    /// <summary>The peer a granted login was made for when it is <paramref name="name"/>'s, or null.</summary>
    public static string? PeerOf(string login, string name)
    {
        var suffix = "_" + Part(name);
        return login.StartsWith(LoginPrefix, StringComparison.OrdinalIgnoreCase) && login.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            && login.Length > LoginPrefix.Length + suffix.Length
            ? login[LoginPrefix.Length..^suffix.Length] : null;
    }

    /// <summary>A random password of <paramref name="length"/> letters and digits (at least one upper, lower and digit, for SQL
    /// Server's password policy).</summary>
    public static string NewPassword(int length)
    {
        length = Math.Clamp(length, 32, 128);
        while (true)
        {
            var p = RandomNumberGenerator.GetString(Alphabet, length);
            if (p.Any(char.IsAsciiLetterUpper) && p.Any(char.IsAsciiLetterLower) && p.Any(char.IsAsciiDigit)) return p;
        }
    }

    /// <summary>The local admin connection to <paramref name="instance"/> (default: this machine's default instance), Windows auth.</summary>
    public static string LocalConnection(string? instance, int connectTimeoutSeconds) => new SqlConnectionStringBuilder
    {
        DataSource = string.IsNullOrWhiteSpace(instance) ? "localhost" : instance.Trim(),
        InitialCatalog = "master",
        IntegratedSecurity = true,
        Encrypt = true,
        TrustServerCertificate = true,
        ConnectTimeout = connectTimeoutSeconds > 0 ? connectTimeoutSeconds : 15,
        ApplicationName = "orchestrator mesh db",
    }.ConnectionString;

    /// <summary>Runs on a real SQL Server at <paramref name="connectionString"/>.</summary>
    public static LocalSql Sql(string connectionString) => new(
        (sql, p) =>
        {
            using var c = new SqlConnection(connectionString);
            c.Open();
            using var cmd = Command(c, sql, p);
            cmd.ExecuteNonQuery();
        },
        (sql, p) =>
        {
            using var c = new SqlConnection(connectionString);
            c.Open();
            using var cmd = Command(c, sql, p);
            using var r = cmd.ExecuteReader();
            var rows = new List<string>();
            while (r.Read()) rows.Add(r.IsDBNull(0) ? "" : Convert.ToString(r.GetValue(0), System.Globalization.CultureInfo.InvariantCulture) ?? "");
            return rows;
        });

    private static SqlCommand Command(SqlConnection c, string sql, IReadOnlyDictionary<string, object> p)
    {
        var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (k, v) in p) cmd.Parameters.AddWithValue(k, v);
        return cmd;
    }

    /// <summary>Whether <paramref name="database"/> exists on the local server.</summary>
    public static bool DatabaseExists(LocalSql sql, string database) =>
        sql.Query("SELECT CASE WHEN DB_ID(@d) IS NULL THEN 0 ELSE 1 END;", new Dictionary<string, object> { ["@d"] = database }) is [ "1" ];

    /// <summary>Creates the login (or resets its password), its user in the database, and data rights only: db_datareader and
    /// db_datawriter, and out of db_owner if it was ever put there. Every name goes through QUOTENAME; the password is a
    /// parameter, quoted by QUOTENAME too, never part of the text.</summary>
    public const string GrantSql = """
        DECLARE @sql NVARCHAR(MAX);
        IF SUSER_ID(@login) IS NULL
            SET @sql = N'CREATE LOGIN ' + QUOTENAME(@login) + N' WITH PASSWORD = ' + QUOTENAME(@password, '''') + N', CHECK_POLICY = ON, CHECK_EXPIRATION = OFF, DEFAULT_DATABASE = ' + QUOTENAME(@db) + N';';
        ELSE
            SET @sql = N'ALTER LOGIN ' + QUOTENAME(@login) + N' WITH PASSWORD = ' + QUOTENAME(@password, '''') + N'; ALTER LOGIN ' + QUOTENAME(@login) + N' ENABLE;';
        EXEC (@sql);
        SET @sql = N'USE ' + QUOTENAME(@db) + N';
            IF USER_ID(' + QUOTENAME(@login, '''') + N') IS NULL CREATE USER ' + QUOTENAME(@login) + N' FOR LOGIN ' + QUOTENAME(@login) + N';
            IF IS_ROLEMEMBER(''db_owner'', ' + QUOTENAME(@login, '''') + N') = 1 ALTER ROLE [db_owner] DROP MEMBER ' + QUOTENAME(@login) + N';
            ALTER ROLE [db_datareader] ADD MEMBER ' + QUOTENAME(@login) + N';
            ALTER ROLE [db_datawriter] ADD MEMBER ' + QUOTENAME(@login) + N';';
        EXEC (@sql);
        """;

    /// <summary>Drops the user from the database and the login, each only when it exists.</summary>
    public const string RevokeSql = """
        DECLARE @sql NVARCHAR(MAX);
        IF DB_ID(@db) IS NOT NULL
        BEGIN
            SET @sql = N'USE ' + QUOTENAME(@db) + N'; IF USER_ID(' + QUOTENAME(@login, '''') + N') IS NOT NULL DROP USER ' + QUOTENAME(@login) + N';';
            EXEC (@sql);
        END
        IF SUSER_ID(@login) IS NOT NULL
        BEGIN
            SET @sql = N'DROP LOGIN ' + QUOTENAME(@login) + N';';
            EXEC (@sql);
        END
        """;

    /// <summary>The granted logins on the local server (<see cref="LoginPrefix"/>).</summary>
    public const string GrantsSql = "SELECT name FROM sys.server_principals WHERE type = 'S' AND name LIKE 'meshdb[_]%' ORDER BY name;";

    /// <summary>Hands a credential to a peer; exit 0 when the peer kept it, else 1 and why. Tests pass a fake.</summary>
    public delegate (int ExitCode, string Output) Deliver(string peer, Credential credential);

    /// <summary>
    /// <c>mesh db grant</c>'s work on the host: refuses when <paramref name="row"/> isn't this machine's, when the peer isn't
    /// reachable (<paramref name="reachable"/>; no secret is ever queued), then makes or resets the login and hands it over. When
    /// the peer doesn't keep it, the login is dropped again so no live password exists only here. Returns what to print (never
    /// the password) and whether it worked.
    /// </summary>
    public static (bool Ok, string Message) Grant(MeshDatabases.Row row, string machine, string peer, string hostAddress, int passwordChars,
        LocalSql sql, Func<string, string?> reachable, Deliver deliver)
    {
        if (!string.Equals(row.HostMachine, machine, StringComparison.OrdinalIgnoreCase))
            return (false, $"{row.Name} is hosted by {row.HostMachine}, not this machine: only its host grants it.");
        if (string.Equals(peer.Trim(), machine, StringComparison.OrdinalIgnoreCase))
            return (false, "This machine reaches its own databases with Windows authentication; grant another machine.");
        if (reachable(peer) is { } why)
            return (false, $"{peer} isn't reachable ({why}); nothing was made. Secrets are never queued: grant again once it is online.");
        var login = LoginName(peer, row.Name);
        var password = NewPassword(passwordChars);
        sql.Execute(GrantSql, new Dictionary<string, object> { ["@login"] = login, ["@password"] = password, ["@db"] = row.DatabaseName });
        var (code, output) = deliver(peer, new Credential(row.Name, hostAddress, row.DatabaseName, login, password));
        if (code == 0) return (true, $"Granted {peer} {row.Name} ({row.DatabaseName} at {hostAddress}) as {login}: data read and write only. {peer} keeps the password sealed.");
        sql.Execute(RevokeSql, new Dictionary<string, object> { ["@login"] = login, ["@db"] = row.DatabaseName });
        return (false, $"{peer} didn't keep the credential ({Redact(output, password).Trim()}); {login} was dropped again.");
    }

    /// <summary><paramref name="text"/> with <paramref name="secret"/> taken out wherever it shows.</summary>
    public static string Redact(string text, string secret) => secret.Length == 0 ? text : text.Replace(secret, "***", StringComparison.Ordinal);

    /// <summary>The credential in a gateway request's JSON, or null when it isn't one.</summary>
    public static Credential? Parse(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject o) return null;
            string? S(string k) => o[k] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;
            return S("name") is { } n && S("host") is { } h && S("database") is { } d && S("login") is { } l && o["password"] is JsonValue pv
                && pv.TryGetValue<string>(out var p) && p.Length > 0 ? new Credential(n, h, d, l, p) : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// <c>mesh db receive</c>'s work on the peer: keeps <paramref name="credential"/> from <paramref name="sender"/> only when
    /// <paramref name="rows"/> name <paramref name="sender"/> as its host and the login is the one that host makes for this
    /// machine, or, for a <see cref="AppLogins.RemoteKind"/> row (an app's database on mindattic-01, M.ORCH-T3226), from any
    /// paired node when the login is an app's <c>app_&lt;app&gt;</c>. The registry entry holds no password; it names the sealed
    /// file beside it. A <paramref name="spoke"/> keeps no app login, whoever hands it (M.ORCH-T5176). Returns the refusal, or null
    /// when kept.
    /// </summary>
    public static string? Accept(Credential credential, string sender, string machine, IReadOnlyList<MeshDatabases.Row> rows,
        VaultDatabasesFile registry, string sealedFile, MeshSqlLogin.Protector? protector = null, bool spoke = false)
    {
        if (spoke && AppLogins.IsLogin(credential.Login)) return $"{machine} is a spoke of the hub and keeps no app database login";
        var row = rows.FirstOrDefault(r => string.Equals(r.Name, credential.Name, StringComparison.OrdinalIgnoreCase));
        if (row is null) return $"no database named {credential.Name} is in mesh_databases";
        var remote = string.Equals(row.Kind, AppLogins.RemoteKind, StringComparison.OrdinalIgnoreCase);
        if (!remote && !string.Equals(row.HostMachine, sender, StringComparison.OrdinalIgnoreCase))
            return $"{credential.Name} is hosted by {row.HostMachine}, not {sender}";
        if (!string.Equals(row.DatabaseName, credential.Database, StringComparison.OrdinalIgnoreCase))
            return $"{credential.Name} is {row.DatabaseName} on its host, not {credential.Database}";
        if (remote && !AppLogins.IsLogin(credential.Login)) return $"{credential.Name} is opened only by an app's app_ login";
        if (!remote && !string.Equals(credential.Login, LoginName(machine, row.Name), StringComparison.OrdinalIgnoreCase))
            return $"the login isn't the one {sender} makes for {machine}";
        var parts = credential.Host.Split(',');
        var address = parts.Length == 1 || (remote && parts.Length == 2 && ushort.TryParse(parts[1], out _)) ? parts[0] : null;
        if (address is null || !System.Net.IPAddress.TryParse(address, out _)) return "the host address isn't an IP address";
        MeshSqlLogin.Write(credential.Login, credential.Password, sealedFile, protector);
        registry.Set(row.Name, credential.Host, credential.Database, credential.Login, sealedFile);
        return null;
    }

    /// <summary>Where a received database's password is sealed: <c>%APPDATA%\MindAttic\Mesh\db-&lt;name&gt;.json</c>.</summary>
    public static string SealedFile(string name) => Path.Combine(Path.GetDirectoryName(MeshConfig.FilePath)!, $"db-{Part(name)}.json");

    /// <summary>Where a received credential is sealed: an app login's in the app's file (<see cref="AppLogins.SealedFile"/>, the one
    /// its provisioning node uses), any other under its database name.</summary>
    public static string SealedFileFor(Credential credential) => AppLogins.IsLogin(credential.Login)
        ? AppLogins.SealedFile(credential.Login[AppLogins.LoginPrefix.Length..]) : SealedFile(credential.Name);

    /// <summary>The connection string for <paramref name="name"/> as its entry and sealed file give it, the password shown as
    /// <c>***</c> (or <c>(missing)</c> when the sealed file doesn't unseal here); null when there's no entry.</summary>
    public static string? RedactedConnection(VaultDatabasesFile registry, string name, MeshSqlLogin.Protector? protector = null)
    {
        if (registry.Get(name) is not { } e) return null;
        var b = new SqlConnectionStringBuilder { DataSource = e.Host, InitialCatalog = e.Database, Encrypt = true, TrustServerCertificate = e.TrustServerCertificate };
        if (e.User is null) b.IntegratedSecurity = true;
        else
        {
            b.UserID = e.User;
            var sealedLogin = e.PasswordFile is { } f ? MeshSqlLogin.Read(f, protector) : null;
            b.Password = sealedLogin is { } s && string.Equals(s.Login, e.User, StringComparison.OrdinalIgnoreCase) ? "***" : "(missing)";
        }
        return b.ConnectionString;
    }
}

/// <summary>
/// The peer's side of Vault's Databases bucket, <c>%APPDATA%\MindAttic\Databases\providers.json</c>: <c>{ "&lt;Name&gt;": { "host",
/// "database", "user", ... } }</c>, the format MindAttic.Vault's <c>DatabaseRegistry</c> reads. Written here rather than through
/// Vault's package because that class isn't published yet (M.VALT-T271); switch to it once it is. Vault's entries keep a
/// <c>password</c> in plain text, so this writes none: the password is DPAPI-sealed in <c>passwordFile</c> (MeshSqlLogin's
/// format), which Vault's DatabaseRegistry unseals into ConnectionStrings:&lt;Name&gt; (M.VALT-T271). Writes take Vault's <c>providers.json.lock</c> and swap the file atomically.
/// </summary>
public sealed class VaultDatabasesFile(string directory)
{
    public sealed record Entry(string Host, string Database, string? User, string? PasswordFile, bool TrustServerCertificate);

    public static VaultDatabasesFile Default { get; } = new(Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(MeshConfig.FilePath))!, "Databases"));

    public string FilePath => Path.Combine(directory, "providers.json");

    public Entry? Get(string name)
    {
        if (Load().FirstOrDefault(p => string.Equals(p.Key, name.Trim(), StringComparison.OrdinalIgnoreCase)).Value is not JsonObject o) return null;
        string? S(string k) => o[k] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s : null;
        return S("host") is { } h && S("database") is { } d
            ? new Entry(h, d, S("user"), S("passwordFile"), o["trustServerCertificate"] is JsonValue t && t.TryGetValue<bool>(out var b) && b) : null;
    }

    /// <summary>Every entry's name and host, for a check of what still points at this machine; nothing else is read out.</summary>
    public IReadOnlyList<(string Name, string Host)> Hosts() =>
        [.. Load().Where(p => p.Value is JsonObject o && o["host"] is JsonValue v && v.TryGetValue<string>(out _))
            .Select(p => (p.Key, (string)p.Value!["host"]!))];

    /// <summary>Adds or replaces <paramref name="name"/>, every other entry kept. Trusts the offered certificate until the host's is
    /// pinned (docs/MESH_ARCHITECTURE.md "A node's own databases").</summary>
    public void Set(string name, string host, string database, string user, string passwordFile)
    {
        Directory.CreateDirectory(directory);
        using var _ = Lock();
        var root = Load();
        foreach (var key in root.Select(p => p.Key).Where(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase)).ToList()) root.Remove(key);
        root[name] = new JsonObject
        {
            ["host"] = host, ["database"] = database, ["user"] = user, ["passwordFile"] = passwordFile, ["trustServerCertificate"] = true,
        };
        Save(root);
    }

    /// <summary>Takes <paramref name="name"/> out, every other entry kept; nothing changes when there's no such entry.</summary>
    public void Remove(string name)
    {
        if (!File.Exists(FilePath)) return;
        using var _ = Lock();
        var root = Load();
        var keys = root.Select(p => p.Key).Where(k => string.Equals(k, name.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        if (keys.Count == 0) return;
        foreach (var key in keys) root.Remove(key);
        Save(root);
    }

    private void Save(JsonObject root)
    {
        var temp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, FilePath, overwrite: true);
    }

    private JsonObject Load()
    {
        if (!File.Exists(FilePath)) return [];
        var text = File.ReadAllText(FilePath);
        if (string.IsNullOrWhiteSpace(text)) return [];
        return JsonNode.Parse(text) as JsonObject ?? throw new InvalidDataException($"{FilePath} isn't a JSON object; nothing was changed.");
    }

    private FileStream Lock()
    {
        var path = Path.Combine(directory, "providers.json.lock");
        for (var i = 0; ; i++)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
            catch (IOException) when (i < 50) { Thread.Sleep(100); }
        }
    }
}
