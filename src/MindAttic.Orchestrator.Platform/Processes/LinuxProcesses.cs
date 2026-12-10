using System.Diagnostics;
using System.Globalization;

namespace MindAttic.Orchestrator.Platform.Processes;

/// <summary>Linux (M.ORCH-T3953): each <c>/proc/&lt;pid&gt;/stat</c> for the parent and <c>cmdline</c> for the name and the
/// command line. The name is the file name of argv[0], since <c>stat</c>'s comm is cut at 15 characters (too short for
/// <c>MindAttic.Orchestrator.TermHost</c>); comm only when argv is empty (a kernel thread, a zombie).</summary>
public sealed class LinuxProcesses(string procRoot = "/proc") : IProcessPlatform
{
    public IReadOnlyDictionary<int, ProcessEntry> Snapshot()
    {
        var processes = new Dictionary<int, ProcessEntry>();
        IEnumerable<string> dirs;
        try { dirs = Directory.EnumerateDirectories(procRoot); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return processes; }
        foreach (var dir in dirs)
        {
            if (!int.TryParse(Path.GetFileName(dir), NumberStyles.None, CultureInfo.InvariantCulture, out var pid)) continue;
            // A process can exit between the listing and the read: it's simply left out.
            var stat = Read(Path.Combine(dir, "stat"));
            if (stat is null || ParseStat(stat) is not { } s) continue;
            var argv = Read(Path.Combine(dir, "cmdline")) is { } c ? ParseCmdline(c) : [];
            processes[pid] = new(s.Parent, argv.Count > 0 && argv[0].Length > 0 ? Path.GetFileName(argv[0]) : s.Comm);
        }
        return processes;
    }

    public string? CommandLine(int pid) =>
        Read(Path.Combine(procRoot, pid.ToString(CultureInfo.InvariantCulture), "cmdline")) is { } c && ParseCmdline(c) is { Count: > 0 } argv
            ? ProcessPlatform.JoinArgv(argv) : null;

    public ProcessStartInfo ShellStart(string command) => ProcessPlatform.Start("/bin/sh", ["-c", command]);

    public ProcessStartInfo ScriptStart(string path, IEnumerable<string> args) => ProcessPlatform.ScriptStart(path, args, windows: false);

    /// <summary>comm and the parent pid from one <c>/proc/&lt;pid&gt;/stat</c> line, <c>pid (comm) state ppid ...</c>. comm may
    /// hold spaces and parentheses, so it runs to the last ')'. Null when the line isn't one.</summary>
    public static (string Comm, int Parent)? ParseStat(string text)
    {
        var open = text.IndexOf('(');
        var close = text.LastIndexOf(')');
        if (open < 0 || close < open) return null;
        var rest = text[(close + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return rest.Length >= 2 && int.TryParse(rest[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parent)
            ? (text[(open + 1)..close], parent) : null;
    }

    /// <summary>argv from <c>/proc/&lt;pid&gt;/cmdline</c>: NUL-separated, with a trailing NUL.</summary>
    public static IReadOnlyList<string> ParseCmdline(string text) =>
        text.Length == 0 ? [] : text.TrimEnd('\0').Split('\0');

    private static string? Read(string path)
    {
        try { return File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
