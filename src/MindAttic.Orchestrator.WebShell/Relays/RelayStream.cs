using System.Threading.Channels;
using MindAttic.Components.WebView2.Host;

namespace MindAttic.Orchestrator.WebShell.Relays;

/// <summary>
/// Carries one relay connection's frames to the page over a kit stream, in order. The relay calls <see cref="Post"/> and
/// <see cref="Closed"/> from its reader; the pump sends each frame once the stream's window has room and then tells the
/// relay how much the page has taken, so a page that stops reading backs up into the relay, which stops reading UiHost.
/// </summary>
internal sealed class RelayStream
{
    private readonly Channel<(object Frame, long Weight)> _frames =
        Channel.CreateUnbounded<(object, long)>(new UnboundedChannelOptions { SingleReader = true });

    private object? _end;

    /// <summary>A frame for the page, counted as <paramref name="weight"/> in the relay's units (frames or bytes).</summary>
    public void Post(object frame, long weight) => _frames.Writer.TryWrite((frame, weight));

    /// <summary>The connection ended: the stream's last frame is <c>{ closed: [code, reason] }</c>.</summary>
    public void Closed(int code, string reason)
    {
        _end = new { closed = new object[] { code, reason } };
        _frames.Writer.TryComplete();
    }

    /// <summary>Sends the frames until the connection ends or the page cancels; <paramref name="taken"/> gets the running total.</summary>
    public async Task PumpAsync(WebShellStream stream, Action<long> taken)
    {
        long total = 0;
        try
        {
            await foreach (var (frame, weight) in _frames.Reader.ReadAllAsync(stream.Over).ConfigureAwait(false))
            {
                await stream.SendAsync(frame).ConfigureAwait(false);
                total += weight;
                taken(total);
            }
        }
        catch (OperationCanceledException) when (stream.Over.IsCancellationRequested)
        {
            return;
        }
        stream.End(_end);
    }
}
