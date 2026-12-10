namespace MindAttic.Orchestrator.Sessions;

/// <summary>Where <see cref="ClaudeExe.Resolve()"/> found claude.exe, or every path it tried when it found none.</summary>
public sealed record ClaudeExeLookup(string? Path, IReadOnlyList<string> Tried)
{
    /// <summary>Whether claude.exe was found.</summary>
    public bool Found => Path is not null;

    /// <summary>The path found, or why there's none: every path tried, so a node missing it says where it looked.</summary>
    public string Message => Path ?? (Tried.Count == 0
        ? "claude.exe wasn't found: nowhere to look (no ClaudeExe setting, PATH, %USERPROFILE% or %APPDATA%)."
        : "claude.exe wasn't found; tried:" + string.Concat(Tried.Select(t => Environment.NewLine + "  " + t)) + Environment.NewLine +
          "Install Claude Code, or set its path with orchestrator settings --claude-exe <PATH> (Settings > Folders > Claude exe).");
}

/// <summary>
/// Finds claude.exe on any node (M.ORCH-T3320): the ClaudeExe setting first (a file, or a folder holding claude.exe), then each
/// PATH entry, then the native installer's <c>%USERPROFILE%\.local\bin</c>, then npm's <c>%APPDATA%\npm</c> (and the package's own
/// bin under it). The first that exists wins; when none does, the lookup lists every path tried. Never throws.
/// </summary>
public static class ClaudeExe
{
    /// <summary>The exe's file name: <c>claude</c> off Windows (M.ORCH-T4001).</summary>
    public static readonly string FileName = OperatingSystem.IsWindows() ? "claude.exe" : "claude";

    /// <summary>claude.exe as this machine's ClaudeExe setting, PATH, %USERPROFILE% and %APPDATA% find it; a setting that can't
    /// be read searches the rest.</summary>
    public static ClaudeExeLookup Resolve()
    {
        string? setting;
        try { setting = new Settings.JsonStore().LoadSettings().ClaudeExe; }
        catch (Exception) { setting = null; }
        return Resolve(setting);
    }

    /// <summary>claude.exe as <paramref name="setting"/> (empty searches), this process's PATH, %USERPROFILE% and %APPDATA% find it.</summary>
    public static ClaudeExeLookup Resolve(string? setting) => Resolve(setting, Environment.GetEnvironmentVariable("PATH"),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        File.Exists);

    /// <summary>The lookup with every input given (seam).</summary>
    internal static ClaudeExeLookup Resolve(string? setting, string? path, string? userProfile, string? appData, Func<string, bool> exists)
    {
        var tried = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in Candidates(setting, path, userProfile, appData))
        {
            if (!seen.Add(candidate.TrimEnd('\\', '/'))) continue;
            tried.Add(candidate);
            try
            {
                if (exists(candidate)) return new ClaudeExeLookup(candidate, tried);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        return new ClaudeExeLookup(null, tried);
    }

    private static IEnumerable<string> Candidates(string? setting, string? path, string? userProfile, string? appData)
    {
        if (Expand(setting) is { } s)
            yield return s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(s) == FileName ? s : Join(s, FileName);
        foreach (var entry in (path ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (Expand(entry.Trim('"')) is { } dir) yield return Join(dir, FileName);
        if (Expand(userProfile) is { } home) yield return Join(home, ".local", "bin", FileName);
        if (Expand(appData) is { } roaming)
        {
            yield return Join(roaming, "npm", FileName);
            yield return Join(roaming, "npm", "node_modules", "@anthropic-ai", "claude-code", "bin", FileName);
        }
    }

    private static string? Expand(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : Environment.ExpandEnvironmentVariables(value.Trim());

    private static string Join(params string[] parts)
    {
        try { return Path.Combine(parts); }
        catch (ArgumentException) { return string.Join('\\', parts); } // a PATH entry with characters a path can't hold
    }
}
