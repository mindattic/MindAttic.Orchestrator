namespace MindAttic.Orchestrator.Platform.Ipc;

/// <summary>
/// A named wake-up one of this account's processes gives another (M.ORCH-T4259; docs/electron/cross-platform.md, ipc rows): show a
/// viewer or the dashboard, ask the dashboard or the daemon to exit, tell <c>orchestrator ui follow</c> the mesh UI was written.
/// Windows uses the named event of that name, exactly as before, so a process of an older build still reaches it
/// (<see cref="WindowsSignal"/>); a named event throws <see cref="PlatformNotSupportedException"/> elsewhere, so macOS and Linux
/// use a Unix domain socket per name in an owner-only folder (<see cref="UnixSignal"/>). Names keep their Windows form
/// (<c>Local\…</c>, <c>Global\…</c>, <c>Session\&lt;id&gt;\…</c>); off Windows only the part after the last backslash counts.
/// </summary>
public interface ILocalSignal
{
    /// <summary>Whether some process listens for <paramref name="name"/>.</summary>
    bool Exists(string name);

    /// <summary>Wakes the process listening for <paramref name="name"/>; false when none does.</summary>
    bool Signal(string name);

    /// <summary>Listens for <paramref name="name"/>: <paramref name="onSignal"/> runs on a pool thread each time it is signalled,
    /// until the returned handle is disposed.</summary>
    IDisposable Listen(string name, Action onSignal);

    /// <summary>Listens once for <paramref name="name"/>, a signal that stays given (an exit request, M.ORCH-T4766):
    /// <paramref name="onSignal"/> runs once on a pool thread, until the returned handle is disposed. On Windows this is a
    /// manual-reset event, as the exit events have always been, so a set stays set for every waiter.</summary>
    IDisposable ListenLatched(string name, Action onSignal);
}

/// <summary>This OS's <see cref="ILocalSignal"/>.</summary>
public static class LocalSignal
{
    static LocalSignal() => RegisterDefaults();

    public static ILocalSignal Current => Platform.Get<ILocalSignal>();

    internal static void RegisterDefaults()
    {
        if (OperatingSystem.IsWindows()) Platform.Register<ILocalSignal>(OsKind.Windows, CreateWindows);
        Platform.Register<ILocalSignal>(OsKind.Linux, () => new UnixSignal());
        Platform.Register<ILocalSignal>(OsKind.MacOs, () => new UnixSignal());
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static ILocalSignal CreateWindows() => new WindowsSignal();
}
