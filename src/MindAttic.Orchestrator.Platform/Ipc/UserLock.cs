using MindAttic.Orchestrator.Platform.Paths;

namespace MindAttic.Orchestrator.Platform.Ipc;

/// <summary>
/// A lock this account's processes share by name (M.ORCH-T3950): on Windows the <c>Local\</c> mutex of that name, as before, so
/// a process of an older build still contends for the same one; on macOS and Linux a lock file in <c>&lt;data folder&gt;/locks</c>
/// (0700) held open exclusively, which .NET takes as an advisory <c>flock</c>. Either is let go when its holder dies: an abandoned
/// mutex counts as acquired, and the OS drops a dead process's <c>flock</c>.
/// </summary>
public sealed class UserLock : IDisposable
{
    private readonly Mutex? mutex;
    private readonly FileStream? file;

    private UserLock(Mutex? mutex, FileStream? file)
    {
        this.mutex = mutex;
        this.file = file;
    }

    /// <summary>The lock named <paramref name="name"/>, waited for up to <paramref name="timeout"/>; null when another holder
    /// kept it that long. Release it by disposing it, on the thread that took it.</summary>
    public static UserLock? TryAcquire(string name, TimeSpan timeout) =>
        OperatingSystem.IsWindows() ? TryMutex(name, timeout) : TryFile(LockPath(name, PlatformPaths.Current), timeout);

    /// <summary>The lock file for <paramref name="name"/> on a Unix <paramref name="paths"/>.</summary>
    public static string LockPath(string name, IPlatformPaths paths) => UnixPaths.Join(paths.DataFolder, "locks", name + ".lock");

    private static UserLock? TryMutex(string name, TimeSpan timeout)
    {
        var mutex = new Mutex(false, @"Local\" + name);
        bool owned;
        try { owned = mutex.WaitOne(timeout); }
        catch (AbandonedMutexException) { owned = true; }
        if (owned) return new UserLock(mutex, null);
        mutex.Dispose();
        return null;
    }

    /// <summary>Holds <paramref name="path"/> open with no sharing, retrying until <paramref name="timeout"/>.</summary>
    internal static UserLock? TryFile(string path, TimeSpan timeout)
    {
        var folder = Path.GetDirectoryName(path)!;
        Files.UserOnlyFile.CreateDirectory(folder);
        IpcPipes.EnsureFolder(folder);
        var deadline = DateTime.UtcNow + timeout;
        for (var wait = 5; ; wait = Math.Min(wait * 2, 100))
        {
            try
            {
                var options = new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None };
                if (!OperatingSystem.IsWindows()) options.UnixCreateMode = Files.UserOnlyFile.FileMode;
                return new UserLock(null, new FileStream(path, options));
            }
            catch (IOException) when (DateTime.UtcNow < deadline) { Thread.Sleep(wait); }
            catch (IOException) { return null; }
        }
    }

    public void Dispose()
    {
        if (mutex is not null)
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
        }
        file?.Dispose();
    }
}
