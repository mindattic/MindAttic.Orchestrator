using System.Net;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using MindAttic.SideBar.Mesh.Transport;

namespace MindAttic.SideBar.Rendezvous;

/// <summary>
/// What keeps strangers from wearing the rendezvous out (M.ORCH-T5193): Kestrel's caps on connections, headers, bodies and slow
/// senders, a cap on each source's open connections, and a back-off for a source that keeps failing the TLS handshake or the mesh
/// gate. Every number is a <see cref="RendezvousOptions"/> option. A source is an IPv4 address or an IPv6 /64.
/// </summary>
internal sealed class RendezvousLimits(RendezvousOptions options)
{
    private const string Shaken = "MindAttic.Rendezvous.HandshakeDone";

    private readonly SourceBackoff backoff = new(options.BackoffFailures, TimeSpan.FromSeconds(options.BackoffWindowSeconds),
        TimeSpan.FromSeconds(options.BackoffSeconds), options.TrackedSources);
    private readonly SourceConnections connections = new(options.ConnectionsPerSource);

    /// <summary>Where the start of a back-off is logged; set once the app is built.</summary>
    public ILogger? Log { get; set; }

    /// <summary>How long a client may take over its TLS handshake, and then over a request's headers.</summary>
    public TimeSpan Headers => TimeSpan.FromSeconds(options.HeaderTimeoutSeconds);

    /// <summary>How long a request may run: the longest a route holds one open on purpose, plus the timeout. The relay and the db
    /// tunnel's link, which live as long as their sockets, opt out.</summary>
    public TimeSpan Request => TimeSpan.FromSeconds(options.SignalWaitSeconds + options.RequestTimeoutSeconds);

    public static string Source(EndPoint? remote) => remote is IPEndPoint ip ? JoinMailbox.Source(ip.Address) : "?";

    public static string Source(HttpContext http) => http.Connection.RemoteIpAddress is { } ip ? JoinMailbox.Source(ip) : "?";

    public void Apply(KestrelServerLimits limits)
    {
        limits.MaxConcurrentConnections = options.MaxConnections;
        // A WebSocket stops counting against the limit above once it is upgraded.
        limits.MaxConcurrentUpgradedConnections = options.MaxConnections;
        limits.MaxRequestHeadersTotalSize = options.MaxHeaderKb * 1024;
        limits.MaxRequestBodySize = options.MaxBodyKb * 1024L;
        limits.RequestHeadersTimeout = Headers;
    }

    /// <summary>Guards each TCP connection before its handshake; added ahead of UseHttps, with <see cref="AfterTls"/> behind it.
    /// Kestrel ends a connection whose handshake failed without calling on, which is how one is told here.</summary>
    public ConnectionDelegate BeforeTls(ConnectionDelegate next) => async connection =>
    {
        var source = Source(connection.RemoteEndPoint);
        if (backoff.Blocked(source) || !connections.TryEnter(source))
        {
            connection.Abort();
            return;
        }
        try
        {
            await next(connection);
            if (!connection.Items.ContainsKey(Shaken)) Failed(source);
        }
        finally { connections.Leave(source); }
    };

    public ConnectionDelegate AfterTls(ConnectionDelegate next) => connection =>
    {
        connection.Items[Shaken] = true;
        return next(connection);
    };

    /// <summary>A request the mesh gate refused. Once its source is backing off, the connection it came on ends with the answer.</summary>
    public void Refused(HttpContext http)
    {
        var source = Source(http);
        Failed(source);
        if (backoff.Blocked(source)) http.Connection.RequestClose();
    }

    public void Admitted(HttpContext http) => backoff.Admitted(Source(http));

    private void Failed(string source)
    {
        if (backoff.Failed(source))
            Log?.LogWarning("backing off {Source} for {Seconds} s after {Failures} TLS or gate failures", source, options.BackoffSeconds, options.BackoffFailures);
    }
}
