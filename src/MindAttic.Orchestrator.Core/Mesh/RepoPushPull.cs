using System.Text.Json;
using System.Text.Json.Serialization;
using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// The peer pull (M.ORCH-T3356, epic M.ORCH-T3308; contract docs/contracts/REPO_PUSHED.md): each push a peer sent this node
/// (<see cref="RepoPushFanOut.Received"/>) brings this node's checkout of that repo, <c>&lt;workspace root&gt;\&lt;repo name&gt;</c>,
/// up to the pushed sha. Only the checkout's main line is pulled, and only by a fast-forward
/// (<see cref="MeshLeases.SyncCheckout(string, bool, out MeshLeases.CheckoutSync)"/> with <c>fastForwardOnly</c>): a dirty or
/// diverged checkout is never stashed, reset or merged, only left as it is. Every event acted on writes the checkout's
/// <see cref="RepoStaleMarker"/>, so the pre-turn pull hook (MAT-T572) fast-forwards it before the next turn once it can; one that
/// couldn't be brought up is kept in <see cref="StaleFileName"/> in the gateway's folder, which the dashboard shows as a notice
/// until the checkout holds the sha (<see cref="Recheck"/>). Pulls run one at a time, off the caller's thread. Never throws into
/// its caller.
/// </summary>
public sealed class RepoPushPull
{
    private static readonly Serilog.ILogger log = OrchestratorLog.For("RepoPush");

    /// <summary>The file in the gateway's folder holding the checkouts a push couldn't bring up, a JSON array.</summary>
    public const string StaleFileName = "repo-stale.json";

    /// <summary>How often <see cref="Recheck"/> looks at the stale checkouts again.</summary>
    public static readonly TimeSpan RecheckEvery = TimeSpan.FromMinutes(1);

    /// <summary>What a pull did with one event.</summary>
    public enum Outcome { NoCheckout, OtherBranch, AlreadyThere, Pulled, Stale }

    /// <summary>A checkout a push couldn't bring up: the repo (<c>owner/name</c>), its folder, the branch and sha it is behind on,
    /// the event, why it was left as it is, and since when.</summary>
    public sealed record StaleCheckout(
        [property: JsonPropertyName("repo")] string Repo,
        [property: JsonPropertyName("folder")] string Folder,
        [property: JsonPropertyName("branch")] string Branch,
        [property: JsonPropertyName("sha")] string Sha,
        [property: JsonPropertyName("eventId")] Guid EventId,
        [property: JsonPropertyName("why")] string Why,
        [property: JsonPropertyName("sinceUtc")] DateTime SinceUtc);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly Lock gate = new();
    private readonly Func<string?> workspaceRoot;
    private readonly string stalePath;
    private readonly IProcessRunner runner;
    private readonly Func<string, string> sync;
    private Task tail = Task.CompletedTask;
    private DateTime lastRecheckUtc = DateTime.MinValue;

    /// <param name="workspaceRoot">The folder the checkouts are in.</param>
    /// <param name="stalePath">The stale file; null is <see cref="StalePath"/> in the gateway's default folder.</param>
    /// <param name="runner">Runs git to find the checkout; null is the real one.</param>
    /// <param name="sync">Fast-forwards a checkout, returning what it did in a line; null is
    /// <see cref="MeshLeases.SyncCheckout(string, bool, out MeshLeases.CheckoutSync)"/>, fast-forward only.</param>
    public RepoPushPull(Func<string?> workspaceRoot, string? stalePath = null, IProcessRunner? runner = null, Func<string, string>? sync = null)
    {
        this.workspaceRoot = workspaceRoot;
        this.stalePath = stalePath ?? StalePath();
        this.runner = runner ?? ProcessRunner.Default;
        this.sync = sync ?? (folder => MeshLeases.SyncCheckout(folder, fastForwardOnly: true, out _));
    }

    /// <summary>The stale file in <paramref name="directory"/>, or in <see cref="TermGateway.DefaultDirectory"/> when null.</summary>
    public static string StalePath(string? directory = null) => Path.Combine(directory ?? TermGateway.DefaultDirectory, StaleFileName);

    /// <summary>Pulls on every event <paramref name="fanOut"/> receives, until disposed.</summary>
    public IDisposable Hook(RepoPushFanOut fanOut)
    {
        Action<RepoPushedEvent, string?> received = (e, from) => Enqueue(() => Pull(e, from));
        fanOut.Received += received;
        return new Unhook(() => fanOut.Received -= received);
    }

    /// <summary>The pull or recheck queued last, for a caller that waits on it.</summary>
    internal Task Pending { get { lock (gate) return tail; } }

