using System.Diagnostics;

namespace MindAttic.Orchestrator.Platform.Processes;

/// <summary>One running process at a snapshot: its parent's pid (0 when none) and its executable's file name, as the OS names it
/// (<c>claude.exe</c> on Windows, <c>claude</c> elsewhere).</summary>
public readonly record struct ProcessEntry(int Parent, string Name);

/// <summary>
/// The process tree, a process's command line, killing a tree and starting a shell command or a script, per OS (M.ORCH-T3953;
/// docs/electron/cross-platform.md, section Plan): Windows' Toolhelp snapshot and NtQueryInformationProcess, Linux's <c>/proc</c>,
/// macOS's <c>ps</c>. Reads return empty or null rather than throwing.
/// </summary>
public interface IProcessPlatform
{
    /// <summary>Every running process, by pid, at one moment.</summary>
    IReadOnlyDictionary<int, ProcessEntry> Snapshot();

    /// <summary><paramref name="pid"/>'s full command line, its arguments joined by spaces; null when it's gone or can't be read.</summary>
    string? CommandLine(int pid);

    /// <summary>Starts <paramref name="command"/> in this OS's shell (<c>cmd.exe /c</c> on Windows, <c>/bin/sh -c</c> elsewhere):
    /// no window, no shell execute, the caller sets redirects and the working folder.</summary>
    ProcessStartInfo ShellStart(string command);

    /// <summary>Starts the script at <paramref name="path"/> with <paramref name="args"/> through the interpreter its extension
    /// calls for (<c>.ps1</c> through PowerShell, <c>.cmd</c>/<c>.bat</c> through cmd, <c>.sh</c> through sh), or as itself.</summary>
    ProcessStartInfo ScriptStart(string path, IEnumerable<string> args);

    /// <summary>Kills <paramref name="pid"/> and everything under it; returns how many processes were ended.</summary>
    int KillTree(int pid) => ProcessPlatform.KillTree(Snapshot(), pid);
}

/// <summary>This OS's <see cref="IProcessPlatform"/>, and the parts every OS shares.</summary>
public static class ProcessPlatform
{
    static ProcessPlatform() => RegisterDefaults();

    public static IProcessPlatform Current => Platform.Get<IProcessPlatform>();

    internal static void RegisterDefaults()
    {
        if (OperatingSystem.IsWindows()) Platform.Register<IProcessPlatform>(OsKind.Windows, CreateWindows);
        Platform.Register<IProcessPlatform>(OsKind.Linux, () => new LinuxProcesses());
        Platform.Register<IProcessPlatform>(OsKind.MacOs, () => new MacProcesses());
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static IProcessPlatform CreateWindows() => new WindowsProcesses();

    /// <summary><paramref name="pid"/> and its descendants in <paramref name="processes"/>, the root first, then each level below
    /// it; a pid cycle ends.</summary>
    public static IReadOnlyList<int> TreeOf(IReadOnlyDictionary<int, ProcessEntry> processes, int pid)
    {
        var children = processes.Where(p => p.Key != p.Value.Parent).ToLookup(p => p.Value.Parent, p => p.Key);
        var result = new List<int> { pid };
        var seen = new HashSet<int> { pid };
        for (var i = 0; i < result.Count; i++)
            foreach (var child in children[result[i]])
                if (seen.Add(child)) result.Add(child);
        return result;
    }

    /// <summary>Kills <paramref name="pid"/>'s tree as <paramref name="processes"/> saw it, the root first so it starts no more.</summary>
    internal static int KillTree(IReadOnlyDictionary<int, ProcessEntry> processes, int pid)
    {
        var killed = 0;
        foreach (var id in TreeOf(processes, pid))
        {
            try
            {
                using var p = Process.GetProcessById(id);
                p.Kill();
                killed++;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
        }
        return killed;
    }

    /// <summary>A start with no window and no shell execute, the way every caller runs a child.</summary>
    internal static ProcessStartInfo Start(string file, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    /// <summary>The start for a script on <paramref name="windows"/> or a Unix: the interpreter its extension calls for.</summary>
    internal static ProcessStartInfo ScriptStart(string path, IEnumerable<string> args, bool windows) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".ps1" => Start(windows ? "powershell.exe" : "pwsh", ["-NoLogo", "-NoProfile", .. windows ? (string[])["-ExecutionPolicy", "Bypass"] : [], "-File", path, .. args]),
            ".cmd" or ".bat" when windows => Start("cmd.exe", ["/d", "/c", path, .. args]),
            ".sh" => Start(windows ? "sh" : "/bin/sh", [path, .. args]),
            _ => Start(path, args),
        };

    /// <summary>Unix argv joined into one line, an argument with a space, quote or nothing in it single-quoted as sh would take it.</summary>
    internal static string JoinArgv(IEnumerable<string> argv) =>
        string.Join(' ', argv.Select(a => a.Length > 0 && !a.Any(c => char.IsWhiteSpace(c) || c is '\'' or '"') ? a : "'" + a.Replace("'", "'\\''") + "'"));
}
