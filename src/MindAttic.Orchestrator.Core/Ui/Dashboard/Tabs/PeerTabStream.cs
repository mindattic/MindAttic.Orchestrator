using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard.Sidebar;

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

    /// <summary>An open stream, what must be let go once it closes, whether it was opened to only watch, and the machine it
    /// reaches, as its gateway is named here, with the session's id there.</summary>
    public sealed record Opened(Stream Stream, IDisposable Owner, bool Watch = false, string? Node = null, string? SessionId = null);

    /// <summary>How long one try at opening tab <paramref name="tabId"/>'s stream may take (the
    /// <c>PeerTermConnectTimeoutSeconds</c> setting); null when it isn't a peer machine's tab.</summary>
    public static TimeSpan? ConnectTimeout(DashboardModel model, string tabId) =>
        model.Tabs.Get(tabId) is { Node: not null } ? TimeSpan.FromSeconds(Math.Max(1, model.Store.LoadSettings().PeerTermConnectTimeoutSeconds)) : null;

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
        try { return await (connect ?? ((t, c) => OverGatewayAsync(model, t, c)))(target, ct).ConfigureAwait(false) with { Watch = target.Watch, Node = target.Remote.Name, SessionId = target.SessionId }; }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException and not IOException)
        {
            throw new IOException(ex.Message, ex);
        }
    }

    /// <summary>Whether tab <paramref name="tabId"/> keeps attaching again after its stream dropped (M.ORCH-T4211): it is still a
    /// peer machine's tab and its gateway in <paramref name="sources"/> still lists its CLI or can't be reached
    /// (<see cref="SidebarRules.KeepReattaching"/>, as <see cref="PeerTabSet.Alive"/> keeps the tab).</summary>
    public static bool Keeps(DashboardModel model, string tabId, IReadOnlyList<WallSource> sources)
    {
        if (model.Tabs.Get(tabId) is not { Node: { } gateway } tab) return false;
        var source = sources.FirstOrDefault(s => string.Equals(s.Gateway, gateway, StringComparison.OrdinalIgnoreCase));
        return SidebarRules.KeepReattaching(source is not null, source?.Online == true,
            source?.Sessions.Any(x => string.Equals(x.Key, tab.Id, StringComparison.OrdinalIgnoreCase)) == true);
    }

    /// <summary>Opens tab <paramref name="tabId"/>'s stream again after it dropped: one try after each mesh read
    /// (<see cref="MeshFeed.Passed"/>), or once the <c>PeerTermReattachSeconds</c> setting passed without one (0: never, only
    /// after a read), while <see cref="Keeps"/> holds on the last read's sources, each try given <see cref="ConnectTimeout"/>.
    /// Null once the tab no longer keeps attaching.</summary>
    public static async Task<Opened?> ReattachAsync(DashboardModel model, string tabId, CancellationToken ct,
        Func<Target, CancellationToken, Task<Opened>>? connect = null)
    {
        while (true)
        {
            var sooner = model.Store.LoadSettings().PeerTermReattachSeconds;
            var passed = new TaskCompletionSource<MeshDashboardRead>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Read(MeshDashboardRead read) => passed.TrySetResult(read);
            model.MeshFeed.Passed += Read;
            MeshDashboardRead? last;
            try { last = await passed.Task.WaitAsync(sooner > 0 ? TimeSpan.FromSeconds(sooner) : Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false); }
            catch (TimeoutException) { last = model.MeshFeed.Last; }
            finally { model.MeshFeed.Passed -= Read; }
            if (last is not null && !Keeps(model, tabId, last.Sources)) return null;
            if (ConnectTimeout(model, tabId) is not { } timeout) return null;
            using var trying = CancellationTokenSource.CreateLinkedTokenSource(ct);
            trying.CancelAfter(timeout);
            try { return await ConnectAsync(model, tabId, trying.Token, connect).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested)) { }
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
