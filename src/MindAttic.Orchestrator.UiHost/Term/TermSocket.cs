using System.Net.WebSockets;
using System.Text;
using MindAttic.Components.Electron.Host;
using MindAttic.Orchestrator.Flow;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.Tabs;

namespace MindAttic.Orchestrator.UiHost.Term;

/// <summary>Opens the frame stream of TermHost session <c>sessionId</c>; throws when it can't be reached. UiHost's is
/// <see cref="TermSocket.ConnectSessionAsync"/>; register another as a singleton to attach elsewhere (tests).</summary>
public delegate Task<Stream> TermConnect(string sessionId, CancellationToken ct);

/// <summary>
/// UiHost's <c>/term</c> WebSocket (M.ORCH-T3692, docs/electron/protocol.md section 6): the first text frame is a
/// <see cref="TermAttachRequest"/>, checked against the same launch token <c>/ui</c>'s <c>session.hello</c> proves; then the
/// socket is attached to the session through <see cref="TermAttach"/>: this machine's TermHost pipe, or, for a tab that is
/// another mesh machine's CLI (M.ORCH-T4128), that machine's gateway (<see cref="PeerTabStream"/>), attached again when its
/// stream drops while the tab keeps attaching (M.ORCH-T4211). Refusals close with the kit's codes (4400 bad first
/// frame, 4401 token, 4408 no first frame within the hello timeout) or 4404 when the session can't be reached.
/// </summary>
public static class TermSocket
{
    /// <summary>The WebSocket path a terminal page attaches through.</summary>
    public const string Path = "/term";

    /// <summary>The session can't be reached: no live host serves it.</summary>
    public const int NoSessionCode = 4404;

