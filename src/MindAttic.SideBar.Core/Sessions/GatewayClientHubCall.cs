using System.Text.Json.Nodes;
using MindAttic.SideBar.Mesh;

namespace MindAttic.SideBar.Sessions;

public sealed partial class GatewayClient
{
    /// <summary>The client of this machine's own gateway that <see cref="HubCallAsync"/> keeps, so calls share a connection and a
    /// minted token, and the address and certificate it was made for.</summary>
    private static volatile Tuple<string, GatewayClient>? hubGateway;

    /// <summary>Posts <paramref name="call"/> to <c>/mesh/hub-call</c> on this machine's own gateway (M.ORCH-T5603): the status and
    /// body, or -1 and why it couldn't be asked.</summary>
    internal static async Task<(int Status, string Body)> HubCallAsync(JsonObject call, CancellationToken ct)
    {
        if (Term.TermGateway.Running() is not { } running) return (-1, "it isn't running");
        var at = $"{running.Port} {running.CertSha256}";
        var kept = hubGateway;
        if (kept?.Item1 != at)
        {
            if (LocalRemote() is not { } remote) return (-1, "it isn't running");
            hubGateway = kept = Tuple.Create(at, new GatewayClient(remote));
        }
        var answer = await kept.Item2.SendRawAsync(HttpMethod.Post, HubGatewayCall.Route, call, ct).ConfigureAwait(false);
        // A token its gateway no longer takes (its signing key was replaced) isn't used again.
        if (answer.Item1 == 401 && ReferenceEquals(hubGateway, kept)) hubGateway = null;
        return answer;
    }
}
