using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Mesh;

/// <summary>One thing wrong with the shared databases' backups: <paramref name="Key"/> names it for the repeat rule.</summary>
public sealed record MeshBackupProblem(string Key, string Text);

/// <summary>
/// What is wrong with the backups <c>tools\mesh-backup-log.ps1</c> takes of the shared databases, judged from the files it leaves,
/// so a run that never started is noticed like one that failed (M.ORCH-T5019): a database whose newest full or log backup is
/// missing or old, and copies to a mesh member that have kept failing (<c>copy-failed-&lt;member&gt;.txt</c>). Reads only.
/// </summary>
public static class MeshBackupWatch
{
    private const string FailedCopyPrefix = "copy-failed-";

    private static readonly (string Short, string Database)[] Databases = [("tickets", "MindAttic.Tickets"), ("mesh", "MindAttic.Mesh")];

    /// <summary>Whether the shared databases are on this machine, as the backup scripts decide: the mesh database.json's
    /// <c>Server</c> names it, or, with that label dropped, its connection is this machine's own SQL Server. False without a
    /// readable file.</summary>
    public static bool HostedHere(string? path = null)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path ?? MeshConfig.FilePath));
            if (doc.RootElement.TryGetProperty("Server", out var server) && server.ValueKind == JsonValueKind.String)
                return string.Equals(server.GetString(), Environment.MachineName, StringComparison.OrdinalIgnoreCase);
            return doc.RootElement.TryGetProperty("SqlServer", out var sql) && sql.ValueKind == JsonValueKind.String
                && MeshConfig.IsLocalConnection(sql.GetString());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return false; }
    }

    /// <summary>The host's backup folder: <see cref="OrchestratorSettings.MeshHostBackupFolder"/>, else Backup\MindAttic\mesh-host
    /// under the Temp folder.</summary>
    public static string Folder(OrchestratorSettings s) => string.IsNullOrWhiteSpace(s.MeshHostBackupFolder)
        ? Path.Combine(SetupConfig.Current.TempFolder, "Backup", "MindAttic", "mesh-host")
        : s.MeshHostBackupFolder.Trim();

    public static IReadOnlyList<MeshBackupProblem> Problems(string folder, OrchestratorSettings s, DateTime nowUtc)
    {
        List<MeshBackupProblem> found = [];
        foreach (var (name, database) in Databases)
        {
            if (Newest(folder, name, "bak") is not { } full)
                found.Add(new($"full|{name}", $"{database} has no full backup in {folder}."));
            else if (nowUtc - full > TimeSpan.FromHours(s.MeshBackupFullAlertHours))
                found.Add(new($"full|{name}", $"The last full backup of {database} is from {Local(full)}."));
            if (Newest(Path.Combine(folder, "log"), name, "trn") is not { } log)
                found.Add(new($"log|{name}", $"{database} has no log backup in {folder}."));
            else if (nowUtc - log > TimeSpan.FromMinutes(s.MeshBackupLogAlertMinutes))
                found.Add(new($"log|{name}", $"The last log backup of {database} is from {Local(log)}."));
        }
        if (!Directory.Exists(folder)) return found;
        foreach (var file in Directory.EnumerateFiles(folder, $"{FailedCopyPrefix}*.txt"))
        {
            string[] lines;
            // The backup run that keeps the file may be writing or clearing it; the next look reads it.
            try { lines = File.ReadAllLines(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (lines.Length == 0 || !DateTime.TryParse(lines[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var since)) continue;
            if (nowUtc - since.ToUniversalTime() < TimeSpan.FromHours(s.MeshBackupCopyAlertHours)) continue;
            var member = Path.GetFileNameWithoutExtension(file)[FailedCopyPrefix.Length..];
            var why = lines.Length > 1 ? $": {lines[1]}" : "";
            found.Add(new($"copy|{member}", $"Backup copies to {member} have failed since {Local(since.ToUniversalTime())}{why}."));
        }
        return found;
    }

    /// <summary>When the newest <c>&lt;name&gt;-&lt;yyyyMMdd-HHmmss&gt;.&lt;extension&gt;</c> in <paramref name="folder"/> was
    /// written; null when there is none.</summary>
    private static DateTime? Newest(string folder, string name, string extension)
    {
        if (!Directory.Exists(folder)) return null;
        var pattern = new Regex($@"^{name}-\d{{8}}-\d{{6}}\.{extension}$", RegexOptions.IgnoreCase);
        return new DirectoryInfo(folder).EnumerateFiles($"{name}-*.{extension}")
            .Where(f => pattern.IsMatch(f.Name)).Select(f => (DateTime?)f.LastWriteTimeUtc).Max();
    }

    private static string Local(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}
