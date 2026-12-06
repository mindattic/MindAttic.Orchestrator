using System.Collections;
using Microsoft.Data.SqlClient;

namespace MindAttic.Orchestrator.Setup;

/// <summary>
/// <c>orchestrator db local-check</c> (M.ORCH-T3230, part of the database move to mindattic-01): everything on this machine still
/// opening a local database, so SQL Server and LocalDB can be switched off. User sessions on the MSSQLSERVER instance and on every
/// running LocalDB instance (program, host, login and database, never this check's own session), the user and machine
/// <c>ConnectionStrings__*</c> variables, the Vault Databases entries and the Orchestrator's <c>database.json</c> that name LocalDB,
/// '.', localhost or 127.0.0.1. Names only: no connection string, password or token is ever read into a finding.
/// </summary>
public sealed class LocalSqlCheck
{
    /// <summary>One user session on a local instance.</summary>
    public sealed record Session(string Program, string Host, string Login, string Database);

    /// <summary>One thing still opening a local database: where it was found and what names it.</summary>
    public sealed record Finding(string Source, string Detail);

    public const string FullInstance = ".";

    private static readonly TimeSpan LocalDbTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Sessions on a server (<c>.</c> or <c>(localdb)\name</c>); an instance that can't be reached has none.</summary>
    public required Func<string, IReadOnlyList<Session>> Sessions { get; init; }

    public required IProcessRunner Runner { get; init; }

    /// <summary>The user's, then the machine's, environment variables.</summary>
    public required Func<IReadOnlyDictionary<string, string>> UserVariables { get; init; }
    public required Func<IReadOnlyDictionary<string, string>> MachineVariables { get; init; }

    /// <summary>The Vault Databases entries: name and host.</summary>
    public required Func<IReadOnlyList<(string Name, string Host)>> VaultEntries { get; init; }

    /// <summary>The server (data source) of the Orchestrator's database.json connection; null with none.</summary>
    public required Func<string?> OrchestratorServer { get; init; }

    public IReadOnlyList<Finding> Run()
    {
        var found = new List<Finding>();
        foreach (var s in Sessions(FullInstance)) found.Add(SessionFinding("MSSQLSERVER", s));
        foreach (var instance in RunningLocalDb())
            foreach (var s in Sessions($@"(localdb)\{instance}")) found.Add(SessionFinding($"LocalDB {instance}", s));
        AddVariables(found, "user", UserVariables());
        AddVariables(found, "machine", MachineVariables());
        foreach (var (name, host) in VaultEntries())
            if (IsLocal(host)) found.Add(new Finding("Vault Databases", name));
        if (OrchestratorServer() is { } server && IsLocal(server)) found.Add(new Finding("database.json", "SqlServer"));
        return found;
    }

    private static Finding SessionFinding(string instance, Session s) =>
        new($"{instance} session", $"{Or(s.Program)} from {Or(s.Host)} as {Or(s.Login)} on {Or(s.Database)}");

    private static string Or(string v) => string.IsNullOrWhiteSpace(v) ? "?" : v.Trim();

    private List<string> RunningLocalDb()
    {
        var running = new List<string>();
        ProcessResult list;
        try { list = Runner.Run("sqllocaldb", ["info"], LocalDbTimeout); }
        catch (System.ComponentModel.Win32Exception) { return running; }
        if (list.TimedOut || list.ExitCode != 0) return running;
        foreach (var name in list.Output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var info = Runner.Run("sqllocaldb", ["info", name], LocalDbTimeout);
            if (info.TimedOut || info.ExitCode != 0) continue;
            if (info.Output.Split('\n', StringSplitOptions.TrimEntries).Any(l =>
                    l.StartsWith("State:", StringComparison.OrdinalIgnoreCase) && l[6..].Trim().Equals("Running", StringComparison.OrdinalIgnoreCase)))
                running.Add(name);
        }
        return running;
    }

    private static void AddVariables(List<Finding> found, string scope, IReadOnlyDictionary<string, string> variables)
    {
        foreach (var (name, value) in variables)
            if (name.StartsWith("ConnectionStrings__", StringComparison.OrdinalIgnoreCase) && ServerOf(value) is { } server && IsLocal(server))
                found.Add(new Finding($"{scope} variable", name));
    }

    private static string? ServerOf(string connection)
    {
        try { return new SqlConnectionStringBuilder(connection).DataSource; }
        catch (Exception ex) when (ex is ArgumentException or FormatException) { return null; }
    }

    /// <summary>Whether a server or host names this machine's SQL Server or LocalDB: <c>(localdb)\x</c>, <c>.</c>, <c>(local)</c>,
    /// localhost or 127.0.0.1, with an optional <c>tcp:</c> prefix, instance name or port.</summary>
    public static bool IsLocal(string server)
    {
        var s = server.Trim();
        if (s.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase)) s = s[4..];
        var cut = s.IndexOfAny(['\\', ',']);
        var host = cut < 0 ? s : s[..cut];
        return host is "." or "(local)" || host.Equals("(localdb)", StringComparison.OrdinalIgnoreCase)
            || host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host == "127.0.0.1";
    }

    private static IReadOnlyDictionary<string, string> Variables(EnvironmentVariableTarget target)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry e in Environment.GetEnvironmentVariables(target))
            if (e.Key is string k && e.Value is string v) map[k] = v;
        return map;
    }

    /// <summary>The check against this machine's real SQL Server, LocalDB, environment, Vault and database.json.</summary>
    public static LocalSqlCheck ForThisMachine() => new()
    {
        Sessions = QuerySessions,
        Runner = new ProcessRunner(),
        UserVariables = () => Variables(EnvironmentVariableTarget.User),
        MachineVariables = () => Variables(EnvironmentVariableTarget.Machine),
        VaultEntries = () => Mesh.VaultDatabasesFile.Default.Hosts(),
        OrchestratorServer = () => Settings.OrchestratorServer.Configured() is { } c ? ServerOf(c) : null,
    };

    private static List<Session> QuerySessions(string server)
    {
        var rows = new List<Session>();
        try
        {
            using var connection = new SqlConnection(new SqlConnectionStringBuilder
            {
                DataSource = server, IntegratedSecurity = true, TrustServerCertificate = true, Encrypt = false, ConnectTimeout = 5,
                ApplicationName = "MindAttic.Orchestrator local-check",
            }.ConnectionString);
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT s.program_name, s.host_name, s.login_name, DB_NAME(s.database_id) FROM sys.dm_exec_sessions s " +
                              "WHERE s.is_user_process = 1 AND s.session_id <> @@SPID";
            using var r = cmd.ExecuteReader();
            string Text(int i) => r.IsDBNull(i) ? "" : r.GetString(i);
            while (r.Read()) rows.Add(new Session(Text(0), Text(1), Text(2), Text(3)));
        }
        catch (SqlException) { }
        return rows;
    }
}
