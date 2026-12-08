using MindAttic.Orchestrator.Gateway;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Settings;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3814: the node's file-transfer and deploy settings reach the Gateway's channels as --mesh-* arguments.</summary>
public sealed class MeshDeploySettingsTests
{
    [Test]
    public void TheDaemonPassesFileAndDeploySettingsToTheGateway()
    {
        var settings = new OrchestratorSettings { MeshFileChunkKb = 512, MeshFileMaxMb = 2048, MeshFileStallSeconds = 90, MeshDeployMaxMb = 1024, MeshDeployTimeoutMinutes = 45 };
        var deploy = DeployOptions.From(settings);
        Assert.That(new GatewaySettings().Arguments(), Has.No.Member("--mesh-file-chunk-kb"));
        Assert.That(new GatewaySettings { MeshDeploy = DeployOptions.Default }.Arguments(), Has.No.Member("--mesh-deploy-max-mb"));
        var args = new GatewaySettings { MeshDeploy = deploy }.Arguments();
        Assert.That(args, Is.SupersetOf(new[] { "--mesh-file-chunk-kb", "512", "--mesh-file-max-mb", "2048", "--mesh-file-stall-seconds", "90", "--mesh-deploy-max-mb", "1024", "--mesh-deploy-timeout-minutes", "45" }));
        var options = GatewayOptions.Parse(args, out var error);
        Assert.That(error, Is.Empty);
        Assert.That(options!.MeshDeploy, Is.EqualTo(deploy));
        Assert.That(options.MeshDeploy.Files.ChunkBytes, Is.EqualTo(512 * 1024));
        Assert.That(GatewayOptions.Parse([], out _)!.MeshDeploy, Is.EqualTo(DeployOptions.Default));
    }

    [TestCase("--mesh-file-chunk-kb", "8")]
    [TestCase("--mesh-file-chunk-kb", "2048")]
    [TestCase("--mesh-file-max-mb", "0")]
    [TestCase("--mesh-file-stall-seconds", "2")]
    [TestCase("--mesh-deploy-max-mb", "70000")]
    [TestCase("--mesh-deploy-timeout-minutes", "1")]
    [TestCase("--mesh-deploy-timeout-minutes", "long")]
    public void AValueOutsideTheSettingsBoundsIsRefused(string argument, string value) =>
        Assert.That(GatewayOptions.Parse(["serve", argument, value], out _), Is.Null);
}
