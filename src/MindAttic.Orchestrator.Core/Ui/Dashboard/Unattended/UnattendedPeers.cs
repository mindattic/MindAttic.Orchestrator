using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Ui.Dashboard.Unattended;

/// <summary>
/// The other mesh machines' open CLIs for the unattended slice (M.ORCH-T4306): every other member a gateway is paired with here
/// is asked its roster through its gateway and this machine's peer key
/// (<see cref="MindAttic.Orchestrator.Sessions.GatewayClient.ClisOnPeerAsync"/>), all at once within the mesh's connect timeout,
/// off the caller's thread. <see cref="Current"/> answers what the last read held and starts the next one, so a slice pass never
/// waits on a peer; a machine that doesn't answer or is older lists none. Nothing is asked outside a mesh.
/// </summary>
public sealed class UnattendedPeers(JsonStore store, Func<Sidebar.MeshDashboardRead?> mesh, Action? changed = null)
{
    private IReadOnlyList<UnattendedCli> last = [];
    private DateTime startedUtc = DateTime.MinValue;
    private int reading;

    /// <summary>How long after one read starts before the next may.</summary>
    public TimeSpan Every { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>The peers' CLIs as last read, each naming its machine. Starts a read when none runs and the last started
    /// <see cref="Every"/> ago or more; one that changes them raises <c>changed</c>.</summary>
    public IReadOnlyList<UnattendedCli> Current(DateTime nowUtc)
    {
        if (nowUtc - startedUtc >= Every && Interlocked.CompareExchange(ref reading, 1, 0) == 0)
        {
            startedUtc = nowUtc;
            _ = Task.Run(async () =>
            {
                var differs = false;
                try
                {
                    var settings = store.TryLoadSettings(out var s) ? s : new OrchestratorSettings();
                    var next = await ReadAsync(settings, mesh(), CancellationToken.None).ConfigureAwait(false);
                    differs = !next.SequenceEqual(Interlocked.Exchange(ref last, next), UnattendedModel.CliSame);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    OrchestratorLog.For("Unattended").Warning(ex, "The other mesh machines' CLIs couldn't be read");
                }
                finally { Volatile.Write(ref reading, 0); }
                if (differs) changed?.Invoke();
            });
        }
        return Volatile.Read(ref last);
    }

    /// <summary>Every other member of <paramref name="mesh"/>'s CLIs, in the members' order; none without a mesh or a paired
    /// gateway. <paramref name="ask"/> stands in for the gateway's client in tests.</summary>
    public static async Task<IReadOnlyList<UnattendedCli>> ReadAsync(OrchestratorSettings settings, Sidebar.MeshDashboardRead? mesh, CancellationToken ct,
        Func<GatewayRemote, CancellationToken, Task<(IReadOnlyList<MindAttic.Orchestrator.Sessions.GatewayClient.PeerCli>? Clis, string Why)>>? ask = null)
    {
        if (mesh is null) return [];
        var remotes = UnattendedCommands.PeerRemotes(settings, mesh);
        if (remotes.Count == 0) return [];
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, settings.MeshConnectTimeoutSeconds)));
        var log = OrchestratorLog.For("Unattended");
        var lists = await Task.WhenAll(remotes.Select(async remote =>
        {
            (IReadOnlyList<MindAttic.Orchestrator.Sessions.GatewayClient.PeerCli>? Clis, string Why) answer;
            try { answer = await (ask ?? AskAsync)(remote, cts.Token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { answer = (null, ex.Message); }
            if (answer.Clis is null) log.Debug("{Machine:l}'s CLIs not read: {Why:l}", remote.Name, answer.Why);
            return (answer.Clis ?? []).Select(c => new UnattendedCli(c.SessionId, c.Pid, c.Repo, null, c.Allocate, c.AllocateRepos ?? [], c.Idle, remote.Name));
        })).ConfigureAwait(false);
        return [.. lists.SelectMany(l => l)];
    }

    private static async Task<(IReadOnlyList<MindAttic.Orchestrator.Sessions.GatewayClient.PeerCli>? Clis, string Why)> AskAsync(GatewayRemote remote, CancellationToken ct)
    {
        using var client = new MindAttic.Orchestrator.Sessions.GatewayClient(remote);
        return await client.ClisOnPeerAsync(ct).ConfigureAwait(false);
    }
}
