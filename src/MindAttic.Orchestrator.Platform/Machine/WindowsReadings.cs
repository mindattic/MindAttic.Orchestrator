using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace MindAttic.Orchestrator.Platform.Machine;

/// <summary>Windows (M.ORCH-T3955): one K32GetPerformanceInfo call for RAM, commit charge and handles, and GetSystemTimes for CPU,
/// the calls Core's MachineHealth and MeshResources made before the seam.</summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsReadings : IMachineReadings
{
    public MachineMemory? Memory()
    {
        var info = new PERFORMANCE_INFORMATION { cb = (uint)Marshal.SizeOf<PERFORMANCE_INFORMATION>() };
        if (!GetPerformanceInfo(ref info, info.cb)) return null;
        var page = (double)info.PageSize;
        var total = (double)info.PhysicalTotal;
        var avail = (double)info.PhysicalAvailable;
        var used = total <= 0 ? 100 : Math.Round(100.0 * (total - avail) / total);
        return new MachineMemory(total * page / MachineReadings.Gb, avail * page / MachineReadings.Gb, used,
            info.CommitTotal * page / MachineReadings.Gb, info.CommitLimit * page / MachineReadings.Gb, info.HandleCount);
    }

    public CpuTimes? Cpu() => GetSystemTimes(out var idle, out var kernel, out var user) ? new(idle, kernel, user) : null;

    [StructLayout(LayoutKind.Sequential)]
    private struct PERFORMANCE_INFORMATION
    {
        public uint cb;
        public nuint CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable, SystemCache,
            KernelTotal, KernelPaged, KernelNonpaged, PageSize;
        public uint HandleCount, ProcessCount, ThreadCount;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "K32GetPerformanceInfo", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetPerformanceInfo(ref PERFORMANCE_INFORMATION info, uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemTimes(out long idle, out long kernel, out long user);
}
