using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;

namespace MindAttic.SideBar.Sessions;

/// <summary>
/// Finds every Launcher-hosted agent tab. Each <c>MindAttic.Launcher.exe host</c> process listens on
/// <c>mindattic-host-{provider}-{pid}</c> (MindAttic.Launcher's HostInputPipeServer), so the pipe
/// namespace is a live registry; the process command line says which directory the tab is rooted at.
/// </summary>
public sealed partial class HostSessionScanner(OrchestratorOptions options)
{
    /// <summary>What every Launcher host's input pipe name starts with (<c>mindattic-host-{provider}-{pid}</c>).</summary>
    public const string PipeNamePrefix = "mindattic-host-";

    /// <summary>Every Launcher-hosted tab whose input pipe is open now, with the directory it's rooted at when its command
    /// line can be read.</summary>
    public IReadOnlyList<HostSession> Scan()
    {
        var launcher = ScanLauncher();
        // A claude.exe pane started by CliHost itself (M.ORCH-T3321) has no Launcher host and no mindattic-host pipe; its
        // registry record (CliHost's Registration) stands in, with the CliHost pipe, which SessionControl types into.
        var seen = launcher.Select(h => h.PipeName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. launcher, .. DirectClaudeSessions(TermRecords()).Where(h => !seen.Contains(h.PipeName))];
    }

    /// <summary>The live CliHost registry (tests set their own).</summary>
    internal Func<IReadOnlyList<Term.TermSessionRecord>> TermRecords { get; init; } = () => Term.TermSessions.Enumerate();

    /// <summary>The registry records that run claude.exe directly, as host sessions: the command line's program is claude.exe, or
    /// the session's tab (<see cref="TermPaneFile"/>, <paramref name="paneOf"/>) says <see cref="PaneRequest.DirectClaude"/>, since a
    /// pane the daemon starts runs claude.exe inside an encoded PowerShell (<see cref="PaneRequest.ProcessCommandLine"/>):
    /// provider Claude, <see cref="HostSession.ProcessId"/> the CliHost's pid, <see cref="HostSession.PipeName"/> the CliHost
    /// pipe. A menu, an exited CLI, and a Launcher-hosted one (its own pipe lists it) are left out.</summary>
    internal static IEnumerable<HostSession> DirectClaudeSessions(IEnumerable<Term.TermSessionRecord> records, Func<string, PaneRequest?>? paneOf = null) =>
        records.Where(r => !r.IsMenu && !r.Exited && (IsClaudeExe(r.CommandLine) || (paneOf ?? (id => TermPaneFile.Read(id)))(r.Id) is { DirectClaude: true }))
            .Select(r => new HostSession("Claude", r.HostPid,
                string.IsNullOrWhiteSpace(r.Pipe) ? Term.TermProtocol.PipeName(r.Id) : r.Pipe, r.Cwd)
            {
                Title = r.Title,
            });

    /// <summary>Whether <paramref name="commandLine"/> starts claude.exe (or its renamed <c>claude.exe.old.N</c>), by program name only.</summary>
    internal static bool IsClaudeExe(string commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return false;
        var args = SplitCommandLine(commandLine);
        if (args.Count == 0) return false;
        return Path.GetFileName(args[0]).StartsWith("claude.exe", StringComparison.OrdinalIgnoreCase);
    }

    private IReadOnlyList<HostSession> ScanLauncher()
    {
        var pipes = EnumeratePipes()
            .Select(ParsePipeName)
            .OfType<(string Provider, int Pid, string Name)>()
            .ToList();
        if (pipes.Count == 0) return [];

        var commandLines = LauncherCommandLines();
        var roster = LoadRoster();
        return [.. pipes.Select(p =>
        {
            commandLines.TryGetValue(p.Pid, out var cmd);
            return new HostSession(p.Provider, p.Pid, p.Name, cmd is null ? null : WorkingDirectoryOf(cmd, roster))
            {
                Title = cmd is null ? null : TitleOf(cmd),
            };
        })];
    }

    internal static (string Provider, int Pid, string Name)? ParsePipeName(string pathOrName)
    {
        var slash = pathOrName.LastIndexOf('\\');
        var name = slash >= 0 ? pathOrName[(slash + 1)..] : pathOrName;
        if (!name.StartsWith(PipeNamePrefix, StringComparison.OrdinalIgnoreCase)) return null;

        var rest = name[PipeNamePrefix.Length..];
        var dash = rest.LastIndexOf('-');
        if (dash <= 0 || !int.TryParse(rest[(dash + 1)..], out var pid)) return null;
        // The pipe lowercases the provider key; restore the Launcher's spelling when it's a known one.
        var provider = rest[..dash];
        provider = SessionControl.Providers.FirstOrDefault(p => p.Equals(provider, StringComparison.OrdinalIgnoreCase)) ?? provider;
        return (provider, pid, name);
    }

