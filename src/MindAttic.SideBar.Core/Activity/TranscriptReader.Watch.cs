using System.Collections.Concurrent;

namespace MindAttic.SideBar.Activity;

/// <summary>
/// The transcripts a poll looks at between full checks (M.ORCH-T5531). A full listing walks every project's folder; done every
/// poll it was about 1M file operations a minute, with Defender scanning behind it and the kernel's NTFS and Filter Manager
/// records of the files filling paged pool until RAM ran out. Between full checks a poll looks only at the transcripts still
/// being written (hot), any not read since the cache restored them, and those a <see cref="FileSystemWatcher"/> saw created,
/// grown or renamed. The watcher starts on the second poll, so a reader polled once (a one-off history read) never makes one;
/// until it runs, and after it overflows or fails, every poll is a full listing as before.
/// </summary>
public sealed partial class TranscriptReader : IDisposable
{
    /// <summary>Whether polls between full checks may rely on a watcher (on for the status aggregator's long-lived reader); off,
    /// every poll lists everything, as before.</summary>
    public bool WatchForChanges { get; init; }

    private int polls;
    private FileSystemWatcher? watcher;
    private volatile bool watcherLost;
    private readonly ConcurrentDictionary<string, byte> touched = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether the watcher is reporting changes, starting it on the second poll; false means list everything.</summary>
    private bool Watching()
    {
        polls++;
        if (watcherLost)
        {
            // Lost events (an overflowing buffer) or a failed watcher: start again, and list everything this time.
            watcherLost = false;
            watcher?.Dispose();
            watcher = null;
            touched.Clear();
        }
        if (watcher is not null) return true;
        if (!WatchForChanges || polls < 2 || !Directory.Exists(projectsDir)) return false;
        try
        {
            var w = new FileSystemWatcher(projectsDir, "*.jsonl")
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite,
                InternalBufferSize = 64 * 1024,
            };
            w.Created += (_, e) => touched[e.FullPath] = 0;
            w.Changed += (_, e) => touched[e.FullPath] = 0;
            w.Renamed += (_, e) => touched[e.FullPath] = 0;
            w.Error += (_, _) => watcherLost = true;
            w.EnableRaisingEvents = true;
            watcher = w;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException) { }
        // This poll still lists everything: what changed before the watcher started isn't in it.
        return false;
    }

    /// <summary>The transcripts to look at between full checks: hot or restored ones already known, and those the watcher reported.</summary>
    private IEnumerable<FileInfo> Recheck(DateTime nowUtc)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, state) in files)
            // Not Restored too: a long-quiet one keeps that flag for good, so every transcript in the cache was stat'ed each poll
            // (M.ORCH-T5531). The first poll is always a full listing, which visits every restored file once.
            if (nowUtc - state.LastWriteUtc < HotFor) paths.Add(path);
        foreach (var path in touched.Keys)
        {
            touched.TryRemove(path, out _);
            paths.Add(path);
        }
        foreach (var path in paths)
        {
            var info = new FileInfo(path);
            if (info.Exists) yield return info;
        }
    }

    /// <summary>Between full checks: the known files a partial poll looked at and found missing.</summary>
    private IEnumerable<string> Vanished(HashSet<string> present) =>
        // Hot or restored first: File.Exists on every known transcript each poll opened all ~10,000 of them (M.ORCH-T5531).
        files.Keys.Where(k => !present.Contains(k) && UtcNow() - files[k].LastWriteUtc < HotFor && !File.Exists(k)).ToList();

    public void Dispose()
    {
        watcher?.Dispose();
        watcher = null;
    }
}
