using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.Orchestrator.Mesh.Transport;

namespace MindAttic.Orchestrator.Gateway;

/// <summary>
/// The mesh commands on this machine reach a peer's gateway over its mesh link (M.ORCH-T4084, docs/electron/mesh-transport.md
/// section 12.1): the CLI owns no links, so it asks this gateway on loopback, which calls the peer's rpc channel
/// (<see cref="PeerRpc"/>). <c>GET /mesh/peers/{machine}/health</c> answers what the peer's own <c>GET /health</c> would. A machine
/// the roster doesn't name (or refuses) answers 404, no link or a failed call 502 with the reason.
/// </summary>
internal static class GatewayPeerRpc
{
    public const string HealthRoute = "/mesh/peers/{machine}/health";

    /// <summary>Serves this node's rpc methods to its peers: <see cref="PeerRpc.Health"/>.</summary>
    public static void Register(ChannelRegistry channels) =>
        PeerRpc.Register(channels, new Dictionary<string, Func<string, JsonNode?, CancellationToken, Task<JsonNode?>>>
        {
            [PeerRpc.Health] = (_, _, _) => Task.FromResult(JsonSerializer.SerializeToNode(GatewayApp.Health())),
        });

    /// <summary>The routes' caller on a node enrolled in the mesh: <paramref name="manager"/>'s link to the machine, named through
    /// the roster's members that aren't refused.</summary>
    public static Func<string, string, CancellationToken, Task<(bool Known, JsonNode? Result)>> For(PeerConnectionManager manager)
    {
        var roster = new RosterStore(RosterStore.DefaultFile);
        return For(manager, () => roster.Roster);
    }

    public static Func<string, string, CancellationToken, Task<(bool Known, JsonNode? Result)>> For(PeerConnectionManager? manager, Func<RosterBody?> roster) =>
        async (machine, method, cancel) =>
        {
            var body = roster();
            var now = DateTimeOffset.UtcNow;
            if (body?.Members.FirstOrDefault(m => string.Equals(m.Machine, machine, StringComparison.OrdinalIgnoreCase) && !body.Refuses(m.NodeId, now)) is not { } member)
                return (false, null);
            if (manager?.Link(member.NodeId) is not { } link) throw new NoPeerLinkException(machine);
            return (true, await PeerRpc.CallAsync(manager.Channels, link, method, null, cancel).ConfigureAwait(false));
        };

    /// <summary>Calls <paramref name="method"/> on <paramref name="machine"/> and answers its result. The caller has already
    /// checked who may.</summary>
    public static async Task<IResult> ServeAsync(GatewayServices g, string machine, string method, CancellationToken cancel)
    {
        if (g.PeerRpc is not { } call) return Results.NotFound();
        try
        {
            var (known, result) = await call(machine, method, cancel).ConfigureAwait(false);
            return known ? Results.Json(result) : Results.NotFound();
        }
        catch (Exception ex) when (ex is NoPeerLinkException or IOException or InvalidDataException)
        {
            return Results.Text(ex.Message, statusCode: StatusCodes.Status502BadGateway);
        }
    }
}
