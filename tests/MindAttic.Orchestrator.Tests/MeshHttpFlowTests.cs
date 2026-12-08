using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using MindAttic.Orchestrator.Flow;
using MindAttic.Orchestrator.Health;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T4119: a peer reached by HTTP (the Tailscale path) counts on its own Flow edge, and a links probe's latency
/// readings are the round trips of the edges it is given.</summary>
public sealed class MeshHttpFlowTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    [Test]
    public void ThePeersEdgeIsAMeshEdgeOnTheTailscalePath() =>
        Assert.That(MeshHttpFlow.EdgeOf("one", "TWO").Value, Is.EqualTo("mesh:one>TWO:tailscale"));

    [Test]
    public async Task APeerHttpCallsRequestAndResponseBytesShowOnThatPeersCounter()
    {
        var answer = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 4\r\nConnection: close\r\n\r\npong");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var body = new string('x', 2000);
        var served = Task.Run(async () =>
        {
            using var peer = await listener.AcceptTcpClientAsync();
            var stream = peer.GetStream();
            var buffer = new byte[8192];
            var got = new StringBuilder();
            while (!got.ToString().EndsWith(body, StringComparison.Ordinal))
            {
                var read = await stream.ReadAsync(buffer);
                if (read == 0) break;
                got.Append(Encoding.ASCII.GetString(buffer, 0, read));
            }
            await stream.WriteAsync(answer);
            return got.Length;
        });

        var registry = new FlowRegistry(FlowOptions.Default);
        var counter = registry.Counter(MeshHttpFlow.EdgeOf("one", "two"));
        var other = registry.Counter(MeshHttpFlow.EdgeOf("one", "three"));
        Assert.That(counter.RoundTrip, Is.Null);
        using (var http = new HttpClient(new SocketsHttpHandler { ConnectCallback = MeshHttpFlow.Connect(counter) }))
        {
            using var response = await http.PostAsync($"http://127.0.0.1:{port}/mesh/poke", new StringContent(body)).WaitAsync(Wait);
            Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo("pong"));
        }

        var totals = counter.Totals;
        Assert.That(totals.BytesSent, Is.EqualTo(await served.WaitAsync(Wait)), "the request line, headers and body as the peer read them");
        Assert.That(totals.BytesSent, Is.GreaterThan(body.Length));
        Assert.That(totals.BytesReceived, Is.EqualTo(answer.Length));
        Assert.That(totals.MessagesSent, Is.GreaterThan(0));
        Assert.That(totals.MessagesReceived, Is.GreaterThan(0));
        Assert.That(totals.Errors, Is.Zero);
        Assert.That(totals.LastActivity, Is.Not.Null);
        Assert.That(counter.RoundTrip, Is.Not.Null, "the connection's open is the edge's round trip");
        Assert.That(other.Totals.BytesSent + other.Totals.BytesReceived, Is.Zero, "another peer's counter is untouched");
    }

    [Test]
    public async Task APeerThatRefusesTheConnectionCountsAnError()
    {
        int port;
        using (var listener = new TcpListener(IPAddress.Loopback, 0))
        {
            listener.Start();
            port = ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        var counter = new FlowRegistry(FlowOptions.Default).Counter(MeshHttpFlow.EdgeOf("one", "two"));
        using var http = new HttpClient(new SocketsHttpHandler { ConnectCallback = MeshHttpFlow.Connect(counter) });

        Assert.That(async () => await http.GetAsync($"http://127.0.0.1:{port}/").WaitAsync(Wait), Throws.InstanceOf<HttpRequestException>());

        Assert.That(counter.Totals.Errors, Is.EqualTo(1));
        Assert.That(counter.Totals.BytesSent, Is.Zero);
        Assert.That(counter.RoundTrip, Is.Null);
    }

    [Test]
    public async Task ALinksProbeReadingIsTheRoundTripOfTheEdgeItIsGiven()
    {
        var registry = new FlowRegistry(FlowOptions.Default);
        var daemon = registry.Counter(FlowEdgeId.Of("bus", "p:one:daemon", "p:one:daemon"));
        var sql = registry.Counter(LinkProbe.TicketDbEdge("one"));
        Assert.That(sql.Id.Value, Is.EqualTo("sql:p:one:daemon>x:sql"));
        var probe = new LinkProbe
        {
            ReachDaemon = _ => Task.FromResult(new DaemonReach(12)),
            Flow = new Dictionary<string, FlowCounter> { [LinkProbe.DaemonLink] = daemon },
        };

        await probe.RunAsync();

        Assert.That(daemon.RoundTrip, Is.EqualTo(TimeSpan.FromMilliseconds(12)));
        Assert.That(sql.RoundTrip, Is.Null, "a link the probe isn't given a counter for feeds nothing");
        Assert.That(daemon.Totals.BytesSent + daemon.Totals.BytesReceived, Is.Zero, "a round trip is no traffic");

        await new LinkProbe { ReachDaemon = _ => Task.FromResult(new DaemonReach(null, "the daemon isn't listening")), Flow = probe.Flow }.RunAsync();
        Assert.That(daemon.RoundTrip, Is.EqualTo(TimeSpan.FromMilliseconds(12)), "no answer leaves the last reading");
    }
}
