using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using MindAttic.Components.WebView2.Host;
using MindAttic.Orchestrator.Client.WebRelay;
using MindAttic.Orchestrator.WebShell.Native;
using MindAttic.Orchestrator.WebShell.Relays;

namespace MindAttic.Orchestrator.WebShell;

/// <summary>What a WebView2 host of the shared renderer supplies besides its CoreWebView2 and window.</summary>
public sealed class OrchestratorWebShellOptions
{
    /// <summary>The UiHost the page's relays connect to; the token stays with it and never reaches the page.</summary>
    public required RelayHost RelayHost { get; init; }

    /// <summary>The host's name in the window title ("WPF" or "MAUI"), as Tauri's entry passes "Tauri"; the page asks <c>app:platform</c>.</summary>
    public required string Platform { get; init; }

    /// <summary>The assembly whose vN and configuration About shows (app_build); the entry assembly when not given.</summary>
    public Assembly? BuildAssembly { get; init; }

    /// <summary>Shows hostStats.daemonRunning on the host's tray (tray_daemon); a host with no tray leaves it out.</summary>
    public Action<bool?>? TrayDaemon { get; init; }
}

/// <summary>
/// The Orchestrator's own verbs and streams on the kit's WebView2 host (M.ORCH-T4587), for the WPF shell and the MAUI app:
/// what the Tauri app answers in src-tauri\src\relay.rs, term.rs and native.rs, so the renderer's native layer works the
/// same. The page reaches each as an app verb (<c>invokeApp(name, args)</c>) or app stream (<c>openStream(name, args)</c>):
/// <list type="bullet">
/// <item>stream <c>bridge</c>: UiHost's socket through the Client's <see cref="BridgeRelay"/>, which adds the token to the
/// page's hello. Frames <c>{ opened: id }</c> first, then <c>{ text }</c>, and last <c>{ closed: [code, reason] }</c>; the page
/// sends with <c>bridge_send { id, text }</c> and closes with <c>bridge_close { id, code?, reason? }</c>. The stream's own
/// acknowledgements are the relay's, so there is no bridge_ack.</item>
/// <item>stream <c>chat</c>: ChatHost's socket through a second <see cref="BridgeRelay"/> over <see cref="ChatHostFinder"/>,
/// which finds or starts ChatHost and adds its token to the hello (M.ORCH-T4719); the same frames as <c>bridge</c>, sent with
/// <c>chat_send</c> and closed with <c>chat_close</c>.</item>
/// <item>stream <c>term</c> with <c>{ name, params }</c>: a <c>/term</c> stream through <see cref="TermRelay"/>. Frames
/// <c>{ opened: id }</c>, then <c>{ bytes }</c> (output in base64) or <c>{ text }</c>, and last <c>{ closed: [code, reason] }</c>;
/// the page sends <c>term_input { id, bytes }</c> (base64), <c>term_send { id, text }</c> and <c>term_close { id }</c>.</item>
/// <item><c>native_capabilities</c>, <c>carry_out { instruction }</c>, <c>window_handle</c>, <c>capture_window</c> (a PNG in
/// base64), <c>open_admin_shell { exe, root }</c>, <c>app_build</c>, <c>platform</c> and, with a tray, <c>tray_daemon
/// { daemonRunning }</c>. carry_out and open_admin_shell answer why they couldn't, or null, as native.rs does.</item>
/// <item><c>dropped_paths { nonce }</c>: the local paths of the files the page posted with <c>{ orchestratorDrop: nonce }</c>
/// (<see cref="Native.DroppedPaths"/>).</item>
/// </list>
/// Cancelling a stream, which the kit does when the page navigates, closes its connection.
/// </summary>
public static class OrchestratorWebShell
{
    public const string BridgeStream = "bridge";
    public const string ChatStream = "chat";
    public const string TermStream = "term";
    public const string PeerChatStream = PeerChatRelay.StreamName;

