using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// Delivers each hosted CLI's queued prompts (docs/MESH_ARCHITECTURE.md j.5, M.ORCH-T3134): only the machine hosting a CLI
/// delivers to it, so a prompt is typed once however many nodes hold the queue. Each <see cref="TickAsync"/> looks at every
/// session this machine hosts (<see cref="TermSessions.Enumerate()"/>); one whose badge (<see cref="TermActivity.Read"/>) is
/// <see cref="TermActivity.Idle"/> and has stayed idle <see cref="OrchestratorSettings.PromptQueueSettleSeconds"/>, counted from
/// the later of when it was first seen idle and the last delivery to it, gets its head <see cref="QueuedPrompt"/>: marked
/// <see cref="PromptQueue.Sending"/> stamped with this machine and flushed to the store, its images materialized
/// (<see cref="PromptImages.Materialize"/>) while their rows are still held, typed with its images
/// (<see cref="TermSendKeys.SendAsync(string, string, IReadOnlyList{string}, TimeSpan, bool)"/>, M.ORCH-T3334), then removed. Busy, asking or no fresh badge never delivers. Delivery is
/// at most once: a send that fails is removed and logged, never retried, and a sending item stamped with this machine that a
/// tick finds (left by a crash mid-send) is removed and logged, never resent.
/// </summary>
public sealed class PromptQueueDelivery
{
    private static readonly Serilog.ILogger log = OrchestratorLog.For("PromptQueueDelivery");

    private readonly MeshUiReplica replica;
    private readonly string machine;
    private readonly Func<TimeSpan> settle;
    private readonly Action flush;
    private readonly Func<DateTime> clock;
    private readonly Func<DateTime, IReadOnlyDictionary<string, TermActivityEntry>> badges;
    private readonly Func<IReadOnlyList<string>> sessions;
    private readonly Func<string, QueuedPrompt, IReadOnlyList<string?>, Task> send;
    private readonly Dictionary<string, DateTime> idleSince = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim one = new(1, 1);

    /// <param name="replica">The shared UI replica holding every queue.</param>
    /// <param name="machine">This machine's mesh name, stamped on an item it takes.</param>
    /// <param name="settle">How long a CLI must have been idle, and since its last delivery.</param>
    /// <param name="flush">Sends the replica's pending edits to the store (the sending mark goes out before the typing).</param>
    /// <param name="clock">UTC now.</param>
    /// <param name="badges">This machine's hosted CLIs' badges at a time, by session id.</param>
    /// <param name="sessions">The ids of the sessions this machine hosts.</param>
    /// <param name="send">Types a prompt's text into a session's CLI and presses Enter (a prompt's images left out).</param>
    public PromptQueueDelivery(MeshUiReplica replica, string machine, Func<TimeSpan> settle, Action flush,
        Func<DateTime> clock, Func<DateTime, IReadOnlyDictionary<string, TermActivityEntry>> badges,
        Func<IReadOnlyList<string>> sessions, Func<string, string, Task> send)
        : this(replica, machine, settle, flush, clock, badges, sessions, (session, prompt, _) => send(session, prompt.Text)) { }

    /// <param name="replica">The shared UI replica holding every queue.</param>
    /// <param name="machine">This machine's mesh name, stamped on an item it takes.</param>
    /// <param name="settle">How long a CLI must have been idle, and since its last delivery.</param>
    /// <param name="flush">Sends the replica's pending edits to the store (the sending mark goes out before the typing).</param>
    /// <param name="clock">UTC now.</param>
    /// <param name="badges">This machine's hosted CLIs' badges at a time, by session id.</param>
    /// <param name="sessions">The ids of the sessions this machine hosts.</param>
    /// <param name="send">Types a whole prompt into a session's CLI and presses Enter: the prompt, and its images' cache files in
    /// <see cref="QueuedPrompt.Images"/> order (null for one this node couldn't materialize).</param>
    public PromptQueueDelivery(MeshUiReplica replica, string machine, Func<TimeSpan> settle, Action flush,
        Func<DateTime> clock, Func<DateTime, IReadOnlyDictionary<string, TermActivityEntry>> badges,
        Func<IReadOnlyList<string>> sessions, Func<string, QueuedPrompt, IReadOnlyList<string?>, Task> send)
    {
        ArgumentNullException.ThrowIfNull(replica);
        ArgumentException.ThrowIfNullOrWhiteSpace(machine);
        this.replica = replica;
        this.machine = machine;
        this.settle = settle;
        this.flush = flush;
        this.clock = clock;
        this.badges = badges;
        this.sessions = sessions;
        this.send = send;
    }

    /// <summary>Delivery on this machine as it really runs: its registry's sessions, its badge file, the real typing with images,
    /// and <paramref name="settings"/>' settle time, chip wait and Alt+V fallback (read at each tick, so a change applies at once).</summary>
    public static PromptQueueDelivery ForThisMachine(MeshUiReplica replica, string machine, Action flush, Func<OrchestratorSettings> settings) =>
        new(replica, machine, () => Settle(settings()), flush, () => DateTime.UtcNow, now => TermActivity.Read(now),
            () => [.. TermSessions.Enumerate().Select(s => s.Id)],
            (session, prompt, images) =>
            {
                var s = settings();
                return TermSendKeys.SendAsync(session, prompt.Text, images, ChipTimeout(s), s.PromptImageReplay);
            });

