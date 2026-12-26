using System.Collections.Concurrent;
using MindAttic.SideBar.Platform.Ipc;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Status;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// Tells every paired mesh peer that something changed on this machine (M.ORCH-T2693, docs/MESH_ARCHITECTURE.md "Push and poll"):
/// <c>POST /mesh/poke</c> on each peer's gateway with this machine's peer key, so each dashboard there reads the mesh at once instead
/// of at its next <c>MeshDashboardReadSeconds</c>. Changes within <c>MeshPokeDebounceMs</c> are gathered into one poke per peer;
/// each peer gets <c>MeshPokeTimeoutSeconds</c>. Never blocks its caller and never throws: a miss is only logged, as the timed
/// read stays the fallback. The same change is said on this machine's bus as a topic (M.ORCH-T5753), which the gateway's open peer
/// streams carry (<see cref="PeerTopics"/>); the poke still goes, for a peer on an older build or with no stream open.
/// </summary>
public static class MeshPoker
{
    private static readonly Serilog.ILogger log = OrchestratorLog.For("MeshPoke");
    private static readonly Lock gate = new();
    private static readonly HashSet<string> waiting = new(StringComparer.Ordinal);
    private static Func<OrchestratorSettings>? settingsFor;
    private static Task pending = Task.CompletedTask, said = Task.CompletedTask;
    private static bool scheduled;

    /// <summary>Queues a poke saying <paramref name="what"/> (<see cref="MeshPokeBus.Members"/>, <see cref="MeshPokeBus.Sessions"/> or
    /// <see cref="MeshPokeBus.Stats"/>) changed here; <paramref name="settings"/> is read when it goes, off the caller's thread.</summary>
    public static void Poke(string what, Func<OrchestratorSettings> settings)
    {
        if (!MeshPokeBus.IsWhat(what) || what == MeshPokeBus.Ui) return;
        lock (gate)
        {
            waiting.Add(what);
            settingsFor = settings;
            said = Task.WhenAll(said, Task.Run(() => ChangeBus.Say(what)));
            if (scheduled) return;
            scheduled = true;
            pending = Task.Run(SendAsync);
        }
    }

    /// <summary>Tells every peer that this machine wrote revision <paramref name="rev"/> of the shared UI state in restore epoch
    /// <paramref name="epoch"/> (M.ORCH-T3021): not behind <c>MeshPokeDebounceMs</c> but gathered for <c>MeshUiPokeCoalesceMs</c>
    /// into one <c>ui</c> poke naming the highest revision, sent to all peers at once. A lost one costs only the peers' next
    /// timed catch-up. This machine's own gateway feed is woken at once through <see cref="UiWrittenEvent"/> (M.ORCH-T3482).</summary>
    public static void PokeUi(long rev, long epoch, Func<OrchestratorSettings> settings)
    {
        HintLocalUi();
        lock (gate) uiSettingsFor = settings;
        uiPokes.Offer(rev, epoch);
    }

    /// <summary>The event <c>orchestrator ui follow</c> holds and reads at once when set (M.ORCH-T3482): the gateway's UI stream feed on
    /// this machine, which no <c>ui</c> poke reaches since those go only to the peers. <c>Local\</c> is session 0's global namespace,
    /// so a gateway there is reached through <c>Global\</c>.</summary>
    public const string UiWrittenEvent = @"Local\MindAttic.SideBar.MeshUi.Written";

