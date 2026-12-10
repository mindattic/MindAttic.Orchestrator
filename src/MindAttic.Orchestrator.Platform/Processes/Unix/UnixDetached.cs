using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using MindAttic.Orchestrator.Platform.Pty.Unix;
using Native = MindAttic.Orchestrator.Platform.Pty.Unix.UnixPty.Native;

namespace MindAttic.Orchestrator.Platform.Processes.Unix;

/// <summary>
/// Starts a process that outlives its caller on Linux and macOS (M.ORCH-T4659), what the job breakaway is on Windows: it is
/// spawned in a session of its own (<c>POSIX_SPAWN_SETSID</c>), so the caller's terminal hanging up or its process group being
/// killed doesn't reach it, with stdin, stdout and stderr on <c>/dev/null</c> so it holds none of the caller's pipes. The command
/// line runs under <c>/bin/sh -c</c> as <see cref="UnixPty"/>'s does. A reaper thread waits for it, so it leaves no zombie behind
/// when it exits before its caller.
/// </summary>
[UnsupportedOSPlatform("windows")]
public static class UnixDetached
{
    /// <summary>Starts <paramref name="commandLine"/> detached, in <paramref name="workingDirectory"/> (null: the caller's), with
    /// <paramref name="environment"/> as its whole environment (null: the caller's; a null value leaves a variable out) and returns
    /// the pid of the <c>/bin/sh</c> running it (prefix the line with <c>exec</c> for that to be the program's). Throws
    /// <see cref="Win32Exception"/> carrying errno when it can't be started.</summary>
    public static int Start(string commandLine, string? workingDirectory = null, IEnumerable<KeyValuePair<string, string?>>? environment = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commandLine);
        var pid = Spawn(commandLine, workingDirectory, Environment(environment));
        new Thread(() => Reap(pid)) { IsBackground = true, Name = "reap " + pid }.Start();
        return pid;
    }

    private static int Spawn(string commandLine, string? workingDirectory, List<string> environment)
    {
        var actions = Marshal.AllocHGlobal(1024);
        var attr = Marshal.AllocHGlobal(1024);
        var signals = Marshal.AllocHGlobal(256);
        var strings = new List<IntPtr>();
        IntPtr argv = IntPtr.Zero, envp = IntPtr.Zero;
        bool actionsMade = false, attrMade = false;
        try
        {
            Check(Native.posix_spawn_file_actions_init(actions), "posix_spawn_file_actions_init");
            actionsMade = true;
            Check(Native.posix_spawnattr_init(attr), "posix_spawnattr_init");
            attrMade = true;

            if (!string.IsNullOrWhiteSpace(workingDirectory))
                Check(Native.posix_spawn_file_actions_addchdir_np(actions, workingDirectory), "chdir " + workingDirectory);
            Check(Native.posix_spawn_file_actions_addopen(actions, 0, "/dev/null", Native.O_RDWR, 0), "open /dev/null");
            Check(Native.posix_spawn_file_actions_adddup2(actions, 0, 1), "dup2");
            Check(Native.posix_spawn_file_actions_adddup2(actions, 0, 2), "dup2");

            Check(Native.sigemptyset(signals), "sigemptyset");
            Check(Native.posix_spawnattr_setsigmask(attr, signals), "posix_spawnattr_setsigmask");
            foreach (var signal in Native.DefaultedSignals) Check(Native.sigaddset(signals, signal), "sigaddset");
            Check(Native.posix_spawnattr_setsigdefault(attr, signals), "posix_spawnattr_setsigdefault");
            Check(Native.posix_spawnattr_setflags(attr, (short)(Native.POSIX_SPAWN_SETSID | Native.POSIX_SPAWN_SETSIGMASK | Native.POSIX_SPAWN_SETSIGDEF)),
                "posix_spawnattr_setflags");

            argv = UnixPty.StringArray(["/bin/sh", "-c", commandLine], strings);
            envp = UnixPty.StringArray(environment, strings);
            var error = Native.posix_spawn(out var pid, "/bin/sh", actions, attr, argv, envp);
            if (error != 0) throw new Win32Exception(error, "posix_spawn: " + commandLine);
            return pid;
        }
        finally
        {
            if (actionsMade) Native.posix_spawn_file_actions_destroy(actions);
            if (attrMade) Native.posix_spawnattr_destroy(attr);
            Marshal.FreeHGlobal(actions);
            Marshal.FreeHGlobal(attr);
            Marshal.FreeHGlobal(signals);
            foreach (var s in strings) Marshal.FreeCoTaskMem(s);
            if (argv != IntPtr.Zero) Marshal.FreeHGlobal(argv);
            if (envp != IntPtr.Zero) Marshal.FreeHGlobal(envp);
        }
    }

    /// <summary><paramref name="environment"/> as <c>NAME=value</c> entries, or this process's when null; names are case-sensitive
    /// here, a null value leaves the variable out and a name given twice keeps its last value.</summary>
    internal static List<string> Environment(IEnumerable<KeyValuePair<string, string?>>? environment)
    {
        var vars = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (environment is null)
        {
            foreach (System.Collections.DictionaryEntry e in System.Environment.GetEnvironmentVariables())
                vars[(string)e.Key] = (string?)e.Value ?? "";
        }
        else
        {
            foreach (var (name, value) in environment)
            {
                if (string.IsNullOrEmpty(name)) continue;
                if (value is null) vars.Remove(name);
                else vars[name] = value;
            }
        }
        return [.. vars.Select(v => v.Key + "=" + v.Value)];
    }

    /// <summary>Waits for <paramref name="pid"/> to exit and reaps it. ECHILD (already reaped, or SIGCHLD ignored) ends it too.</summary>
    private static void Reap(int pid)
    {
        while (Native.waitpid(pid, out _, 0) < 0 && Marshal.GetLastPInvokeError() == Native.EINTR) { }
    }

    private static void Check(int result, string what)
    {
        if (result == 0) return;
        throw result == -1 ? new Win32Exception(Marshal.GetLastPInvokeError(), what) : new Win32Exception(result, what);
    }
}
