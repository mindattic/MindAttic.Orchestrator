using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// Tells every paired mesh peer that something changed on this machine (M.ORCH-T2693, docs/MESH_ARCHITECTURE.md "Push and poll"):
/// <c>POST /mesh/poke</c> on each peer's gateway with this machine's peer key, so each dashboard there reads the mesh at once instead
/// of at its next <c>MeshDashboardReadSeconds</c>. Changes within <c>MeshPokeDebounceMs</c> are gathered into one poke per peer;
/// each peer gets <c>MeshPokeTimeoutSeconds</c>. Never blocks its caller and never throws: a miss is only logged, as the timed
/// read stays the fallback.
/// </summary>
public static class MeshPoker
{
    private static readonly Serilog.ILogger log = OrchestratorLog.For("MeshPoke");
    private static readonly Lock gate = new();
    private static readonly HashSet<string> waiting = new(StringComparer.Ordinal);
    private static Func<OrchestratorSettings>? settingsFor;
    private static Task pending = Task.CompletedTask;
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
            if (scheduled) return;
            scheduled = true;
            pending = Task.Run(SendAsync);
        }
    }

    /// <summary>Tells every peer that this machine wrote revision <paramref name="rev"/> of the shared UI state in restore epoch
    /// <paramref name="epoch"/> (M.ORCH-T3021): not behind <c>MeshPokeDebounceMs</c> but gathered for <c>MeshUiPokeCoalesceMs</c>
    /// into one <c>ui</c> poke naming the highest revision, sent to all peers at once. A lost one costs only the peers' next
    /// timed catch-up.</summary>
    public static void PokeUi(long rev, long epoch, Func<OrchestratorSettings> settings)
    {
        lock (gate) uiSettingsFor = settings;
        uiPokes.Offer(rev, epoch);
    }

    private static Func<OrchestratorSettings>? uiSettingsFor;
    private static readonly MeshUiPokeCoalescer uiPokes = new(
        wait: () => uiSettingsFor?.Invoke().MeshUiPokeCoalesceMs is > 0 and var ms ? Task.Delay(ms) : Task.CompletedTask,
        send: SendUiAsync,
        failed: ex => log.Warning(ex, "Poking the mesh peers about the shared UI state failed; contained"));

    private static async Task SendUiAsync(long rev, long epoch)
    {
        var settings = uiSettingsFor?.Invoke() ?? new OrchestratorSettings();
        var peers = settings.Gateway.Remotes.Where(r => r.SealedPeerKey is not null && GatewayRemotes.IsValidName(r.Name)).ToList();
        if (peers.Count == 0) return;
        var timeout = TimeSpan.FromSeconds(Math.Max(1, settings.MeshPokeTimeoutSeconds));
        await Task.WhenAll(peers.Select(peer => PokePeerUiAsync(peer, rev, epoch, timeout))).ConfigureAwait(false);
    }

    private static async Task PokePeerUiAsync(GatewayRemote peer, long rev, long epoch, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            using var client = new GatewayClient(peer);
            var (ok, why) = await client.PokeAsync(MeshPokeBus.Ui, cts.Token, rev, epoch).ConfigureAwait(false);
            if (!ok) log.Information("Couldn't poke {Peer:l} (ui rev {Rev}): {Why:l}", peer.Name, rev, why);
        }
        catch (OperationCanceledException) { log.Information("Couldn't poke {Peer:l} (ui): it didn't answer in {Seconds}s", peer.Name, timeout.TotalSeconds); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { log.Information("Couldn't poke {Peer:l} (ui): {Message:l}", peer.Name, ex.Message); }
    }

    /// <summary>Waits for the pokes queued so far to go, at most the gather and one peer's timeout: a command that exits straight after.</summary>
    public static void Flush(OrchestratorSettings settings)
    {
        Task last;
        lock (gate) last = Task.WhenAll(pending, uiPokes.Pending);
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
            var peers = settings.Gateway.Remotes.Where(r => r.SealedPeerKey is not null && GatewayRemotes.IsValidName(r.Name)).ToList();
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
