using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3549: the CLIXML a remote Windows PowerShell writes to stderr comes out of a mesh deploy's log as plain lines.</summary>
[Category("Mesh")]
public sealed class ClixmlTests
{
    private const string Head = "<Objs Version=\"1.1.0.1\" xmlns=\"http://schemas.microsoft.com/powershell/2004/04\">";

    private const string Progress =
        "<Obj S=\"progress\" RefId=\"0\"><TN RefId=\"0\"><T>System.Management.Automation.PSCustomObject</T><T>System.Object</T></TN><MS>" +
        "<I64 N=\"SourceId\">1</I64><PR N=\"Record\"><AV>Preparing modules for first use.</AV><AI>0</AI><Nil /><PI>-1</PI><PC>-1</PC>" +
        "<T>Completed</T><SR>-1</SR><SD> </SD></PR></MS></Obj>";

    private static string Information(int id, string text, string tag) =>
        $"<Obj S=\"information\" RefId=\"{id}\"><TN RefId=\"{id}\"><T>System.Management.Automation.InformationRecord</T><T>System.Object</T></TN>" +
        $"<ToString>{text}</ToString><Props><Obj N=\"MessageData\" RefId=\"{id + 100}\"><TN RefId=\"{id + 100}\"><T>System.Management.Automation.HostInformationMessage</T>" +
        $"<T>System.Object</T></TN><ToString>{text}</ToString><Props><S N=\"Message\">{text}</S><B N=\"NoNewLine\">false</B></Props></Obj>" +
        $"<S N=\"Source\">C:\\setup-common.ps1</S><Obj N=\"Tags\" RefId=\"{id + 200}\"><TN RefId=\"{id + 200}\"><T>System.Collections.Generic.List`1</T>" +
        $"<T>System.Object</T></TN><LST><S>{tag}</S></LST></Obj><S N=\"User\">Omni\\ryand</S></Props></Obj>";

    private static IReadOnlyList<string> Feed(params string[] lines)
    {
        var clixml = new Clixml();
        return lines.SelectMany(clixml.Line).Concat(clixml.Flush()).ToList();
    }

    [Test]
    public void ProgressAndTheMarkerAreDroppedAndPlainLinesPassThrough()
    {
        var lines = Feed(
            "#< CLIXML",
            "Signed in as Omni\\ryand, profile C:\\Users\\ryand, on OMNI; administrator: True.",
            "Copying the setup scripts to Omni.",
            Head + Progress + "</Objs>#< CLIXML",
            "",
            "[13:08:54] == Update MindAttic.Orchestrator");
        Assert.That(lines, Is.EqualTo(new[]
        {
            "Signed in as Omni\\ryand, profile C:\\Users\\ryand, on OMNI; administrator: True.",
            "Copying the setup scripts to Omni.",
            "",
            "[13:08:54] == Update MindAttic.Orchestrator",
        }));
    }

    [Test]
    public void WriteHostRecordsAreDroppedButOtherInformationIsKept()
    {
        var lines = Feed(Head + Progress + Information(1, "[13:08:54] ", "PSHOST") + Information(2, "a note_x000D__x000A_second line", "Note") + "</Objs>");
        Assert.That(lines, Is.EqualTo(new[] { "a note", "second line" }));
    }

    [Test]
    public void ErrorsAndWarningsKeepTheirMessage()
    {
        var lines = Feed(
            "#< CLIXML",
            Head + "<S S=\"Error\">git : fatal: not a git repository_x000D__x000A_</S>" +
            "<S S=\"Error\">At line:1 char:1_x000D__x000A_</S><S S=\"warning\">careful</S>" +
            "<Obj S=\"error\" RefId=\"0\"><TN RefId=\"0\"><T>System.Management.Automation.ErrorRecord</T></TN><ToString>Cannot find path 'X'.</ToString></Obj></Objs>");
        Assert.That(lines, Is.EqualTo(new[] { "git : fatal: not a git repository", "At line:1 char:1", "careful", "Cannot find path 'X'." }));
    }

    [Test]
    public void ARecordSetSplitAcrossLinesIsReadWhole()
    {
        var lines = Feed("before " + Head + "<S S=\"Error\">one</S>", "<S S=\"Error\">two</S></Objs> after");
        Assert.That(lines, Is.EqualTo(new[] { "before ", "one", "two", " after" }));
    }

    [Test]
    public void TextWithoutClixmlIsUnchanged()
    {
        const string Text = "[13:10:34] Desktop shortcut: MindAttic.Orchestrator v789\r\n\r\nOmni's MindAttic.Orchestrator is updated and redeployed.";
        Assert.That(Clixml.Strip(Text), Is.EqualTo(Text.Replace("\r\n", Environment.NewLine)));
    }

    [Test]
    public void BrokenXmlComesOutAsItCame()
    {
        Assert.That(Feed(Head + "<S S=\"Error\">oops</Objs>"), Is.EqualTo(new[] { Head + "<S S=\"Error\">oops</Objs>" }));
        Assert.That(Feed(Head + "<S S=\"Error\">cut off"), Is.EqualTo(new[] { Head + "<S S=\"Error\">cut off" }));
    }
}
