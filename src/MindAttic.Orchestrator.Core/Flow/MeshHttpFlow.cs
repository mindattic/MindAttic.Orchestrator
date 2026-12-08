using System.Diagnostics;
using System.Net.Sockets;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Status;

namespace MindAttic.Orchestrator.Flow;

/// <summary>
/// A process's Flow counters for the mesh peers it reaches by HTTP at their gateway address, the Tailscale path, where no
/// <see cref="Mesh.Transport.IPeerLink"/> carries the traffic (M.ORCH-T4119, docs/electron/flow.md section 1): a <c>mesh</c> edge
/// per peer with the path as its sub, <c>mesh:&lt;node&gt;&gt;&lt;peer&gt;:tailscale</c>, the peer named as its remote is, since an
/// HTTP caller knows no NodeId. The process calls <see cref="Use"/> once at startup; a <see cref="Sessions.GatewayClient"/> of a
/// peer then takes that peer's counter once and counts what its connections carry on the wire, TLS and headers included (one
/// message per write or read), with the time each connection took to open as the edge's round trip. A process that never
/// calls <see cref="Use"/> counts nothing and connects as it always did.
/// </summary>
public static class MeshHttpFlow
{
    private sealed record Taken(FlowRegistry Registry, string Node);

    private static Taken? taken;

    /// <summary>The edge from <paramref name="node"/> to the peer its remote names <paramref name="peer"/>.</summary>
    public static FlowEdgeId EdgeOf(string node, string peer) => FlowEdgeId.Of(MeshFlow.LinkKind, node, peer, MeshPaths.Tailscale);

    /// <summary>Counts this process's peer HTTP calls into <paramref name="registry"/> (<see cref="FlowRegistry.Process"/> when
    /// null) from here on, as <paramref name="node"/> (this node, <see cref="AppBusFlow.LocalNode"/>, when null).</summary>
    public static void Use(FlowRegistry? registry = null, string? node = null) =>
        Volatile.Write(ref taken, new(registry ?? FlowRegistry.Process, node ?? AppBusFlow.LocalNode()));

    /// <summary>The counter of the edge to <paramref name="peer"/>; null until <see cref="Use"/>.</summary>
    public static FlowCounter? To(string peer) => Volatile.Read(ref taken) is { } t ? t.Registry.Counter(EdgeOf(t.Node, peer)) : null;

    /// <summary>What a reported edge names as its carrier.</summary>
    public const string Carrier = "https";

    /// <summary>Each peer's Tailscale edge as <see cref="MeshFlow.Report"/> reports a link (M.ORCH-T4229), by peer: its path, the
    /// time its last connection took to open as its round trip (<see cref="FlowCounter.RoundTrip"/>; 0, and not open, before one
    /// did), its counters and no channels. Samples the counters first unless <paramref name="sample"/> is false, for a caller
    /// that just did. Empty until <see cref="Use"/>.</summary>
    public static IReadOnlyList<MeshFlow.Link> Report(bool sample = true)
    {
        if (Volatile.Read(ref taken) is not { } t) return [];
        if (sample) t.Registry.Sample();
        var prefix = EdgeOf(t.Node, "").Value[..^(MeshPaths.Tailscale.Length + 1)];
        var suffix = ":" + MeshPaths.Tailscale;
        return [.. t.Registry.Counters
            .Where(c => c.Id.Value.Length > prefix.Length + suffix.Length && c.Id.Value.StartsWith(prefix, StringComparison.Ordinal) && c.Id.Value.EndsWith(suffix, StringComparison.Ordinal))
            .Select(c => new MeshFlow.Link(c.Id.Value[prefix.Length..^suffix.Length], MeshPaths.Tailscale, Carrier, c.RoundTrip?.TotalMilliseconds ?? 0,
                c.RoundTrip is not null, MeshFlow.Of(c), []))
            .OrderBy(l => l.NodeId, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>A <see cref="SocketsHttpHandler.ConnectCallback"/> that connects as the handler does by default and counts the
    /// connection on <paramref name="counter"/>: a failed connect is an error, the time a good one took is the round trip.</summary>
    public static Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> Connect(FlowCounter counter) => async (context, ct) =>
    {
        var started = Stopwatch.GetTimestamp();
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(context.DnsEndPoint, ct).ConfigureAwait(false);
            counter.ReportRoundTrip(Stopwatch.GetElapsedTime(started));
            return new Counted(new NetworkStream(socket, ownsSocket: true), counter);
        }
        catch
        {
            counter.Failed();
            socket.Dispose();
            throw;
        }
    };

    private sealed class Counted(Stream inner, FlowCounter counter) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(buffer, offset, count);
            if (read > 0) counter.Received(read);
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read > 0) counter.Received(read);
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Write(byte[] buffer, int offset, int count)
        {
            inner.Write(buffer, offset, count);
            counter.Sent(count);
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
            counter.Sent(buffer.Length);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
