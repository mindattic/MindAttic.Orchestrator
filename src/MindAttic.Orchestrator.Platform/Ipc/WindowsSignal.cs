using System.Runtime.Versioning;

namespace MindAttic.Orchestrator.Platform.Ipc;

/// <summary>
/// <see cref="ILocalSignal"/> on Windows (M.ORCH-T4259): the auto-reset named event of that name, opened and set by a signaller
/// and created and waited on by a listener, as the Orchestrator has always done. Errors opening one (another account's, a bad
/// name) reach the caller as they always have.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsSignal : ILocalSignal
{
    public bool Exists(string name)
    {
        if (!EventWaitHandle.TryOpenExisting(name, out var handle)) return false;
        handle.Dispose();
        return true;
    }

    public bool Signal(string name)
    {
        if (!EventWaitHandle.TryOpenExisting(name, out var handle)) return false;
        using (handle) handle.Set();
        return true;
    }

    public IDisposable Listen(string name, Action onSignal)
    {
        var handle = new EventWaitHandle(false, EventResetMode.AutoReset, name);
        var registration = ThreadPool.RegisterWaitForSingleObject(handle, (_, _) => onSignal(), null, Timeout.Infinite, executeOnlyOnce: false);
        return new Listener(handle, registration);
    }

    public IDisposable ListenLatched(string name, Action onSignal)
    {
        var handle = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        var registration = ThreadPool.RegisterWaitForSingleObject(handle, (_, _) => onSignal(), null, Timeout.Infinite, executeOnlyOnce: true);
        return new Listener(handle, registration);
    }

    private sealed class Listener(EventWaitHandle handle, RegisteredWaitHandle registration) : IDisposable
    {
        public void Dispose()
        {
            registration.Unregister(null);
            handle.Dispose();
        }
    }
}
