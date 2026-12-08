using MindAttic.Orchestrator.Ui.Dashboard;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>cmd.desktop.pin (M.ORCH-T4066): the handle and mode it takes, and a window left alone while the setting is off.</summary>
[TestFixture]
public sealed class DesktopCommandsTests
{
    [TestCase("123456", 123456L)]
    [TestCase("4294967296", 4294967296L)]
    public void Handle_reads_a_decimal_handle(string text, long value) =>
        Assert.That(DesktopCommands.Handle(text), Is.EqualTo(new IntPtr(value)));

    [TestCase(null)]
    [TestCase("")]
    [TestCase("0")]
    [TestCase("-5")]
    [TestCase("0x1234")]
    [TestCase(" 12")]
    public void Handle_is_null_for_anything_else(string? text) => Assert.That(DesktopCommands.Handle(text), Is.Null);

    [Test]
    public void Problems_name_a_bad_handle_and_mode()
    {
        Assert.That(DesktopCommands.Problems(new PinDesktopCommand("12", DesktopCommands.SettingMode)), Is.Empty);
        Assert.That(DesktopCommands.Problems(new PinDesktopCommand("12", DesktopCommands.Desktop1Mode)), Is.Empty);
        Assert.That(DesktopCommands.Problems(new PinDesktopCommand("x", "everywhere")), Has.Exactly(2).Items);
    }

    [Test]
    public void The_setting_mode_leaves_the_window_alone_while_the_setting_is_off() =>
        Assert.That(DesktopCommands.Pin(new PinDesktopCommand("12", DesktopCommands.SettingMode), () => false), Is.False);

    [Test]
    public void A_setting_that_cant_be_read_leaves_the_window_alone() =>
        Assert.That(DesktopCommands.Pin(new PinDesktopCommand("12", DesktopCommands.SettingMode), () => throw new IOException("locked")), Is.False);
}
