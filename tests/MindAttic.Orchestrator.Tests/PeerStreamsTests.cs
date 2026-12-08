using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3882: a peer's session stream goes over the link first when the <c>mesh.transport</c> setting includes the
/// MindAttic transport, and falls back to Tailscale on any failure.</summary>
[TestFixture]
public sealed class PeerStreamsTests
{
    private readonly List<string> tried = [];

    [SetUp]
    public void Clear() => tried.Clear();

    private Task<Stream> Tailscale(string id, bool watch, CancellationToken ct)
    {
        tried.Add($"tailscale {id} {watch}");
        return Task.FromResult<Stream>(new MemoryStream([1]));
    }

    private Func<string, string, bool, CancellationToken, Task<Stream>> Link(Exception? fails = null) => (machine, id, watch, ct) =>
    {
        tried.Add($"link {machine} {id} {watch}");
        return fails is null ? Task.FromResult<Stream>(new MemoryStream([2])) : Task.FromException<Stream>(fails);
    };

    private async Task<int> OpenAsync(string? transport, Func<string, string, bool, CancellationToken, Task<Stream>> link, CancellationToken ct = default)
    {
        await using var stream = await PeerStreams.ConnectAsync(transport, "RIG", "s1", true, Tailscale, link, ct);
        return stream.ReadByte();
    }

    [Test]
    public async Task Tailscale_alone_never_tries_the_link()
    {
        Assert.That(await OpenAsync(MeshTransportChoice.Tailscale, Link()), Is.EqualTo(1));
        Assert.That(tried, Is.EqualTo(new[] { "tailscale s1 True" }));
    }

    [TestCase(MeshTransportChoice.Both)]
    [TestCase(MeshTransportChoice.MindAttic)]
    public async Task The_link_is_tried_first_and_its_stream_kept(string transport)
    {
        Assert.That(await OpenAsync(transport, Link()), Is.EqualTo(2));
        Assert.That(tried, Is.EqualTo(new[] { "link RIG s1 True" }));
    }

    [Test]
    public async Task A_link_failure_falls_back_to_Tailscale()
    {
        Assert.That(await OpenAsync(MeshTransportChoice.Both, Link(new InvalidOperationException("no link"))), Is.EqualTo(1));
        Assert.That(tried, Is.EqualTo(new[] { "link RIG s1 True", "tailscale s1 True" }));
    }

    [Test]
    public async Task A_link_refusal_is_not_final()
    {
        var refused = new System.Net.WebSockets.WebSocketException("The server returned status code '404' when status code '101' was expected.");
        Assert.That(await OpenAsync(MeshTransportChoice.MindAttic, Link(refused)), Is.EqualTo(1));
        Assert.That(tried, Has.Count.EqualTo(2));
    }

    [Test]
    public void A_cancelled_open_does_not_fall_back()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.That(async () => await OpenAsync(MeshTransportChoice.Both, Link(new OperationCanceledException(cancel.Token)), cancel.Token),
            Throws.InstanceOf<OperationCanceledException>());
        Assert.That(tried, Is.EqualTo(new[] { "link RIG s1 True" }));
    }
}