    private const string NoSuchConnection = "That connection is not open.";

    /// <summary>
    /// Registers the verbs and streams on <paramref name="host"/>, on the UI thread it was attached on. Dispose the result
    /// when the window goes, to drop the relays' connections.
    /// </summary>
    public static IDisposable Register(WebShellHost host, CoreWebView2 core, IWebShellWindow window, OrchestratorWebShellOptions options)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(options);

        var bridge = new BridgeRelay(options.RelayHost);
        var chat = new BridgeRelay(new ChatHostFinder());
        var term = new TermRelay(options.RelayHost);
        var peerChat = new PeerChatRelay(options.RelayHost);
        RegisterBridge(host, BridgeStream, bridge);
        RegisterBridge(host, ChatStream, chat);
        RegisterTerm(host, term);
        RegisterPeerChat(host, peerChat);

        var platform = options.Platform;
        var build = AppBuild.Of(options.BuildAssembly ?? Assembly.GetEntryAssembly() ?? typeof(OrchestratorWebShell).Assembly);
        var tray = options.TrayDaemon is { } show ? new TrayDaemon(show) : null;

        host.Register("native_capabilities", _ => new
        {
            hostInstructions = true,
            desktopPin = true,
            timelapse = true,
            adminShell = true,
            trayDaemon = tray is not null,
            appBuild = true,
            droppedPaths = true,
        });
        host.Register("platform", _ => platform);
        host.Register("carry_out", args => HostInstructions.CarryOut(Args.Member(args, "instruction"), platform));
        host.Register("open_admin_shell", AdminShell.Open);
        host.Register("window_handle", _ => window.Handle == 0 ? null : ((ulong)window.Handle).ToString(System.Globalization.CultureInfo.InvariantCulture));
        host.Register("capture_window", (_, cancel) => WindowCapture.CaptureAsync(core, cancel));
        host.Register("app_build", _ => build);
        if (tray is not null) host.Register("tray_daemon", tray.Set);

