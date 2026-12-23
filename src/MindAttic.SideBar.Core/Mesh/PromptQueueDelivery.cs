using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Mesh;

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
/// <para>A prompt a machine queued (<see cref="MachinePrompts.IsMachines"/>, M.ORCH-T5551) is first asked about
/// (<see cref="MachinePrompts.WhyWait"/>): held, it stays queued with its reason in <see cref="Waiting"/>, and the first prompt after
/// it that may go is typed instead, so it never holds up a person's. One of the Foreman's is also typed into a CLI busy only through
/// a claim nothing works, and into one with no badge yet, which has had no turn.</para>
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
    // The same for a CLI only the Foreman's prompts may go to yet: held busy by an unstarted claim, or with no badge.
    private readonly Dictionary<string, DateTime> foremanSince = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> waiting = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim one = new(1, 1);

    /// <summary>Why a machine's prompt must wait, by session, its badge (null: none) and the prompt; null when it may be typed (seam;
    /// <see cref="MachinePrompts.AskAsync"/>).</summary>
    internal Func<string, TermActivityEntry?, QueuedPrompt, Task<string?>> WhyWait { get; init; } = (_, _, _) => Task.FromResult<string?>(null);

    /// <summary>Why each session's machine-made prompt still waits, by session id, as the last pass over it found.</summary>
    public IReadOnlyDictionary<string, string> Waiting => waiting;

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
            })
        { WhyWait = (session, badge, prompt) => MachinePrompts.AskAsync(session, badge, prompt, settings(), new ContextCycler()) };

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
            foreach (var gone in foremanSince.Keys.Where(k => !hosted.Contains(k)).ToList()) foremanSince.Remove(gone);
            foreach (var gone in waiting.Keys.Where(k => !hosted.Contains(k)).ToList()) waiting.TryRemove(gone, out _);
            var typed = 0;
            foreach (var sessionId in hosted)
            {
                DropLeftovers(sessionId);
                var entry = badge.GetValueOrDefault(sessionId);
                var idle = entry?.Activity == TermActivity.Idle;
                (idle ? foremanSince : idleSince).Remove(sessionId);
                if (!idle && entry is not (null or { Activity: TermActivity.Busy, ClaimOnly: true }))
                {
                    foremanSince.Remove(sessionId);
                    waiting.TryRemove(sessionId, out _);
                    continue;
                }
                var quiet = idle ? idleSince : foremanSince;
                if (!quiet.TryGetValue(sessionId, out var since)) quiet[sessionId] = since = now;
                if (now - since < settle()) continue;
                if (await DeliverFirstAsync(sessionId, entry, foremansOnly: !idle).ConfigureAwait(false) is not { } sent) continue;
                if (sent) typed++;
                // The settle gap counts again from this delivery (or failed try), whatever the badge says until it turns busy.
                quiet[sessionId] = clock();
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

    /// <summary>Types the head of <paramref name="sessionId"/>'s queue, or the first after it when a machine's prompts before it must
    /// wait: true when it was typed, false when typing it failed (it is removed either way), null when there is none to send (empty,
    /// held, or the head is being sent by another machine). <paramref name="foremansOnly"/>: only the Foreman's may go.</summary>
    private async Task<bool?> DeliverFirstAsync(string sessionId, TermActivityEntry? badge, bool foremansOnly)
    {
        var items = PromptQueue.Items(replica, sessionId);
        if (items.Count == 0 || items[0].IsSending) { waiting.TryRemove(sessionId, out _); return null; }
        QueuedPrompt? next = null;
        string? held = null;
        foreach (var item in items)
        {
            if (item.IsSending || (foremansOnly && item.By != MachinePrompts.Foreman)) continue;
            if (MachinePrompts.IsMachines(item) && await WhyWait(sessionId, badge, item).ConfigureAwait(false) is { } why)
            {
                held ??= why;
                continue;
            }
            next = item;
            break;
        }
        NoteWaiting(sessionId, held);
        return next is null ? null : await DeliverAsync(sessionId, next, badge).ConfigureAwait(false);
    }

    /// <summary>Keeps why <paramref name="sessionId"/>'s machine-made prompt waits, logging each new reason once.</summary>
    private void NoteWaiting(string sessionId, string? why)
    {
        if (why is null) { waiting.TryRemove(sessionId, out _); return; }
        if (waiting.TryGetValue(sessionId, out var was) && was == why) return;
        waiting[sessionId] = why;
        log.Debug("A machine's prompt for {Session} waits: {Why:l}", sessionId, why);
    }

    /// <summary>Types <paramref name="head"/> into <paramref name="sessionId"/>'s CLI, as <see cref="DeliverFirstAsync"/> answers.</summary>
    private async Task<bool?> DeliverAsync(string sessionId, QueuedPrompt head, TermActivityEntry? badge)
    {
        if (PromptQueue.MarkSending(replica, sessionId, head.Id, machine) is not { } taken
            || !string.Equals(taken.Node, machine, StringComparison.OrdinalIgnoreCase)) return null;
        try { flush(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log.Warning(ex, "Couldn't flush the sending mark of queued prompt {Item} for {Session}; typing it anyway", head.Id, sessionId);
        }
        // The flush can take seconds, in which a person may have started typing: asked again at the last moment.
        if (MachinePrompts.IsMachines(head) && await WhyWait(sessionId, badge, head).ConfigureAwait(false) is { } late)
        {
            NoteWaiting(sessionId, late);
            PromptQueue.Release(replica, sessionId, head.Id, machine);
            return null;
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
