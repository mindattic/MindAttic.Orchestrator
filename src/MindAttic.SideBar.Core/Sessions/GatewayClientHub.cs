using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Sessions;

public sealed partial class GatewayClient
{
    /// <summary>The clients of <see cref="HubStoreAsync"/> by remote, kept so calls share a connection and a minted token.</summary>
    private static readonly ConcurrentDictionary<GatewayRemote, Lazy<GatewayClient>> Hubs = new();

    /// <summary>Posts one hub store call to <paramref name="remote"/>'s own URL with this machine's peer token, never over its link
    /// (M.ORCH-T5167): the status and body, or -1 and why it couldn't be asked.</summary>
    internal static Task<(int Status, string Body)> HubStoreAsync(GatewayRemote remote, string route, JsonNode? args, CancellationToken ct) =>
        Hubs.GetOrAdd(remote, r => new(() => new GatewayClient(r, null, null, overLink: false))).Value
            .SendRawAsync(HttpMethod.Post, route, args ?? new JsonObject(), ct);
}
