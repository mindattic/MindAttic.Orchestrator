using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using MindAttic.SideBar.Platform.Processes.Unix;

namespace MindAttic.SideBar.Term;

/// <summary>The console a process started by <see cref="Breakaway"/> gets.</summary>
public enum BreakawayConsole
{
    /// <summary>The caller's console when it has one, else a new one for a console program (as <c>Process.Start</c>).</summary>
    Inherit,

    /// <summary>A console program gets a console with no window (<c>CREATE_NO_WINDOW</c>, as <c>CreateNoWindow</c>).</summary>
    NoWindow,

    /// <summary>No console at all and its own process group (<c>DETACHED_PROCESS | CREATE_NEW_PROCESS_GROUP</c>): a detached CliHost.</summary>
    Detached,
}

/// <summary>What <see cref="Breakaway.Start(string, string?, BreakawayConsole, IEnumerable{KeyValuePair{string, string?}}?)"/> started:
/// its pid, and whether it is outside the caller's jobs (false: it was started inside one, said through <see cref="Breakaway.FellBack"/>).</summary>
public readonly record struct BreakawayStart(int Pid, bool BrokeAway);

/// <summary>
/// The one way the orchestrator starts a process that is meant to outlive its caller (M.ORCH-T1691): the dashboard, the daemon,
/// the gateway, a detached CliHost, a TermViewer, the Launcher's terminal, Tickets Desktop. A hosted CLI runs inside a
/// kill-on-close <see cref="MindAttic.SideBar.Platform.Processes.Windows.JobObject"/> (M.ORCH-T1674), so whatever it starts the ordinary way (<c>Process.Start</c>, PowerShell's
/// <c>Start-Process</c>) ends when that CLI's host does. These are started with <c>CREATE_BREAKAWAY_FROM_JOB</c> instead, which
/// that job allows, so a deploy run from a CLI leaves a dashboard and a daemon that stay up.
/// <para>A job can forbid breakaway (Windows answers access denied). Task Scheduler's does, and it is the job the daemon runs in when
/// Scheduler's task started it (M.ORCH-T5696). The process is then created as a child of the user's shell instead, which is outside
/// that job (<see cref="ShellParent"/>). Only when that can't be done either is it started the ordinary way, inside the job, and
/// <see cref="FellBack"/> says so: better up and owned than not started. Outside any job the flag does nothing.</para>
/// Handles are not inherited, so the started process holds none of the caller's pipes (a script capturing the caller's output
/// doesn't wait on it). Builds, tests and a CLI's own tool children never come through here: they stay contained.
/// <para>On Linux and macOS (M.ORCH-T4659) there is no job: the process is started in a session of its own instead
/// (<see cref="UnixDetached"/>), as <c>/bin/sh -c 'exec &lt;command line&gt;'</c> so its pid is the program's, with its streams on
/// <c>/dev/null</c>, and command lines are quoted for sh.</para>
/// </summary>
public static class Breakaway
{
    internal const uint DETACHED_PROCESS = 0x00000008, CREATE_NEW_PROCESS_GROUP = 0x00000200, CREATE_UNICODE_ENVIRONMENT = 0x00000400,
        CREATE_BREAKAWAY_FROM_JOB = 0x01000000, CREATE_NO_WINDOW = 0x08000000;
    internal const int ERROR_ACCESS_DENIED = 5;

    /// <summary>Told when a process could only be started inside the caller's job, so it ends with it, and why (M.ORCH-T5696). The
    /// engine's log and CliHost's own take it over; until then it goes to standard error. Must not throw.</summary>
    public static Action<string> FellBack { get; set; } = line => Console.Error.WriteLine(line);

    /// <summary>One <c>CreateProcess</c> attempt with these creation flags: the pid, or the Win32 error it failed with.</summary>
    internal delegate (int Pid, int Error) Creator(uint flags);

