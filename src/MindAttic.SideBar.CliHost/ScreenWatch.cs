using System.Threading.Channels;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.CliHost;

/// <summary>
/// One watcher of a session's screen text (M.ORCH-T5749): it is sent the screen at once, then again only when the text differs, at
/// most <paramref name="perSecond"/> times a second. The session says when the screen may have changed (<see cref="Changed"/>);
/// nothing is read or timed while it doesn't, and a watcher that reads slowly gets the newest screen, never a queue of old ones.
/// </summary>
internal sealed class ScreenWatch(int perSecond)
{
    private readonly TimeSpan gap = TimeSpan.FromSeconds(1.0 / Math.Max(1, perSecond));
    private readonly Channel<bool> changed = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    /// <summary>The screen may differ now. Cheap, and safe under any lock.</summary>
    public void Changed() => changed.Writer.TryWrite(true);

    /// <summary>Hands <paramref name="send"/> the payload of each screen <paramref name="read"/> gives that differs from the last
    /// one, until it gives none or <paramref name="ct"/> cancels (which throws).</summary>
    public async Task RunAsync(Func<TermScreenText?> read, Func<byte[], Task> send, CancellationToken ct)
    {
        byte[]? last = null;
        while (read() is { } screen)
        {
            var payload = screen.Payload();
            if (last is null || !payload.AsSpan().SequenceEqual(last))
            {
                await send(payload).ConfigureAwait(false);
                last = payload;
            }
            var next = Environment.TickCount64 + (long)Math.Ceiling(gap.TotalMilliseconds);
            await changed.Reader.ReadAsync(ct).ConfigureAwait(false);
            if (next - Environment.TickCount64 is > 0 and var wait) await Task.Delay(TimeSpan.FromMilliseconds(wait), ct).ConfigureAwait(false);
            // Whatever changed while it waited is in the read that follows.
            changed.Reader.TryRead(out _);
        }
    }

    /// <summary>Calls <paramref name="rewritten"/> when the file at <paramref name="path"/> is written or replaced; null when its
    /// folder can't be watched.</summary>
    public static IDisposable? OnRewrite(string path, Action rewritten)
    {
        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(Path.GetDirectoryName(path)!, Path.GetFileName(path)) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
            watcher.Changed += (_, _) => rewritten();
            watcher.Created += (_, _) => rewritten();
            watcher.Renamed += (_, _) => rewritten();
            watcher.Error += (_, _) => rewritten();
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            watcher?.Dispose();
            return null;
        }
    }
}
