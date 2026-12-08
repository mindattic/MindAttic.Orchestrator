using System.Runtime.InteropServices;

namespace MindAttic.Orchestrator.FrontendStress.Sampling;

/// <summary>One process as the system reported it. CreateTime and CpuTicks are in 100 ns units; CpuTicks is kernel plus user
/// time since the process started.</summary>
public readonly record struct ProcessEntry(
    int Pid, int ParentPid, string Image, long CreateTime, long CpuTicks, long PrivateBytes, long WorkingSet, int Handles, int Threads);

/// <summary>Every process at one moment, read in one system call (M.ORCH-T4266), so a sample costs the same whatever the
/// number of processes it follows and opens none of them.</summary>
public sealed class ProcessSnapshot
{
    const int SystemProcessInformation = 5;
    const int ProcessCommandLineInformation = 60;
    const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
    const uint ProcessQueryLimitedInformation = 0x1000;

    static IntPtr buffer;
    static int bufferSize = 1 << 20;

    readonly Dictionary<int, ProcessEntry> processes = [];
    readonly Dictionary<int, List<int>> children = [];

    public IReadOnlyDictionary<int, ProcessEntry> Processes => processes;

    public static ProcessSnapshot Take()
    {
        if (!OperatingSystem.IsWindows() || IntPtr.Size != 8)
            throw new PlatformNotSupportedException("the process sampler reads 64-bit Windows only");

        var snapshot = new ProcessSnapshot();
        while (true)
        {
            if (buffer == IntPtr.Zero) buffer = Marshal.AllocHGlobal(bufferSize);
            var status = NtQuerySystemInformation(SystemProcessInformation, buffer, bufferSize, out var needed);
            if (status == 0) break;
            if (status != StatusInfoLengthMismatch) throw new InvalidOperationException($"NtQuerySystemInformation: 0x{status:X8}");
            Marshal.FreeHGlobal(buffer);
            buffer = IntPtr.Zero;
            bufferSize = Math.Max(bufferSize * 2, needed + (1 << 16));
        }

        // SYSTEM_PROCESS_INFORMATION, 64-bit layout.
        var at = buffer;
        while (true)
        {
            var nameLength = (ushort)Marshal.ReadInt16(at, 56);
            var namePointer = Marshal.ReadIntPtr(at, 64);
            var entry = new ProcessEntry(
                Pid: (int)Marshal.ReadIntPtr(at, 80),
                ParentPid: (int)Marshal.ReadIntPtr(at, 88),
                Image: namePointer == IntPtr.Zero ? "" : Marshal.PtrToStringUni(namePointer, nameLength / 2),
                CreateTime: Marshal.ReadInt64(at, 32),
                CpuTicks: Marshal.ReadInt64(at, 40) + Marshal.ReadInt64(at, 48),
                PrivateBytes: Marshal.ReadInt64(at, 200),
                WorkingSet: Marshal.ReadInt64(at, 144),
                Handles: Marshal.ReadInt32(at, 96),
                Threads: Marshal.ReadInt32(at, 4));
            snapshot.processes[entry.Pid] = entry;

            var next = Marshal.ReadInt32(at, 0);
            if (next == 0) break;
            at += next;
        }

        foreach (var entry in snapshot.processes.Values)
        {
            // A parent id outlives its process and can be handed to a younger one, which is no parent.
            if (entry.Pid == 0 || entry.ParentPid == 0 || entry.ParentPid == entry.Pid) continue;
            if (!snapshot.processes.TryGetValue(entry.ParentPid, out var parent) || parent.CreateTime > entry.CreateTime) continue;
            if (!snapshot.children.TryGetValue(entry.ParentPid, out var list)) snapshot.children[entry.ParentPid] = list = [];
            list.Add(entry.Pid);
        }
        return snapshot;
    }

    public IEnumerable<ProcessEntry> Named(string image) =>
        processes.Values.Where(p => string.Equals(p.Image, image, StringComparison.OrdinalIgnoreCase));

    /// <summary>The roots and every descendant. A process in <paramref name="stopAt"/> is left out with all below it.</summary>
    public HashSet<int> Tree(IEnumerable<int> roots, IReadOnlySet<int> stopAt)
    {
        var tree = new HashSet<int>();
        var pending = new Stack<int>(roots.Where(pid => !stopAt.Contains(pid)));
        while (pending.Count > 0)
        {
            var pid = pending.Pop();
            if (!tree.Add(pid) || !children.TryGetValue(pid, out var below)) continue;
            foreach (var child in below)
                if (!stopAt.Contains(child)) pending.Push(child);
        }
        return tree;
    }

    /// <summary>A process's command line, or "" when it has ended or may not be read.</summary>
    public static string CommandLine(int pid)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero) return "";
        var size = 1 << 17;
        var memory = Marshal.AllocHGlobal(size);
        try
        {
            if (NtQueryInformationProcess(handle, ProcessCommandLineInformation, memory, size, out _) != 0) return "";
            // A UNICODE_STRING, then its characters.
            var length = (ushort)Marshal.ReadInt16(memory, 0);
            var text = Marshal.ReadIntPtr(memory, 8);
            return text == IntPtr.Zero ? "" : Marshal.PtrToStringUni(text, length / 2);
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
            CloseHandle(handle);
        }
    }

    [DllImport("ntdll.dll")]
    static extern int NtQuerySystemInformation(int informationClass, IntPtr information, int length, out int returnLength);

    [DllImport("ntdll.dll")]
    static extern int NtQueryInformationProcess(IntPtr process, int informationClass, IntPtr information, int length, out int returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);
}
