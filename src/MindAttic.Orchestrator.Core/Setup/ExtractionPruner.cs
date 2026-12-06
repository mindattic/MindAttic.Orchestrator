namespace MindAttic.Orchestrator.Setup;

/// <summary>
/// The single-file exe unpacks its native libraries into &lt;base&gt;\&lt;app&gt;\&lt;build hash&gt; on its first run, and .NET never
/// removes an old build's folder: about 10.5 MB per deploy, a gigabyte in ten days of allocate (M.ORCH-T469).
/// </summary>
public static class ExtractionPruner
{
    /// <summary>Where single-file exes unpack: <c>DOTNET_BUNDLE_EXTRACT_BASE_DIR</c> when set, else <c>%TEMP%\.net</c>.</summary>
    public static string BaseDir() =>
        Environment.GetEnvironmentVariable("DOTNET_BUNDLE_EXTRACT_BASE_DIR") is { Length: > 0 } dir
            ? dir
            : Path.Combine(Path.GetTempPath(), ".net");

    /// <summary>How long a build folder is kept after it was unpacked even with nothing in it loaded: a copy that has just
    /// started unpacks its native libraries first and loads them only at its first window (M.ORCH-T3442).</summary>
    public static readonly TimeSpan FreshGrace = TimeSpan.FromMinutes(15);

    /// <summary>Deletes every build folder of <paramref name="app"/> no running copy uses; returns how many and their bytes.
    /// The newest folder and any unpacked within <see cref="FreshGrace"/> are never deleted: a dashboard a deploy has
    /// just restarted holds none of its files open yet, and deleting them crashed it with DllNotFoundException (M.ORCH-T3442).</summary>
    public static (int Folders, long Bytes) Prune(string baseDir, string app, DateTime? nowUtc = null)
    {
        var appDir = Path.Combine(baseDir, app);
        if (!Directory.Exists(appDir)) return (0, 0);
        var now = nowUtc ?? DateTime.UtcNow;
        var builds = Directory.GetDirectories(appDir)
            .Select(d => new DirectoryInfo(d))
            .OrderByDescending(Unpacked)
            .ToList();
        var (folders, bytes) = (0, 0L);
        foreach (var dir in builds.Skip(1).Where(d => now - Unpacked(d) >= FreshGrace).Select(d => d.FullName))
        {
            try
            {
                var files = new DirectoryInfo(dir).GetFiles("*", SearchOption.AllDirectories);
                if (files.Any(InUse)) continue;
                Directory.Delete(dir, recursive: true);
                folders++;
                bytes += files.Sum(f => f.Length);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return (folders, bytes);
    }

    // When a build was unpacked: the later of the folder's creation and its last write, so a copy made with old
    // timestamps still counts as new.
    private static DateTime Unpacked(DirectoryInfo dir)
    {
        try { return dir.CreationTimeUtc > dir.LastWriteTimeUtc ? dir.CreationTimeUtc : dir.LastWriteTimeUtc; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return DateTime.MaxValue; }
    }

    // A loaded DLL is mapped with delete sharing, so its folder can still be renamed or partly deleted; it can't be opened for writing.
    private static bool InUse(FileInfo file)
    {
        try
        {
            using var _ = file.Open(FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }
}
