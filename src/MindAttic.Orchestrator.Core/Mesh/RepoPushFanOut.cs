using System.Text.Json;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// The fan-out of repo-pushed events between mesh nodes (M.ORCH-T3355, epic M.ORCH-T3308; contract docs/contracts/REPO_PUSHED.md).
/// <list type="bullet">
/// <item>A push detected on this node (<see cref="RepoPushDetector.Detected"/>) is remembered and sent to every paired peer at once
/// (<see cref="MeshPoker.PokeRepoPushed"/>, <c>POST /mesh/repo-pushed</c> with the peer token).</item>
/// <item>An event a peer sent (its gateway puts it on the daemon's inbox as <see cref="MeshRepoPushWire.Kind"/>) is taken once per
/// event id and raised as <see cref="Received"/>, which the peer pull (M.ORCH-T3356) acts on. It is not sent on: every node sends
/// its own pushes to every peer itself.</item>
/// <item>The last event per repo and branch this node knows of, its own or a peer's, is kept in the gateway's
/// <see cref="MeshRepoPushWire.HeadsFileName"/>, which the gateway serves at <c>GET /mesh/repo-heads</c>.</item>
/// <item>On the mesh heartbeat (<see cref="Tick"/>), when the daemon starts, when the shared mesh database answers again after an
/// outage, and every <see cref="CatchUpEvery"/> besides, it reads every peer's last events and compares this node's checkouts with
/// them: an event whose sha a checkout here doesn't hold on that branch is raised as <see cref="Received"/>, so a node back from
/// offline catches up on what it missed.</item>
/// </list>
/// Never throws into its caller.
/// </summary>
public sealed class RepoPushFanOut
{
    private static readonly Serilog.ILogger log = OrchestratorLog.For("RepoPush");
    private static readonly TimeSpan GitTimeout = TimeSpan.FromSeconds(15);

    /// <summary>How many event ids are remembered for the dedupe; past it the oldest are forgotten.</summary>
    internal const int Remembered = 4096;

    /// <summary>How often the heartbeat compares this node's checkouts with the peers' last events when nothing else asks.</summary>
    public static readonly TimeSpan CatchUpEvery = TimeSpan.FromMinutes(15);

    private readonly Lock gate = new();
    private readonly HashSet<Guid> seen = [];
    private readonly Queue<Guid> order = new();
    private readonly Dictionary<string, RepoPushedEvent> heads = new(StringComparer.OrdinalIgnoreCase);
    private readonly string headsPath;
    private readonly Func<string?> workspaceRoot;
    private readonly IProcessRunner runner;
    private Task? catchUp;
    private DateTime lastCatchUpUtc = DateTime.MinValue;
    private bool meshWasDown;

    /// <summary>An event this node hadn't seen, from a peer (live, or found by a catch-up): the sending peer's name, null when
    /// unknown. Raised once per event id, off the caller's thread is not promised.</summary>
    public event Action<RepoPushedEvent, string?>? Received;

    /// <param name="headsPath">The heads file; null is <see cref="MeshRepoPushWire.HeadsPath"/> in the gateway's default folder.</param>
    /// <param name="workspaceRoot">The folder the checkouts are in, <c>&lt;root&gt;\&lt;repo name&gt;</c>; read only for a catch-up.</param>
    /// <param name="runner">Runs git; null is the real one.</param>
    public RepoPushFanOut(string? headsPath = null, Func<string?>? workspaceRoot = null, IProcessRunner? runner = null)
    {
        this.headsPath = headsPath ?? MeshRepoPushWire.HeadsPath();
        this.workspaceRoot = workspaceRoot ?? (() => null);
        this.runner = runner ?? ProcessRunner.Default;
        foreach (var e in ParseAll(ReadHeadsFile(this.headsPath)))
        {
            heads[HeadKey(e)] = e;
            Note(e.EventId);
        }
    }

    /// <summary>The last event per repo and branch this node knows of.</summary>
    public IReadOnlyList<RepoPushedEvent> Heads { get { lock (gate) return [.. heads.Values]; } }

    /// <summary>The running catch-up, if any.</summary>
    internal Task? CatchUpPass { get { lock (gate) return catchUp; } }

    /// <summary>Notes <paramref name="e"/> as seen and as its branch's last event when it's the newest; false when its id was
    /// already seen (nothing changes then).</summary>
    public bool Remember(RepoPushedEvent e)
    {
        bool changed;
        lock (gate)
        {
            if (!Note(e.EventId)) return false;
            var key = HeadKey(e);
            changed = !heads.TryGetValue(key, out var had) || e.PushedUtc >= had.PushedUtc;
            if (changed) heads[key] = e;
        }
        if (changed) SaveHeads();
        return true;
    }