    private void Enqueue(Action work)
    {
        lock (gate)
            tail = tail.ContinueWith(_ =>
            {
                try { work(); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { log.Warning(ex, "Pulling a peer's push failed; contained"); }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    /// <summary>Brings this node's checkout of <paramref name="e"/>'s repo up to <c>after</c> by a fast-forward, writing its marker;
    /// one that can't be is noted stale. What it did.</summary>
    internal Outcome Pull(RepoPushedEvent e, string? from)
    {
        var root = workspaceRoot();
        var folder = string.IsNullOrWhiteSpace(root) ? null : Path.Combine(root, e.Repo.Split('/')[^1]);
        if (folder is null || !Directory.Exists(folder) || RepoPushDetector.Locate([folder], e.Repo, runner) is null)
        {
            log.Debug("No checkout of {Repo:l} here to pull push {EventId} into", e.Repo, e.EventId);
            return Outcome.NoCheckout;
        }
        var mainline = Dispatcher.Mainline(folder);
        if (!string.Equals(e.Branch, mainline, StringComparison.Ordinal))
        {
            log.Debug("Push {EventId} moved {Repo:l} {Branch:l}, not its main line {Mainline:l}; not pulled", e.EventId, e.Repo, e.Branch, mainline);
            return Outcome.OtherBranch;
        }
        if (!RepoStaleMarker.For(e).Write(folder)) log.Warning("Couldn't write the stale marker in {Folder:l}", folder);
        if (Holds(folder, e.After))
        {
            Clear(folder);
            return Outcome.AlreadyThere;
        }
        var line = sync(folder);
        if (Holds(folder, e.After))
        {
            log.Information("Pulled {Repo:l}'s push {After:l} from {Peer:l}: {Line:l}", e.Repo, Short(e.After), from ?? "a peer", line);
            Clear(folder);
            return Outcome.Pulled;
        }
        log.Warning("Push {Repo:l} {Branch:l} -> {After:l} from {Peer:l} not pulled, the checkout is marked stale: {Line:l}",
            e.Repo, e.Branch, Short(e.After), from ?? "a peer", line);
        Update(list =>
        {
            list.RemoveAll(s => SameFolder(s.Folder, folder));
            list.Add(new StaleCheckout(e.Repo, folder, e.Branch, e.After, e.EventId, line, DateTime.UtcNow));
        });
        return Outcome.Stale;
    }

    /// <summary>The heartbeat: at most every <see cref="RecheckEvery"/>, drops each stale checkout that now holds its sha (a pull,
    /// the pre-turn hook or a person brought it up) or is gone. Off the caller's thread, after any pull queued before it.</summary>
    public void Recheck(DateTime nowUtc)
    {
        lock (gate)
        {
            if (nowUtc - lastRecheckUtc < RecheckEvery) return;
            lastRecheckUtc = nowUtc;
        }
        if (ReadStale(stalePath).Count == 0) return;
        Enqueue(() => Update(list => list.RemoveAll(s => !Directory.Exists(s.Folder) || Holds(s.Folder, s.Sha))));
    }

    /// <summary>The checkouts a push couldn't bring up, as the stale file holds them; empty when there is none or it can't be read.</summary>
    public static IReadOnlyList<StaleCheckout> ReadStale(string? path = null)
    {
        try
        {
            var file = path ?? StalePath();
            if (!File.Exists(file)) return [];
            return JsonSerializer.Deserialize<List<StaleCheckout>>(File.ReadAllText(file), Json) is { } list
                ? [.. list.Where(s => s is not null && !string.IsNullOrWhiteSpace(s.Folder))]
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { return []; }
    }

    private void Clear(string folder)
    {
        if (ReadStale(stalePath).Any(s => SameFolder(s.Folder, folder))) Update(list => list.RemoveAll(s => SameFolder(s.Folder, folder)));
    }

    /// <summary>Changes the stale file through a temp file. Only the pull queue calls it, so no two changes overlap.</summary>
    private void Update(Action<List<StaleCheckout>> change)
    {
        var list = ReadStale(stalePath).ToList();
        var before = JsonSerializer.Serialize(list, Json);
        change(list);
        var after = JsonSerializer.Serialize(list, Json);
        if (after == before) return;
        var temp = stalePath + "." + Environment.ProcessId + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(stalePath)!);
            File.WriteAllText(temp, after + "\n");
            File.Move(temp, stalePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warning("Keeping the stale checkouts in {Path:l} failed: {Message:l}", stalePath, ex.Message);
            try { File.Delete(temp); } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Whether the checkout's HEAD contains <paramref name="sha"/>.</summary>
    private static bool Holds(string folder, string sha) => Dispatcher.Git(folder, "merge-base", "--is-ancestor", sha, "HEAD").Code == 0;

    private static bool SameFolder(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    private static string Short(string sha) => sha[..Math.Min(12, sha.Length)];

    private sealed class Unhook(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }
}
