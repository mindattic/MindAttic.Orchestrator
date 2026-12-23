using System.Text.Json.Nodes;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Ui.Dashboard;

/// <summary>
/// Another mesh machine's CLI in the sidebar (M.ORCH-T5480, docs/plans/MESH-ELECTRON-LINK.md): its tab id is "gateway/session",
/// its window here is a Windows Terminal window attached over that machine's mesh link (<see cref="FallbackViewers.OpenPeer"/>),
/// and its peek, answers and quick replies go over the link's rpc channel, where its own machine decides whether they may.
/// </summary>
public static partial class CliWindows
{
    /// <summary>Asks <paramref name="peer"/>'s machine for its CLI's last screen lines; none, with why logged, when it can't say.</summary>
    private static async Task<IReadOnlyList<string>> PeerPeekAsync(PeerSession peer, CancellationToken ct)
    {
        var (answer, problem) = await AskPeerAsync(peer, "peek", [], ct).ConfigureAwait(false);
        if (answer?["lines"] is JsonArray lines)
            return PeekLines([.. lines.Select(l => l is JsonValue v && v.TryGetValue<string>(out var text) ? text : "")], PeekLineCount);
        OrchestratorLog.For("Dashboard").Debug("Peek at {Tab:l}: {Why:l}", peer.Address, problem ?? "its answer held no lines");
        return [];
    }

    /// <summary>Sends <paramref name="call"/> (<c>answer</c> or <c>reply</c>) to <paramref name="peer"/>'s machine, which types it only
    /// while its CLI is asking (or, for a reply, idle); whether it was typed.</summary>
    private static async Task<bool> PeerKeysAsync(PeerSession peer, string call, JsonObject args, CancellationToken ct)
    {
        var (answer, problem) = await AskPeerAsync(peer, call, args, ct).ConfigureAwait(false);
        var sent = answer?["sent"] is JsonValue v && v.TryGetValue<bool>(out var ok) && ok;
        var log = OrchestratorLog.For("Dashboard");
        if (sent) log.Information("Keys to CLI {Tab:l}: {What:l} sent over its mesh link", peer.Address, call);
        else log.Warning("Keys to CLI {Tab:l} not sent: {Why:l}", peer.Address, problem ?? "its machine didn't say it typed them");
        return sent;
    }

    private static async Task<(JsonObject? Answer, string? Problem)> AskPeerAsync(PeerSession peer, string call, JsonObject args, CancellationToken ct)
    {
        if (GatewayClient.LocalRemote() is not { } local) return (null, "this machine's gateway isn't running");
        using var client = new GatewayClient(local);
        args["id"] = peer.Id;
        return await client.PeerCliAsync(peer.Machine, call, args, SessionTimings.GatewayConnectTimeout + TermSendKeys.Timeout, ct).ConfigureAwait(false);
    }
}
