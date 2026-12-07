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
    public void SingleAndDoubleQuotesReachTheNodeIntact()
    {
        // M.ORCH-T3033. Windows PowerShell 5.1 passes the inner double quotes unescaped, so the split words lose them.
        const string Intended = "Write-Output 'single' \"double\"";
        var ps51 = "orchestrator.exe node exec omni -- \"Write-Output 'single' \"double\"\"";
        Assert.That(NodeExec.Command(["Write-Output 'single' double"], ps51), Is.EqualTo(Intended));

        // Escaped properly (PowerShell 7, bash, .NET's ArgumentList): the one argument already holds them.
        var escaped = "\"C:\\Apps\\orchestrator.exe\" node exec omni -- \"Write-Output 'single' \\\"double\\\"\"";
        Assert.That(NodeExec.Command([Intended], escaped), Is.EqualTo(Intended));

        var desktop = "orchestrator node exec omni -- \"Get-ChildItem ([Environment]::GetFolderPath('DesktopDirectory'))\"";
        Assert.That(NodeExec.Command(["Get-ChildItem ([Environment]::GetFolderPath('DesktopDirectory'))"], desktop),
            Is.EqualTo("Get-ChildItem ([Environment]::GetFolderPath('DesktopDirectory'))"));

        var script = Encoding.Unicode.GetString(Convert.FromBase64String(NodeExec.Args("k.key", "ryan@omni", Intended)[^1].Split(' ')[^1]));
        Assert.That(script, Does.Contain(Intended));
    }

    [Test]
    public void TheCommandLineIsUsedOnlyWhenItIsWhereTheWordsCameFrom()
    {
        Assert.That(NodeExec.Command(["hostname;", "whoami"], "orchestrator node exec omni -- hostname; whoami"), Is.EqualTo("hostname; whoami"));
        Assert.That(NodeExec.Command(["Get-Date"], "dotnet testhost.dll -- \"something else\""), Is.EqualTo("Get-Date"));
        Assert.That(NodeExec.Command(["Get-Date"], ""), Is.EqualTo("Get-Date"));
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
        Assert.That(args[^1], Does.StartWith("powershell -NoProfile -NonInteractive -ExecutionPolicy Bypass -OutputFormat Text -EncodedCommand "));
        var script = Encoding.Unicode.GetString(Convert.FromBase64String(args[^1].Split(' ')[^1]));
        Assert.That(script, Is.EqualTo(NodeInstall.Quiet + NodeExec.Script("Get-Date")));
        Assert.That(script, Does.Contain("Get-Date").And.EndWith("exit $LASTEXITCODE"));
    }
}
