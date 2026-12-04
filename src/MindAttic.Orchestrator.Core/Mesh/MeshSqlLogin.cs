using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Sessions;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// This machine's mesh SQL login, its password sealed (M.ORCH-T2711): <c>%APPDATA%\MindAttic\Mesh\sql-login.json</c> holds
/// <c>{"Login": "mesh_&lt;machine&gt;", "Protected": "&lt;hex&gt;"}</c>, the password's UTF-8 bytes sealed with Windows DPAPI for this
/// user (no entropy), as setup-node.ps1 writes it. The database.json files keep their connection strings without a password,
/// and <see cref="Fill"/> puts it back in memory when the string's User ID is that login. A string that still holds its
/// password is used as written.
/// </summary>
public static class MeshSqlLogin
{
    /// <summary>Seals and unseals the password; tests pass a fake.</summary>
    public sealed record Protector(Func<byte[], byte[]> Protect, Func<byte[], byte[]?> Unprotect)
    {
        /// <summary>DPAPI, this Windows user, no entropy.</summary>
        public static Protector Dpapi { get; } = new(d => LoginTokens.Dpapi.Protect(d, []), d => LoginTokens.Dpapi.Unprotect(d, []));
    }

    /// <summary>The sealed login, beside the mesh's database.json.</summary>
    public static string FilePath => Path.Combine(Path.GetDirectoryName(MeshConfig.FilePath)!, "sql-login.json");

    /// <summary>The sealed login and its password, or null when there is none or it doesn't unseal for this user.</summary>
    public static (string Login, string Password)? Read(string? file = null, Protector? protector = null)
    {
        try
        {
            file ??= FilePath;
            if (!File.Exists(file)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (!doc.RootElement.TryGetProperty("Login", out var l) || l.GetString() is not { Length: > 0 } login
                || !doc.RootElement.TryGetProperty("Protected", out var p) || p.GetString() is not { Length: > 0 } hex) return null;
            return (protector ?? Protector.Dpapi).Unprotect(Convert.FromHexString(hex)) is { } plain ? (login, Encoding.UTF8.GetString(plain)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException
            or FormatException or LoginTokens.CryptographicFailure or PlatformNotSupportedException) { return null; }
    }

    /// <summary>Seals <paramref name="password"/> for <paramref name="login"/> into <paramref name="file"/> (replacing it).</summary>
    public static void Write(string login, string password, string? file = null, Protector? protector = null)
    {
        file ??= FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var sealedHex = Convert.ToHexString((protector ?? Protector.Dpapi).Protect(Encoding.UTF8.GetBytes(password))).ToLowerInvariant();
        var temp = file + ".tmp";
        File.WriteAllText(temp, new JsonObject { ["Login"] = login, ["Protected"] = sealedHex }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, file, overwrite: true);
    }

    /// <summary><paramref name="connection"/> with the sealed password added when it names a User ID but no Password and the
    /// sealed login is that user (case-insensitive); otherwise exactly as given.</summary>
    public static string? Fill(string? connection, string? file = null, Protector? protector = null)
    {
        if (string.IsNullOrWhiteSpace(connection)) return connection;
        SqlConnectionStringBuilder b;
        try { b = new SqlConnectionStringBuilder(connection); }
        catch (Exception ex) when (ex is ArgumentException or FormatException or KeyNotFoundException) { return connection; }
        if (b.UserID.Length == 0 || b.Password.Length > 0) return connection;
        if (Read(file, protector) is not { } sealedLogin || !string.Equals(sealedLogin.Login, b.UserID, StringComparison.OrdinalIgnoreCase)) return connection;
        b.Password = sealedLogin.Password;
        return b.ConnectionString;
    }

    /// <summary>The <c>SqlServer</c> connection in the JSON file at <paramref name="file"/>, or null.</summary>
    private static string? ReadConnection(string file)
    {
        if (!File.Exists(file)) return null;
        return JsonNode.Parse(File.ReadAllText(file)) is JsonObject root && root["SqlServer"] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;
    }

    /// <summary>
    /// <c>orchestrator mesh seal-password</c>'s work: every file in <paramref name="files"/> whose connection holds a password
    /// for the same login has it moved into the sealed file (written when missing, after checking it unseals to the same
    /// password), then is rewritten without it, every other property kept. Nothing is stripped unless the sealed copy unseals
    /// to exactly that password. Returns what it did, one line each, and whether it succeeded; a second run finds nothing to do.
    /// </summary>
    public static (bool Ok, List<string> Lines) Seal(IEnumerable<string> files, string? loginFile = null, Protector? protector = null)
    {
        loginFile ??= FilePath;
        var lines = new List<string>();
        var holders = new List<(string File, string User, string Password)>();
        foreach (var file in files)
        {
            SqlConnectionStringBuilder b;
            try
            {
                if (ReadConnection(file) is not { } connection) { lines.Add($"{file}: no connection."); continue; }
                b = new SqlConnectionStringBuilder(connection);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or FormatException or KeyNotFoundException)
            {
                lines.Add($"{file} couldn't be read ({ex.GetType().Name}); nothing was changed.");
                return (false, lines);
            }
            if (b.Password.Length == 0) { lines.Add($"{file}: holds no password."); continue; }
            if (b.UserID.Length == 0) { lines.Add($"{file} holds a password with no User ID; nothing was changed."); return (false, lines); }
            holders.Add((file, b.UserID, b.Password));
        }
        if (holders.Count == 0)
        {
            var ok = Read(loginFile, protector) is not null;
            lines.Add(ok ? "Nothing to seal: the password is only in the sealed file." : $"Nothing to seal, but {loginFile} is missing or doesn't unseal for this user.");
            return (ok, lines);
        }
        var (_, user, password) = holders[0];
        if (holders.Any(h => !string.Equals(h.User, user, StringComparison.OrdinalIgnoreCase) || h.Password != password))
        {
            lines.Add("The files hold different logins or passwords; nothing was changed.");
            return (false, lines);
        }

        if (File.Exists(loginFile))
        {
            if (Read(loginFile, protector) is not { } existing)
            {
                lines.Add($"{loginFile} doesn't unseal for this user; nothing was changed.");
                return (false, lines);
            }
            if (!string.Equals(existing.Login, user, StringComparison.OrdinalIgnoreCase) || existing.Password != password)
            {
                lines.Add($"{loginFile} seals another login or another password than the connections hold; nothing was changed.");
                return (false, lines);
            }
        }
        else
        {
            Write(user, password, loginFile, protector);
            if (Read(loginFile, protector) is not { } written || written.Password != password || !string.Equals(written.Login, user, StringComparison.OrdinalIgnoreCase))
            {
                lines.Add($"{loginFile} was written but doesn't unseal to the same password; nothing else was changed.");
                return (false, lines);
            }
            lines.Add($"Sealed {user}'s password in {loginFile}.");
        }

        foreach (var (file, _, _) in holders)
        {
            var root = (JsonObject)JsonNode.Parse(File.ReadAllText(file))!;
            var b = new SqlConnectionStringBuilder(root["SqlServer"]!.GetValue<string>());
            b.Remove("Password");
            root["SqlServer"] = b.ConnectionString;
            var temp = file + ".tmp";
            File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, file, overwrite: true);
            lines.Add($"{file}: password removed.");
        }
        return (true, lines);
    }
}
