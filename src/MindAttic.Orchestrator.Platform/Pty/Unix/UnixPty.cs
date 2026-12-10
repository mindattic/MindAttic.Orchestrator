using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace MindAttic.Orchestrator.Platform.Pty.Unix;

/// <summary>Starts CLIs on a Unix pseudoterminal, Linux and macOS (M.ORCH-T3968).</summary>
[UnsupportedOSPlatform("windows")]
public sealed class UnixPtyLauncher : IPseudoTerminalLauncher
{
    public IPseudoTerminal Start(PtyStartInfo info) => UnixPty.Start(info);
}

/// <summary>
/// A CLI on a Unix pseudoterminal (M.ORCH-T3968), the counterpart of <see cref="Windows.ConPty"/>. The pair comes from
/// <c>openpty</c>; the CLI is started with <c>posix_spawn</c> rather than <c>forkpty</c>, since a forked copy of the runtime may
/// run nothing but async-signal-safe calls before its exec. The spawn makes the CLI a session leader (<c>POSIX_SPAWN_SETSID</c>)
/// and then opens the slave as its stdin, stdout and stderr, which makes it the session's controlling terminal. The command line
/// runs under <c>/bin/sh -c</c>, as <see cref="Processes.LinuxProcesses.ShellStart"/> does, so a missing command is sh's exit 127
/// rather than a throw. With <see cref="PtyStartInfo.ContainTree"/> the CLI's process group (its pid, as a session leader) stands
/// in for the Job object: <see cref="KillTree"/> sends it SIGKILL.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class UnixPty : IPseudoTerminal
{
    // Like ConPty's gate (M.ORCH-T991): every resize and the close take it, and the close marks the pty closed first.
    private readonly object gate = new();
    private bool closed;
    private int master = -1;
    private int group;
    private int exitCode = -1, exited;
    private readonly Action<string> log;

    private UnixPty(Action<string> log) => this.log = log;

    public int ProcessId { get; private set; }
    public Stream Input { get; private set; } = Stream.Null;
    public Stream Output { get; private set; } = Stream.Null;

    /// <summary>Starts the CLI; on any failure everything made so far is freed and the <see cref="Win32Exception"/> (carrying
    /// errno) thrown.</summary>
    public static UnixPty Start(PtyStartInfo info)
    {
        var pty = new UnixPty(info.Log ?? (_ => { }));
        try
        {
            pty.StartCli(info);
            return pty;
        }
        catch
        {
            pty.Dispose();
            throw;
        }
    }

    private void StartCli(PtyStartInfo info)
    {
        var size = new WinSize { Rows = info.Rows, Columns = info.Columns };
        if (Native.OpenPty(out master, out var slave, ref size) != 0) throw Error("openpty");
        try
        {
            // Neither end may leak into a process this one starts at the same time: it would hold the pty open after the CLI.
            Native.CloseOnExec(master);
            Native.CloseOnExec(slave);
            var slaveName = Native.SlaveName(master);
            ProcessId = Spawn(info, slaveName);
        }
        finally { Native.close(slave); }

        if (info.ContainTree) group = ProcessId;
        var input = Native.dup(master);
        if (input < 0) throw Error("dup");
        Native.CloseOnExec(input);
        Input = new FdStream(input, write: true);
        Output = new FdStream(master, write: false);
        master = -1;
        log($"cli started pid={ProcessId}" + (info.ContainTree ? " in its own process group" : " (no process group kill: its children are found by parent pid)"));
    }

    private static int Spawn(PtyStartInfo info, string slaveName)
    {
        // posix_spawn_file_actions_t and posix_spawnattr_t are opaque (a pointer on macOS, under 400 bytes on glibc).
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

            if (!string.IsNullOrWhiteSpace(info.WorkingDirectory))
                Check(Native.posix_spawn_file_actions_addchdir_np(actions, info.WorkingDirectory), "chdir " + info.WorkingDirectory);
            // Opened after setsid (the attribute runs first), without O_NOCTTY: the slave becomes the controlling terminal.
            Check(Native.posix_spawn_file_actions_addopen(actions, 0, slaveName, Native.O_RDWR, 0), "open " + slaveName);
            Check(Native.posix_spawn_file_actions_adddup2(actions, 0, 1), "dup2");
            Check(Native.posix_spawn_file_actions_adddup2(actions, 0, 2), "dup2");

            // The runtime ignores SIGPIPE and may block signals; the CLI starts with them as a shell would give them.
            Check(Native.sigemptyset(signals), "sigemptyset");
            Check(Native.posix_spawnattr_setsigmask(attr, signals), "posix_spawnattr_setsigmask");
            foreach (var signal in Native.DefaultedSignals) Check(Native.sigaddset(signals, signal), "sigaddset");
            Check(Native.posix_spawnattr_setsigdefault(attr, signals), "posix_spawnattr_setsigdefault");
            Check(Native.posix_spawnattr_setflags(attr, (short)(Native.POSIX_SPAWN_SETSID | Native.POSIX_SPAWN_SETSIGMASK | Native.POSIX_SPAWN_SETSIGDEF)),
                "posix_spawnattr_setflags");

            argv = StringArray(["/bin/sh", "-c", info.CommandLine], strings);
            envp = StringArray(Environment(info.Environment), strings);
            var error = Native.posix_spawn(out var pid, "/bin/sh", actions, attr, argv, envp);
            if (error != 0) throw new Win32Exception(error, "posix_spawn: " + info.CommandLine);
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

    /// <summary>This process's environment with <paramref name="overrides"/> applied (a null value removes the variable), as
    /// <c>NAME=value</c> entries; names are case-sensitive here.</summary>
    private static List<string> Environment(IReadOnlyDictionary<string, string?>? overrides)
    {
        var vars = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry e in System.Environment.GetEnvironmentVariables())
            vars[(string)e.Key] = (string?)e.Value ?? "";
        foreach (var (name, value) in overrides ?? new Dictionary<string, string?>())
        {
            if (value is null) vars.Remove(name);
            else vars[name] = value;
        }
        return [.. vars.Select(v => v.Key + "=" + v.Value)];
    }

    /// <summary>A null-terminated array of UTF-8 strings; each string goes on <paramref name="owned"/> to be freed.</summary>
    internal static IntPtr StringArray(IReadOnlyList<string> items, List<IntPtr> owned)
    {
        var array = Marshal.AllocHGlobal(IntPtr.Size * (items.Count + 1));
        for (var i = 0; i < items.Count; i++)
        {
            var s = Marshal.StringToCoTaskMemUTF8(items[i]);
            owned.Add(s);
            Marshal.WriteIntPtr(array, i * IntPtr.Size, s);
        }
        Marshal.WriteIntPtr(array, items.Count * IntPtr.Size, IntPtr.Zero);
        return array;
    }

    private static void Check(int result, string what)
    {
        // posix_spawn_* return the error; sig* return -1 and set errno.
        if (result == 0) return;
        throw result == -1 ? Error(what) : new Win32Exception(result, what);
    }

    private static Win32Exception Error(string what) => new(Marshal.GetLastPInvokeError(), what);

    public bool Resize(ushort columns, ushort rows)
    {
        lock (gate)
        {
            if (closed || Output is not FdStream output || output.Fd < 0) return false;
            var size = new WinSize { Rows = rows, Columns = columns };
            if (Native.SetWindowSize(output.Fd, ref size) != 0) throw Error("TIOCSWINSZ");
            return true;
        }
    }

    public int WaitForExit()
    {
        if (ProcessId <= 0 || Volatile.Read(ref exited) != 0) return exitCode;
        int status, result;
        do { result = Native.waitpid(ProcessId, out status, 0); }
        while (result < 0 && Marshal.GetLastPInvokeError() == Native.EINTR);
        // A second waiter finds the child reaped (ECHILD) and returns what the first one read.
        if (result != ProcessId) return exitCode;
        var signal = status & 0x7f;
        exitCode = signal == 0 ? (status >> 8) & 0xff : 128 + signal;
        Volatile.Write(ref exited, 1);
        return exitCode;
    }

    /// <summary>SIGKILL to the CLI's process group, once. A child that made a group of its own (a shell's job) is not in it; the
    /// hangup <see cref="Close"/> sends reaches those through the terminal.</summary>
    public void KillTree()
    {
        var pgid = Interlocked.Exchange(ref group, 0);
        if (pgid > 0) Native.kill(-pgid, Native.SIGKILL);
    }

    /// <summary>Closes the pseudoterminal once: no resize reaches it after, and the CLI's session is hung up (SIGHUP to its
    /// group, as a terminal's hangup gives the session), so the CLI exits and <see cref="Output"/> ends once its last output is
    /// read.</summary>
    public void Close()
    {
        lock (gate)
        {
            if (closed) return;
            closed = true;
        }
        if (ProcessId > 0 && Volatile.Read(ref exited) == 0) Native.kill(-ProcessId, Native.SIGHUP);
    }

    public void Dispose()
    {
        try { Close(); } catch (Exception) { }
        try { KillTree(); } catch (Exception) { }
        try { Input.Dispose(); } catch (Exception) { }
        lock (gate)
        {
            try { Output.Dispose(); } catch (Exception) { }
        }
        if (master >= 0) Native.close(master);
        // Reaped if it has exited, so no zombie is left behind; a CLI still running is never waited for here.
        if (ProcessId > 0 && Volatile.Read(ref exited) == 0 && Native.waitpid(ProcessId, out _, Native.WNOHANG) == ProcessId)
            Volatile.Write(ref exited, 1);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WinSize { public ushort Rows, Columns, XPixels, YPixels; }

    /// <summary>One end of the pty as a blocking stream on its descriptor. The master reads EIO once every slave is closed
    /// (Linux), which ends the stream like an end of file.</summary>
    private sealed class FdStream(int fd, bool write) : Stream
    {
        public int Fd { get; private set; } = fd;

        public override bool CanRead => !write;
        public override bool CanWrite => write;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override unsafe int Read(Span<byte> buffer)
        {
            if (write) throw new NotSupportedException();
            if (buffer.IsEmpty) return 0;
            while (true)
            {
                var fd = Fd;
                if (fd < 0) return 0;
                nint n;
                fixed (byte* p = buffer) n = Native.read(fd, p, buffer.Length);
                if (n >= 0) return (int)n;
                var errno = Marshal.GetLastPInvokeError();
                if (errno == Native.EINTR) continue;
                if (errno == Native.EIO) return 0;
                throw new IOException($"read from the pseudoterminal failed (errno {errno})", errno);
            }
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override unsafe void Write(ReadOnlySpan<byte> buffer)
        {
            if (!write) throw new NotSupportedException();
            while (!buffer.IsEmpty)
            {
                var fd = Fd;
                if (fd < 0) throw new ObjectDisposedException(nameof(FdStream));
                nint n;
                fixed (byte* p = buffer) n = Native.write(fd, p, buffer.Length);
                if (n < 0)
                {
                    var errno = Marshal.GetLastPInvokeError();
                    if (errno == Native.EINTR) continue;
                    throw new IOException($"write to the pseudoterminal failed (errno {errno})", errno);
                }
                buffer = buffer[(int)n..];
            }
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            var fd = Fd;
            Fd = -1;
            if (fd >= 0) Native.close(fd);
            base.Dispose(disposing);
        }
    }

    /// <summary>libc. The numbers that differ between Linux and macOS are picked at run time.</summary>
    internal static unsafe class Native
    {
        private const string Libc = "libc";

        public const int O_RDWR = 2, EINTR = 4, EIO = 5, WNOHANG = 1, SIGHUP = 1, SIGKILL = 9;
        public const int POSIX_SPAWN_SETSIGDEF = 0x04, POSIX_SPAWN_SETSIGMASK = 0x08;
        public static readonly int POSIX_SPAWN_SETSID = OperatingSystem.IsMacOS() ? 0x400 : 0x80;

        // SIGHUP, SIGINT, SIGQUIT, SIGPIPE, SIGTERM, SIGCHLD (17 on Linux, 20 on macOS).
        public static readonly int[] DefaultedSignals = [1, 2, 3, 13, 15, OperatingSystem.IsMacOS() ? 20 : 17];

        private static readonly nuint TIOCSWINSZ = OperatingSystem.IsMacOS() ? 0x80087467 : 0x5414u;
        private static readonly nuint FIOCLEX = OperatingSystem.IsMacOS() ? 0x20006601 : 0x5451u;

        // ioctl is variadic. Apple's arm64 ABI passes variadic arguments on the stack, so there the pointer goes ninth, past
        // the eight argument registers (filled with zeros).
        private static readonly bool StackVarargs = OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64;

        public static int SetWindowSize(int fd, ref WinSize size)
        {
            fixed (WinSize* p = &size)
                return StackVarargs ? ioctl(fd, TIOCSWINSZ, 0, 0, 0, 0, 0, 0, p) : ioctl(fd, TIOCSWINSZ, p);
        }

        /// <summary>FD_CLOEXEC on <paramref name="fd"/> (FIOCLEX takes no argument, so no variadic one is passed).</summary>
        public static void CloseOnExec(int fd)
        {
            if (ioctl(fd, FIOCLEX) != 0) throw Error("FIOCLEX");
        }

        public static int OpenPty(out int master, out int slave, ref WinSize size)
        {
            fixed (WinSize* p = &size)
            fixed (int* m = &master)
            fixed (int* s = &slave)
                return ((delegate* unmanaged<int*, int*, byte*, void*, WinSize*, int>)OpenPtyExport.Value)(m, s, null, null, p);
        }

        /// <summary>openpty is in libc on macOS and on glibc 2.34 and later, in libutil before.</summary>
        private static readonly Lazy<IntPtr> OpenPtyExport = new(() =>
        {
            foreach (var library in OperatingSystem.IsMacOS() ? new[] { "libc" } : ["libc.so.6", "libutil.so.1"])
                if (NativeLibrary.TryLoad(library, typeof(Native).Assembly, null, out var handle) && NativeLibrary.TryGetExport(handle, "openpty", out var export))
                    return export;
            throw new EntryPointNotFoundException("openpty");
        });

        public static string SlaveName(int master)
        {
            var name = ptsname(master);
            if (name == IntPtr.Zero) throw Error("ptsname");
            return Marshal.PtrToStringUTF8(name)!;
        }

        [DllImport(Libc, SetLastError = true)] private static extern IntPtr ptsname(int fd);
        [DllImport(Libc, SetLastError = true)] private static extern int ioctl(int fd, nuint request);
        [DllImport(Libc, SetLastError = true)] private static extern int ioctl(int fd, nuint request, WinSize* size);
        [DllImport(Libc, SetLastError = true)]
        private static extern int ioctl(int fd, nuint request, long r2, long r3, long r4, long r5, long r6, long r7, WinSize* size);

        [DllImport(Libc, SetLastError = true)] public static extern int close(int fd);
        [DllImport(Libc, SetLastError = true)] public static extern int dup(int fd);
        [DllImport(Libc, SetLastError = true)] public static extern nint read(int fd, byte* buffer, nint count);
        [DllImport(Libc, SetLastError = true)] public static extern nint write(int fd, byte* buffer, nint count);
        [DllImport(Libc, SetLastError = true)] public static extern int kill(int pid, int signal);
        [DllImport(Libc, SetLastError = true)] public static extern int waitpid(int pid, out int status, int options);

        [DllImport(Libc, SetLastError = true)] public static extern int sigemptyset(IntPtr set);
        [DllImport(Libc, SetLastError = true)] public static extern int sigaddset(IntPtr set, int signal);

        [DllImport(Libc)] public static extern int posix_spawn_file_actions_init(IntPtr actions);
        [DllImport(Libc)] public static extern int posix_spawn_file_actions_destroy(IntPtr actions);
        [DllImport(Libc)] public static extern int posix_spawn_file_actions_adddup2(IntPtr actions, int fd, int newFd);
        [DllImport(Libc)]
        public static extern int posix_spawn_file_actions_addopen(IntPtr actions, int fd,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, int mode);
        [DllImport(Libc)]
        public static extern int posix_spawn_file_actions_addchdir_np(IntPtr actions, [MarshalAs(UnmanagedType.LPUTF8Str)] string path);

        [DllImport(Libc)] public static extern int posix_spawnattr_init(IntPtr attr);
        [DllImport(Libc)] public static extern int posix_spawnattr_destroy(IntPtr attr);
        [DllImport(Libc)] public static extern int posix_spawnattr_setflags(IntPtr attr, short flags);
        [DllImport(Libc)] public static extern int posix_spawnattr_setsigmask(IntPtr attr, IntPtr set);
        [DllImport(Libc)] public static extern int posix_spawnattr_setsigdefault(IntPtr attr, IntPtr set);

        [DllImport(Libc)]
        public static extern int posix_spawn(out int pid, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, IntPtr actions,
            IntPtr attr, IntPtr argv, IntPtr envp);
    }
}
