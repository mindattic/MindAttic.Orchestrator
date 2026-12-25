namespace MindAttic.SideBar.Platform.Services;

/// <summary>
/// Background services and starts at logon (M.ORCH-T3957; docs/electron/cross-platform.md, section Plan). Windows uses the per-user
/// Run key and scheduled tasks (<see cref="WindowsScheduledTasks"/>); macOS a launchd agent (<see cref="MacLaunchd"/>, M.ORCH-T3971) and Linux a
/// <c>systemd --user</c> unit (M.ORCH-T3972). A logon start is named, so installing it again replaces it.
/// </summary>
public interface IServiceInstaller
{
    /// <summary>How <see cref="LogonStart"/> reads back a start of <paramref name="exe"/> with <paramref name="args"/>, to tell
    /// whether the one installed is already right.</summary>
    string CommandLine(string exe, IReadOnlyList<string> args);

    /// <summary>The command line <paramref name="name"/> starts at logon now, or null when there is none.</summary>
    string? LogonStart(string name);

    /// <summary>Starts <paramref name="exe"/> with <paramref name="args"/> at this user's logon, replacing any start of that name.</summary>
    void SetLogonStart(string name, string exe, IReadOnlyList<string> args);

    /// <summary>Removes the logon start <paramref name="name"/>, if there is one.</summary>
    void RemoveLogonStart(string name);

    /// <summary>Whether a scheduled job <paramref name="name"/> exists (another app's, such as Scheduler's daemon job).</summary>
    bool JobExists(string name);

    /// <summary>Asks the OS to run scheduled job <paramref name="name"/> now (M.ORCH-T4999), returning whether it took the request. A job
    /// already running is left as it is. The job's program starts on its own time: true doesn't mean it is up yet.</summary>
    bool RunJob(string name);

    /// <summary>Ends the running instance of scheduled job <paramref name="name"/>, if any.</summary>
    void EndJob(string name);

    /// <summary>Deletes scheduled job <paramref name="name"/>, if there is one.</summary>
    void DeleteJob(string name);
}

/// <summary>This OS's <see cref="IServiceInstaller"/>, when it has one.</summary>
public static class ServiceInstaller
{
    static ServiceInstaller() => RegisterDefaults();

    /// <summary>The installer for this OS. <see cref="Platform.Supports{T}"/> says whether there is one yet.</summary>
    public static IServiceInstaller Current => Platform.Get<IServiceInstaller>();

    /// <summary>Whether this OS has an installer.</summary>
    public static bool Available => Platform.Supports<IServiceInstaller>();

    internal static void RegisterDefaults()
    {
        if (OperatingSystem.IsWindows()) Platform.Register<IServiceInstaller>(OsKind.Windows, CreateWindows);
        Platform.Register<IServiceInstaller>(OsKind.Linux, () => new LinuxSystemd());
        Platform.Register<IServiceInstaller>(OsKind.MacOs, () => new MacLaunchd());
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static IServiceInstaller CreateWindows() => new WindowsScheduledTasks();
}