    private static void HintLocalUi()
    {
        string[] names = OperatingSystem.IsWindows() ? [UiWrittenEvent, @"Global\" + UiWrittenEvent[6..]] : [UiWrittenEvent];
        foreach (var name in names)
            try { LocalSignal.Current.Signal(name); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException) { }
    }

    private static Func<OrchestratorSettings>? uiSettingsFor;
    private static readonly MeshUiPokeCoalescer uiPokes = new(
        wait: () => uiSettingsFor?.Invoke().MeshUiPokeCoalesceMs is > 0 and var ms ? Task.Delay(ms) : Task.CompletedTask,
        send: SendUiAsync,
        failed: ex => log.Warning(ex, "Poking the mesh peers about the shared UI state failed; contained"));

    private static async Task SendUiAsync(long rev, long epoch)
    {
        var settings = uiSettingsFor?.Invoke() ?? new OrchestratorSettings();
        var peers = settings.Gateway.Remotes.Where(r => GatewayRemotes.IsMeshPeer(r) && GatewayRemotes.IsValidName(r.Name)).ToList();
        if (peers.Count == 0) return;
        var timeout = TimeSpan.FromSeconds(Math.Max(1, settings.MeshPokeTimeoutSeconds));
        await Task.WhenAll(peers.Select(peer => PokePeerUiAsync(peer, rev, epoch, timeout))).ConfigureAwait(false);
    }

    private static async Task PokePeerUiAsync(GatewayRemote peer, long rev, long epoch, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            var (ok, why) = await UiClient(peer).PokeAsync(MeshPokeBus.Ui, cts.Token, rev, epoch).ConfigureAwait(false);
            if (!ok) log.Information("Couldn't poke {Peer:l} (ui rev {Rev}): {Why:l}", peer.Name, rev, why);
        }
        catch (OperationCanceledException) { log.Information("Couldn't poke {Peer:l} (ui): it didn't answer in {Seconds}s", peer.Name, timeout.TotalSeconds); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { log.Information("Couldn't poke {Peer:l} (ui): {Message:l}", peer.Name, ex.Message); }
    }

    private static readonly ConcurrentDictionary<string, GatewayClient> uiClients = new(StringComparer.Ordinal);

    /// <summary>The client <paramref name="peer"/>'s <c>ui</c> pokes go through, kept while the remote stays the same, so a poke rides
    /// its open TLS connection and minted token instead of a handshake and a <c>/auth/token</c> round trip each time
    /// (M.ORCH-T3481).</summary>
    private static GatewayClient UiClient(GatewayRemote peer)
    {
        while (true)
        {
            if (uiClients.TryGetValue(peer.Name, out var held))
            {
                if (held.Remote == peer) return held;
                if (!uiClients.TryRemove(new(peer.Name, held))) continue;
                held.Dispose();
            }
            var client = new GatewayClient(peer);
            if (uiClients.TryAdd(peer.Name, client)) return client;
            client.Dispose();
        }
    }

    /// <summary>How long a peer that missed a repo-pushed event waits before it is sent again, once (M.ORCH-T3355).</summary>
    internal static readonly TimeSpan RepoPushedRetry = TimeSpan.FromSeconds(3);

    /// <summary>Sends repo-pushed event <paramref name="e"/> to every paired peer at once (M.ORCH-T3355, docs/contracts/REPO_PUSHED.md):
    /// <c>POST /mesh/repo-pushed</c> with this machine's peer key, not gathered behind <c>MeshPokeDebounceMs</c>, each peer allowed
    /// <c>MeshPokeTimeoutSeconds</c> and a miss tried once more after <see cref="RepoPushedRetry"/>. The receivers dedupe by event id,
    /// so the retry is harmless; a peer still unreachable catches up from the others' last events once it is back. Never blocks its
    /// caller and never throws. The send, for a caller that wants to wait.</summary>
    public static Task PokeRepoPushed(RepoPushedEvent e, Func<OrchestratorSettings> settings) => Task.Run(async () =>
    {
        try
        {
            var s = settings();
            var peers = s.Gateway.Remotes.Where(r => GatewayRemotes.IsMeshPeer(r) && GatewayRemotes.IsValidName(r.Name)).ToList();
            if (peers.Count == 0) return;
            var json = e.ToJson();
            var timeout = TimeSpan.FromSeconds(Math.Max(1, s.MeshPokeTimeoutSeconds));
            var missed = (await Task.WhenAll(peers.Select(p => SendRepoPushedAsync(p, json, e, timeout, retrying: false))).ConfigureAwait(false))
                .Zip(peers).Where(x => !x.First).Select(x => x.Second).ToList();
            if (missed.Count > 0)
            {
                await Task.Delay(RepoPushedRetry).ConfigureAwait(false);
                await Task.WhenAll(missed.Select(p => SendRepoPushedAsync(p, json, e, timeout, retrying: true))).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { log.Warning(ex, "Sending push {EventId} to the mesh peers failed; contained", e.EventId); }
    });

    private static async Task<bool> SendRepoPushedAsync(GatewayRemote peer, string json, RepoPushedEvent e, TimeSpan timeout, bool retrying)
    {
        string why;
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            using var client = new GatewayClient(peer);
            (var ok, why) = await client.SendRepoPushedAsync(json, cts.Token).ConfigureAwait(false);
            if (ok)
            {
                log.Information("Sent push {Repo:l} {Branch:l} ({EventId}) to {Peer:l}", e.Repo, e.Branch, e.EventId, peer.Name);
                return true;
            }
        }
        catch (OperationCanceledException) { why = $"it didn't answer in {timeout.TotalSeconds}s"; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { why = ex.Message; }
        log.Information("Couldn't send push {Repo:l} {Branch:l} ({EventId}) to {Peer:l}{Again:l}: {Why:l}",
            e.Repo, e.Branch, e.EventId, peer.Name, retrying ? " again" : "", why);
        return false;
    }

    /// <summary>Waits for the pokes queued so far to go, at most the gather and one peer's timeout: a command that exits straight after.</summary>
    public static void Flush(OrchestratorSettings settings)
    {
        Task last;
        lock (gate) last = Task.WhenAll(pending, said, uiPokes.Pending);
        try { last.Wait(TimeSpan.FromMilliseconds(Math.Max(0, Math.Max(settings.MeshPokeDebounceMs, settings.MeshUiPokeCoalesceMs))) + TimeSpan.FromSeconds(Math.Max(1, settings.MeshPokeTimeoutSeconds) + 1)); }
        catch (Exception ex) when (ex is AggregateException or ObjectDisposedException) { }
    }

    private static async Task SendAsync()
    {
        try
        {
            var settings = settingsFor?.Invoke() ?? new OrchestratorSettings();
            if (settings.MeshPokeDebounceMs > 0) await Task.Delay(settings.MeshPokeDebounceMs).ConfigureAwait(false);
            List<string> what;
            Func<OrchestratorSettings>? read;
            lock (gate)
            {
                what = [.. waiting];
                waiting.Clear();
                read = settingsFor;
                scheduled = false;
            }
            settings = read?.Invoke() ?? settings;
            var peers = settings.Gateway.Remotes.Where(r => GatewayRemotes.IsMeshPeer(r) && GatewayRemotes.IsValidName(r.Name)).ToList();
            if (peers.Count == 0 || what.Count == 0) return;
            var timeout = TimeSpan.FromSeconds(Math.Max(1, settings.MeshPokeTimeoutSeconds));
            await Task.WhenAll(peers.Select(peer => PokePeerAsync(peer, what, timeout))).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            lock (gate) scheduled = false;
            log.Warning(ex, "Poking the mesh peers failed; contained");
        }
    }

    private static async Task PokePeerAsync(GatewayRemote peer, IReadOnlyList<string> what, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            using var client = new GatewayClient(peer);
            foreach (var w in what)
            {
                var (ok, why) = await client.PokeAsync(w, cts.Token).ConfigureAwait(false);
                if (!ok) { log.Information("Couldn't poke {Peer:l} ({What:l}): {Why:l}", peer.Name, w, why); return; }
            }
        }
        catch (OperationCanceledException) { log.Information("Couldn't poke {Peer:l}: it didn't answer in {Seconds}s", peer.Name, timeout.TotalSeconds); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { log.Information("Couldn't poke {Peer:l}: {Message:l}", peer.Name, ex.Message); }
    }
}
