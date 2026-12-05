using System.Text;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2911: the ssh call <c>orchestrator node exec</c> makes.</summary>
[Category("Mesh")]
public sealed class NodeExecTests
{
    [Test]
    public void TheWordsAfterTheSeparatorAreOneCommand()
    {
        Assert.That(NodeExec.Command(["Get-ChildItem", @"$env:PUBLIC\Desktop"]), Is.EqualTo(@"Get-ChildItem $env:PUBLIC\Desktop"));
        Assert.That(NodeExec.Command(["hostname; whoami"]), Is.EqualTo("hostname; whoami"));
    }

    [Test]
    public void NoCommandIsRefused()
    {
        Assert.That(NodeExec.Command([]), Is.Null);
        Assert.That(NodeExec.Command(["  "]), Is.Null);
    }

    [Test]
    public void TheCommandGoesEncodedThroughTheInstallKeysSshCall()
    {
        var args = NodeExec.Args("k.key", "ryan@omni", "Get-Date");
        Assert.That(args.Take(2), Is.EqualTo(new[] { "-i", "k.key" }));
        Assert.That(args[^2], Is.EqualTo("ryan@omni"));
        Assert.That(args[^1], Does.StartWith("powershell -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand "));
        var script = Encoding.Unicode.GetString(Convert.FromBase64String(args[^1].Split(' ')[^1]));
        Assert.That(script, Is.EqualTo(NodeExec.Script("Get-Date")));
        Assert.That(script, Does.Contain("Get-Date").And.EndWith("exit $LASTEXITCODE"));
    }
}
