using System.Text.Json;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// This machine's place in the mesh (M.ORCH-T2563, docs/MESH_ARCHITECTURE.md a and g): the connection string of the shared mesh
/// database and the name this machine holds claims under. Read from <c>%APPDATA%\MindAttic\Mesh\database.json</c>
/// (<c>{"SqlServer": "...", "Machine": "..."}</c>); <see cref="EnvVar"/> overrides the connection string. No file and no variable
/// means no mesh: the machine is a mesh of one and claims only in its own store, exactly as before. A connection with a User ID
/// and no Password gets its password from the sealed <c>sql-login.json</c> beside the file (<see cref="MeshSqlLogin.Fill"/>).
/// </summary>
public sealed record MeshConfig(string ConnectionString, string Machine)
{
    /// <summary>Overrides the file's connection string.</summary>
    public const string EnvVar = "MINDATTIC_MESH_SQLSERVER";

    /// <summary>Where the per-machine mesh connection lives (sealed to this Windows user's profile, never committed).</summary>
    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MindAttic", "Mesh", "database.json");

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
}