    /// <summary>Starts <paramref name="commandLine"/> outside the caller's jobs, in <paramref name="workingDirectory"/> (null: the
    /// caller's), with <paramref name="environment"/> as its whole environment (null: the caller's). Throws
    /// <see cref="Win32Exception"/> when it can't be started at all.</summary>
    public static BreakawayStart Start(string commandLine, string? workingDirectory = null, BreakawayConsole console = BreakawayConsole.Inherit,
        IEnumerable<KeyValuePair<string, string?>>? environment = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commandLine);
        var directory = string.IsNullOrEmpty(workingDirectory) ? null : workingDirectory;
        if (!OperatingSystem.IsWindows())
            return new(UnixDetached.Start("exec " + commandLine, directory, environment), BrokeAway: true);
        var block = environment is null ? null : EnvironmentBlock(environment);
        return Start(console, flags =>
        {
            var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>() };
            // CreateProcess may write to the command line, so it gets its own buffer each attempt.
            if (!CreateProcessW(null, (commandLine + "\0").ToCharArray(), IntPtr.Zero, IntPtr.Zero, false, flags, block, directory, ref si, out var pi))
                return (0, Marshal.GetLastWin32Error());
            CloseHandle(pi.hThread);
            CloseHandle(pi.hProcess);
            return (pi.dwProcessId, 0);
        }, () => OperatingSystem.IsWindows() ? ShellParent.Start(commandLine, directory, CreationFlags(console, breakaway: false), block) : (0, null), commandLine);
    }

    /// <summary>Starts what <paramref name="psi"/> describes outside the caller's jobs: its file and arguments, working directory,
    /// environment and <c>CreateNoWindow</c>. For a plain start only: a shell start (<c>UseShellExecute</c>, a verb), another
    /// user's or redirected streams throw <see cref="NotSupportedException"/>, since <c>CreateProcess</c> can't break those away
    /// the same way and a caller reading a process's output is waiting on it, not letting it outlive anything.</summary>
    public static BreakawayStart Start(ProcessStartInfo psi)
    {
        ArgumentNullException.ThrowIfNull(psi);
        if (psi.UseShellExecute || !string.IsNullOrEmpty(psi.Verb) || !string.IsNullOrEmpty(psi.UserName))
            throw new NotSupportedException("A breakaway start is a plain CreateProcess: no shell start, verb or other user.");
        if (psi.RedirectStandardInput || psi.RedirectStandardOutput || psi.RedirectStandardError)
            throw new NotSupportedException("A breakaway start can't redirect the process's streams.");
        return Start(CommandLine(psi), psi.WorkingDirectory, psi.CreateNoWindow ? BreakawayConsole.NoWindow : BreakawayConsole.Inherit, psi.Environment);
    }

    /// <summary>The breakaway attempt; when a job refused it, <paramref name="outside"/> (its pid, or why it couldn't); when that fails
    /// too, the ordinary one, said through <see cref="FellBack"/>. Any other failure throws.</summary>
    internal static BreakawayStart Start(BreakawayConsole console, Creator create, Func<(int Pid, string? Why)>? outside = null, string what = "a process")
    {
        var (pid, error) = create(CreationFlags(console, breakaway: true));
        if (error == 0) return new(pid, BrokeAway: true);
        if (error != ERROR_ACCESS_DENIED) throw new Win32Exception(error);
        var (outsidePid, why) = outside?.Invoke() ?? (0, null);
        if (outsidePid != 0) return new(outsidePid, BrokeAway: true);
        (pid, error) = create(CreationFlags(console, breakaway: false));
        if (error == 0)
        {
            FellBack($"Started pid {pid} inside this process's job, so it ends when that job is ended: the job forbids breaking away{(why is null ? "" : ", and " + why)}. Command: {Program(what)}");
            return new(pid, BrokeAway: false);
        }
        throw new Win32Exception(error);
    }

    /// <summary>The program of <paramref name="commandLine"/>, without its arguments, which can hold a prompt.</summary>
    private static string Program(string commandLine) =>
        commandLine.StartsWith('"') && commandLine.IndexOf('"', 1) is > 0 and var end ? commandLine[1..end] : commandLine.Split(' ', 2)[0];

    /// <summary>The <c>CreateProcess</c> creation flags for <paramref name="console"/>, with or without breakaway.</summary>
    internal static uint CreationFlags(BreakawayConsole console, bool breakaway) =>
        CREATE_UNICODE_ENVIRONMENT
        | (breakaway ? CREATE_BREAKAWAY_FROM_JOB : 0)
        | console switch
        {
            BreakawayConsole.NoWindow => CREATE_NO_WINDOW,
            BreakawayConsole.Detached => DETACHED_PROCESS | CREATE_NEW_PROCESS_GROUP,
            _ => 0u,
        };

    /// <summary>The command line <c>Process.Start</c> would build for <paramref name="psi"/>: the file quoted, then its
    /// <c>ArgumentList</c> each quoted, or its <c>Arguments</c> as written.</summary>
    internal static string CommandLine(ProcessStartInfo psi) => CommandLine(psi, posix: !OperatingSystem.IsWindows());

    /// <summary><see cref="CommandLine(ProcessStartInfo)"/> quoted for sh (<paramref name="posix"/>) or for Windows.</summary>
    internal static string CommandLine(ProcessStartInfo psi, bool posix)
    {
        if (string.IsNullOrWhiteSpace(psi.FileName)) throw new InvalidOperationException("No file to start.");
        if (psi.ArgumentList.Count > 0) return CommandLine(psi.FileName, psi.ArgumentList, posix);
        // Always in quotes, as Process.Start writes it: a path with a space is one word, and a bare name is still searched for.
        var file = posix ? PosixQuote(psi.FileName) : psi.FileName.Contains('"') ? psi.FileName : '"' + psi.FileName + '"';
        return string.IsNullOrEmpty(psi.Arguments) ? file : file + " " + psi.Arguments;
    }

    /// <summary><paramref name="file"/> and <paramref name="arguments"/> as one command line, each quoted for <c>CommandLineToArgvW</c>
    /// on Windows, for sh elsewhere.</summary>
    public static string CommandLine(string file, IEnumerable<string> arguments) => CommandLine(file, arguments, posix: !OperatingSystem.IsWindows());

    /// <summary><paramref name="file"/> and <paramref name="arguments"/> as one command line quoted for sh (<paramref name="posix"/>) or
    /// for Windows.</summary>
    internal static string CommandLine(string file, IEnumerable<string> arguments, bool posix) =>
        string.Join(' ', new[] { file }.Concat(arguments).Select(posix ? PosixQuote : (Func<string, string>)WindowsQuote));

    /// <summary><paramref name="arg"/> as one word: <see cref="WindowsQuote"/> on Windows, <see cref="PosixQuote"/> elsewhere.</summary>
    public static string Quote(string arg) => OperatingSystem.IsWindows() ? WindowsQuote(arg) : PosixQuote(arg);

    /// <summary>sh's quoting: <paramref name="arg"/> as it is when it holds only characters sh takes literally, else in single
    /// quotes, each <c>'</c> in it written <c>'\''</c>.</summary>
    public static string PosixQuote(string arg) =>
        arg.Length > 0 && arg.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' or '/' or ':' or ',' or '+' or '=' or '@' or '%')
            ? arg
            : "'" + arg.Replace("'", "'\\''") + "'";

    /// <summary>Windows' argv quoting: what <c>CommandLineToArgvW</c> reads back as <paramref name="arg"/>.</summary>
    public static string WindowsQuote(string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny([' ', '\t', '\n', '\v', '"']) < 0) return arg;
        var quoted = new StringBuilder("\"");
        var slashes = 0;
        foreach (var c in arg)
        {
            if (c == '\\') { slashes++; continue; }
            // Backslashes before a quote are doubled, and the quote escaped; anywhere else they stand as they are.
            quoted.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
            slashes = 0;
        }
        // Before the closing quote they're doubled too, or the last one would escape it.
        return quoted.Append('\\', slashes * 2).Append('"').ToString();
    }

    /// <summary>A Unicode environment block: <c>NAME=value\0</c> for each variable, sorted by name as Windows expects, then a
    /// closing <c>\0</c>. A null value leaves the variable out; a name given twice (in any case) keeps its last value.</summary>
    internal static char[] EnvironmentBlock(IEnumerable<KeyValuePair<string, string?>> environment)
    {
        var variables = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in environment)
        {
            if (string.IsNullOrEmpty(name)) continue;
            if (value is null) variables.Remove(name);
            else variables[name] = value;
        }
        var block = new StringBuilder();
        foreach (var (name, value) in variables) block.Append(name).Append('=').Append(value).Append('\0');
        // An empty block still ends in two: one for the (missing) last variable, one for the block.
        if (variables.Count == 0) block.Append('\0');
        return block.Append('\0').ToString().ToCharArray();
    }

    /// <summary>The running process <paramref name="pid"/>, for a caller that watches what it started; null when it has already
    /// gone (or can't be opened).</summary>
    public static Process? TryOpen(int pid)
    {
        try { return Process.GetProcessById(pid); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { return null; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STARTUPINFO
    {
        public int cb;
        public IntPtr lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessW(string? lpApplicationName, char[] lpCommandLine, IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles, uint dwCreationFlags, char[]? lpEnvironment,
        string? lpCurrentDirectory, ref STARTUPINFO lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
