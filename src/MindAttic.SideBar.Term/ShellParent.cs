using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;

namespace MindAttic.SideBar.Term;

/// <summary>
/// Starts a process outside a job that forbids breakaway (M.ORCH-T5696): created as a child of this user's shell
/// (<c>PROC_THREAD_ATTRIBUTE_PARENT_PROCESS</c>), it takes that process's jobs, token and priority instead of the caller's. The shell
/// must run in this session, as this user, at the same elevation and outside any job, so the new process has the session and rights
/// the caller has. Its environment and folder are still the caller's.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ShellParent
{
    // Explorer, and sihost for the moments at logon (or while Explorer restarts) when there is no Explorer.
    private static readonly string[] Names = ["explorer", "sihost"];

    private const uint PROCESS_CREATE_PROCESS = 0x0080, PROCESS_QUERY_LIMITED_INFORMATION = 0x1000, TOKEN_QUERY = 0x0008, TOKEN_DUPLICATE = 0x0002,
        EXTENDED_STARTUPINFO_PRESENT = 0x00080000;
    private const int STARTF_USESTDHANDLES = 0x0100, TokenElevation = 20;
    private static readonly IntPtr ProcThreadAttributeParentProcess = 0x00020000;

    /// <summary>The pid started, or 0 and why not. Never throws.</summary>
    public static (int Pid, string? Why) Start(string commandLine, string? directory, uint flags, char[]? environment)
    {
        try
        {
            string? why = null;
            using var self = Process.GetCurrentProcess();
            var mine = TokenOf(self.Handle);
            foreach (var name in Names)
                foreach (var candidate in Process.GetProcessesByName(name))
                    using (candidate)
                    {
                        if (candidate.SessionId != self.SessionId) continue;
                        var parent = OpenProcess(PROCESS_CREATE_PROCESS | PROCESS_QUERY_LIMITED_INFORMATION, false, candidate.Id);
                        if (parent == IntPtr.Zero) { why = $"{name} can't be opened"; continue; }
                        try
                        {
                            if (!IsProcessInJob(parent, IntPtr.Zero, out var inJob) || inJob) { why = $"{name} is in a job itself"; continue; }
                            if (mine is null || TokenOf(parent) != mine) { why = $"{name} runs with other rights than this process"; continue; }
                            var (pid, error) = Create(parent, commandLine, directory, flags, environment);
                            if (error == 0) return (pid, null);
                            why = $"starting it under {name} failed: {new Win32Exception(error).Message}";
                        }
                        finally { CloseHandle(parent); }
                    }
            return (0, why ?? "this session has no shell to start it under");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException or System.Security.SecurityException or UnauthorizedAccessException)
        {
            return (0, "starting it under the shell failed: " + ex.Message);
        }
    }

    private static (int Pid, int Error) Create(IntPtr parent, string commandLine, string? directory, uint flags, char[]? environment)
    {
        nint size = 0;
        InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
        var list = Marshal.AllocHGlobal(size);
        var value = Marshal.AllocHGlobal(IntPtr.Size);
        var initialized = false;
        try
        {
            initialized = InitializeProcThreadAttributeList(list, 1, 0, ref size);
            if (!initialized) return (0, Marshal.GetLastWin32Error());
            Marshal.WriteIntPtr(value, parent);
            if (!UpdateProcThreadAttribute(list, 0, ProcThreadAttributeParentProcess, value, IntPtr.Size, IntPtr.Zero, IntPtr.Zero)) return (0, Marshal.GetLastWin32Error());
            var si = new STARTUPINFOEX { lpAttributeList = list };
            si.StartupInfo.cb = Marshal.SizeOf<STARTUPINFOEX>();
            // With no console of its own to fill them in, the standard handles are said to be none, or Windows may take the shell's.
            if ((flags & Breakaway.DETACHED_PROCESS) != 0) si.StartupInfo.dwFlags = STARTF_USESTDHANDLES;
            if (!CreateProcessW(null, (commandLine + "\0").ToCharArray(), IntPtr.Zero, IntPtr.Zero, false, flags | EXTENDED_STARTUPINFO_PRESENT,
                    environment, directory, ref si, out var pi)) return (0, Marshal.GetLastWin32Error());
            CloseHandle(pi.hThread);
            CloseHandle(pi.hProcess);
            return (pi.dwProcessId, 0);
        }
        finally
        {
            if (initialized) DeleteProcThreadAttributeList(list);
            Marshal.FreeHGlobal(value);
            Marshal.FreeHGlobal(list);
        }
    }

    /// <summary>Whose token <paramref name="process"/> has and whether it is elevated; null when it can't be read.</summary>
    private static (string User, bool Elevated)? TokenOf(IntPtr process)
    {
        if (!OpenProcessToken(process, TOKEN_QUERY | TOKEN_DUPLICATE, out var token)) return null;
        try
        {
            if (!GetTokenInformation(token, TokenElevation, out var elevated, sizeof(int), out _)) return null;
            using var identity = new WindowsIdentity(token);
            return identity.User is { } user ? (user.Value, elevated != 0) : null;
        }
        finally { CloseHandle(token); }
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
    private struct STARTUPINFOEX { public STARTUPINFO StartupInfo; public IntPtr lpAttributeList; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsProcessInJob(IntPtr process, IntPtr job, [MarshalAs(UnmanagedType.Bool)] out bool result);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(IntPtr token, int kind, out int information, int length, out int needed);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref nint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, nint size, IntPtr previous, IntPtr returnSize);

    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(IntPtr list);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessW(string? lpApplicationName, char[] lpCommandLine, IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles, uint dwCreationFlags, char[]? lpEnvironment,
        string? lpCurrentDirectory, ref STARTUPINFOEX lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
