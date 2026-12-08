using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Ui.Dashboard.Tabs;

/// <summary>
/// The frame stream of another mesh machine's CLI opened as a tab here (M.ORCH-T4128), as WPF's OpenPeerTab opens it: through
/// that machine's gateway on this machine's peer key, over the way the <c>mesh.transport</c> setting chooses
/// (<see cref="PeerStreams"/>), watching only when the last mesh read doesn't say this machine may type into it.
/// </summary>
public static class PeerTabStream
{
    /// <summary>Where a peer tab's CLI is: the gateway paired here for its machine, its session id there, whether to only watch,
    /// and the transport setting.</summary>
    public sealed record Target(GatewayRemote Remote, string SessionId, bool Watch, string? Transport);

    /// <summary>An open stream and what must be let go once it closes.</summary>
    public sealed record Opened(Stream Stream, IDisposable Owner);

    /// <summary>Tab <paramref name="tabId"/>'s target; null when it isn't a peer machine's tab (no such tab, or one of this
    /// machine's). Throws <see cref="IOException"/> when no gateway to its machine is paired here.</summary>
    public static Target? Of(DashboardModel model, string tabId)
    {
        if (model.Tabs.Get(tabId) is not { Node: { } gateway } tab) return null;
        var settings = model.Store.LoadSettings();
        if (GatewayRemotes.Find(settings.Gateway, gateway) is not { } remote)
            throw new IOException($"no gateway to {gateway} is paired here");
        var sessions = model.MeshFeed.Last?.Sources
            .Where(s => string.Equals(s.Gateway, gateway, StringComparison.OrdinalIgnoreCase)).SelectMany(s => s.Sessions) ?? [];
        var session = sessions.FirstOrDefault(s => string.Equals(s.Key, tab.Id, StringComparison.OrdinalIgnoreCase));
        var prefix = gateway + "/";
        var id = session?.Id ?? (tab.Id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? tab.Id[prefix.Length..] : tab.Id);
        return new Target(remote, id, session?.CanInteract != true, settings.Gateway.MeshTransport);
    }

    /// <summary>Opens tab <paramref name="tabId"/>'s stream; null when it isn't a peer machine's tab. Any failure to reach the
    /// session (no gateway paired, the machine offline or refusing, the session gone) is an <see cref="IOException"/>.
    /// <paramref name="connect"/> stands in for the gateway in tests.</summary>
    public static async Task<Opened?> ConnectAsync(DashboardModel model, string tabId, CancellationToken ct,
        Func<Target, CancellationToken, Task<Opened>>? connect = null)
    {
        if (Of(model, tabId) is not { } target) return null;
        try { return await (connect ?? ((t, c) => OverGatewayAsync(model, t, c)))(target, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException and not IOException)
        {
            throw new IOException(ex.Message, ex);
        }
    }

    private static async Task<Opened> OverGatewayAsync(DashboardModel model, Target target, CancellationToken ct)
    {
        var client = new GatewayClient(target.Remote, () => GatewayRemotes.Find(model.Store.LoadSettings().Gateway, target.Remote.Name),
            () => MeshJoin.NoteRefused(model.Store, target.Remote.Name));
        try { return new Opened(await PeerStreams.For(client, target.Transport)(target.SessionId, target.Watch, ct).ConfigureAwait(false), client); }
        catch
        {
            client.Dispose();
            throw;
        }
    }
}
