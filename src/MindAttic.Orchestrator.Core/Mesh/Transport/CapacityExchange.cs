using System.Text.Json;
using System.Text.Json.Serialization;
using MindAttic.Orchestrator.Activity;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>A node's capacity as it publishes it over a link (M.ORCH-T3800): its machine (as its <c>mesh_resources</c> row names
/// it), free RAM, CPU load, free subagent slots and admission level, when it was measured, how old it was when sent (the sender's
/// clock, so the receiver never compares two clocks) and how often the node measures.</summary>
public sealed record CapacityReading(string Machine, double? RamFreeGb, double? CpuPercent, int FreeSlots, MemoryLevel? AdmissionLevel,
    DateTime MeasuredUtc, int IntervalSeconds, int AgeSeconds = 0)
{
    private const double Gb = 1024.0 * 1024 * 1024;

    /// <summary>This node's capacity from the reading the daemon just took.</summary>
    public static CapacityReading Of(string machine, MeshResources.Reading reading, int intervalSeconds, DateTime nowUtc) =>
        new(machine, reading.RamFree / Gb, reading.CpuPercent, Math.Max(0, reading.AdmissionFits ?? 0), reading.AdmissionLevel, nowUtc,
            Math.Max(1, intervalSeconds));

    /// <summary>This reading as it goes on the wire at <paramref name="nowUtc"/>: its age then.</summary>
    public CapacityReading Sent(DateTime nowUtc) => this with { AgeSeconds = Math.Max(0, (int)(nowUtc - MeasuredUtc).TotalSeconds) };
}

/// <summary>
/// The capacity readings this machine holds (M.ORCH-T3800), two files in <paramref name="dir"/>: its own latest reading, which
/// the daemon writes every <c>MeshResourcePublishSeconds</c> with its <c>mesh_resources</c> row, and the latest reading each peer
/// published over a link, which the Gateway's <see cref="CapacityExchange"/> writes and <see cref="NodeCapacity.PeersFor"/> reads.
/// </summary>
public sealed class CapacityBook(string dir)
{
    /// <summary>A peer's reading and when this machine received it.</summary>
    public sealed record Entry(string PeerNodeId, CapacityReading Reading, DateTime ReceivedUtc)
    {
        /// <summary>The peer's capacity at <paramref name="nowUtc"/>: its age when sent plus the time since it arrived.</summary>
        public NodeCapacity Capacity(DateTime nowUtc) => new(Reading.Machine, Reading.RamFreeGb, Reading.CpuPercent, Reading.FreeSlots,
            Reading.AdmissionLevel, Reading.AgeSeconds + Math.Max(0, (int)(nowUtc - ReceivedUtc).TotalSeconds));
    }

    public static CapacityBook Default => new(NodeKeys.Dir);

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static readonly Lock gate = new();
    private string SelfFile => Path.Combine(dir, "capacity.json");
    private string PeersFile => Path.Combine(dir, "peer-capacity.json");

    /// <summary>This node's own latest reading; null when the daemon hasn't written one.</summary>
    public CapacityReading? Self() => Read<CapacityReading>(SelfFile);

    public void WriteSelf(CapacityReading reading) => Write(SelfFile, reading);

    /// <summary>Each peer's latest reading over a link.</summary>
    public IReadOnlyList<Entry> Peers() => Read<List<Entry>>(PeersFile) ?? [];

    /// <summary>Keeps <paramref name="reading"/> as <paramref name="peerNodeId"/>'s latest.</summary>
    public void Keep(string peerNodeId, CapacityReading reading, DateTime receivedUtc) =>
        Change(peers => [.. peers.Where(e => e.PeerNodeId != peerNodeId), new Entry(peerNodeId, reading, receivedUtc)]);

    /// <summary>Drops <paramref name="peerNodeId"/>'s reading (its link went down).</summary>
    public void Forget(string peerNodeId) => Change(peers => [.. peers.Where(e => e.PeerNodeId != peerNodeId)]);

    private void Change(Func<IReadOnlyList<Entry>, List<Entry>> change)
    {
        lock (gate) Write(PeersFile, change(Peers()));
    }

    internal static T? Read<T>(string file) where T : class
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllText(file), Json) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private void Write<T>(string file, T value) => Write(dir, file, value);

    internal static void Write<T>(string dir, string file, T value)
    {
        Directory.CreateDirectory(dir);
        var temp = $"{file}.{Environment.ProcessId}.{Environment.CurrentManagedThreadId}.tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, Json));
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(temp, file, overwrite: true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 20) { Thread.Sleep(10); }
        }
    }
}

/// <summary>One message of the capacity exchange: this exchange's version and the sender's reading (null when it has none yet).</summary>
public sealed record CapacityMessage(int V, CapacityReading? Reading);

