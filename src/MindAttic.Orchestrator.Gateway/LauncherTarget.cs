using System.Runtime.InteropServices;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Gateway;

/// <summary>
/// What <c>orchestrator restart</c> and <c>orchestrator move</c> are told to act on for a hosted session (M.ORCH-T2842): the pid of
/// its Launcher host, the child of the session's TermHost (<see cref="TermSessionRecord.HostPid"/>) that runs the CLI and owns the
/// control pipe; else the folder the CLI runs in (<see cref="TermSessionRecord.Cwd"/>); null when it has neither.
/// </summary>
internal static class LauncherTarget
{
    /// <summary>The Launcher's exe name, or the start of it (an update can rename it).</summary>
    public const string LauncherExe = "MindAttic.Launcher";

    /// <summary>The target for <paramref name="session"/> off <paramref name="processes"/> (pid to parent and exe name).</summary>
    public static string? Of(TermSessionRecord session, IReadOnlyDictionary<int, (int Parent, string Exe)> processes)
    {
        if (session.HostPid > 0)
        {
            var launcher = processes
                .Where(p => p.Value.Parent == session.HostPid && p.Key != session.HostPid
                            && p.Value.Exe.StartsWith(LauncherExe, StringComparison.OrdinalIgnoreCase))
                .Select(p => p.Key)
                .Order()
                .FirstOrDefault();
            if (launcher > 0) return launcher.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return string.IsNullOrWhiteSpace(session.Cwd) ? null : session.Cwd.Trim();
    }

    /// <summary>Every running process's parent and exe name, by pid, at one moment (empty when the snapshot fails).</summary>
    public static IReadOnlyDictionary<int, (int Parent, string Exe)> Processes()
    {
        var result = new Dictionary<int, (int, string)>();
        var snapshot = CreateToolhelp32Snapshot(SnapProcess, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1)) return result;
        try
        {
            var entry = new ProcessEntry32 { dwSize = (uint)Marshal.SizeOf<ProcessEntry32>() };
            for (var ok = Process32First(snapshot, ref entry); ok; ok = Process32Next(snapshot, ref entry))
                result[(int)entry.th32ProcessID] = ((int)entry.th32ParentProcessID, entry.szExeFile ?? "");
        }
        finally { CloseHandle(snapshot); }
        return result;
    }

    private const uint SnapProcess = 0x00000002;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW", SetLastError = true)]
    private static extern bool Process32First(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW", SetLastError = true)]
    private static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
