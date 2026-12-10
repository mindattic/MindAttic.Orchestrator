using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;
using MindAttic.Orchestrator.Platform.Processes.Windows;

namespace MindAttic.Orchestrator.Platform.Pty.Windows;

/// <summary>Starts CLIs on ConPTY (M.ORCH-T4639).</summary>
[SupportedOSPlatform("windows")]
public sealed class ConPtyLauncher : IPseudoTerminalLauncher
{
    public IPseudoTerminal Start(PtyStartInfo info) => ConPty.Start(info);
}

/// <summary>
/// A CLI on a Windows pseudoconsole (M.ORCH-T4639, from TermHost's TermSession, M.ORCH-T924), in the shapes
/// EasyWindowsTerminalControl's TermPTY and ProcessFactory use. The pseudoconsole calls go to <c>conpty.dll</c>, which the host
/// ships (TermHost's Microsoft.Windows.Console.ConPTY package), not kernel32's inbox copy. With
/// <see cref="PtyStartInfo.ContainTree"/> the CLI runs in a kill-on-close <see cref="JobObject"/> from its first instruction
/// (M.ORCH-T1674).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ConPty : IPseudoTerminal
{
    // M.ORCH-T991: every ResizePseudoConsole and the close take gate; the close sets closed and zeroes hPC first, so no resize
    // ever reaches a closed (freed) pseudoconsole.
    private readonly object gate = new();
    private bool closed;
    private IntPtr hPC, hProcess;
    private JobObject? job;
    private int exitCode = -1;
    private readonly Action<string> log;

    private ConPty(Action<string> log) => this.log = log;

    public int ProcessId { get; private set; }
    public Stream Input { get; private set; } = Stream.Null;
    public Stream Output { get; private set; } = Stream.Null;

    /// <summary>Starts the CLI; on any failure everything made so far is freed and the <see cref="Win32Exception"/> thrown.</summary>
    public static ConPty Start(PtyStartInfo info)
    {
        var pty = new ConPty(info.Log ?? (_ => { }));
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
        if (!CreatePipe(out var inRead, out var inWrite, IntPtr.Zero, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "CreatePipe");
        // On a failure before the streams own them, the pipes' handles are closed (bughunt 2026-10-27).
        if (!CreatePipe(out var outRead, out var outWrite, IntPtr.Zero, 0))
        {
            var error = Marshal.GetLastWin32Error();
            CloseHandle(inRead);
            CloseHandle(inWrite);
            throw new Win32Exception(error, "CreatePipe");
        }
        var hr = CreatePseudoConsole(new COORD { X = (short)info.Columns, Y = (short)info.Rows }, inRead, outWrite, 0, out hPC);
        if (hr != 0)
        {
            hPC = IntPtr.Zero;
            foreach (var h in new[] { inRead, inWrite, outRead, outWrite }) CloseHandle(h);
            throw new Win32Exception(hr, $"CreatePseudoConsole 0x{hr:x}");
        }
        Input = new FileStream(new SafeFileHandle(inWrite, true), FileAccess.Write, 1, false);
        Output = new FileStream(new SafeFileHandle(outRead, true), FileAccess.Read, 1, false);

        job = info.ContainTree ? CreateJob() : null;
        try
        {
            PROCESS_INFORMATION pi;
            try { pi = CreateCli(info, job); }
            // Never refused for the job's sake (M.ORCH-T1674): a start that fails with it is tried once more without. A command
            // that isn't there (2, 3) fails the same either way.
            catch (Win32Exception ex) when (job is not null && ex.NativeErrorCode is not (2 or 3))
            {
                log($"starting the CLI in its job object failed ({ex.Message}, error {ex.NativeErrorCode}); starting it without one");
                KillTree();
                pi = CreateCli(info, null);
            }
            hProcess = pi.hProcess;
            ProcessId = pi.dwProcessId;
            CloseHandle(pi.hThread);
            log($"cli started pid={pi.dwProcessId}" + (job is null ? " (no job object: its children are found by parent pid)" : " in a kill-on-close job object"));
        }
        finally
        {
            // The pseudoconsole holds its own ends now.
            CloseHandle(inRead);
            CloseHandle(outWrite);
        }
    }

    /// <summary>Starts the CLI on the pseudoconsole and, with <paramref name="inJob"/>, inside that job from its first instruction
    /// (<c>PROC_THREAD_ATTRIBUTE_JOB_LIST</c>, M.ORCH-T1674): no child it starts can be born outside it. The caller is not in the
    /// job, and neither is the pseudoconsole's own OpenConsole, which the caller started.</summary>
    private PROCESS_INFORMATION CreateCli(PtyStartInfo info, JobObject? inJob)
    {
        var attributes = inJob is null ? 1 : 2;
        var size = IntPtr.Zero;
        InitializeProcThreadAttributeList(IntPtr.Zero, attributes, 0, ref size);
        var list = Marshal.AllocHGlobal(size);
        // The job list's value is a pointer to the handles, which must outlive the attribute list.
        var jobs = inJob is null ? IntPtr.Zero : Marshal.AllocHGlobal(IntPtr.Size);
        var environment = info.Environment is null ? IntPtr.Zero : Marshal.StringToHGlobalUni(EnvironmentBlock(info.Environment));
        try
        {
            if (!InitializeProcThreadAttributeList(list, attributes, 0, ref size)) throw new Win32Exception(Marshal.GetLastWin32Error(), "InitializeProcThreadAttributeList");
            try
            {
                if (!UpdateProcThreadAttribute(list, 0, PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE, hPC, IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "UpdateProcThreadAttribute");
                if (inJob is not null)
                {
                    Marshal.WriteIntPtr(jobs, inJob.Handle);
                    if (!UpdateProcThreadAttribute(list, 0, JobObject.ProcThreadAttributeJobList, jobs, IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "UpdateProcThreadAttribute (job list)");
                }
                var si = new STARTUPINFOEX { lpAttributeList = list };
                si.StartupInfo.cb = Marshal.SizeOf<STARTUPINFOEX>();
                var cwd = string.IsNullOrWhiteSpace(info.WorkingDirectory) ? null : info.WorkingDirectory;
                if (!CreateProcessW(null, (info.CommandLine + "\0").ToCharArray(), IntPtr.Zero, IntPtr.Zero, false,
                        EXTENDED_STARTUPINFO_PRESENT | CREATE_UNICODE_ENVIRONMENT, environment, cwd, ref si, out var pi))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateProcess: " + info.CommandLine);
                return pi;
            }
            finally { DeleteProcThreadAttributeList(list); }
        }
        finally
        {
            Marshal.FreeHGlobal(list);
            if (jobs != IntPtr.Zero) Marshal.FreeHGlobal(jobs);
            if (environment != IntPtr.Zero) Marshal.FreeHGlobal(environment);
        }
    }

    /// <summary>This process's environment with <paramref name="overrides"/> applied (a null value removes the variable), as the
    /// sorted, double-null-terminated block <c>CREATE_UNICODE_ENVIRONMENT</c> takes.</summary>
    private static string EnvironmentBlock(IReadOnlyDictionary<string, string?> overrides)
    {
        var vars = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry e in System.Environment.GetEnvironmentVariables())
            vars[(string)e.Key] = (string?)e.Value ?? "";
        foreach (var (name, value) in overrides)
        {
            if (value is null) vars.Remove(name);
            else vars[name] = value;
        }
        var block = new StringBuilder();
        foreach (var (name, value) in vars) block.Append(name).Append('=').Append(value).Append('\0');
        return block.Append('\0').ToString();
    }

    /// <summary>The CLI's job (M.ORCH-T1674), or null when Windows refused one, which is logged and never stops the CLI from starting.</summary>
    private JobObject? CreateJob()
    {
        var created = JobObject.TryCreate(out var why);
        if (created is null) log($"no job object ({why}); the CLI's children are found by parent pid, as before");
        return created;
    }

    public bool Resize(ushort columns, ushort rows)
    {
        lock (gate)
        {
            if (closed || hPC == IntPtr.Zero) return false;
            var hr = ResizePseudoConsole(hPC, new COORD { X = (short)columns, Y = (short)rows });
            if (hr != 0) throw new Win32Exception(hr, $"ResizePseudoConsole 0x{hr:x}");
            return true;
        }
    }

    public int WaitForExit()
    {
        var process = hProcess;
        if (process == IntPtr.Zero) return exitCode;
        WaitForSingleObject(process, INFINITE);
        var code = GetExitCodeProcess(process, out var raw) ? (int)raw : -1;
        // Never needed again after this: closed here like pi.hThread is, right after its last use.
        if (Interlocked.CompareExchange(ref hProcess, IntPtr.Zero, process) == process) CloseHandle(process);
        exitCode = code;
        return code;
    }

    public void KillTree() => Interlocked.Exchange(ref job, null)?.Dispose();

    /// <summary>Closes the pseudoconsole once (M.ORCH-T991): under the gate it is marked closed and its handle zeroed before the
    /// close, so a resize racing it finds it closed instead of calling ResizePseudoConsole on freed memory. The close itself runs
    /// outside the lock: it can wait for the output to drain.</summary>
    public void Close()
    {
        IntPtr closing;
        lock (gate)
        {
            closed = true;
            closing = hPC;
            hPC = IntPtr.Zero;
        }
        if (closing != IntPtr.Zero) ClosePseudoConsole(closing);
    }

    public void Dispose()
    {
        try { Close(); } catch (Exception) { }
        try { KillTree(); } catch (Exception) { }
        try { Input.Dispose(); } catch (Exception) { }
        try { Output.Dispose(); } catch (Exception) { }
        var process = Interlocked.Exchange(ref hProcess, IntPtr.Zero);
        if (process != IntPtr.Zero) CloseHandle(process);
    }

    private const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000, CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    private const uint INFINITE = 0xFFFFFFFF;
    private static readonly IntPtr PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE = 0x00020016;

    [StructLayout(LayoutKind.Sequential)]
    private struct COORD { public short X, Y; }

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
    private static extern bool CreatePipe(out IntPtr hReadPipe, out IntPtr hWritePipe, IntPtr lpPipeAttributes, int nSize);

    [DllImport("conpty.dll", SetLastError = true)]
    private static extern int CreatePseudoConsole(COORD size, IntPtr hInput, IntPtr hOutput, uint dwFlags, out IntPtr phPC);

    [DllImport("conpty.dll", SetLastError = true)]
    private static extern int ResizePseudoConsole(IntPtr hPC, COORD size);

    [DllImport("conpty.dll", SetLastError = true)]
    private static extern void ClosePseudoConsole(IntPtr hPC);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr lpAttributeList, int dwAttributeCount, int dwFlags, ref IntPtr lpSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(IntPtr lpAttributeList, uint dwFlags, IntPtr attribute, IntPtr lpValue,
        IntPtr cbSize, IntPtr lpPreviousValue, IntPtr lpReturnSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern void DeleteProcThreadAttributeList(IntPtr lpAttributeList);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessW(string? lpApplicationName, char[] lpCommandLine, IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes, bool bInheritHandles, uint dwCreationFlags, IntPtr lpEnvironment, string? lpCurrentDirectory,
        ref STARTUPINFOEX lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
