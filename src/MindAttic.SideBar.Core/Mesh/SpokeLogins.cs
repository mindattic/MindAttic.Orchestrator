using System.Net;
using System.Net.NetworkInformation;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Setup;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// No database login lives on a spoke (M.ORCH-T5176, docs/contracts/HUB_STORE.md "Not served to a spoke"): what
/// <c>orchestrator db logins</c> reports there, and <c>db logins --revoke-spoke &lt;machine&gt;</c>, which takes back the app logins
/// handed out before the hub (M.ORCH-T3228). The hub prints the T-SQL and commands and changes nothing; the spoke removes its own
/// app entries and sealed files. Nothing here reads a password.
/// </summary>
public static class SpokeLogins
{
    /// <summary>One app login known on this node. <paramref name="SealedFile"/> is null when no file is recorded.</summary>
    public sealed record AppLogin(string Name, IReadOnlyList<(string Name, VaultDatabasesFile.Entry Entry)> Entries, string? SealedFile)
    {
        public string App => Name[AppLogins.LoginPrefix.Length..];
    }

    /// <summary>Why this machine can't provision an app login, or null: once a hub is named, only the hub does.</summary>
    public static string? ProvisionRefusal(MeshHubOptions hub, string machine) =>
        hub.HubMachine is { } h && !hub.IsHub(machine)
            ? $"{machine} isn't the hub ({h} is): app database logins are made and kept only there. Nothing was made." : null;

