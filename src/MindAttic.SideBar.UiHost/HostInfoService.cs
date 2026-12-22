using MindAttic.Components.Electron.Host;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Platform;
using MindAttic.SideBar.Term;
using MindAttic.SideBar.Ui.Contract;
using MindAttic.SideBar.Ui.Dashboard;

namespace MindAttic.SideBar.UiHost;

/// <summary>
/// Keeps the <c>host.info</c> state path (M.ORCH-T3789): this machine, its mesh NodeId, the whole-number Orchestrator version,
/// Debug or Release, how long this UiHost has been up and the OS's <see cref="Capabilities"/> (M.ORCH-T3956) and the shells its CliHost offers (M.ORCH-T4662), refreshed as a <see cref="BackgroundPoll"/>.
/// </summary>
internal sealed class HostInfoService(IElectronState state, IElectronHostInfo host) : BackgroundService
{
    /// <summary>The <see cref="HostInfo"/> for a host on <paramref name="os"/> that started at <paramref name="startedAt"/>, as of <paramref name="now"/>,
    /// whose CliHost offers <paramref name="shells"/>.</summary>
    internal static HostInfo Build(string nodeId, Version? version, DateTimeOffset startedAt, DateTimeOffset now, OsKind os, IReadOnlyList<TermShell> shells) => new(
        Environment.MachineName,
        nodeId,
        version is { Major: > 0 } v ? $"v{v.Major}" : "unversioned",
#if DEBUG
        BuildKind.Debug,
#else
        BuildKind.Release,
#endif
        Math.Max(0, (long)(now - startedAt).TotalSeconds),
        Capabilities.For(os),
        [.. shells.Select(shell => new HostShell(shell.Name, shell.Command))]);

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

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nodeId = state.Get<HostInfo>(OrchestratorStatePaths.HostInfo)?.NodeId ?? "";
        return BackgroundPoll.RunAsync(() => Publish(nodeId), stoppingToken, now: false);
    }

    private void Publish(string nodeId)
    {
        state.Set(OrchestratorStatePaths.HostInfo, Build(nodeId, typeof(HostInfoService).Assembly.GetName().Version, host.StartedAt, DateTimeOffset.UtcNow, Os.Current, TermShells.Current));
    }
}
