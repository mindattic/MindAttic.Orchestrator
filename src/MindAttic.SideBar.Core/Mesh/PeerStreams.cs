using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// How this machine opens a mesh peer's session stream (M.ORCH-T3882, docs/electron/mesh-transport.md section 9): when the
/// <c>mesh.transport</c> setting includes the MindAttic transport, first over the link through this machine's own gateway
/// (<see cref="GatewayClient.ConnectPeerAsync"/>), then, on any failure, over Tailscale with the peer's own client. A link
/// refusal is not final: the link attaches as the peer scope, while the caller's client may hold the owner key.
/// </summary>
public static class PeerStreams
{
    private static readonly Serilog.ILogger log = OrchestratorLog.For("MeshStream");

    /// <summary>Opens a session of <paramref name="client"/>'s machine as <paramref name="transport"/> chooses: (id, watch, ct). Over
    /// the link the machine is what the roster calls the remote's NodeId now (M.ORCH-T5188).</summary>
    public static Func<string, bool, CancellationToken, Task<Stream>> For(GatewayClient client, string? transport)
    {
        return (id, watch, ct) => ConnectAsync(transport, GatewayRemotes.RosterMachine(client.Remote), id, watch, client.ConnectAsync, OverLinkAsync, ct);
    }

    /// <summary>The chooser itself, with both ways in as seams for tests.</summary>
    internal static async Task<Stream> ConnectAsync(string? transport, string machine, string sessionId, bool watch,
        Func<string, bool, CancellationToken, Task<Stream>> overTailscale, Func<string, string, bool, CancellationToken, Task<Stream>> overLink,
        CancellationToken ct)
    {
        if (MeshPaths.UsesTransport(transport))
        {
            try { return await overLink(machine, sessionId, watch, ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OutOfMemoryException && !ct.IsCancellationRequested)
            {
                log.Debug("Session {Session:l} on {Machine:l} over the link failed ({Why:l}); trying Tailscale", sessionId, machine, ex.Message);
            }
        }
        return await overTailscale(sessionId, watch, ct).ConfigureAwait(false);
    }

    /// <summary>Opens the session over this machine's own gateway's mesh link; throws when the gateway isn't running or the link
    /// can't carry it.</summary>
    public static async Task<Stream> OverLinkAsync(string machine, string sessionId, bool watch, CancellationToken ct)
    {
        if (GatewayClient.LocalRemote() is not { } local) throw new InvalidOperationException("This machine's gateway isn't running.");
        using var client = new GatewayClient(local);
        return await client.ConnectPeerAsync(machine, sessionId, watch, ct).ConfigureAwait(false);
    }
}
