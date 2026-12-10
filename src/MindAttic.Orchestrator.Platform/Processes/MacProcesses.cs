using System.Diagnostics;
using System.Globalization;

namespace MindAttic.Orchestrator.Platform.Processes;

/// <summary>macOS (M.ORCH-T3953): <c>ps -axo pid=,ppid=,comm=</c> for the tree (comm is the executable's path there, which the
/// name is the file name of) and <c>ps -ww -o command= -p &lt;pid&gt;</c> for a command line.</summary>
public sealed class MacProcesses : IProcessPlatform
{
    public IReadOnlyDictionary<int, ProcessEntry> Snapshot() =>
        Run("-axo pid=,ppid=,comm=") is { } text ? ParsePs(text) : new Dictionary<int, ProcessEntry>();

    public string? CommandLine(int pid) =>
        Run($"-ww -o command= -p {pid.ToString(CultureInfo.InvariantCulture)}") is { Length: > 0 } line ? line : null;

    public ProcessStartInfo ShellStart(string command) => ProcessPlatform.Start("/bin/sh", ["-c", command]);

    public ProcessStartInfo ScriptStart(string path, IEnumerable<string> args) => ProcessPlatform.ScriptStart(path, args, windows: false);

    /// <summary>Each <c>pid ppid comm</c> line of <c>ps</c>'s output; comm runs to the end of the line, spaces and all.</summary>
    public static IReadOnlyDictionary<int, ProcessEntry> ParsePs(string text)
    {
        var processes = new Dictionary<int, ProcessEntry>();
        foreach (var raw in text.Split('\n'))
        {
            var f = raw.Trim().Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
            if (f.Length < 3
                || !int.TryParse(f[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid)
                || !int.TryParse(f[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parent)) continue;
            processes[pid] = new(parent, Path.GetFileName(f[2].Trim()));
        }
        return processes;
    }

    private static string? Run(string args)
    {
        try
        {
            var psi = ProcessPlatform.Start("/bin/ps", []);
            psi.Arguments = args;
            psi.RedirectStandardOutput = true;
            using var p = Process.Start(psi);
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEnd();
            return p.WaitForExit(5000) && p.ExitCode == 0 ? output.Trim() : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return null; }
    }
}
