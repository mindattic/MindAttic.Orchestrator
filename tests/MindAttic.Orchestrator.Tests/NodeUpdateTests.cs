using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2738: <c>orchestrator node update</c>'s argument checks and the update-node-app command it runs on a node.</summary>
[Category("Mesh")]
public sealed class NodeUpdateTests
{
    private static NodeUpdateCommand.Settings Settings(string name = "omni", string app = "MindAttic.Tickets", string commit = "1a2b3c4d", string? user = null) =>
        new() { Name = name, App = app, Commit = commit, User = user };

    [Test]
    public void ValidSettingsPass()
    {
        Assert.That(NodeUpdate.Validate(Settings()), Is.Null);
        Assert.That(NodeUpdate.Validate(Settings("", commit: new string('f', 40))), Is.Null);
    }

    [TestCase("MindAttic.Agency")]
    [TestCase("mindattic.tickets")]
    [TestCase("MindAttic.Tickets'; calc; '")]
    [TestCase("")]
    public void OnlyCoreAppsPass(string app) => Assert.That(NodeUpdate.Validate(Settings(app: app)), Is.Not.Null);

    [TestCase("abc123")]
    [TestCase("1a2b3c4dz")]
    [TestCase("1a2b3c4d; calc")]
    [TestCase("")]
    public void BadCommitsAreRefused(string commit) => Assert.That(NodeUpdate.Validate(Settings(commit: commit)), Is.Not.Null);

    [Test]
    public void BadNamesAndUsersAreRefused()
    {
        Assert.That(NodeUpdate.Validate(Settings("omni;calc")), Is.Not.Null);
        Assert.That(NodeUpdate.Validate(Settings(user: "x'y")), Is.Not.Null);
    }

    [Test]
    public void UpdateScriptRunsTheCopiedScriptWithQuotedArguments() =>
        Assert.That(NodeUpdate.UpdateScript("MindAttic.Tickets", "1a2b3c4d"), Is.EqualTo(
            "& (Join-Path $env:USERPROFILE 'AppData/Local/MindAttic/Setup/remote/update-node-app.ps1') -App 'MindAttic.Tickets' -Commit '1a2b3c4d'; exit $LASTEXITCODE"));

    [Test]
    public void UpdateScriptRefusesWhatValidateWould()
    {
        Assert.Throws<ArgumentException>(() => NodeUpdate.UpdateScript("MindAttic.Agency", "1a2b3c4d"));
        Assert.Throws<ArgumentException>(() => NodeUpdate.UpdateScript("MindAttic.Tickets", "nothex!"));
    }

    [Test]
    public void TheUpdateScriptIsCopiedWithTheSetupScripts() => Assert.That(NodeInstall.Scripts, Does.Contain(NodeUpdate.ScriptName));

    [TestCase("", "SNOWCRASH", true)]
    [TestCase("snowcrash", "SNOWCRASH", true)]
    [TestCase("snowcrash.tail1234.ts.net", "SNOWCRASH", true)]
    [TestCase("omni", "SNOWCRASH", false)]
    public void NoNameOrThisMachinesNameRunsHere(string name, string machine, bool here) =>
        Assert.That(NodeUpdate.IsHere(name, machine), Is.EqualTo(here));
}
