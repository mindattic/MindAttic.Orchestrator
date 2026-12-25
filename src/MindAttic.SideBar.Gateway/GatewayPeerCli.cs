using System.Net.WebSockets;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Term;
using MindAttic.SideBar.Ui.Dashboard;

namespace MindAttic.SideBar.Gateway;

/// <summary>
/// A sidebar's peek at another machine's CLI, its Yes or No and its quick reply (M.ORCH-T5480), over the mesh link's rpc channel.
/// <c>POST /mesh/peers/{machine}/cli/{call}</c> on the asking machine's gateway (loopback, the owner's own token) carries the
/// call; the CLI's machine answers it here, as a mesh peer's own stream would be let: only a session it shares with peers, masked
/// as that is, nothing while it's paused, and keys only with interact access. An answer or a reply names
/// the question or state it was written for, and is typed only while this node's own reading of the CLI still finds that
/// (<see cref="CliAnswer"/>, M.ORCH-T5571).
/// </summary>
internal static class GatewayPeerCli
{
    /// <summary>The loopback route: <c>peek</c>, <c>answer</c> or <c>reply</c>, its body the call's params.</summary>
    public const string Route = "/mesh/peers/{machine}/cli/{call}";

    /// <summary>The params of an answer or reply: the question it is for, the state a reply was written for, and how many milliseconds
    /// it may still take, after which it is never typed.</summary>
    public const string PromptId = "promptId", State = "state", Within = "withinMs";

    /// <summary>The rpc method <see cref="Route"/>'s <paramref name="call"/> asks; null when it names none.</summary>
    public static string? Method(string call) => call switch
    {
        "peek" => PeerRpc.CliPeek,
        "answer" => PeerRpc.CliAnswer,
        "reply" => PeerRpc.CliReply,
        _ => null,
    };

    /// <summary>The route's caller on a node enrolled in the mesh: the machine, the rpc method and its params, to whether the roster
    /// names the machine and its answer. Tried again (<see cref="SessionTimings.PeerCliTries"/>) while the link's one rpc channel is
    /// taken: refused, it never reached the peer. What the call may still take (<see cref="Within"/>) shrinks by the time spent here.</summary>
    public static Func<string, string, JsonNode, CancellationToken, Task<(bool Known, JsonNode? Result)>> For(PeerConnectionManager manager)
    {
        var roster = new RosterStore(RosterStore.DefaultFile);
        return async (machine, method, args, cancel) =>
        {
            var started = System.Diagnostics.Stopwatch.StartNew();
            var within = Number(args, Within);
            for (var tries = 1; ; tries++)
            {
                var asked = args.DeepClone();
                if (within is { } ms) asked[Within] = Math.Max(0, ms - started.ElapsedMilliseconds);
                try { return await GatewayPeerRpc.CallAsync(manager, () => roster.Roster, machine, method, asked, cancel).ConfigureAwait(false); }
                catch (ChannelRefusedException) when (tries < SessionTimings.PeerCliTries) { await Task.Delay(SessionTimings.PeerCliRetry * tries, cancel).ConfigureAwait(false); }
            }
        };
    }

    /// <summary>This node's answer to peer <paramref name="machine"/>'s <paramref name="method"/>: <c>{ lines }</c>, <c>{ sent }</c>,
    /// <c>{ error }</c> saying why nothing was typed, or <c>{ unknown }</c> why it can't tell. What was typed is audited by its length, never logged.</summary>
    public static Task<JsonNode?> AnswerAsync(GatewayServices g, string machine, string method, JsonNode? args, CancellationToken cancel) =>
        AnswerAsync(g, new GatewayPrincipal(g.Options.Owner, GatewayScopes.Peer, DateTime.MaxValue, machine), machine, method, args, cancel);

    /// <summary>This node's answer over a link with a kept node on it (M.ORCH-T5004): a peek at a CLI its <c>member-node</c> scope may
    /// watch. An answer or a reply is typed as this machine's own viewer, past the keyboard gap, so those are refused.</summary>
    public static Task<JsonNode?> MemberAsync(GatewayServices g, string machine, string method, JsonNode? args, CancellationToken cancel) =>
        method == PeerRpc.CliPeek && g.MemberNodes?.Principal(machine) is { } who ? AnswerAsync(g, who, machine, method, args, cancel)
            : Task.FromResult<JsonNode?>(Failed("it doesn't take that from this machine"));

