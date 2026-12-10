using MindAttic.Orchestrator.Platform;

namespace MindAttic.Orchestrator.Term;

/// <summary>A shell a TermHost can start: its <paramref name="Name"/> as menus show it and the <paramref name="Command"/> that
/// starts it (a bare program name on Windows, a whole path elsewhere).</summary>
public sealed record TermShell(string Name, string Command);

/// <summary>
/// The shells a TermHost offers on each OS (M.ORCH-T4660): on Windows pwsh when it is installed, then powershell.exe and cmd.exe;
/// on macOS and Linux zsh, bash and pwsh, each one only when installed, found on PATH or in <see cref="UnixFolders"/>. The first
/// is the default shell. Which files exist is a seam, so tests pass a fake file system.
/// </summary>
public static class TermShells
{
    /// <summary>The folders a Unix shell is looked for in after PATH: the system's own and Homebrew's.</summary>
    public static IReadOnlyList<string> UnixFolders { get; } = ["/bin", "/usr/bin", "/usr/local/bin", "/opt/homebrew/bin"];

    private static readonly string[] UnixNames = ["zsh", "bash", "pwsh"];

    /// <summary>The shells on <paramref name="os"/> whose PATH is <paramref name="pathVariable"/>, where
    /// <paramref name="fileExists"/> says which files are there.</summary>
    public static IReadOnlyList<TermShell> For(OsKind os, string? pathVariable, Func<string, bool> fileExists)
    {
        var separator = os == OsKind.Windows ? ';' : ':';
        var path = (pathVariable ?? "").Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (os == OsKind.Windows)
        {
            var pwsh = path.Any(dir => Exists(fileExists, () => Path.Combine(dir, "pwsh.exe")));
            return [.. pwsh ? [new TermShell("pwsh", "pwsh")] : Array.Empty<TermShell>(),
                new TermShell("powershell.exe", "powershell.exe"), new TermShell("cmd.exe", "cmd.exe")];
        }
        var folders = path.Concat(UnixFolders).Select(dir => dir.TrimEnd('/')).Where(dir => dir.Length > 0).Distinct().ToList();
        var shells = new List<TermShell>();
        foreach (var name in UnixNames)
        {
            var found = folders.Select(dir => dir + "/" + name).FirstOrDefault(file => Exists(fileExists, () => file));
            if (found is not null) shells.Add(new TermShell(name, found));
        }
        return shells;
    }

    /// <summary>This machine's shells.</summary>
    public static IReadOnlyList<TermShell> Current => For(Os.Current, Environment.GetEnvironmentVariable("PATH"), File.Exists);

    /// <summary>The shell a TermHost starts when it is given no command off Windows: this machine's first, else <c>/bin/sh</c>.</summary>
    public static string UnixDefault(IReadOnlyList<TermShell> shells) => shells.Count > 0 ? shells[0].Command : "/bin/sh";

    private static bool Exists(Func<string, bool> fileExists, Func<string> file)
    {
        try { return fileExists(file()); }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return false; }
    }
}
