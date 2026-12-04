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
        if (!MeshPokeBus.IsWhat(what)) return;
        lock (gate)
        {
            waiting.Add(what);
            settingsFor = settings;
            if (scheduled) return;
            scheduled = true;
            pending = Task.Run(SendAsync);
        }
    }

    /// <summary>Waits for the pokes queued so far to go, at most the gather and one peer's timeout: a command that exits straight after.</summary>
    public static void Flush(OrchestratorSettings settings)
    {
        Task last;
        lock (gate) last = pending;
        try { last.Wait(TimeSpan.FromMilliseconds(Math.Max(0, settings.MeshPokeDebounceMs)) + TimeSpan.FromSeconds(Math.Max(1, settings.MeshPokeTimeoutSeconds) + 1)); }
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
