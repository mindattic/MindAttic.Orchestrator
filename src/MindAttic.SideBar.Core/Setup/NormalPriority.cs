using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MindAttic.SideBar.Setup;

/// <summary>
/// Puts this process back at normal priority (M.ORCH-T4999). Task Scheduler runs a job at its priority 7 unless told otherwise:
/// below normal, with low disk and memory priority, and the processes it starts inherit that. The daemon starts every CLI, so one
/// started by Scheduler's job would run them all slower than one a deploy started directly.
/// </summary>
public static class NormalPriority
{
    private const int ProcessMemoryPriority = 0, ProcessIoPriority = 33, NormalIo = 2, NormalMemory = 5;

    /// <summary>Restores CPU, disk and memory priority to normal; what it did, or null when it was already normal or isn't Windows.
    /// Never lowers a higher one, and never throws.</summary>
    public static string? Restore()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var self = Process.GetCurrentProcess();
            if (self.PriorityClass is not (ProcessPriorityClass.BelowNormal or ProcessPriorityClass.Idle)) return null;
            var was = self.PriorityClass;
            self.PriorityClass = ProcessPriorityClass.Normal;
            int io = NormalIo, memory = NormalMemory;
            var ioSet = NtSetInformationProcess(self.Handle, ProcessIoPriority, ref io, sizeof(int)) == 0;
            var memorySet = SetProcessInformation(self.Handle, ProcessMemoryPriority, ref memory, sizeof(int));
            return $"Raised this process from {was} to normal priority{(ioSet ? "" : ", but not its disk priority")}{(memorySet ? "" : ", but not its memory priority")}";
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or EntryPointNotFoundException)
        {
            return $"Couldn't raise this process to normal priority: {ex.Message}";
        }
    }

    [DllImport("ntdll.dll")]
    private static extern int NtSetInformationProcess(IntPtr process, int informationClass, ref int information, int length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessInformation(IntPtr process, int informationClass, ref int information, int length);
}
