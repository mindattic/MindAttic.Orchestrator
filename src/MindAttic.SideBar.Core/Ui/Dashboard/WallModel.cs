using System.Globalization;
using System.IO.Pipes;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;
using MindAttic.SideBar.Ui.Contract;
using MindAttic.SideBar.Platform.Ipc;

namespace MindAttic.SideBar.Ui.Dashboard;

/// <summary>Names the terminal tabs the team wall shows right now (M.ORCH-T4072); an empty list stops the feed.</summary>
public sealed record WatchWallCommand(IReadOnlyList<string> TabIds)
{
    public const string Name = "cmd.wall.watch";
}

/// <summary>
/// The team wall's terminal snapshots (M.ORCH-T4072): the visible screen text of the tabs a client watches, published at the wall
/// slice as one tile per tab. It is cheap by design: only watched tabs are read, each through its CliHost's screen text request
/// (<see cref="TermScreenText.RequestAsync"/>, a one-shot that never joins the host's viewers) at most
/// <see cref="OrchestratorSettings.WallReadsPerSecond"/> times a second and no sooner than the poll interval (<see cref="BackgroundPoll"/>) after its last read, a tab whose read is still out isn't asked again, a tile is
/// replaced only when its text or asking state changed, and the changes of one burst are published together. With nothing
/// watched nothing polls.
/// </summary>
public sealed class WallModel
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DashboardModel, WallModel> Owned = [];

    private readonly object gate = new();
    private readonly Dictionary<string, Watched> watched = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> order = [];
    private readonly Func<string, CancellationToken, Task<TermScreenText?>> read;
    private readonly Func<int> readsPerSecond;
    private readonly CoalescedRun publish;
    private readonly bool timed;
    private readonly Func<TimeSpan> atLeast;
    private TimeSpan interval;
    private BackgroundPoll? poll;
    private readonly object ownerGate = new();
    private CancellationTokenRegistration ownerGone;

    /// <summary>A wall publishing on <paramref name="scheduler"/>. <paramref name="read"/> reads one tab's screen (null when its
    /// host has none to give); the default asks the tab's CliHost. <paramref name="readsPerSecond"/> is asked each time the
    /// watched tabs change. <paramref name="atLeast"/> is the shortest time between two reads of a tab, whatever
    /// the rate says. With <paramref name="timed"/> false nothing ticks on its own: the caller drives
    /// <see cref="TickAsync"/>.</summary>
    public WallModel(IUiScheduler scheduler, Func<int> readsPerSecond, Func<string, CancellationToken, Task<TermScreenText?>>? read = null,
        bool timed = true, Func<TimeSpan>? atLeast = null)
    {
        this.atLeast = atLeast ?? (() => TimeSpan.Zero);
        this.readsPerSecond = readsPerSecond;
        this.read = read ?? ReadHostAsync;
        this.timed = timed;
        publish = new(scheduler.Post, Publish);
    }

    /// <summary><paramref name="model"/>'s one wall, reading at the rate its settings give; made on first use.</summary>
    public static WallModel For(DashboardModel model) => Owned.GetValue(model, m =>
        new(m.Scheduler, () => (m.Store.TryLoadSettings(out var s) ? s : new()).WallReadsPerSecond,
            atLeast: () => ActivityTunables.SideBarPoll));

    /// <summary>The wall slice.</summary>
    public UiSliceValue<WallSlice> Source { get; } = new(OrchestratorStatePaths.Wall, new([]));

    /// <summary>Reads a watched tab that is a chat rather than a terminal (M.ORCH-T4073); the host that talks to ChatHost sets
    /// it, and without it only terminal tabs get tiles.</summary>
    public WallChats? Chats { get; set; }

    /// <summary>How this process names itself to a host it asks for its screen (the host logs it).</summary>
    public static string ViewerId => TermProtocol.LogSafeId(TermProtocol.ViewerIdOn($"wall-{Environment.ProcessId}"));

    /// <summary>The tabs being read, in the order they were given.</summary>
    public IReadOnlyList<string> WatchedTabs
    {
        get { lock (gate) return [.. order]; }
    }

    /// <summary>Handles <see cref="WatchWallCommand"/> on <paramref name="commands"/>.</summary>
    internal static void Add(DashboardCommands commands, DashboardModel model)
    {
        commands.Declare<WatchWallCommand, bool>(WatchWallCommand.Name, "the team wall's visible tiles (Electron)");
        commands.Handle<WatchWallCommand, bool>(WatchWallCommand.Name, p => For(model).Watch(p.TabIds));
    }

    /// <summary>Makes <paramref name="tabIds"/> the watched tabs: a tab no longer named is dropped with its tile, a new one is
    /// read at once, and none at all stops the reading. Whether the set changed.</summary>
    public bool Watch(IReadOnlyList<string> tabIds)
    {
        var ids = tabIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        lock (gate)
        {
            if (ids.SequenceEqual(order, StringComparer.OrdinalIgnoreCase)) return false;
            foreach (var gone in order.Except(ids, StringComparer.OrdinalIgnoreCase).ToList()) watched.Remove(gone);
            foreach (var id in ids) watched.TryAdd(id, new());
            order.Clear();
            order.AddRange(ids);
            interval = Interval();
            if (order.Count == 0)
            {
                poll?.Dispose();
                poll = null;
            }
            else if (!timed) { }
            else if (poll is null) poll = new(Pass, Interval);
            else poll.Soon();
        }
        publish.Request();
        return true;
    }

    /// <summary>Makes the client that ends with <paramref name="gone"/> the watch's owner (M.ORCH-T4140): when it is cancelled
    /// the watch stops, as an empty <see cref="Watch"/> stops it. The owner is the last one named, so call this before the
    /// client's <see cref="Watch"/>; an earlier owner ending no longer stops anything.</summary>
    public void EndWith(CancellationToken gone)
    {
        lock (ownerGate)
        {
            ownerGone.Dispose();
            ownerGone = gone.Register(() => Watch([]));
        }
    }

    /// <summary>Reads every watched tab that is due at <paramref name="nowUtc"/>: one whose last read began at least a read
    /// interval ago and has come back. Done when those reads are.</summary>
    public Task TickAsync(DateTime nowUtc, CancellationToken ct = default)
    {
        List<Task> reads = [];
        lock (gate)
            foreach (var id in order)
            {
                var tab = watched[id];
                if (tab.Reading || nowUtc - tab.LastRead < interval) continue;
                tab.Reading = true;
                tab.LastRead = nowUtc;
                reads.Add(ReadAsync(id, tab, nowUtc, ct));
            }
        return Task.WhenAll(reads);
    }

    private void Pass()
    {
        lock (gate) interval = Interval();
        _ = TickAsync(DateTime.UtcNow);
    }

    private TimeSpan Interval()
    {
        var rate = TimeSpan.FromSeconds(1.0 / Math.Clamp(readsPerSecond(), 1, 20));
        return atLeast() is var least && least > rate ? least : rate;
    }

    private async Task ReadAsync(string id, Watched tab, DateTime nowUtc, CancellationToken ct)
    {
        TermScreenText? screen = null;
        try
        {
            screen = await read(id, ct).ConfigureAwait(false) ?? (Chats is { } chats ? await chats.ReadAsync(id, ct).ConfigureAwait(false) : null);
        }
        // Any failure (a garbled frame throws InvalidDataException) leaves no screen; Reading must still clear below, or the tile
        // is never read again.
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
        }
        lock (gate)
        {
            tab.Reading = false;
            if (screen is null || !watched.TryGetValue(id, out var current) || !ReferenceEquals(current, tab)) return;
            if (tab.Tile is { } tile && tile.Asking == screen.Asking && tile.Lines.SequenceEqual(screen.Lines)) return;
            tab.Tile = new(id, screen.Lines, screen.Asking, nowUtc.ToString("O", CultureInfo.InvariantCulture));
        }
        publish.Request();
    }

    private void Publish()
    {
        WallTile[] tiles;
        lock (gate) tiles = [.. order.Select(id => watched[id].Tile).OfType<WallTile>()];
        if (tiles.Length == 0 && Source.Value.Tiles.Count == 0) return;
        Source.Set(new(tiles));
    }

    /// <summary>Tab <paramref name="tabId"/>'s visible screen, asked of its CliHost once without joining its viewers; null when
    /// it has no host here. The wall's reads and the sidebar's hover preview (<c>cmd.cli.peek</c>, M.ORCH-T5127) use it.</summary>
    internal static async Task<TermScreenText?> ReadHostAsync(string tabId, CancellationToken ct)
    {
        if (TermSessions.Get(tabId) is not { } record) return null;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TermSendKeys.Timeout);
        await using var pipe = new NamedPipeClientStream(".", IpcPipes.Name(string.IsNullOrWhiteSpace(record.Pipe) ? TermProtocol.PipeName(record.Id) : record.Pipe),
            PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(limit.Token).ConfigureAwait(false);
        return await TermScreenText.RequestAsync(pipe, ViewerId, limit.Token).ConfigureAwait(false);
    }

    private sealed class Watched
    {
        public DateTime LastRead;
        public bool Reading;
        public WallTile? Tile;
    }
}
