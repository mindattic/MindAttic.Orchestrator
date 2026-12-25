using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// This machine's place in the mesh (M.ORCH-T2563, docs/MESH_ARCHITECTURE.md a and g): the connection string of the shared mesh
/// database and the name this machine holds claims under. Read from <c>%APPDATA%\MindAttic\Mesh\database.json</c>
/// (<c>{"SqlServer": "...", "Machine": "..."}</c>); <see cref="EnvVar"/> overrides the connection string. No file and no variable
/// means no mesh: the machine is a mesh of one and claims only in its own store, exactly as before. A connection with a User ID
/// and no Password gets its password from the sealed <c>sql-login.json</c> beside the file (<see cref="MeshSqlLogin.Fill"/>).
/// </summary>
public sealed record MeshConfig(string ConnectionString, string Machine)
{
    /// <summary>The node whose call the hub is running, as its database login would be named (<c>mesh_omni</c>); null for this
    /// machine's own work (M.ORCH-T5166, docs/contracts/HUB_STORE.md decision 3).</summary>
    public string? Caller { get; init; }

    /// <summary>The session context key <see cref="MeshOwners"/>' functions read the <see cref="Caller"/> from.</summary>
    public const string CallerKey = "mesh.caller";

    /// <summary>Names the <see cref="Caller"/> on <paramref name="connection"/> until it closes, so the owner triggers judge its writes
    /// as that node's and not as the administrator's running them; nothing for this machine's own work.</summary>
    internal void StampCaller(Microsoft.Data.SqlClient.SqlConnection connection)
    {
        if (Caller is null) return;
        using var command = connection.CreateCommand();
        command.CommandText = "EXEC sys.sp_set_session_context @key = N'" + CallerKey + "', @value = @caller, @read_only = 1;";
        command.Parameters.AddWithValue("@caller", Caller);
        command.ExecuteNonQuery();
    }

    /// <summary>Overrides the file's connection string.</summary>
    public const string EnvVar = "MINDATTIC_MESH_SQLSERVER";

    /// <summary>Where the per-machine mesh connection lives (sealed to this Windows user's profile, never committed).</summary>
    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MindAttic", "Mesh", "database.json");

    /// <summary>How this process calls the hub's <c>store.*</c> methods over its mesh link (<see cref="HubMeshStore.Over"/>, M.ORCH-T5165):
    /// the Gateway sets it once its links are up; null in a process with no link, where a spoke's
    /// store asks this machine's gateway instead (<see cref="HubGatewayCall"/>, M.ORCH-T5603).</summary>
    public static Func<string, JsonNode?, CancellationToken, Task<JsonNode?>>? HubCall { get; set; }

    /// <summary>The shared mesh data as this machine reaches it (M.ORCH-T5165, docs/contracts/HUB_STORE.md): the hub over
    /// <paramref name="hubCall"/> (<see cref="HubCall"/> by default, else this machine's gateway) when <c>MeshStoreAccess</c> is <c>hub</c> and this isn't the hub,
    /// its own SQL otherwise.</summary>
    public IMeshStore Store(OrchestratorSettings settings, Func<string, JsonNode?, CancellationToken, Task<JsonNode?>>? hubCall = null)
    {
        var options = MeshHubOptions.From(settings);
        return options.IsSpoke(Machine) ? new HubMeshStore(hubCall ?? HubCall ?? (options.HubMachine is null ? null : HubGatewayCall.CallAsync), options) { ClaimRetries = settings.MeshClaimRetries }
            : new SqlMeshStore(this, settings.MeshConnectTimeoutSeconds) { ClaimSettings = settings };
    }

    /// <summary>This machine's mesh config, or null when it isn't in a mesh (or the file can't be read).</summary>
    public static MeshConfig? Load(string? path = null)
    {
        string? connection = Environment.GetEnvironmentVariable(EnvVar);
        string? machine = null;
        try
        {
            var file = path ?? FilePath;
            if (File.Exists(file))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                if (string.IsNullOrWhiteSpace(connection) && doc.RootElement.TryGetProperty("SqlServer", out var s) && s.ValueKind == JsonValueKind.String)
                    connection = s.GetString();
                if (doc.RootElement.TryGetProperty("Machine", out var m) && m.ValueKind == JsonValueKind.String)
                    machine = m.GetString();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        if (string.IsNullOrWhiteSpace(connection)) return null;
        return new(MeshSqlLogin.Fill(connection, path is null ? null : Path.Combine(Path.GetDirectoryName(path)!, "sql-login.json"))!,string.IsNullOrWhiteSpace(machine) ? Environment.MachineName.ToLowerInvariant() : machine.Trim());
    }

    /// <summary>Whether the shared database is on this machine's own SQL Server (M.ORCH-T5370): the connection names localhost,
    /// 127.0.0.1, <c>.</c>, <c>(local)</c> or this machine, on SQL Server's own port. The db tunnel's 127.0.0.1 on its own port
    /// is another machine's server. A database.json <c>Server</c> label then names nothing and is ignored.</summary>
    public bool IsOnThisMachine => IsLocalConnection(ConnectionString);

    /// <inheritdoc cref="IsOnThisMachine"/>
    public static bool IsLocalConnection(string? connection)
    {
        if (MeshDoctor.DataSourceHost(connection) is not { } host) return false;
        var source = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connection).DataSource;
        if (source.Contains(',') && MeshRepoint.PortOf(source) != 1433) return false;
        return MindAttic.SideBar.Setup.LocalSqlCheck.IsLocal(host) || host == "::1"
            || string.Equals(host, Environment.MachineName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A connection to this machine's own SQL Server as this Windows user (its administrator, the owner), for the
    /// owner step when <see cref="IsOnThisMachine"/>: the same database, integrated security, the local certificate trusted.</summary>
    public string LocalAdminConnection(int timeoutSeconds) =>
        new Microsoft.Data.SqlClient.SqlConnectionStringBuilder
        {
            DataSource = "localhost",
            InitialCatalog = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(ConnectionString).InitialCatalog,
            IntegratedSecurity = true,
            TrustServerCertificate = true,
            ConnectTimeout = timeoutSeconds > 0 ? timeoutSeconds : 15,
        }.ConnectionString;
}
