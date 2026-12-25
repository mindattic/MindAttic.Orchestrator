using System.IO.Pipelines;
using Microsoft.AspNetCore.Http.Features;

namespace MindAttic.SideBar.Rendezvous;

/// <summary>
/// One log line for every request (M.ORCH-T5193): the caller's NodeId or <c>none</c>, its source, the route, the status and the
/// body bytes each way. The route is the pattern a request matched, never its path, so no handle, session or query is written, and
/// never anything of a body. A WebSocket's line comes when it ends, without its traffic: the relay's metrics count that.
/// </summary>
internal static class RequestAudit
{
    /// <summary>Added first, so that a request refused further in still gets its line.</summary>
    public static void UseRequestAudit(this WebApplication app, Func<HttpContext, (string MeshId, string NodeId)?> caller)
    {
        var log = app.Logger;
        app.Use(async (http, next) =>
        {
            // Read now: a roster offered in this request may refuse its own caller by the end of it.
            var nodeId = caller(http)?.NodeId ?? "none";
            var route = Route(http);
            var received = new CountedRead(http.Request.Body);
            http.Request.Body = received;
            var sent = new CountedBody(http.Features.GetRequiredFeature<IHttpResponseBodyFeature>());
            http.Features.Set<IHttpResponseBodyFeature>(sent);
            int? failed = null;
            try { await next(http); }
            catch (Exception e)
            {
                failed = e is BadHttpRequestException bad ? bad.StatusCode
                    : http.RequestAborted.IsCancellationRequested ? StatusCodes.Status499ClientClosedRequest : StatusCodes.Status500InternalServerError;
                throw;
            }
            finally
            {
                log.LogInformation("audit {NodeId} from {Source} {Route} {Status} in {BytesIn} out {BytesOut}",
                    nodeId, RendezvousLimits.Source(http), route, failed ?? http.Response.StatusCode, received.Bytes, sent.Bytes);
            }
        });
    }

    private static string Route(HttpContext http)
    {
        var method = http.Request.Method;
        var known = HttpMethods.IsGet(method) || HttpMethods.IsPost(method) || HttpMethods.IsConnect(method) ? method : "other";
        return $"{known} {(http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "(no route)"}";
    }

    /// <summary>A request body that counts what is read of it.</summary>
    private sealed class CountedRead(Stream inner) : Stream
    {
        public long Bytes { get; private set; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default)
        {
            var read = await inner.ReadAsync(buffer, cancel);
            Bytes += read;
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancel) =>
            ReadAsync(buffer.AsMemory(offset, count), cancel).AsTask();

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(buffer, offset, count);
            Bytes += read;
            return read;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>A response body that counts what is written to it and otherwise leaves the server's own in charge.</summary>
    private sealed class CountedBody : IHttpResponseBodyFeature
    {
        private readonly IHttpResponseBodyFeature inner;
        private readonly CountedWriter writer;

        public CountedBody(IHttpResponseBodyFeature inner)
        {
            this.inner = inner;
            writer = new CountedWriter(inner.Writer);
            Stream = writer.AsStream(leaveOpen: true);
        }

        public long Bytes => writer.Bytes;
        public Stream Stream { get; }
        public PipeWriter Writer => writer;
        public void DisableBuffering() => inner.DisableBuffering();
        public Task StartAsync(CancellationToken cancel = default) => inner.StartAsync(cancel);
        public Task CompleteAsync() => inner.CompleteAsync();
        public Task SendFileAsync(string path, long offset, long? count, CancellationToken cancel = default) =>
            SendFileFallback.SendFileAsync(Stream, path, offset, count, cancel);
    }

    private sealed class CountedWriter(PipeWriter inner) : PipeWriter
    {
        public long Bytes { get; private set; }

        public override void Advance(int bytes)
        {
            inner.Advance(bytes);
            Bytes += bytes;
        }

        public override Memory<byte> GetMemory(int sizeHint = 0) => inner.GetMemory(sizeHint);
        public override Span<byte> GetSpan(int sizeHint = 0) => inner.GetSpan(sizeHint);
        public override ValueTask<FlushResult> FlushAsync(CancellationToken cancel = default) => inner.FlushAsync(cancel);
        public override void CancelPendingFlush() => inner.CancelPendingFlush();
        public override void Complete(Exception? exception = null) => inner.Complete(exception);
        public override ValueTask CompleteAsync(Exception? exception = null) => inner.CompleteAsync(exception);
        public override bool CanGetUnflushedBytes => inner.CanGetUnflushedBytes;
        public override long UnflushedBytes => inner.UnflushedBytes;
    }
}
