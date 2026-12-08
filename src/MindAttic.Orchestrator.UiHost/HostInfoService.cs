using MindAttic.Components.Electron.Host;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Ui.Contract;

namespace MindAttic.Orchestrator.UiHost;

/// <summary>
/// Keeps the <c>host.info</c> state path (M.ORCH-T3789): this machine, its mesh NodeId, the whole-number Orchestrator version,
/// Debug or Release and how long this UiHost has been up, refreshed every <see cref="RefreshEvery"/>.
/// </summary>
internal sealed class HostInfoService(IElectronState state, IElectronHostInfo host) : BackgroundService
{
    private static readonly TimeSpan RefreshEvery = TimeSpan.FromMinutes(1);

    /// <summary>The <see cref="HostInfo"/> for a host that started at <paramref name="startedAt"/>, as of <paramref name="now"/>.</summary>
    internal static HostInfo Build(string nodeId, Version? version, DateTimeOffset startedAt, DateTimeOffset now) => new(
        Environment.MachineName,
        nodeId,
        version is { Major: > 0 } v ? $"v{v.Major}" : "unversioned",
#if DEBUG
        BuildKind.Debug,
#else
        BuildKind.Release,
#endif
        Math.Max(0, (long)(now - startedAt).TotalSeconds));

    /// <summary>This node's mesh NodeId; empty when this machine has no node key (not enrolled) or this user can't unseal it.</summary>
    internal static string LocalNodeId()
    {
        try
        {
            using var key = NodeKeys.Load(NodeKeys.NodeKeyFile);
            return key is null ? "" : NodeKeys.NodeId(key);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return "";
        }
    }

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        Publish(LocalNodeId());
        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nodeId = state.Get<HostInfo>(OrchestratorStatePaths.HostInfo)?.NodeId ?? "";
        using var timer = new PeriodicTimer(RefreshEvery);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            Publish(nodeId);
        }
    }

    private void Publish(string nodeId)
    {
        state.Set(OrchestratorStatePaths.HostInfo, Build(nodeId, typeof(HostInfoService).Assembly.GetName().Version, host.StartedAt, DateTimeOffset.UtcNow));
    }
}
