using System.IO.Pipes;
using System.Text;
using MindAttic.SideBar.Term;
using MindAttic.SideBar.Platform.Ipc;

namespace MindAttic.SideBar.Sessions;

/// <summary>
/// Types into a claude.exe pane hosted by CliHost (M.ORCH-T3324), whose pipe speaks <see cref="TermProtocol"/>'s frames rather
/// than the Launcher host's raw text pipe: <see cref="TermSendKeys"/> does the attach, paste and Enter; text without Enter
/// (an Escape, <c>--no-submit</c>) attaches the same way and writes the keys alone.
/// </summary>
public static class CliHostInput
{
    /// <summary>Types <paramref name="text"/> into the session behind <paramref name="pipeName"/>; <paramref name="submit"/> presses
    /// Enter after it. False when the host can't be reached or the CLI has exited.</summary>
    public static Task<bool> SendAsync(string pipeName, string text, bool submit, CancellationToken ct) =>
        SendAsync(c => ConnectAsync(pipeName, c), text, submit, ct);

    /// <summary>The same over the host's stream as <paramref name="connect"/> opens it.</summary>
    public static async Task<bool> SendAsync(Func<CancellationToken, Task<Stream>> connect, string text, bool submit, CancellationToken ct)
    {
        try
        {
            if (submit)
                await TermSendKeys.SendAsync(c => ConnectLinkedAsync(connect, ct, c), text).ConfigureAwait(false);
            else
                await KeysOnlyAsync(connect, text, ct).ConfigureAwait(false);
            return true;
        }
        // A pipe failure is false even when the caller has given up meanwhile; only the caller's own cancel is let through.
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException
                                   || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return false;
        }
    }

    private static async Task KeysOnlyAsync(Func<CancellationToken, Task<Stream>> connect, string text, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TermSendKeys.Timeout);
        await using var stream = await connect(limit.Token).ConfigureAwait(false);
        await stream.WriteAsync(TermProtocol.Frame(TermFrameKind.Hello,
            TermProtocol.Hello(TermProtocol.MultiViewer, 0, 0, interactive: true, TermSendKeys.ViewerId)), limit.Token).ConfigureAwait(false);
        while (true)
        {
            var (kind, payload) = await TermProtocol.ReadFrameAsync(stream, limit.Token).ConfigureAwait(false);
            if (kind == TermFrameKind.Exit) throw new IOException($"That CLI has already exited (code {TermProtocol.ReadExit(payload)}).");
            if (kind == TermFrameKind.Live) break;
        }
        await stream.WriteAsync(TermProtocol.Frame(TermFrameKind.Input, Encoding.UTF8.GetBytes(text)), limit.Token).ConfigureAwait(false);
    }

    /// <summary>Connects under both tokens; the linked source only lives as long as the connect.</summary>
    private static async Task<Stream> ConnectLinkedAsync(Func<CancellationToken, Task<Stream>> connect, CancellationToken ct, CancellationToken connecting)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, connecting);
        return await connect(linked.Token).ConfigureAwait(false);
    }

    private static async Task<Stream> ConnectAsync(string pipeName, CancellationToken ct)
    {
        var pipe = new NamedPipeClientStream(".", IpcPipes.Name(pipeName), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(ct).ConfigureAwait(false);
            return pipe;
        }
        catch
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
