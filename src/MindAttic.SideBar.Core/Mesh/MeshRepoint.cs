using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// Points this machine's shared-database connections at another server after the databases moved
/// (<c>tools/mesh-move.ps1</c>, M.ORCH-T2719): the mesh <c>database.json</c> and the Tickets one keep their login, database,
/// timeouts and application name; only the address changes, spelled as setup-node writes it (<c>tcp:&lt;tailnet IP&gt;,&lt;port&gt;</c>).
/// The password stays sealed in <c>sql-login.json</c>. The old server's pinned certificate can't match the new server, so the pin
/// is replaced by the new server's certificate when one is given, and otherwise cleared (encrypted, not yet verified) until
/// setup-node.ps1 or <c>orchestrator mesh tls --apply</c> pins it. <see cref="Tunnel"/> instead points them at this machine's
/// db tunnel (M.ORCH-T4516), keeping the pin. The node's own store goes along when it is on the mesh's server
/// (<see cref="IsNodeStore"/>, M.ORCH-T5218).
/// </summary>
public static class MeshRepoint
{
    /// <summary>The port a connection names, else SQL Server's default.</summary>
    public static int PortOf(string dataSource)
    {
        var comma = dataSource.LastIndexOf(',');
        return comma >= 0 && int.TryParse(dataSource[(comma + 1)..].Trim(), out var port) ? port : 1433;
    }

    /// <summary><paramref name="connection"/> pointed at <paramref name="address"/> (its port kept), pinned to
    /// <paramref name="certFile"/> when given, else encrypted with the old pin cleared.</summary>
    public static string Retarget(string connection, string address, string? certFile)
    {
        var b = new SqlConnectionStringBuilder(connection);
        b.DataSource = $"tcp:{address},{PortOf(b.DataSource)}";
        if (certFile is { Length: > 0 }) return MeshTls.Pinned(b.ConnectionString, certFile);
        b.Encrypt = SqlConnectionEncryptOption.Mandatory;
        b.TrustServerCertificate = true;
        b.ServerCertificate = "";
        return b.ConnectionString;
    }

    /// <summary>Where the db tunnel listens on every member (M.ORCH-T4510): loopback only.</summary>
    public const string TunnelAddress = "127.0.0.1";

    /// <summary><paramref name="connection"/> pointed at this machine's db tunnel, <c>tcp:127.0.0.1,&lt;port&gt;</c> (M.ORCH-T4516).
    /// Encryption, the pinned certificate and the login are kept; the certificate's name is still checked, against
    /// <c>Host Name In Certificate</c>: the one it names already, else the old address when that is a name, else
    /// <paramref name="server"/>.</summary>
    public static string Tunnel(string connection, int port, string? server)
    {
        var b = new SqlConnectionStringBuilder(connection);
        if (string.IsNullOrWhiteSpace(b.HostNameInCertificate))
        {
            var host = MeshDoctor.DataSourceHost(connection);
            var name = host is { Length: > 0 } && !IPAddress.TryParse(host, out _) && !string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
                ? host : server;
            if (name is { Length: > 0 }) b.HostNameInCertificate = name;
        }
        b.DataSource = $"tcp:{TunnelAddress},{port}";
        return b.ConnectionString;
    }

    /// <summary>Whether <paramref name="connection"/> is <paramref name="machine"/>'s own store on the mesh's server
    /// (<c>MindAttic.Orchestrator.&lt;machine&gt;</c>, <see cref="OrchestratorServer.ForMesh"/>), which moves with the shared
    /// databases; a store on this machine's own SQL Server doesn't.</summary>
    public static bool IsNodeStore(string connection, string machine)
    {
        try
        {
            return !MeshConfig.IsLocalConnection(connection) && string.Equals(new SqlConnectionStringBuilder(connection).InitialCatalog,
                OrchestratorServer.DefaultDatabase + "." + machine, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException) { return false; }
    }

    /// <summary>Whether the server answers <paramref name="connection"/> but won't open its database (SQL error 4060: not
    /// restored there, or its user not remapped). False when it opens, and when the server doesn't answer at all.</summary>
    public static bool RefusesDatabase(string connection, int timeoutSeconds)
    {
        try
        {
            using var c = new SqlConnection(timeoutSeconds > 0
                ? new SqlConnectionStringBuilder(connection) { ConnectTimeout = timeoutSeconds }.ConnectionString : connection);
            c.Open();
            return false;
        }
        catch (SqlException ex) { return ex.Number == 4060; }
    }

    /// <summary>The <c>Server</c> the mesh file at <paramref name="file"/> names (setup-node writes it), or null; null too when its
    /// connection is to this machine's own SQL Server, where the label is a stale one (M.ORCH-T5370).</summary>
    public static string? ServerOf(string file)
    {
        try
        {
            return File.Exists(file) && JsonNode.Parse(File.ReadAllText(file)) is JsonObject root
                && !(root["SqlServer"] is JsonValue c && c.TryGetValue<string>(out var cs) && MeshConfig.IsLocalConnection(cs))
                && root["Server"] is JsonValue v && v.TryGetValue<string>(out var s) && s.Trim() is { Length: > 0 } t ? t : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>The JSON <paramref name="json"/> with its <c>SqlServer</c> connection retargeted; with
    /// <paramref name="server"/>, its <c>Server</c> and <c>ServerAddress</c> (the mesh file's) set too. Null when it holds no
    /// connection or nothing changed.</summary>
    public static string? Rewrite(string json, string address, string? certFile, string? server = null) =>
        Edit(json, connection => Retarget(connection, address, certFile), root =>
        {
            if (server is not { Length: > 0 }) return;
            root["Server"] = server;
            root["ServerAddress"] = address;
        });

    /// <summary>The JSON <paramref name="json"/> with its <c>SqlServer</c> connection through the db tunnel (<see cref="Tunnel"/>);
    /// a <c>ServerAddress</c> (the mesh file's) becomes the tunnel's address. Null when it holds no connection or nothing changed.</summary>
    public static string? RewriteTunnel(string json, int port, string? server) =>
        Edit(json, connection => Tunnel(connection, port, server), root =>
        {
            if (root.ContainsKey("ServerAddress")) root["ServerAddress"] = TunnelAddress;
        });

    private static string? Edit(string json, Func<string, string> retarget, Action<JsonObject> more)
    {
        if (JsonNode.Parse(json) is not JsonObject root || root["SqlServer"]?.GetValue<string>() is not { Length: > 0 } connection) return null;
        var before = root.ToJsonString();
        root["SqlServer"] = retarget(connection);
        more(root);
        var after = root.ToJsonString();
        return after == before ? null : root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>Rewrites the file at <paramref name="file"/> as <see cref="Rewrite"/> says (written whole, then moved into place);
    /// true when it changed. A missing file or one with no connection is left alone.</summary>
    public static bool RewriteFile(string file, string address, string? certFile, string? server = null) =>
        Replace(file, json => Rewrite(json, address, certFile, server));

    /// <summary>Rewrites the file at <paramref name="file"/> as <see cref="RewriteTunnel"/> says; true when it changed.</summary>
    public static bool RewriteFileTunnel(string file, int port, string? server) =>
        Replace(file, json => RewriteTunnel(json, port, server));

    private static bool Replace(string file, Func<string, string?> rewrite)
    {
        if (!File.Exists(file) || rewrite(File.ReadAllText(file)) is not { } text) return false;
        var temp = file + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, file, overwrite: true);
        return true;
    }
}