    /// <summary>
    /// The directory a <c>host</c> invocation is rooted at: <c>--path</c> wins, otherwise
    /// <c>--name</c> is looked up the way the Launcher does (its roster, falling back to a workspace
    /// folder of that name).
    /// </summary>
    internal string? WorkingDirectoryOf(string commandLine, IReadOnlyDictionary<string, string> roster)
    {
        var args = SplitCommandLine(commandLine);
        string? path = null, name = null;
        for (var i = 0; i < args.Count - 1; i++)
        {
            if (args[i].Equals("--path", StringComparison.OrdinalIgnoreCase)) path = args[i + 1];
            else if (args[i].Equals("--name", StringComparison.OrdinalIgnoreCase)) name = args[i + 1];
        }
        if (!string.IsNullOrWhiteSpace(path)) return path;
        if (string.IsNullOrWhiteSpace(name)) return null;
        return roster.TryGetValue(name, out var p) ? p : Path.Combine(options.WorkspaceRoot, name);
    }

    /// <summary>The <c>--title</c> a <c>host</c> invocation was given: what its Windows Terminal tab shows (M.ORCH-T619).</summary>
    internal static string? TitleOf(string commandLine)
    {
        var args = SplitCommandLine(commandLine);
        for (var i = 0; i < args.Count - 1; i++)
            if (args[i].Equals("--title", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(args[i + 1])) return args[i + 1];
        return null;
    }

    private static IEnumerable<string> EnumeratePipes()
    {
        try { return Directory.GetFiles(@"\\.\pipe\"); }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    private const string LauncherProcessName = "MindAttic.Launcher";

    // A process's command line never changes, so WMI is asked once per (pid, start time) rather than every refresh (M.ORCH-T2213).
    private static readonly Dictionary<int, (DateTime Started, string CommandLine)> CommandLineCache = [];
    private static readonly Lock CommandLineCacheLock = new();

    /// <summary>Every MindAttic.Launcher.exe running now, its command line by pid (its host tabs').</summary>
    private static IReadOnlyDictionary<int, string> LauncherCommandLines()
    {
        var running = new Dictionary<int, DateTime>();
        foreach (var p in Process.GetProcessesByName(LauncherProcessName))
        {
            using (p)
            {
                try { running[p.Id] = p.StartTime; }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { running[p.Id] = DateTime.MinValue; }
            }
        }
        lock (CommandLineCacheLock) return ResolveCommandLines(running, CommandLineCache, QueryCommandLine);
    }

    /// <summary>The command line of each running pid, from <paramref name="cache"/> when its start time still matches (so a reused
    /// pid is asked again), otherwise from <paramref name="query"/>; pids no longer running leave the cache, and a failed query is
    /// asked again next time.</summary>
    internal static Dictionary<int, string> ResolveCommandLines(
        IReadOnlyDictionary<int, DateTime> running, Dictionary<int, (DateTime Started, string CommandLine)> cache, Func<int, string?> query)
    {
        foreach (var gone in cache.Keys.Where(pid => !running.ContainsKey(pid)).ToList()) cache.Remove(gone);

        var result = new Dictionary<int, string>();
        foreach (var (pid, started) in running)
        {
            if (cache.TryGetValue(pid, out var entry) && entry.Started == started) result[pid] = entry.CommandLine;
            else if (query(pid) is { } cmd) { cache[pid] = (started, cmd); result[pid] = cmd; }
            else cache.Remove(pid);
        }
        return result;
    }

    private static string? QueryCommandLine(int pid)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var searcher = new ManagementObjectSearcher($"SELECT CommandLine FROM Win32_Process WHERE ProcessId = {pid}");
            using var found = searcher.Get();
            foreach (var o in found)
                using (o)
                    if (o["CommandLine"] is string cmd) return cmd;
        }
        catch (ManagementException ex) { OrchestratorLog.For("HostSessionScanner").Warning(ex, "The WMI Launcher command-line query failed; contained"); }
        catch (COMException ex) { OrchestratorLog.For("HostSessionScanner").Warning(ex, "The WMI Launcher command-line query failed; contained"); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        return null;
    }

    /// <summary>The registered project roster (name to path) from the Orchestrator's agent-settings file (M.ORCH-T3432).</summary>
    private static Dictionary<string, string> LoadRoster()
    {
        var roster = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in ProjectRoster.Load()) roster[p.Name] = p.Path;
        return roster;
    }

    internal static IReadOnlyList<string> SplitCommandLine(string commandLine)
    {
        var argv = CommandLineToArgvW(commandLine, out var argc);
        if (argv == IntPtr.Zero) return [];
        try
        {
            var result = new string[argc];
            for (var i = 0; i < argc; i++)
                result[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size)) ?? "";
            return result;
        }
        finally { LocalFree(argv); }
    }

    [LibraryImport("shell32.dll", EntryPoint = "CommandLineToArgvW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr CommandLineToArgvW(string lpCmdLine, out int pNumArgs);

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr LocalFree(IntPtr hMem);
}
