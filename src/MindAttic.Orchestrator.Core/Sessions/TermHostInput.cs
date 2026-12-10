using System.IO.Pipes;
using System.Text;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Platform.Ipc;

namespace MindAttic.Orchestrator.Sessions;

/// <summary>
/// Types into a claude.exe pane hosted by TermHost (M.ORCH-T3324), whose pipe speaks <see cref="TermProtocol"/>'s frames rather
/// than the Launcher host's raw text pipe: <see cref="TermSendKeys"/> does the attach, paste and Enter; text without Enter
/// (an Escape, <c>--no-submit</c>) attaches the same way and writes the keys alone.
/// </summary>
internal static class TermHostInput
{
    /// <summary>Types <paramref name="text"/> into the session behind <paramref name="pipeName"/>; <paramref name="submit"/> presses
    /// Enter after it. False when the host can't be reached or the CLI has exited.</summary>
    public static async Task<bool> SendAsync(string pipeName, string text, bool submit, CancellationToken ct)
    {
        try
        {
            if (submit)
                await TermSendKeys.SendAsync(c => ConnectAsync(pipeName, CancellationTokenSource.CreateLinkedTokenSource(ct, c).Token), text).ConfigureAwait(false);
            else
                await KeysOnlyAsync(pipeName, text, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            return false;
        }
    }

    private static async Task KeysOnlyAsync(string pipeName, string text, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TermSendKeys.Timeout);
        await using var stream = await ConnectAsync(pipeName, limit.Token).ConfigureAwait(false);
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
