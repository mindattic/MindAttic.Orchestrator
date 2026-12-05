using System.Diagnostics;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.TermHost;
using MindAttic.Orchestrator.TermHost.Replay;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>A TermHost stays bounded and ends with its CLI (M.ORCH-T3150): the ring holds its cap, a viewer that goes releases its
/// pipe and queued output, and a host whose CLI has exited leaves once its linger is over.</summary>
public sealed class TermHostBoundsTests
{
    /// <summary>A pipe whose writes never finish until it is disposed, like a viewer that stopped reading.</summary>
    private sealed class StalledPipe : Stream
    {
        private readonly TaskCompletionSource never = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Disposed { get; private set; }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await never.Task.ConfigureAwait(false);
            throw new IOException("the pipe is closed");
        }
        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            never.TrySetResult();
            base.Dispose(disposing);
        }
    }

    [Test]
    public void The_ring_never_holds_more_than_its_capacity_however_much_is_written()
    {
        var ring = new Ring(4096);
        var chunk = new byte[1000];
        Array.Fill(chunk, (byte)'x');
        for (var i = 0; i < 500; i++)
        {
            ring.Append(chunk);
            Assert.That(ring.Length, Is.LessThanOrEqualTo(ring.Capacity));
        }
        Assert.That(ring.Capacity, Is.EqualTo(4096));
        Assert.That(ring.Length, Is.GreaterThan(0));
    }

    [Test]
    public void A_viewer_that_stops_reading_is_dropped_over_the_backlog_and_its_pipe_released()
    {
        using var log = new HostLog("bounds-test-" + Guid.NewGuid().ToString("N"));
        var pipe = new StalledPipe();
        using var link = new ViewerLink(pipe, log);
        var payload = new byte[4 * 1024 * 1024];
        var accepted = 0;
        while (link.Post(TermFrameKind.Output, payload) && accepted < 100) accepted++;

        Assert.That(accepted, Is.LessThan(100), "the backlog cap stopped it");
        Assert.That(link.IsClosed, Is.True);
        Assert.That(pipe.Disposed, Is.True, "its pipe is closed");
        Assert.That(link.Backlog, Is.Zero, "the output it never read is released");
        Assert.That(link.Post(TermFrameKind.Output, payload), Is.False);
        Assert.That(link.Writer.Wait(TimeSpan.FromSeconds(10)), Is.True, "its writer ended");
    }

    [Test]
    public void Disposing_a_viewer_releases_its_pipe_and_queued_frames_and_ends_its_writer()
    {
        using var log = new HostLog("bounds-test-" + Guid.NewGuid().ToString("N"));
        var pipe = new StalledPipe();
        var link = new ViewerLink(pipe, log);
        for (var i = 0; i < 5; i++) Assert.That(link.Post(TermFrameKind.Output, new byte[1000]), Is.True);

        link.Dispose();

        Assert.That(pipe.Disposed, Is.True);
        Assert.That(link.IsClosed, Is.True);
        Assert.That(link.Writer.Wait(TimeSpan.FromSeconds(10)), Is.True);
        Assert.That(link.Backlog, Is.Zero);
        Assert.That(link.Post(TermFrameKind.Output, new byte[10]), Is.False);
    }

    [Test, CancelAfter(60_000)]
    public void A_host_exits_when_its_CLI_exits_and_no_viewer_is_left_to_see_it()
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "MindAttic.Orchestrator.TermHost.exe");
        Assert.That(File.Exists(exe), Is.True, "the host is built beside the tests");
        var id = "bounds-" + Guid.NewGuid().ToString("N")[..12];
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath() };
        foreach (var a in new[] { "--id", id, "--unlisted", "--linger", "0", "--", "cmd.exe", "/c", "exit", "3" }) start.ArgumentList.Add(a);
        using var host = Process.Start(start)!;
        try
        {
            Assert.That(host.WaitForExit(TimeSpan.FromSeconds(40)), Is.True, "the host outlived its CLI");
        }
        finally
        {
            if (!host.HasExited) host.Kill(entireProcessTree: true);
        }
    }
}
