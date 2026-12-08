using System.Text.Json.Nodes;
using MindAttic.Orchestrator.Gateway;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Sessions;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T4242: mesh compare's capture, ui-dump and ui-live reach the peer over its MindAttic link when
/// <c>mesh.transport</c> selects it, fall back to Tailscale under both, and change nothing under tailscale; the rpc answers that
/// carry them.</summary>
public sealed class MeshCompareLinkTests
{
    private static Func<Task<(string? Answer, string? Error)>> Answers(string? answer, string? error, List<string> asked, string name) => () =>
    {
        asked.Add(name);
        return Task.FromResult((answer, error));
    };

    [Test]
    public async Task Under_mindattic_only_the_link_is_asked()
    {
        var asked = new List<string>();
        var got = await PeerRpc.OverAsync("mindattic", Answers("{}", null, asked, "link"), Answers("{}", null, asked, "tailscale"));
        Assert.That(got, Is.EqualTo(("{}", (string?)null, MeshDoctor.ViaLink)));

        var failed = await PeerRpc.OverAsync("mindattic", Answers(null, "no mesh link to omni", asked, "link"), Answers("{}", null, asked, "tailscale"));
        Assert.That(failed, Is.EqualTo(((string?)null, "no mesh link to omni", MeshDoctor.ViaLink)));
        Assert.That(asked, Is.EqualTo(new[] { "link", "link" }));
    }

    [Test]
    public async Task Under_both_the_link_goes_first_and_tailscale_takes_over_when_it_fails()
    {
        var asked = new List<string>();
        var first = await PeerRpc.OverAsync("both", Answers("link", null, asked, "link"), Answers("ts", null, asked, "tailscale"));
        Assert.That(first, Is.EqualTo(("link", (string?)null, MeshDoctor.ViaLink)));
        Assert.That(asked, Is.EqualTo(new[] { "link" }));

        // A second call on a link whose rpc channel is taken is refused, and takes the fallback.
        var fallen = await PeerRpc.OverAsync("both", Answers(null, "the peer refused the rpc channel", asked, "link"), Answers("ts", null, asked, "tailscale"));
        Assert.That(fallen, Is.EqualTo(("ts", (string?)null, MeshPaths.Tailscale)));

        var neither = await PeerRpc.OverAsync("both", Answers(null, "no mesh link to omni", asked, "link"), Answers(null, "it can't be reached", asked, "tailscale"));
        Assert.That(neither.Answer, Is.Null);
        Assert.That(neither.Error, Is.EqualTo("it can't be reached; over its mesh link: no mesh link to omni"));
    }

    [Test]
    public async Task Under_tailscale_the_link_is_never_asked()
    {
        var asked = new List<string>();
        var got = await PeerRpc.OverAsync("tailscale", Answers("link", null, asked, "link"), Answers(null, "it can't be reached", asked, "tailscale"));
        Assert.That(got, Is.EqualTo(((string?)null, "it can't be reached", MeshPaths.Tailscale)));
        Assert.That(asked, Is.EqualTo(new[] { "tailscale" }));
    }

    [Test]
    public void A_capture_crosses_as_base64_with_its_sidebar_and_comes_back_whole()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];
        var answer = GatewayPeerRpc.CaptureAnswer(0, "C:\\t\\a.png\nsidebar 0,40,300,900\n", png, 64 * 1024);

        var (bytes, sidebar, error) = GatewayClient.PeerCapture(answer.ToJsonString());
        Assert.That(error, Is.Null);
        Assert.That(bytes, Is.EqualTo(png));
        Assert.That(sidebar, Is.EqualTo(PixelRect.TryParse("0,40,300,900")));
    }

    [Test]
    public void A_capture_that_failed_or_does_not_fit_a_channel_message_answers_why()
    {
        var none = GatewayClient.PeerCapture(GatewayPeerRpc.CaptureAnswer(2, "No dashboard is running here.\n", null, 64 * 1024).ToJsonString());
        Assert.That(none.Png, Is.Null);
        Assert.That(none.Error, Is.EqualTo("No dashboard is running here."));

        var big = GatewayClient.PeerCapture(GatewayPeerRpc.CaptureAnswer(0, "", new byte[60 * 1024], 64 * 1024).ToJsonString());
        Assert.That(big.Png, Is.Null);
        Assert.That(big.Error, Does.Contain("doesn't fit one mesh channel message").And.Contain("MeshChannelMessageKb"));

        Assert.That(GatewayClient.PeerCapture("not json").Error, Does.Contain("wasn't a capture"));
        Assert.That(GatewayClient.PeerCapture("""{"png":"***"}""").Error, Does.Contain("wasn't a capture"));
    }

    [Test]
    public void A_ui_dump_crosses_as_the_clis_own_json_or_its_error()
    {
        var dump = """{"Scope":"s","Epoch":1,"Watermark":7,"Rows":[]}""";
        Assert.That(GatewayClient.PeerText(GatewayPeerRpc.TextAnswer((0, dump + "\n"), 64 * 1024).ToJsonString()), Is.EqualTo((dump, (string?)null)));
        Assert.That(GatewayClient.PeerText(GatewayPeerRpc.TextAnswer((2, "The dashboard isn't running.\n"), 64 * 1024).ToJsonString()),
            Is.EqualTo(((string?)null, "The dashboard isn't running.")));
        Assert.That(GatewayClient.PeerText(GatewayPeerRpc.TextAnswer((0, new string('x', 40 * 1024)), 64 * 1024).ToJsonString()).Error,
            Does.Contain("doesn't fit one mesh channel message"));
        Assert.That(GatewayClient.PeerText(new JsonObject().ToJsonString()).Error, Does.Contain("held no UI state"));
    }

    [Test]
    public void Each_of_compares_reads_has_its_own_loopback_route_beside_health()
    {
        Assert.That(GatewayPeerRpc.Routes.Select(r => (r.Route, r.Method)), Is.EqualTo(new[]
        {
            ("/mesh/peers/{machine}/health", PeerRpc.Health),
            ("/mesh/peers/{machine}/capture", PeerRpc.Capture),
            ("/mesh/peers/{machine}/ui-dump", PeerRpc.UiDump),
            ("/mesh/peers/{machine}/ui-live", PeerRpc.UiLive),
        }));
    }

    [Test]
    public void The_line_names_what_carried_the_peers_reads()
    {
        Assert.That(MeshCompareCommand.ViaLine("omni", [MeshDoctor.ViaLink, MeshDoctor.ViaLink, MeshDoctor.ViaLink]), Is.EqualTo("Read from omni over its mesh link."));
        Assert.That(MeshCompareCommand.ViaLine("omni", [MeshPaths.Tailscale, MeshPaths.Tailscale]), Is.EqualTo("Read from omni over Tailscale."));
        Assert.That(MeshCompareCommand.ViaLine("omni", [MeshDoctor.ViaLink, MeshPaths.Tailscale, MeshDoctor.ViaLink]),
            Is.EqualTo("Read from omni: capture over its mesh link, shared UI state over Tailscale, dashboard replica over its mesh link."));
    }
}
