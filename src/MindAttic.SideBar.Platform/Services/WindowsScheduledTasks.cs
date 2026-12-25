using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace MindAttic.SideBar.Platform.Services;

/// <summary>
/// Windows (M.ORCH-T3957): a logon start is a value under HKCU's Run key holding <c>"exe" args</c>, and a scheduled job is a Task
/// Scheduler task driven by <c>schtasks</c>, with the same arguments and value text Core's Installer used before the seam.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsScheduledTasks(Func<string, IReadOnlyList<string>, int>? run = null) : IServiceInstaller
{
    /// <summary>HKCU's per-user logon starts.</summary>
    public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private readonly Func<string, IReadOnlyList<string>, int> run = run ?? RunSchtasks;

    public string? LogonStart(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(name) as string;
    }

    public void SetLogonStart(string name, string exe, IReadOnlyList<string> args)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        key.SetValue(name, CommandLine(exe, args));
    }

    public void RemoveLogonStart(string name)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            key?.DeleteValue(name, throwOnMissingValue: false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException) { }
    }

    public bool JobExists(string name) => run("schtasks", QueryArgs(name)) == 0;

    public bool RunJob(string name) => run("schtasks", RunArgs(name)) == 0;

    public void EndJob(string name) => run("schtasks", EndArgs(name));

    public void DeleteJob(string name) => run("schtasks", DeleteArgs(name));

    /// <summary>The Run value's text: the exe quoted, then the arguments (<c>"C:\x\daemon.exe" --daemon</c>).</summary>
    string IServiceInstaller.CommandLine(string exe, IReadOnlyList<string> args) => CommandLine(exe, args);

    public static string CommandLine(string exe, IReadOnlyList<string> args) =>
        args.Count == 0 ? $"\"{exe}\"" : $"\"{exe}\" {string.Join(' ', args)}";

    public static IReadOnlyList<string> QueryArgs(string name) => ["/Query", "/TN", name];

    public static IReadOnlyList<string> RunArgs(string name) => ["/Run", "/TN", name];

    public static IReadOnlyList<string> EndArgs(string name) => ["/End", "/TN", name];

    public static IReadOnlyList<string> DeleteArgs(string name) => ["/Delete", "/TN", name, "/F"];

    /// <summary>Runs schtasks hidden, bounded at a minute (a hung schtasks must not hang an uninstall); its exit code, or -1.</summary>
    private static int RunSchtasks(string file, IReadOnlyList<string> args)
    {
        try
        {
            var psi = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return -1;
            _ = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (p.WaitForExit(TimeSpan.FromMinutes(1))) return p.ExitCode;
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            return -1;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return -1; }
    }
}