    /// <summary><see cref="OrchestratorSettings.PromptImageChipTimeoutMs"/> held to 250..30000 ms.</summary>
    public static TimeSpan ChipTimeout(OrchestratorSettings settings) => TimeSpan.FromMilliseconds(Math.Clamp(settings.PromptImageChipTimeoutMs, 250, 30000));

    /// <summary><see cref="OrchestratorSettings.PromptQueueSettleSeconds"/> held to 1..120 seconds.</summary>
    public static TimeSpan Settle(OrchestratorSettings settings) => TimeSpan.FromSeconds(Math.Clamp(settings.PromptQueueSettleSeconds, 1, 120));

    /// <summary>One pass over this machine's hosted sessions; answers how many prompts were typed. A pass still running when the
    /// next starts makes that one do nothing.</summary>
    public async Task<int> TickAsync()
    {
        if (!await one.WaitAsync(0).ConfigureAwait(false)) return 0;
        try
        {
            var now = clock();
            var badge = badges(now);
            var hosted = new HashSet<string>(sessions(), StringComparer.OrdinalIgnoreCase);
            foreach (var gone in idleSince.Keys.Where(k => !hosted.Contains(k)).ToList()) idleSince.Remove(gone);
            var typed = 0;
            foreach (var sessionId in hosted)
            {
                DropLeftovers(sessionId);
                if (!badge.TryGetValue(sessionId, out var entry) || entry.Activity != TermActivity.Idle)
                {
                    idleSince.Remove(sessionId);
                    continue;
                }
                if (!idleSince.TryGetValue(sessionId, out var since)) idleSince[sessionId] = since = now;
                if (now - since < settle()) continue;
                if (await DeliverHeadAsync(sessionId).ConfigureAwait(false) is not { } sent) continue;
                if (sent) typed++;
                // The settle gap counts again from this delivery (or failed try), whatever the badge says until it turns busy.
                idleSince[sessionId] = clock();
            }
            return typed;
        }
        finally { one.Release(); }
    }

    /// <summary>Removes the sending items of <paramref name="sessionId"/>'s queue stamped with this machine: no pass is
    /// mid-send when this runs, so each is what a crash left behind, and it is dropped rather than sent twice.</summary>
    private void DropLeftovers(string sessionId)
    {
        foreach (var item in PromptQueue.Items(replica, sessionId))
            if (item.IsSending && string.Equals(item.Node, machine, StringComparison.OrdinalIgnoreCase)
                && PromptQueue.Remove(replica, sessionId, item.Id))
                log.Warning("Dropped queued prompt {Item} for {Session}: this machine took it for sending and never finished (at most once, not resent)",
                    item.Id, sessionId);
    }

    /// <summary>Types the head of <paramref name="sessionId"/>'s queue: true when it was typed, false when typing it failed (it is
    /// removed either way), null when there is none to send (empty, or the head is being sent by another machine).</summary>
    private async Task<bool?> DeliverHeadAsync(string sessionId)
    {
        var items = PromptQueue.Items(replica, sessionId);
        if (items.Count == 0 || items[0].IsSending) return null;
        var head = items[0];
        if (PromptQueue.MarkSending(replica, sessionId, head.Id, machine) is not { } taken
            || !string.Equals(taken.Node, machine, StringComparison.OrdinalIgnoreCase)) return null;
        try { flush(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log.Warning(ex, "Couldn't flush the sending mark of queued prompt {Item} for {Session}; typing it anyway", head.Id, sessionId);
        }
        try
        {
            // Before the removal below, which drops the image rows no other item names.
            var images = Materialize(sessionId, taken);
            await send(sessionId, taken, images).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log.Warning(ex, "Couldn't type queued prompt {Item} into {Session}; removed, not retried (at most once)", head.Id, sessionId);
            return false;
        }
        finally
        {
            PromptQueue.Remove(replica, sessionId, head.Id);
        }
    }

    /// <summary>The cache file of each of <paramref name="prompt"/>'s images, in order; null (and logged) for one whose file and
    /// row this node can't find.</summary>
    private List<string?> Materialize(string sessionId, QueuedPrompt prompt)
    {
        var paths = new List<string?>(prompt.Images.Count);
        foreach (var image in prompt.Images)
        {
            string? path = null;
            try { path = PromptImages.Materialize(replica, sessionId, image); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log.Warning(ex, "Couldn't write image {Sha} of queued prompt {Item} for {Session} to the cache", image.Sha256, prompt.Id, sessionId);
            }
            if (path is null) log.Warning("Image {Sha} of queued prompt {Item} for {Session} isn't here; sending without it", image.Sha256, prompt.Id, sessionId);
            paths.Add(path);
        }
        return paths;
    }
}