    /// <summary>This machine's own IP addresses.</summary>
    public static IReadOnlyList<string> LocalAddresses()
    {
        try
        {
            return [.. NetworkInterface.GetAllNetworkInterfaces().SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address.ToString())];
        }
        catch (NetworkInformationException) { return []; }
    }

    /// <summary>Whether an entry's host is this machine: a local name (<see cref="LocalSqlCheck.IsLocal"/>), a loopback address,
    /// <paramref name="machine"/> or one of <paramref name="addresses"/>, whatever its instance or port.</summary>
    public static bool IsHere(string host, string machine, IReadOnlyList<string> addresses)
    {
        if (LocalSqlCheck.IsLocal(host)) return true;
        var s = host.Trim();
        if (s.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase)) s = s[4..];
        var cut = s.IndexOfAny(['\\', ',']);
        s = (cut < 0 ? s : s[..cut]).Trim();
        return string.Equals(s, machine, StringComparison.OrdinalIgnoreCase) || addresses.Contains(s, StringComparer.OrdinalIgnoreCase)
            || (IPAddress.TryParse(s, out var ip) && IPAddress.IsLoopback(ip));
    }

    private static List<(string Name, VaultDatabasesFile.Entry Entry)> Entries(VaultDatabasesFile registry) =>
        [.. registry.Hosts().Select(h => (h.Name, Entry: registry.Get(h.Name))).Where(e => e.Entry is not null).Select(e => (e.Name, e.Entry!))];

    /// <summary>One finding per Vault Databases entry that points at another machine; none means the spoke is clean.</summary>
    public static List<string> Findings(VaultDatabasesFile registry, string machine, IReadOnlyList<string> addresses) =>
        [.. Entries(registry).Where(e => !IsHere(e.Entry.Host, machine, addresses))
            .Select(e => $"{e.Name}: points at another machine ({e.Entry.User ?? "integrated"} on {e.Entry.Host}/{e.Entry.Database}); a spoke reads shared data only through the hub")];

    /// <summary>The app logins the entries name.</summary>
    public static List<AppLogin> Known(VaultDatabasesFile registry) => Group(Entries(registry));

    private static List<AppLogin> Group(IEnumerable<(string Name, VaultDatabasesFile.Entry Entry)> entries) =>
        [.. entries.Where(e => AppLogins.IsLogin(e.Entry.User)).GroupBy(e => e.Entry.User!.ToLowerInvariant()).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new AppLogin(g.Key, [.. g], g.Select(e => e.Entry.PasswordFile).FirstOrDefault(f => f is not null)))];

    /// <summary>The app logins handed to this spoke: the ones its remote entries name, and any <c>db-app-*.json</c> left in
    /// <paramref name="folder"/> with no entry. One an entry on this machine's own server uses is not among them.</summary>
    public static List<AppLogin> Handed(VaultDatabasesFile registry, string folder, string machine, IReadOnlyList<string> addresses)
    {
        var entries = Entries(registry);
        var handed = Group(entries.Where(e => !IsHere(e.Entry.Host, machine, addresses)));
        if (!Directory.Exists(folder)) return handed;
        const string prefix = "db-app-";
        foreach (var file in Directory.EnumerateFiles(folder, prefix + "*.json").Order(StringComparer.OrdinalIgnoreCase))
        {
            if (entries.Any(e => SamePath(e.Entry.PasswordFile, file))) continue;
            var app = Path.GetFileNameWithoutExtension(file)[prefix.Length..];
            if (!AppLogins.IsValidApp(app)) continue;
            handed.Add(new AppLogin(AppLogins.LoginName(app), [], file));
        }
        return handed;
    }

    private static bool SamePath(string? a, string b) =>
        a is not null && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>Removes the handed logins' entries and sealed files (with their prefix records) from this spoke and says what went.
    /// Only <c>db-app-*.json</c> files in <paramref name="folder"/> that no remaining entry names are deleted.</summary>
    public static List<string> Remove(VaultDatabasesFile registry, IReadOnlyList<AppLogin> handed, string folder)
    {
        var lines = new List<string>();
        foreach (var (name, _) in handed.SelectMany(l => l.Entries))
        {
            registry.Remove(name);
            lines.Add($"Removed the Vault Databases entry {name}.");
        }
        var kept = Entries(registry);
        var files = handed.SelectMany(l => l.Entries.Select(e => e.Entry.PasswordFile).Append(l.SealedFile)).OfType<string>()
            .Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            if (!File.Exists(file)) continue;
            var ours = SamePath(Path.GetDirectoryName(file), folder)
                && Path.GetFileName(file).StartsWith("db-app-", StringComparison.OrdinalIgnoreCase);
            if (!ours || kept.Any(e => SamePath(e.Entry.PasswordFile, file))) { lines.Add($"Left {file}: it isn't only a handed app login's."); continue; }
            File.Delete(file);
            AppLogins.WritePrefix(file, null);
            lines.Add($"Deleted {file}.");
        }
        return lines;
    }

    /// <summary>The T-SQL that drops <paramref name="login"/>: disabled and its sessions ended first, databases it owns moved to the
    /// server's sa, its user dropped from every database, then the login. Safe to run again.</summary>
    public static string DropSql(string login) => $"""
        DECLARE @login SYSNAME = N'{login.Replace("'", "''")}', @sql NVARCHAR(MAX);
        IF SUSER_ID(@login) IS NOT NULL
        BEGIN
            SET @sql = N'ALTER LOGIN ' + QUOTENAME(@login) + N' DISABLE;';
            EXEC (@sql);
            SET @sql = N'';
            SELECT @sql += N'KILL ' + CAST(session_id AS NVARCHAR(10)) + N'; ' FROM sys.dm_exec_sessions WHERE login_name = @login;
            EXEC (@sql);
            SET @sql = N'';
            SELECT @sql += N'ALTER AUTHORIZATION ON DATABASE::' + QUOTENAME(name) + N' TO ' + QUOTENAME(SUSER_SNAME(0x01)) + N'; '
            FROM sys.databases WHERE owner_sid = SUSER_SID(@login);
            EXEC (@sql);
        END
        SET @sql = N'';
        SELECT @sql += N'USE ' + QUOTENAME(name) + N'; IF USER_ID(' + QUOTENAME(@login, '''') + N') IS NOT NULL DROP USER ' + QUOTENAME(@login) + N'; '
        FROM sys.databases WHERE database_id > 4 AND state = 0 AND is_read_only = 0 AND HAS_DBACCESS(name) = 1;
        EXEC (@sql);
        IF SUSER_ID(@login) IS NOT NULL
        BEGIN
            SET @sql = N'DROP LOGIN ' + QUOTENAME(@login) + N';';
            EXEC (@sql);
        END
        GO
        """;

    /// <summary>The <c>db provision</c> command that makes <paramref name="login"/> again on the hub alone, with a new password:
    /// its entries, and the databases they and <paramref name="alsoIn"/> (where the server has it a user) name. Null with no entry.</summary>
    public static string? ProvisionCommand(AppLogin login, IReadOnlyList<string> alsoIn)
    {
        if (login.Entries.Count == 0) return null;
        static string Q(string s) => "\"" + s + "\"";
        var host = login.Entries[0].Entry.Host.Split(',');
        var parts = new List<string> { "orchestrator db provision " + login.App };
        parts.AddRange(login.Entries.Select(e => e.Entry.Database).Concat(alsoIn).Distinct(StringComparer.OrdinalIgnoreCase).Select(d => "--database " + Q(d)));
        parts.AddRange(login.Entries.Select(e => "--entry " + Q($"{e.Name}={e.Entry.Database}")));
        if (AppLogins.ReadPrefix(login.SealedFile) is { } prefix) parts.Add("--create-databases " + Q(prefix));
        if (host[0].Trim() != RemoteSqlAdmin.DefaultHost) parts.Add("--host " + Q(host[0].Trim()));
        if (host.Length == 2 && host[1].Trim() != RemoteSqlAdmin.DefaultPort.ToString(System.Globalization.CultureInfo.InvariantCulture)) parts.Add("--port " + host[1].Trim());
        return string.Join(" ", parts);
    }

    /// <summary>What the hub prints to take the app logins back from <paramref name="spoke"/>. <paramref name="databasesOf"/> gives the
    /// databases the server has a login a user in, or is null when the server wasn't read.</summary>
    public static List<string> HubSteps(string spoke, IReadOnlyList<AppLogin> logins, Func<string, IReadOnlyList<string>>? databasesOf)
    {
        if (logins.Count == 0) return ["No Vault Databases entry here names an app login, so there is none to drop."];
        var lines = new List<string>
        {
            $"Steps to take the app logins back from {spoke}. Nothing has been changed.",
            "",
            $"1. On {spoke}: orchestrator db logins --revoke-spoke {spoke}",
            "   It removes the app entries and sealed passwords there; apps there that open these databases stop working.",
            "",
            "2. On the SQL Server, as a sysadmin, run the T-SQL below. This machine's apps use the same logins: they lose their",
            "   databases until step 3, so stop them first.",
            "",
        };
        foreach (var l in logins)
        {
            lines.Add($"-- {l.Name} on {string.Join(", ", l.Entries.Select(e => e.Entry.Host).Distinct(StringComparer.OrdinalIgnoreCase))}");
            lines.AddRange(DropSql(l.Name).ReplaceLineEndings("\n").Split('\n'));
        }
        lines.Add("");
        lines.Add("3. Here, make each login this machine's apps still need again, with a new password kept only here:");
        lines.Add("");
        lines.AddRange(logins.Select(l => ProvisionCommand(l, databasesOf?.Invoke(l.Name) ?? [])).OfType<string>());
        lines.Add("");
        if (databasesOf is null) lines.Add("The server wasn't read, so step 3 names only the databases the entries here do: check it against docs/DATABASES.md.");
        if (logins.Any(l => AppLogins.ReadPrefix(l.SealedFile) is not null))
            lines.Add("A login with --create-databases may own databases step 3 doesn't name: add a --database for each it must still open.");
        lines.Add("4. Here: orchestrator db logins");
        return lines;
    }
}
