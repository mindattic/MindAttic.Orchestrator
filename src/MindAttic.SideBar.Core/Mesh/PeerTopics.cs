using System.Text.Json;
using System.Text.Json.Serialization;
using MindAttic.SideBar.Status;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// This machine's topics as its gateway carries them to the mesh peers (M.ORCH-T5753): the latest <see cref="ChangeNotice"/> its
/// daemon numbered for each topic peers may see (<see cref="IsForPeers"/>), fed from the status stream with <see cref="Take"/>. Each
/// open peer stream runs one <see cref="FollowAsync"/>: every topic's latest at once, then those that moved, gathered. Only this
/// machine's own notices are kept, so what a peer sent never goes on to another. A gather that swallowed a number leaves a gap in
/// <see cref="ChangeNotice.Seq"/>, which the reader takes as the whole topic having changed.
/// </summary>
public sealed class PeerTopics(string machine, Func<TimeSpan> gather)
{
    /// <summary>The topic of who asked to type into a CLI here and what was answered, said by the gateway, which holds them.</summary>
    public const string Consents = "consents";

    /// <summary>The largest topics message read from a peer, in bytes; a longer one is skipped.</summary>
    public const int MaxMessageBytes = 16 * 1024;

    private const int MaxKey = 256, MaxEpoch = 128;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Lock gate = new();
    private readonly Dictionary<string, (ChangeNotice Notice, long At)> held = new(StringComparer.Ordinal);
    private string epoch = "";
    private long version;
    private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed record Message([property: JsonPropertyName("topics")] IReadOnlyList<ChangeNotice?>? Topics);

    /// <summary>Whether <paramref name="topic"/> goes to peers; every other topic stays on this machine.</summary>
    public static bool IsForPeers(string? topic) =>
        topic is MeshPokeBus.Sessions or MeshPokeBus.Stats or MeshPokeBus.Members or ChangeBus.Usage or ChangeBus.Ticket or Consents;

    /// <summary>Keeps <paramref name="envelope"/>'s notice when it's this machine's, of a topic for peers and newer than the one held;
    /// whether it was. Another epoch (the daemon started again) drops what the one before numbered.</summary>
    public bool Take(StatusEnvelope envelope)
    {
        if (envelope.Kind != AppBus.Changed || envelope.V > ChangeBus.Version || envelope.PayloadAs<ChangeNotice>() is not { } notice) return false;
        if (!string.Equals(notice.Machine, machine, StringComparison.OrdinalIgnoreCase) || Clean(notice, machine) is not { } mine) return false;
        TaskCompletionSource fire;
        lock (gate)
        {
            if (mine.Epoch != epoch)
            {
                held.Clear();
                epoch = mine.Epoch;
            }
            else if (held.TryGetValue(mine.Topic, out var was) && mine.Seq <= was.Notice.Seq) return false;
            held[mine.Topic] = (mine, ++version);
            (fire, changed) = (changed, new(TaskCreationOptions.RunContinuationsAsynchronously));
        }
        fire.TrySetResult();
        return true;
    }

    /// <summary>Hands <paramref name="send"/> the latest notice of every topic, then those that moved since each time some did,
    /// gathered for the time given, until <paramref name="ct"/> fires (which never cuts a send short).</summary>
    public async Task FollowAsync(Func<IReadOnlyList<ChangeNotice>, Task> send, CancellationToken ct)
    {
        long seen = 0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                Task next;
                List<ChangeNotice> moved;
                lock (gate)
                {
                    next = changed.Task;
                    moved = [.. held.Values.Where(h => h.At > seen).OrderBy(h => h.At).Select(h => h.Notice)];
                    seen = version;
                }
                if (moved.Count > 0) await send(moved).ConfigureAwait(false);
                await next.WaitAsync(ct).ConfigureAwait(false);
                if (gather() is var wait && wait > TimeSpan.Zero) await Task.Delay(wait, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    /// <summary>What peer <paramref name="machine"/> sent, as this machine may take it: the last notice of each topic for peers, under
    /// that machine's name whatever it says itself, one without a number or an epoch left out.</summary>
    public static IReadOnlyList<ChangeNotice> From(string machine, IEnumerable<ChangeNotice?>? notices) =>
        [.. (notices ?? []).Select(n => n is null ? null : Clean(n, machine)).OfType<ChangeNotice>().GroupBy(n => n.Topic).Select(g => g.Last())];

    /// <summary>Puts peers' <paramref name="notices"/> on this machine's bus, with the numbers their own daemon gave them.</summary>
    public static void Publish(IReadOnlyList<ChangeNotice> notices)
    {
        foreach (var notice in notices) AppBusClient.Publish(AppBus.Changed, notice, ChangeBus.Version);
    }

    /// <summary>The topics message of <c>/mesh/ui/stream</c>, either way: <c>{ "topics": [ notice, ... ] }</c>.</summary>
    public static string Write(IReadOnlyList<ChangeNotice> notices) => JsonSerializer.Serialize(new Message(notices), Json);

    /// <summary>The notices of the topics message <paramref name="json"/>, as they came (<see cref="From"/>); null when it isn't one.</summary>
    public static IReadOnlyList<ChangeNotice?>? Parse(string json)
    {
        try { return JsonSerializer.Deserialize<Message>(json, Json)?.Topics; }
        catch (JsonException) { return null; }
    }

    private static ChangeNotice? Clean(ChangeNotice notice, string machine) =>
        IsForPeers(notice.Topic) && notice is { Seq: >= 1, Epoch.Length: > 0 and <= MaxEpoch }
            ? new() { Topic = notice.Topic, Key = notice.Key is { Length: <= MaxKey } key ? ChangeBus.KeyOf(key) : null, Machine = machine, Epoch = notice.Epoch, Seq = notice.Seq }
            : null;
}
