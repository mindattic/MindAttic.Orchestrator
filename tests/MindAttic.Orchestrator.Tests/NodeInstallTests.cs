using System.Text;
using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2628: <c>orchestrator node install</c>'s argument checks and the ssh, scp and setup-node commands it builds.</summary>
[Category("Mesh")]
public sealed class NodeInstallTests
{
    private static NodeInstallCommand.Settings Settings(string name = "omni", string? user = null, string? workspace = null, string? temp = null,
        string? owner = null, string? topic = null, string? logins = null, bool redeploy = false, bool check = false, bool disable = false) =>
        new() { Name = name, User = user, Workspace = workspace, Temp = temp, GitHubOwner = owner, Topic = topic, Logins = logins, Redeploy = redeploy, Check = check, Disable = disable };

    [Test]
    public void ValidSettingsPass() =>
        Assert.That(NodeInstall.Validate(Settings("omni.tail1234.ts.net", "ryan", @"E:\Projects\MindAttic\", @"E:\MindAttic-Temp\", "mindattic", "wip", "a@x.com,b@y.com")), Is.Null);

    [TestCase("bad name")]
    [TestCase("-x")]
    [TestCase("omni;calc")]
    public void BadNamesAreRefused(string name) => Assert.That(NodeInstall.Validate(Settings(name)), Is.Not.Null);

    [TestCase("relative\\path")]
    [TestCase(@"E:\x'; calc; '")]
    [TestCase(@"E:\$env:x")]
    public void BadFoldersAreRefused(string folder)
    {
        Assert.That(NodeInstall.Validate(Settings(workspace: folder)), Is.Not.Null);
        Assert.That(NodeInstall.Validate(Settings(temp: folder)), Is.Not.Null);
    }

    [Test]
    public void BadAnswersAreRefused()
    {
        Assert.That(NodeInstall.Validate(Settings(owner: "-bad-")), Is.Not.Null);
        Assert.That(NodeInstall.Validate(Settings(topic: "Upper")), Is.Not.Null);
        Assert.That(NodeInstall.Validate(Settings(logins: "a@x.com,not-an-email")), Is.Not.Null);
        Assert.That(NodeInstall.Validate(Settings(check: true, disable: true)), Is.Not.Null);
    }

    [Test]
    public void LoginsSplitOnCommasSemicolonsAndSpaces() =>
        Assert.That(NodeInstall.SplitLogins(" a@x.com, b@y.com;c@z.com "), Is.EqualTo(new[] { "a@x.com", "b@y.com", "c@z.com" }));

    [Test]
    public void SshUsesOnlyTheInstallKeyAndNeverAPassword()
    {
        var args = NodeInstall.SshArgs(@"C:\t\key", NodeInstall.Target("ryan", "omni"), "cmd").ToArray();
        Assert.That(args[0..2], Is.EqualTo(new[] { "-i", @"C:\t\key" }));
        Assert.That(args, Does.Contain("IdentitiesOnly=yes").And.Contain("BatchMode=yes").And.Contain("PasswordAuthentication=no"));
        Assert.That(args[^2..], Is.EqualTo(new[] { "ryan@omni", "cmd" }));
    }

    [Test]
    public void ScpCopiesEveryFileIntoTheRemoteFolder()
    {
        var args = NodeInstall.ScpArgs("k", "ryan@omni", ["a.ps1", "b.ps1"]).ToArray();
        Assert.That(args[^3..], Is.EqualTo(new[] { "a.ps1", "b.ps1", "ryan@omni:" + NodeInstall.RemoteDir + "/" }));
    }

    [Test]
    public void PowerShellIsEncodedSoNothingNeedsQuoting()
    {
        var line = NodeInstall.PowerShell("Write-Output 'a \"b\"'");
        var encoded = line[(line.LastIndexOf(' ') + 1)..];
        Assert.That(line, Does.StartWith("powershell -NoProfile -NonInteractive -ExecutionPolicy Bypass -OutputFormat Text -EncodedCommand "));
        Assert.That(Encoding.Unicode.GetString(Convert.FromBase64String(encoded)), Is.EqualTo("$ProgressPreference = 'SilentlyContinue'; Write-Output 'a \"b\"'"));
    }

    [Test]
    public void SetupRunsNonInteractiveWithEveryAnswerGiven()
    {
        var script = NodeInstall.SetupScript(Settings(workspace: @"E:\Projects\MindAttic\", temp: @"E:\Temp\", owner: "mindattic", topic: "wip", logins: "a@x.com,b@y.com", redeploy: true));
        Assert.That(script, Does.Contain("setup-node.ps1'"));
        Assert.That(script, Does.Contain(" -NonInteractive"));
        Assert.That(script, Does.Contain(@" -Workspace 'E:\Projects\MindAttic\'").And.Contain(@" -TempFolder 'E:\Temp\'"));
        Assert.That(script, Does.Contain(" -GitHubOwner 'mindattic'").And.Contain(" -Topic 'wip'"));
        Assert.That(script, Does.Contain(" -Logins 'a@x.com','b@y.com'").And.Contain(" -Redeploy"));
        Assert.That(script, Does.EndWith("exit $LASTEXITCODE"));
    }

    [Test]
    public void SetupLeavesOutWhatWasNotGiven()
    {
        var script = NodeInstall.SetupScript(Settings());
        Assert.That(script, Does.Not.Contain("-Workspace").And.Not.Contain("-Logins").And.Not.Contain("-Redeploy"));
    }

    [Test]
    public void SetupDefaultsOwnerAndTopicFromThisMachine()
    {
        var here = new MindAttic.Orchestrator.Term.SetupConfig("acme", "work", @"C:\P", @"C:\T", @"C:\T\Apps", @"C:\T\Cache");
        Assert.That(NodeInstall.SetupScript(Settings(), here), Does.Contain(" -GitHubOwner 'acme'").And.Contain(" -Topic 'work'"));
        Assert.That(NodeInstall.SetupScript(Settings(owner: "mindattic", topic: "wip"), here), Does.Contain(" -GitHubOwner 'mindattic'").And.Contain(" -Topic 'wip'"));
    }

    private const string Key = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAID+Tz4nHDgULPtQvgE5ulj/AN9d1vObHKQiaUEapkFcx mindattic-mesh-install";

    [Test]
    public void InviteCmdElevatesAndRunsTheScriptBesideItWithNoArguments()
    {
        Assert.That(NodeInstall.InviteCmd, Does.StartWith("@echo off\r\n"));
        Assert.That(NodeInstall.InviteCmd, Does.Contain("Start-Process powershell.exe -Verb RunAs"));
        Assert.That(NodeInstall.InviteCmd, Does.Contain("-File \"\"%~dp0Add-This-PC-As-Mesh-Node.ps1\"\"'\"\r\n"));
    }

    [Test]
    public void InviteScriptIsTheRepoScriptWithTheKeyAsDefault()
    {
        var repo = File.ReadAllText(NodeInstall.ScriptFiles(TestContext.CurrentContext.TestDirectory, null).Single(f => f.EndsWith("enable-mesh-install.ps1")));
        var script = NodeInstall.InviteScript(repo, Key);
        Assert.That(script, Does.Contain($"    [string]$PublicKey = '{Key}',"));
        Assert.That(script, Does.Not.Contain("    [string]$PublicKey,"));
        Assert.That(script.Replace("\r\n", "\n").Split('\n').Length, Is.EqualTo(repo.Replace("\r\n", "\n").Split('\n').Length));
    }

    [Test]
    public void InviteScriptRefusesAnythingButAPublicKey() =>
        Assert.Throws<InvalidOperationException>(() => NodeInstall.InviteScript("param(\n    [string]$PublicKey,\n)", "ssh-rsa AAAA x"));

    [Test]
    public void QuoteDoublesSingleQuotes() => Assert.That(NodeInstall.Quote("it's"), Is.EqualTo("'it''s'"));

    [TestCase("ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIAbc+/= mindattic-mesh-install", true)]
    [TestCase("ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIAbc", true)]
    [TestCase("ssh-rsa AAAAB3Nza mindattic-mesh-install", false)]
    [TestCase("ssh-ed25519 AAAA x\ncommand=\"calc\" ssh-ed25519 AAAA", false)]
    [TestCase("", false)]
    public void OnlyOneEd25519KeyLineIsAPublicKey(string line, bool ok) => Assert.That(MeshInstallKey.IsPublicKey(line), Is.EqualTo(ok));

    private const string Status = """
        {
          "Self": { "HostName": "SNOWCRASH", "DNSName": "snowcrash.tail1234.ts.net.", "OS": "windows", "Online": true },
          "Peer": {
            "nodekey:a": { "HostName": "OMNI", "DNSName": "omni.tail1234.ts.net.", "OS": "windows", "Online": false },
            "nodekey:b": { "HostName": "Ryans-Laptop", "DNSName": "ryans-laptop.tail1234.ts.net.", "OS": "windows", "Online": true },
            "nodekey:c": { "HostName": "pixel", "DNSName": "pixel.tail1234.ts.net.", "OS": "android", "Online": true },
            "nodekey:d": { "HostName": "DESK", "DNSName": "desk.tail1234.ts.net.", "OS": "windows", "Online": true },
            "nodekey:e": { "HostName": "Old Box", "DNSName": "", "OS": "windows", "Online": true }
          }
        }
        """;

    [Test]
    public void NewPeersAreWindowsPeersOutsideMeshMembersOnlineFirst()
    {
        var peers = NodeInstall.NewPeers(Status, ["desk", "SNOWCRASH"]);
        Assert.That(peers.Select(p => (p.Name, p.Online)), Is.EqualTo(new[] { ("ryans-laptop", true), ("omni", false) }));
        Assert.That(peers[0].HostName, Is.EqualTo("Ryans-Laptop"));
        Assert.That(peers[0].DnsName, Is.EqualTo("ryans-laptop.tail1234.ts.net"));
    }

    [Test]
    public void AMemberMatchesByHostNameToo() =>
        Assert.That(NodeInstall.NewPeers(Status, ["Ryans-Laptop", "omni", "desk"]), Is.Empty);

    [Test]
    public void OverlayPeerMatchesAMemberByHostNameWhenItsOverlayNameDiffers()
    {
        var peer = new MindAttic.Orchestrator.Term.MeshOverlayPeer("desk-1", "desk-1.tail1234.ts.net", [], true, null, "windows", "DESK");
        Assert.That(NodeInstall.NewPeers([peer], ["desk"]), Is.Empty);
        Assert.That(NodeInstall.NewPeers([peer], ["other"]).Select(p => p.Name), Is.EqualTo(new[] { "desk-1" }));
    }

    [Test]
    public void NoPeersIsAnEmptyList() => Assert.That(NodeInstall.NewPeers("""{ "Self": {} }""", []), Is.Empty);
}
