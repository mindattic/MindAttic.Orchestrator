using System.Net;
using MindAttic.Orchestrator.Mesh.Transport;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>A punch nobody answers ends at its timeout whatever its socket does with the token (M.ORCH-T4312).</summary>
public sealed class HolePunchTimeoutTests
{
    private static readonly IPEndPoint Peer = new(IPAddress.Parse("203.0.113.9"), 7448);

    [Test, CancelAfter(30_000)]
    public async Task A_punch_nobody_answers_ends_at_its_timeout_when_the_send_ignores_the_token()
    {
        using var socket = new DeafSocket();
        var heard = await HolePunch.RunAsync(socket, "s1", [Peer], DateTimeOffset.UtcNow, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(300));
        Assert.That(heard, Is.Null);
        var sent = socket.Sent;
        await Task.Delay(200);
        Assert.That(socket.Sent, Is.EqualTo(sent), "nothing is sent once it has ended");
        Assert.That(sent, Is.LessThan(200), "a probe every interval, not one after another");
    }

    [Test, CancelAfter(30_000)]
    public async Task A_punch_with_no_target_ends_at_its_timeout()
    {
        using var socket = new DeafSocket();
        Assert.That(await HolePunch.RunAsync(socket, "s1", [], DateTimeOffset.UtcNow, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(300)), Is.Null);
    }

    /// <summary>Hears nothing, and sends without looking at the token.</summary>
    private sealed class DeafSocket : IPunchSocket
    {
        private int sent;

        public int Sent => Volatile.Read(ref sent);
        public IPEndPoint LocalEndPoint { get; } = new(IPAddress.Loopback, 7448);

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint to, CancellationToken cancel)
        {
            Interlocked.Increment(ref sent);
            return ValueTask.CompletedTask;
        }

        public async ValueTask<(byte[] Datagram, IPEndPoint From)> ReceiveAsync(CancellationToken cancel)
        {
            await Task.Delay(Timeout.Infinite, cancel);
            throw new OperationCanceledException(cancel);
        }

        public void Dispose() { }
    }
}