    /// <summary>How long reaching the session's pipe may take, as <c>RelayConnection.ConnectPipeAsync</c>; a peer machine's
    /// tab takes <see cref="PeerTabStream.ConnectTimeout"/> instead.</summary>
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);

    /// <summary>This node in a Flow id (docs/electron/flow.md section 1): its mesh NodeId, the machine's name outside a mesh.</summary>
    private static readonly Lazy<string> node = new(() => HostInfoService.LocalNodeId() is { Length: > 0 } id ? id : Environment.MachineName);

    /// <summary>Maps <see cref="Path"/>; call after <c>MapElectronHost</c>, which turns WebSockets on.</summary>
    public static WebApplication MapTermSocket(this WebApplication app)
    {
        app.Map(Path, HandleAsync);
        return app;
    }

    /// <summary>The pipe of session <paramref name="sessionId"/> on this machine: its registry record's, else the name its id
    /// gives, as the dashboard's viewers find it.</summary>
    public static Task<Stream> ConnectSessionAsync(string sessionId, CancellationToken ct)
    {
        var pipe = TermSessions.Get(sessionId)?.Pipe is { Length: > 0 } recorded ? recorded : TermProtocol.PipeName(sessionId);
        return TermSendKeys.ConnectPipeAsync(pipe, ct);
    }

    private static async Task HandleAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        var services = context.RequestServices;
        var options = services.GetRequiredService<ElectronHostOptions>();
        var token = services.GetRequiredService<LaunchToken>();
        var connect = services.GetService<TermConnect>() ?? ConnectSessionAsync;
        var log = OrchestratorLog.For(UiHostOptions.Component);
        var ct = context.RequestAborted;

        using var socket = await context.WebSockets.AcceptWebSocketAsync(new WebSocketAcceptContext
        {
            KeepAliveInterval = options.KeepAliveInterval,
            KeepAliveTimeout = options.KeepAliveTimeout,
        });

        TermAttachRequest? request;
        var helloBytes = 0;
        using (var hello = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            hello.CancelAfter(options.HelloTimeout);
            var buffer = new byte[TermAttach.MaxMessageBytes];
            try
            {
                var (type, count) = await ReceiveAsync(socket, buffer, hello.Token);
                if (type == WebSocketMessageType.Close) return;
                helloBytes = count;
                request = type == WebSocketMessageType.Text ? TermAttachRequest.Parse(Encoding.UTF8.GetString(buffer, 0, count)) : null;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                await CloseAsync(socket, HostCloseCodes.HelloTimeout, "hello timeout");
                return;
            }
            catch (TooBigException)
            {
                request = null;
            }
        }

        if (request is null)
        {
            await CloseAsync(socket, HostCloseCodes.BadHello, "expected {token, sessionId, cols, rows}");
            return;
        }
        if (!token.Verify(request.Token))
        {
            log.Warning("A terminal socket was refused: wrong or missing token");
            await CloseAsync(socket, HostCloseCodes.Unauthorized, "unauthorized");
            return;
        }

        Stream host;
        PeerTabStream.Opened? opened = null;
        var model = services.GetService<DashboardModel>();
        var peerConnect = services.GetService<Func<PeerTabStream.Target, CancellationToken, Task<PeerTabStream.Opened>>>();
        try
        {
            using var connecting = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connecting.CancelAfter((model is null ? null : PeerTabStream.ConnectTimeout(model, request.SessionId)) ?? ConnectTimeout);
            // Another mesh machine's CLI opened as a tab here streams through that machine's gateway (M.ORCH-T4128).
            if (model is not null) opened = await PeerTabStream.ConnectAsync(model, request.SessionId, connecting.Token, peerConnect);
            host = opened?.Stream ?? await connect(request.SessionId, connecting.Token);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException)
        {
            log.Information("A terminal socket found no session {Session:l}: {Reason:l}", TermProtocol.LogSafeId(request.SessionId), ex.Message);
            await CloseAsync(socket, NoSessionCode, "no such session");
            return;
        }

        // One edge pair per attach (M.ORCH-T3928): the page's socket and the session's pipe, gone with the attach. A peer's
        // session is named on its own machine, as this machine's remote names it (MeshHttpFlow does the same).
        var flow = services.GetService<FlowRegistry>() ?? FlowRegistry.Process;
        var attach = Guid.NewGuid().ToString("N")[..8];
        var uiHost = $"p:{node.Value}:uihost";
        var pageEdge = FlowEdgeId.Of("term", $"p:{node.Value}:renderer", uiHost, $"{request.SessionId}:{attach}");
        var pipeEdge = FlowEdgeId.Of("term-pipe", uiHost, $"p:{opened?.Node ?? node.Value}:term:{opened?.SessionId ?? request.SessionId}", attach);
        var peer = opened?.Owner;
        try
        {
            log.Information("A terminal socket attached to session {Session:l}", TermProtocol.LogSafeId(request.SessionId));
            var page = flow.Counter(pageEdge);
            page.Received(helloBytes);
            var attached = new TermAttach(socket, host, page, flow.Counter(pipeEdge))
            {
                Watch = opened?.Watch == true,
                Peer = opened?.Node,
                PendingInputMaxBytes = opened is null ? 0 : model!.Store.LoadSettings().MirrorPendingInputMaxBytes,
                // A peer's stream that dropped is opened again while its tab keeps attaching; the one before is let go first.
                Reattach = opened is null ? null : async c =>
                {
                    if (await PeerTabStream.ReattachAsync(model!, request.SessionId, c, peerConnect) is not { } next) return null;
                    await host.DisposeAsync();
                    peer?.Dispose();
                    (host, peer) = (next.Stream, next.Owner);
                    log.Information("A terminal socket attached to session {Session:l} again", TermProtocol.LogSafeId(request.SessionId));
                    return (next.Stream, next.Watch);
                },
            };
            try { await attached.RunAsync(request.Cols, request.Rows, ct); }
            finally
            {
                flow.Remove(pageEdge);
                flow.Remove(pipeEdge);
            }
        }
        finally
        {
            await host.DisposeAsync();
            peer?.Dispose();
        }
    }

    /// <summary>One whole message into <paramref name="buffer"/>: its type and length. Throws <see cref="TooBigException"/>
    /// for a message longer than the buffer.</summary>
    internal static async Task<(WebSocketMessageType Type, int Count)> ReceiveAsync(WebSocket socket, byte[] buffer, CancellationToken ct)
    {
        var count = 0;
        while (true)
        {
            if (count == buffer.Length) throw new TooBigException();
            var received = await socket.ReceiveAsync(buffer.AsMemory(count), ct).ConfigureAwait(false);
            if (received.MessageType == WebSocketMessageType.Close) return (WebSocketMessageType.Close, 0);
            count += received.Count;
            if (received.EndOfMessage) return (received.MessageType, count);
        }
    }

    private static async Task CloseAsync(WebSocket socket, int code, string reason)
    {
        try { await socket.CloseOutputAsync((WebSocketCloseStatus)code, reason, CancellationToken.None); }
        catch (Exception ex) when (ex is WebSocketException or IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    /// <summary>A message from the page was over <see cref="TermAttach.MaxMessageBytes"/>.</summary>
    internal sealed class TooBigException() : Exception("The message is over the terminal socket's limit.");
}