    private static async Task<JsonNode?> AnswerAsync(GatewayServices g, GatewayPrincipal who, string machine, string method, JsonNode? args, CancellationToken cancel)
    {
        var id = Text(args, "id");
        var session = string.IsNullOrWhiteSpace(id) ? null : g.Sessions.Get(id);
        var broadcast = g.Broadcast.Current;
        var access = session is null || !broadcast.IsSharedWith(session.Id, who.Scope == GatewayScopes.Peer) ? GatewayAccess.None
            : GatewayApp.AccessOf(g, who, session, null).Access;
        // Not found, not shared and not allowed look the same, as for a stream.
        if (session is null || access == GatewayAccess.None || session.Exited) return Failed("it has no such CLI");
        if (broadcast.IsPaused(session.Id)) return Failed("sharing it is paused there");
        try
        {
            if (method == PeerRpc.CliPeek)
            {
                if (broadcast.HistoryFenced(session.Id, session.StartedUtc)) return Lines([FencedPeek]);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                limit.CancelAfter(TermSendKeys.Timeout);
                await using var pipe = await g.Pipes.ConnectAsync(session, limit.Token).ConfigureAwait(false);
                var screen = await TermScreenText.RequestAsync(pipe, TermProtocol.LogSafeId(TermProtocol.ViewerIdOn($"peek-{Environment.ProcessId}")), limit.Token).ConfigureAwait(false);
                IReadOnlyList<string> lines = screen?.Lines ?? [];
                // Paused while its screen was read.
                broadcast = g.Broadcast.Current;
                if (broadcast.IsPaused(session.Id) || broadcast.HistoryFenced(session.Id, session.StartedUtc)) return Failed("sharing it is paused there");
                // The whole screen before it is cut, so a secret that starts above the cut is still known for one.
                if (broadcast.IsMasked(session.Id)) lines = g.Secrets.MaskScreen(lines);
                return Lines(CliWindows.PeekLines(lines, CliWindows.PeekLineCount));
            }
            if (access < GatewayAccess.Interact) return Failed("this machine may only watch it");
            var reply = method == PeerRpc.CliReply;
            var text = Text(args, "text") ?? "";
            var yes = false;
            if (reply)
            {
                if (CliWindows.ReplyProblems(session.Id, text) is [var problem, ..]) return Failed(problem);
                text = CliWindows.ReplyText(text);
            }
            else if (args?["yes"] is JsonValue v && v.TryGetValue<bool>(out yes)) text = CliWindows.AnswerKeys(yes);
            else return Failed("yes or no is needed");
            var within = Number(args, Within) is { } ms && ms < TermSendKeys.Timeout.TotalMilliseconds ? TimeSpan.FromMilliseconds(Math.Max(0, ms)) : TermSendKeys.Timeout;
            var sent = await new CliAnswer(session.Id, c => g.Pipes.ConnectAsync(session, c), () => g.ReadActivity().GetValueOrDefault(session.Id), g.ReadTurn, g.AnsweredDirectory)
                .SendAsync(new CliKeys(reply, yes, text, Text(args, State), Text(args, PromptId)), within, cancel).ConfigureAwait(false);
            g.Log.Write($"{(reply ? "reply" : "answer")} to {session.Id} by peer {TermProtocol.Sanitize(machine)}: {(sent.Outcome == KeysOutcome.Sent ? "typed" : sent.Why)}");
            if (sent.Outcome == KeysOutcome.NotSent) return Failed(sent.Why!);
            GatewayApp.AuditPeerInput(g, session.Id, "mesh:" + machine, System.Text.Encoding.UTF8.GetByteCount(text), reply ? "quick reply" : "answer");
            if (sent.Outcome == KeysOutcome.Unknown) return new JsonObject { ["unknown"] = sent.Why };
            return new JsonObject { ["sent"] = true };
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or InvalidDataException or WebSocketException
                                   || (ex is OperationCanceledException && !cancel.IsCancellationRequested))
        {
            return Failed("its host couldn't be reached");
        }
    }

    /// <summary>A peek's one line once the session's sharing was paused: its screen may still show what was withheld, as an attach's
    /// history would (<see cref="TermBroadcastSettings.HistoryFenced"/>).</summary>
    internal const string FencedPeek = "[screen hidden: this session's broadcast was paused before; open its window to see new output]";

    private static JsonObject Lines(IReadOnlyList<string> lines) => new() { ["lines"] = new JsonArray([.. lines.Select(l => (JsonNode)JsonValue.Create(l)!)]) };

    private static string? Text(JsonNode? args, string name) =>
        args is JsonObject o && o[name] is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;

    private static double? Number(JsonNode? args, string name) =>
        args is JsonObject o && o[name] is JsonValue v && v.TryGetValue<double>(out var number) ? number : null;

    private static JsonObject Failed(string why) => new() { ["error"] = why };
}