        // As in Electron: the page reads the clipboard without a prompt (Shift+Insert in a terminal, an image pasted into a
        // prompt), and the zoom moves only by the page's own Ctrl+=, Ctrl+- and Ctrl+0, not by Ctrl+wheel or a pinch.
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.IsPinchZoomEnabled = false;
        var origin = host.AppOrigin;
        void GrantClipboardRead(object? sender, CoreWebView2PermissionRequestedEventArgs e)
        {
            if (e.PermissionKind == CoreWebView2PermissionKind.ClipboardRead
                && Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri)
                && uri.Scheme == origin.Scheme
                && string.Equals(uri.Authority, origin.Authority, StringComparison.OrdinalIgnoreCase))
                e.State = CoreWebView2PermissionState.Allow;
        }
        core.PermissionRequested += GrantClipboardRead;

        // A file dropped on a terminal types its path, as in Electron (M.ORCH-T4607): only the host sees a dropped file's path.
        var drops = new DroppedPaths(origin);
        core.WebMessageReceived += drops.OnWebMessage;
        host.Register("dropped_paths", drops.TakeAsync);

        return new Registration(bridge, chat, term, peerChat, () =>
        {
            core.PermissionRequested -= GrantClipboardRead;
            core.WebMessageReceived -= drops.OnWebMessage;
        });
    }

    private static void RegisterBridge(WebShellHost host, string name, BridgeRelay bridge)
    {
        host.RegisterStream(name, async stream =>
        {
            var pump = new RelayStream();
            var id = await Opened(() => bridge.OpenAsync(text => pump.Post(new { text }, 1), pump.Closed, stream.Over)).ConfigureAwait(false);
            using var cancelled = stream.Over.Register(() => bridge.Close(id));
            await stream.SendAsync(new { opened = id }).ConfigureAwait(false);
            await pump.PumpAsync(stream, taken => bridge.Ack(id, taken)).ConfigureAwait(false);
        });
        host.Register(name + "_send", args =>
        {
            bridge.Send(IdOf(args), Args.Text(args, "text") ?? throw new WebShellRefusal("A frame needs its text."));
            return null;
        });
        host.Register(name + "_close", args =>
        {
            bridge.Close(IdOf(args), Args.Int(args, "code"), Args.Text(args, "reason"));
            return null;
        });
    }

    private static void RegisterTerm(WebShellHost host, TermRelay term)
    {
        host.RegisterStream(TermStream, async stream =>
        {
            var pump = new RelayStream();
            var name = Args.Text(stream.Args, "name") ?? "";
            var parameters = Args.Member(stream.Args, "params") ?? default;
            var id = await Opened(() => term.OpenAsync(name, parameters,
                output => pump.Post(new { bytes = Convert.ToBase64String(output.Span) }, output.Length),
                text => pump.Post(new { text }, Encoding.UTF8.GetByteCount(text)),
                pump.Closed, stream.Over)).ConfigureAwait(false);
            using var cancelled = stream.Over.Register(() => term.Close(id));
            await stream.SendAsync(new { opened = id }).ConfigureAwait(false);
            await pump.PumpAsync(stream, taken => term.Ack(id, taken)).ConfigureAwait(false);
        });
        host.Register("term_input", args =>
        {
            var id = IdOf(args);
            var text = Args.Text(args, "bytes") ?? throw new WebShellRefusal("Input needs its bytes in base64.");
            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(text);
            }
            catch (FormatException)
            {
                throw new WebShellRefusal("Input needs its bytes in base64.");
            }
            term.Input(id, bytes);
            return null;
        });
        host.Register("term_send", args =>
        {
            term.Send(IdOf(args), Args.Text(args, "text") ?? throw new WebShellRefusal("A message needs its text."));
            return null;
        });
        host.Register("term_close", args =>
        {
            term.Close(IdOf(args));
            return null;
        });
    }

    private static void RegisterPeerChat(WebShellHost host, PeerChatRelay peerChat)
    {
        host.RegisterStream(PeerChatStream, async stream =>
        {
            var pump = new RelayStream();
            var id = await Opened(() => peerChat.OpenAsync(stream.Args ?? default, text => pump.Post(new { text }, 1), pump.Closed, stream.Over)).ConfigureAwait(false);
            using var cancelled = stream.Over.Register(() => peerChat.Close(id));
            await stream.SendAsync(new { opened = id }).ConfigureAwait(false);
            await pump.PumpAsync(stream, taken => peerChat.Ack(id, taken)).ConfigureAwait(false);
        });
        host.Register("peer_chat_send", args =>
        {
            peerChat.Send(IdOf(args), Args.Text(args, "text") ?? throw new WebShellRefusal("A frame needs its text."));
            return null;
        });
        host.Register("peer_chat_close", args =>
        {
            peerChat.Close(IdOf(args));
            return null;
        });
    }

    /// <summary>The relay's id once it opened; why it couldn't, as the stream's refusal.</summary>
    private static async Task<int> Opened(Func<Task<int>> open)
    {
        try
        {
            return await open().ConfigureAwait(false);
        }
        catch (RelayException e)
        {
            throw new WebShellRefusal(e.Message);
        }
    }

    private static int IdOf(JsonElement? args) => Args.Int(args, "id") ?? throw new WebShellRefusal(NoSuchConnection);

    private sealed class Registration(BridgeRelay bridge, BridgeRelay chat, TermRelay term, PeerChatRelay peerChat, Action detach) : IDisposable
    {
        public void Dispose()
        {
            bridge.Dispose();
            chat.Dispose();
            term.Dispose();
            peerChat.Dispose();
            try { detach(); }
            catch (InvalidOperationException) { /* The CoreWebView2 is gone with its window. */ }
            catch (System.Runtime.InteropServices.COMException) { /* Same, reported by the runtime. */ }
        }
    }
}
