using Serilog;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// Records the pushes GitHub's webhook reported (<see cref="MeshRepoPushes.Record"/>) for the daemon, never throwing. By then GitHub
/// has its answer and the peers were told, so nothing waits on it and no <c>git push</c> can fail or hang on it.
/// On a spoke whose hub can't take one now (M.ORCH-T5713) it is said in the log, kept, and tried again on each data sync pass until the
/// hub has it: under its own event id, so it lands once, and with the time it was seen, so landing late it never passes a newer push.
/// Only the newest of each branch is kept, the one a catch-up reads. They are in memory: a daemon that stops first says which are lost.
/// </summary>
/// <param name="pushes">The store to record in, made anew each time from the live settings; null when this machine isn't in a mesh.</param>
internal sealed class RepoPushRecorder(Func<MeshRepoPushes?> pushes, ILogger log)
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, RepoPushedEvent> waiting = new(StringComparer.OrdinalIgnoreCase);
    private Task? retry;

    /// <summary>The pushes the hub doesn't have yet.</summary>
    internal IReadOnlyList<RepoPushedEvent> Waiting { get { lock (gate) return [.. waiting.Values]; } }

    /// <summary>Records <paramref name="pushed"/>; on the caller's thread, for as long as the store takes to answer.</summary>
    public void Record(RepoPushedEvent pushed)
    {
        try
        {
            if (pushes() is not { } store) { Done(pushed); return; }
            if (!store.Record(pushed))
                log.Information("GitHub push {EventId} isn't recorded in the mesh database: its schema is older than version {Version}",
                    pushed.EventId, MeshRepoPushes.SchemaVersion);
            else if (Done(pushed)) log.Information("GitHub push {EventId} of {Repo:l} {Branch:l} is recorded on the hub now", pushed.EventId, pushed.Repo, pushed.Branch);
            Done(pushed);
        }
        catch (MeshStoreException ex) when (ex.Reason is not (MeshStoreException.Refused or MeshStoreException.Conflict or MeshStoreException.TooLarge))
        {
            if (Keep(pushed))
                log.Warning("GitHub push {EventId} of {Repo:l} {Branch:l} isn't recorded on the hub yet, and is tried again each pass: {Message:l}",
                    pushed.EventId, pushed.Repo, pushed.Branch, ex.Message);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Done(pushed);
            log.Warning("Recording GitHub push {EventId} in the mesh database failed: {Message:l}", pushed.EventId, ex.Message);
        }
    }

    /// <summary>Tries the waiting ones again, off the caller's thread; null when there are none or it is at it already. It stops at the
    /// first the hub still can't take.</summary>
    public Task? Retry()
    {
        lock (gate)
        {
            if (waiting.Count == 0 || retry is { IsCompleted: false }) return null;
            return retry = Task.Run(() =>
            {
                foreach (var pushed in Waiting)
                {
                    Record(pushed);
                    lock (gate) if (waiting.TryGetValue(Branch(pushed), out var still) && still.EventId == pushed.EventId) return;
                }
            });
        }
    }

    /// <summary>Says which pushes the hub never got, when the daemon stops.</summary>
    public void Stop()
    {
        foreach (var pushed in Waiting)
            log.Warning("GitHub push {EventId} of {Repo:l} {Branch:l} was never recorded on the hub: a node that was offline for it finds it at its next push or from a peer",
                pushed.EventId, pushed.Repo, pushed.Branch);
    }

    /// <summary>Whether <paramref name="pushed"/> is newly kept: not when it, or a newer push of its branch, already is.</summary>
    private bool Keep(RepoPushedEvent pushed)
    {
        lock (gate)
        {
            if (waiting.TryGetValue(Branch(pushed), out var had) && (had.EventId == pushed.EventId || had.PushedUtc > pushed.PushedUtc)) return false;
            waiting[Branch(pushed)] = pushed;
            return true;
        }
    }

    /// <summary>Forgets <paramref name="pushed"/>; whether it was waiting. A newer one of its branch goes on waiting.</summary>
    private bool Done(RepoPushedEvent pushed)
    {
        lock (gate) return waiting.TryGetValue(Branch(pushed), out var had) && had.EventId == pushed.EventId && waiting.Remove(Branch(pushed));
    }

    private static string Branch(RepoPushedEvent e) => e.Repo + " " + e.Branch;
}
