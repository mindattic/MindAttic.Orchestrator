using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Ui.Dashboard;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>cmd.term.key (M.ORCH-T4188): the win32-input-mode sequence each of the compose box's passthrough keys comes to, the
/// keys the box keeps, and what the command's check refuses.</summary>
public sealed class TermKeyCommandTests
{
    [TestCase("Enter", false, false, "\u001b[13;28;13;1;0;1_\u001b[13;28;13;0;0;1_")]
    [TestCase("Return", false, false, "\u001b[13;28;13;1;0;1_\u001b[13;28;13;0;0;1_")]
    [TestCase("Escape", false, false, "\u001b[27;1;27;1;0;1_\u001b[27;1;27;0;0;1_")]
    [TestCase("ArrowUp", false, false, "\u001b[38;72;0;1;256;1_\u001b[38;72;0;0;256;1_")]
    [TestCase("Down", false, false, "\u001b[40;80;0;1;256;1_\u001b[40;80;0;0;256;1_")]
    [TestCase("ArrowLeft", false, false, "\u001b[37;75;0;1;256;1_\u001b[37;75;0;0;256;1_")]
    [TestCase("Right", false, false, "\u001b[39;77;0;1;256;1_\u001b[39;77;0;0;256;1_")]
    [TestCase("Tab", false, false, "\u001b[9;15;9;1;0;1_\u001b[9;15;9;0;0;1_")]
    [TestCase("Tab", true, false, "\u001b[9;15;9;1;16;1_\u001b[9;15;9;0;16;1_")]
    [TestCase("c", false, true, "\u001b[67;46;3;1;8;1_\u001b[67;46;3;0;8;1_")]
    [TestCase("C", false, true, "\u001b[67;46;3;1;8;1_\u001b[67;46;3;0;8;1_")]
    public void A_passthrough_key_is_its_key_down_and_up(string key, bool shift, bool ctrl, string expected)
    {
        Assert.That(ComposeKeys.Passthrough(key, shift, ctrl), Is.EqualTo(expected));
    }

    [TestCase("c", false, false)]
    [TestCase("y", false, false)]
    [TestCase("3", false, false)]
    [TestCase("Enter", true, false)]
    [TestCase("Enter", false, true)]
    [TestCase("ArrowUp", true, false)]
    [TestCase("Tab", false, true)]
    [TestCase("Home", false, false)]
    [TestCase(null, false, false)]
    public void The_box_keeps_every_other_key(string? key, bool shift, bool ctrl)
    {
        Assert.That(ComposeKeys.Passthrough(key, shift, ctrl), Is.Null);
    }

    [Test]
    public void A_command_without_a_session_or_with_a_kept_key_is_refused()
    {
        Assert.That(TermKeyCommands.Problems(new("s1", "Escape")), Is.Empty);
        Assert.That(TermKeyCommands.Problems(new(" ", "Escape")), Has.Exactly(1).Contains("blank"));
        Assert.That(TermKeyCommands.Problems(new("s1", "y")), Has.Exactly(1).Contains("Not a key"));
    }
}