    /// <summary>A push detected on this node: remembered, then sent to every paired peer. The send, null when it was seen already.</summary>
    public Task? Detected(RepoPushedEvent e, Func<OrchestratorSettings> settings) =>
        Remember(e) ? MeshPoker.PokeRepoPushed(e, settings) : null;

    /// <summary>A push GitHub's webhook reported (M.ORCH-T3360, source <c>github-webhook</c>): raised here as <see cref="Received"/>
    /// unless its id (GitHub's delivery id) was seen already, then sent to every paired peer, which takes it as from any peer and
    /// doesn't send it on. The send, null when it was seen already.</summary>
    public Task? Announce(RepoPushedEvent e, Func<OrchestratorSettings> settings) =>
        Accept(e, "GitHub", "reported by") ? MeshPoker.PokeRepoPushed(e, settings) : null;

    /// <summary>The repo-pushed event for a push GitHub's webhook reported: its id the delivery's GUID, source <c>github-webhook</c>,
    /// seen at <paramref name="nowUtc"/>; null when it breaks the contract (a bad repo name, branch or sha).</summary>
    public static RepoPushedEvent? FromGitHub(Term.GitHubPushMessage push, DateTime nowUtc)
    {
        if (!Guid.TryParseExact(push.Delivery, "D", out var id)) return null;
        var e = new RepoPushedEvent(id, push.Repo, push.Branch, push.Before, push.After, RepoPushSource.FromGitHubWebhook(),
            DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc));
        return e.IsValid ? e : null;
    }

    /// <summary>An event a peer sent (<paramref name="json"/>, the contract's object, from peer <paramref name="from"/>): raised as
    /// <see cref="Received"/> unless it is malformed, another version or seen already. Whether it was raised.</summary>
    public bool Take(string? json, string? from)
    {
        if (RepoPushedEvent.Parse(json ?? "") is not { } e)
        {
            log.Information("A push event from {Peer:l} was dropped: it isn't a valid version-{Version} event", from ?? "a peer", RepoPushedEvent.Version);
            return false;
        }
        return Accept(e, from, "sent by");
    }

    private bool Accept(RepoPushedEvent e, string? from, string how)
    {
        if (!Remember(e))
        {
            log.Debug("Push {EventId} from {Peer:l} was seen already", e.EventId, from ?? "a peer");
            return false;
        }
        log.Information("Push {Repo:l} {Branch:l} -> {After:l} ({EventId}) {How:l} {Peer:l}",
            e.Repo, e.Branch, e.After[..Math.Min(12, e.After.Length)], e.EventId, how, from ?? "a peer");
        var handlers = Received;
        if (handlers is null) { log.Debug("Nothing here pulls on push {EventId} yet", e.EventId); return true; }
        try { handlers(e, from); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { log.Warning(ex, "A push-received handler failed"); }
        return true;
    }

    /// <summary>
    /// The mesh heartbeat: starts a catch-up (off this thread) when none ran yet, when the shared mesh database answers again after
    /// being down (<paramref name="meshDownSinceUtc"/> was set and now isn't), or when the last one is <see cref="CatchUpEvery"/>
    /// old; none while the mesh is down or one is running. Whether it started one.
    /// </summary>
    public bool Tick(Func<OrchestratorSettings> settings, DateTime? meshDownSinceUtc, DateTime nowUtc)
    {
        lock (gate)
        {
            var back = meshWasDown && meshDownSinceUtc is null;
            meshWasDown = meshDownSinceUtc is not null;
            if (meshWasDown || catchUp is { IsCompleted: false }) return false;
            if (!back && nowUtc - lastCatchUpUtc < CatchUpEvery) return false;
            lastCatchUpUtc = nowUtc;
            catchUp = Task.Run(async () =>
            {
                try { await CatchUpAsync(settings()).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { log.Warning(ex, "Catching up on the peers' pushes failed; contained"); }
            });
            return true;
        }
    }

    /// <summary>Reads every paired peer's last events and raises <see cref="Received"/> for each one, unseen here, that a checkout
    /// here is behind on. How many it raised.</summary>
    internal async Task<int> CatchUpAsync(OrchestratorSettings settings)
    {
        var peers = settings.Gateway.Remotes.Where(r => r.SealedPeerKey is not null && GatewayRemotes.IsValidName(r.Name)).ToList();
        if (peers.Count == 0) return 0;
        var timeout = TimeSpan.FromSeconds(Math.Max(5, settings.MeshPokeTimeoutSeconds));
        var answers = await Task.WhenAll(peers.Select(p => HeadsOfAsync(p, timeout))).ConfigureAwait(false);
        var newest = new Dictionary<string, (RepoPushedEvent Event, string Peer)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (peer, events) in answers)
            foreach (var e in ParseAll(events))
                if (!newest.TryGetValue(HeadKey(e), out var had) || e.PushedUtc > had.Event.PushedUtc) newest[HeadKey(e)] = (e, peer);
        var raised = 0;
        foreach (var (e, peer) in newest.Values)
        {
            bool known;
            lock (gate) known = seen.Contains(e.EventId);
            if (known) continue;
            if (Behind(e)) { if (Accept(e, peer, "missed, caught up from")) raised++; }
            else Remember(e);
        }
        log.Information("Caught up on the pushes of {Peers} peer(s) ({Read} answered): {Raised} checkout(s) here were behind",
            peers.Count, answers.Count(a => a.Events is not null), raised);
        return raised;
    }

    private static async Task<(string Peer, IReadOnlyList<string>? Events)> HeadsOfAsync(GatewayRemote peer, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            using var client = new GatewayClient(peer);
            var (events, why) = await client.RepoHeadsAsync(cts.Token).ConfigureAwait(false);
            if (events is null) log.Information("Couldn't read {Peer:l}'s last pushes: {Why:l}", peer.Name, why);
            return (peer.Name, events);
        }
        catch (OperationCanceledException) { log.Information("Couldn't read {Peer:l}'s last pushes: it didn't answer in {Seconds}s", peer.Name, timeout.TotalSeconds); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { log.Information("Couldn't read {Peer:l}'s last pushes: {Message:l}", peer.Name, ex.Message); }
        return (peer.Name, null);
    }

    /// <summary>Whether this node's checkout of <paramref name="e"/>'s repo (<c>&lt;workspace root&gt;\&lt;repo name&gt;</c>, its remote
    /// that repo) has <paramref name="e"/>'s branch and that branch doesn't contain <c>after</c> (or doesn't have the commit at all).
    /// No checkout here, or no such branch in it, is not behind: there is nothing to bring up to date.</summary>
    internal bool Behind(RepoPushedEvent e)
    {
        var root = workspaceRoot();
        var name = e.Repo.Split('/')[^1];
        if (string.IsNullOrWhiteSpace(root)) return false;
        var folder = Path.Combine(root, name);
        if (!Directory.Exists(folder) || RepoPushDetector.Locate([folder], e.Repo, runner) is null) return false;
        var branch = Git(folder, "rev-parse", "--verify", "-q", "refs/heads/" + e.Branch);
        if (branch is not { ExitCode: 0 }) return false;
        var contains = Git(folder, "merge-base", "--is-ancestor", e.After, "refs/heads/" + e.Branch);
        // 0: the branch contains it; 1: it doesn't; anything else (128: the commit isn't here yet) means it was never fetched.
        return contains is not { ExitCode: 0 };
    }

    private ProcessResult? Git(string folder, params string[] args)
    {
        try
        {
            var r = runner.Run("git", ["-C", folder, .. args], GitTimeout);
            return r.TimedOut ? null : r;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }

    /// <summary>Notes <paramref name="id"/> in the dedupe set, forgetting the oldest past <see cref="Remembered"/>; false when it was
    /// there. Under <see cref="gate"/> or in the constructor.</summary>
    private bool Note(Guid id)
    {
        if (!seen.Add(id)) return false;
        order.Enqueue(id);
        while (order.Count > Remembered) seen.Remove(order.Dequeue());
        return true;
    }

    private static string HeadKey(RepoPushedEvent e) => e.Repo + " " + e.Branch;

    private void SaveHeads()
    {
        string json;
        lock (gate)
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartArray();
                foreach (var e in heads.Values.OrderBy(e => e.Repo, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Branch, StringComparer.Ordinal))
                {
                    using var doc = JsonDocument.Parse(e.ToJson());
                    doc.RootElement.WriteTo(w);
                }
                w.WriteEndArray();
            }
            json = System.Text.Encoding.UTF8.GetString(stream.ToArray());
            var temp = headsPath + "." + Environment.ProcessId + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(headsPath)!);
                File.WriteAllText(temp, json + "\n");
                File.Move(temp, headsPath, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log.Warning("Keeping the last pushes in {Path:l} failed: {Message:l}", headsPath, ex.Message);
                try { File.Delete(temp); } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static IReadOnlyList<string> ReadHeadsFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return [];
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.ValueKind == JsonValueKind.Array
                ? [.. doc.RootElement.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).Select(e => e.GetRawText())]
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    private static IEnumerable<RepoPushedEvent> ParseAll(IReadOnlyList<string>? events) =>
        (events ?? []).Select(RepoPushedEvent.Parse).OfType<RepoPushedEvent>();
}
