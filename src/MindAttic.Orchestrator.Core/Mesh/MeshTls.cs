using System.Security.Authentication;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// The shared server's certificate, pinned (M.ORCH-T2635). The server presents its own long-lived certificate
/// (<c>tools/server/mesh-sql-tls</c>); setup-node.ps1 copies its public half to <see cref="CertFile"/>, and a node's connection
/// strings say <c>Server Certificate=&lt;that file&gt;</c> with <c>Trust Server Certificate=False</c>, so SqlClient accepts only
/// that exact certificate. Before the pin a node trusted any certificate: Tailscale's tunnel was the only check on the far end.
/// </summary>
public static class MeshTls
{
    /// <summary>The server certificate this machine pins (its public half only).</summary>
    public static string CertFile => Path.Combine(Path.GetDirectoryName(MeshConfig.FilePath)!, "server-cert.pem");

    /// <summary>The Tickets CLI's connection, which setup-node points at the same shared server.</summary>
    public static string TicketsFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MindAttic", "MindAttic.Tickets", "database.json");

    /// <summary><paramref name="connection"/> verifying the server against <paramref name="certFile"/>: encryption required,
    /// nothing trusted blindly; everything else (address, login, timeouts) as it was.</summary>
    public static string Pinned(string connection, string certFile) => new SqlConnectionStringBuilder(connection)
    {
        Encrypt = SqlConnectionEncryptOption.Mandatory,
        TrustServerCertificate = false,
        ServerCertificate = certFile,
    }.ConnectionString;

    /// <summary>Whether <paramref name="connection"/> pins a server certificate (and doesn't trust any).</summary>
    public static bool IsPinned(string connection)
    {
        try
        {
            var b = new SqlConnectionStringBuilder(connection);
            return !b.TrustServerCertificate && b.ServerCertificate.Length > 0;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException) { return false; }
    }

    /// <summary>Whether <paramref name="ex"/> failed on the server's certificate (TLS authentication) rather than on reaching it.</summary>
    public static bool IsCertificateFailure(Exception ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
            if (e is AuthenticationException || e.Message.Contains("certificate", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>What to tell the owner when a shared-database connection failed: a pinned certificate the server no longer
    /// presents says so and names the fix; anything else is the server not answering.</summary>
    public static string Explain(SqlException ex, string? connection = null) =>
        IsCertificateFailure(ex) && (connection is null || IsPinned(connection))
            ? $"The shared server's TLS certificate isn't the one this machine pinned ({CertFile}), so it was not trusted. If the " +
              "server's certificate was replaced on purpose, run setup-node.ps1 again to pin the new one; if not, something " +
              "between this machine and the server is not the server. (" + ex.Message + ")"
            : "The shared database didn't answer: " + ex.Message;

    /// <summary>Rewrites the <c>SqlServer</c> connection in the JSON file at <paramref name="file"/> to pin
    /// <paramref name="certFile"/>, keeping every other property; true when it changed. A missing file, one with no connection,
    /// and one already pinned to that file are left alone.</summary>
    public static bool PinFile(string file, string certFile)
    {
        if (!File.Exists(file) || JsonNode.Parse(File.ReadAllText(file)) is not JsonObject root
            || root["SqlServer"]?.GetValue<string>() is not { Length: > 0 } connection) return false;
        var pinned = Pinned(connection, certFile);
        if (pinned == connection) return false;
        root["SqlServer"] = pinned;
        var temp = file + ".tmp";
        File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, file, overwrite: true);
        return true;
    }

    /// <summary>Whether two connection strings name the same server (their <c>Data Source</c>s match).</summary>
    public static bool SameServer(string a, string b)
    {
        try { return string.Equals(new SqlConnectionStringBuilder(a).DataSource, new SqlConnectionStringBuilder(b).DataSource, StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is ArgumentException or FormatException) { return false; }
    }
}