/// <summary>
/// Publishes this node's capacity to its peers over their links (M.ORCH-T3800, docs/electron/mesh-transport.md section 9). Each
/// exchange runs on its own <see cref="ChannelKinds.Capacity"/> channel: the opener sends its reading as one channel message, the
/// answerer keeps it in the <see cref="CapacityBook"/> and answers with its own, which the opener keeps. A link this node dialled
/// exchanges as it comes up and again every interval its own reading names (the daemon's <c>MeshResourcePublishSeconds</c>), so
/// one exchange per link refreshes both sides; a link that goes down drops its peer's reading, so placement falls back to the
/// <c>mesh_resources</c> row. As with <see cref="RosterGossip"/>, the link's <see cref="ChannelRegistry"/> accepts the channel.
/// </summary>
public sealed class CapacityExchange(CapacityBook book, Action<string>? log = null) : IDisposable
{
    public const int Version = 1;

    /// <summary>How often a link is refreshed before this node has a reading of its own to name the interval.</summary>
    public const int DefaultIntervalSeconds = 30;

    private readonly CancellationTokenSource stop = new();

    /// <summary>Serves the capacity channel on <paramref name="channels"/>.</summary>
    public void Register(ChannelRegistry channels) => channels.Register(ChannelKinds.Capacity, AnswerChannelAsync);

    /// <summary>Runs an exchange on a capacity channel opened to <paramref name="link"/>'s peer; the peer's reading, kept, or null
    /// when it had none.</summary>
    public async Task<CapacityReading?> OpenAsync(ChannelRegistry channels, IPeerLink link, CancellationToken cancel = default)
    {
        await using var channel = await channels.OpenAsync(link, ChannelKinds.Capacity, cancel: cancel);
        await SendAsync(channel, cancel);
        return (await ReceiveAsync(channel, cancel))?.Reading;
    }

    /// <summary>Exchanges over every link <paramref name="manager"/> holds: serves the channel, opens an exchange on each link this
    /// node dialled as it comes up and every interval after, and forgets a peer's reading when its link goes down.</summary>
    public void Attach(PeerConnectionManager manager)
    {
        Register(manager.Channels);
        manager.LinkUp += link =>
        {
            if (link.DialledBy == manager.Self.NodeId) _ = TryOpenAsync(manager.Channels, link);
        };
        manager.LinkDown += (link, _) => Try(() => book.Forget(link.PeerNodeId));
        _ = RefreshAsync(manager, stop.Token);
    }

    public void Dispose()
    {
        stop.Cancel();
        stop.Dispose();
    }

    private async Task RefreshAsync(PeerConnectionManager manager, CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested)
        {
            foreach (var link in manager.Links.Where(l => l.DialledBy == manager.Self.NodeId)) _ = TryOpenAsync(manager.Channels, link);
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, book.Self()?.IntervalSeconds ?? DefaultIntervalSeconds)), cancel); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task AnswerChannelAsync(PeerChannel channel, CancellationToken cancel)
    {
        try
        {
            if (await ReceiveAsync(channel, cancel) is not null) await SendAsync(channel, cancel);
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidDataException or ObjectDisposedException or UnauthorizedAccessException)
        {
            log?.Invoke($"capacity exchange with {Short(channel.PeerNodeId)} failed: {e.Message}");
        }
    }

    private async Task TryOpenAsync(ChannelRegistry channels, IPeerLink link)
    {
        try { await OpenAsync(channels, link, stop.Token); }
        catch (Exception e) when (e is not OperationCanceledException) { log?.Invoke($"capacity exchange with {Short(link.PeerNodeId)} failed: {e.Message}"); }
    }

    private async Task SendAsync(PeerChannel channel, CancellationToken cancel) =>
        await channel.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new CapacityMessage(Version, book.Self()?.Sent(DateTime.UtcNow)), CapacityBook.Json), cancel);

    /// <summary>The peer's message, its reading kept; null at the channel's end or for another version.</summary>
    private async Task<CapacityMessage?> ReceiveAsync(PeerChannel channel, CancellationToken cancel)
    {
        if (await channel.ReceiveAsync(cancel) is not { } bytes
            || JsonSerializer.Deserialize<CapacityMessage>(bytes, CapacityBook.Json) is not { V: Version } message) return null;
        if (message.Reading is { } reading) book.Keep(channel.PeerNodeId, reading, DateTime.UtcNow);
        return message;
    }

    private void Try(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log?.Invoke($"capacity book: {e.Message}"); }
    }

    private static string Short(string nodeId) => nodeId.Length > 8 ? nodeId[..8] : nodeId;
}
