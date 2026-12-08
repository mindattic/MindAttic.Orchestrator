using MindAttic.Orchestrator.Gateway;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Settings;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3796: the node's channel settings reach the Gateway's link manager as --mesh-* arguments, and a link that takes
/// no streams ends ChannelRegistry.ServeAsync quietly.</summary>
public sealed class MeshChannelSettingsTests
{
    [Test]
    public void TheDaemonPassesChannelSettingsToTheGateway()
    {
        var settings = new OrchestratorSettings { MeshChannelWindowKb = 512, MeshChannelMessageKb = 4096, MeshChannelOpenSeconds = 20, MeshChannelsPerLink = 64 };
        var channels = ChannelOptions.From(settings);
        Assert.That(new GatewaySettings().Arguments(), Has.No.Member("--mesh-channel-window-kb"));
        Assert.That(new GatewaySettings { MeshChannels = ChannelOptions.Default }.Arguments(), Has.No.Member("--mesh-channels-per-link"));
        var args = new GatewaySettings { MeshChannels = channels }.Arguments();
        var options = GatewayOptions.Parse(args, out var error);
        Assert.That(error, Is.Empty);
        Assert.That(options!.MeshChannels, Is.EqualTo(channels));
        Assert.That(options.MeshLinks.ChannelWindow, Is.EqualTo(512 * 1024));
        Assert.That(GatewayOptions.Parse([], out _)!.MeshChannels, Is.EqualTo(ChannelOptions.Default));
        Assert.That(GatewayOptions.Parse(["serve", "--mesh-channels-per-link", "2"], out _), Is.Null);
        Assert.That(GatewayOptions.Parse(["serve", "--mesh-channel-message-kb", "lots"], out _), Is.Null);
    }

    [Test]
    public async Task ServeEndsQuietlyOnALinkThatTakesNoStreams()
    {
        var registry = new ChannelRegistry(ChannelOptions.Default);
        var link = new NoStreamsLink();
        Assert.That(async () => await registry.ServeAsync(link).WaitAsync(TimeSpan.FromSeconds(10)), Throws.Nothing);
        await link.CloseAsync("done");
    }

    private sealed class NoStreamsLink() : PeerLink("PEER", "SELF", "fake", PeerPaths.Lan, TimeSpan.Zero)
    {
        public override ValueTask<Stream> OpenStreamAsync(CancellationToken cancel = default) => throw new NotSupportedException();
        public override ValueTask<Stream> AcceptStreamAsync(CancellationToken cancel = default) => throw new NotSupportedException();

        public override ValueTask CloseAsync(string reason)
        {
            MarkClosed(reason);
            return ValueTask.CompletedTask;
        }
    }
}
