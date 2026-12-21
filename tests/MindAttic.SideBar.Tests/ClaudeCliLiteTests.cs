using MindAttic.SideBar.Chats;
using MindAttic.SideBar.Ui.Contract;
using MindAttic.SideBar.Ui.Dashboard.Chats;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>ClaudeCliLite in SideBar (M.ORCH-T5529): its sessions are listed beside ChatHost's under their own host, never swept
/// as ChatHost's, never opened in a SideBar window of their own; and SideBar starts the program with its flags.</summary>
[TestFixture]
public sealed class ClaudeCliLiteTests
{
    private static ChatInfo Chat(string id, string state = "idle", string? provider = "Lite") =>
        new(id, "jr@example.com", @"D:\Projects\CliTest", "CliTest", state, null, null, null, provider);

    [Test]
    public void AnotherHostsChats_FollowChatHostsAndCarryTheHostAsProvider()
    {
        var model = new ChatsModel();
        model.Listed([Chat("own", provider: null)]);
        model.Listed("ClaudeCliLite", [Chat("ccl", "running")]);

        var rows = model.Source.Value.Chats;
        Assert.That(rows.Select(r => r.ChatId), Is.EqualTo(new[] { "own", "ccl" }));
        Assert.That(rows[1].Provider, Is.EqualTo("ClaudeCliLite"));
        Assert.That(rows[1].Status, Is.EqualTo(ChatStatus.Busy));
    }

    [Test]
    public void AHostListingAgain_ReplacesOnlyItsOwnChats()
    {
        var model = new ChatsModel();
        model.Listed([Chat("own")]);
        model.Listed("ClaudeCliLite", [Chat("a"), Chat("b")]);
        model.Listed("ClaudeCliLite", [Chat("b")]);
        model.Listed([Chat("own"), Chat("own2")]);

        Assert.That(model.Source.Value.Chats.Select(r => r.ChatId), Is.EqualTo(new[] { "own", "own2", "b" }));
    }

    [Test]
    public void LosingAnotherHost_MarksOnlyItsChatsUnavailable()
    {
        var model = new ChatsModel();
        model.Listed([Chat("own")]);
        model.Listed("ClaudeCliLite", [Chat("ccl")]);
        model.Lost("ClaudeCliLite");

        var rows = model.Source.Value.Chats;
        Assert.That(model.Source.Value.Available, Is.True);
        Assert.That(rows.Single(r => r.ChatId == "own").Status, Is.EqualTo(ChatStatus.Idle));
        Assert.That(rows.Single(r => r.ChatId == "ccl").Status, Is.EqualTo(ChatStatus.Unavailable));
    }

    [Test]
    public void TheStaleSweep_NeverOffersAnotherHostsChats()
    {
        var model = new ChatsModel();
        model.Listed([]);
        model.Listed("ClaudeCliLite", [Chat("ccl")]);

        var stale = model.Stale(DateTime.UtcNow.AddDays(30), TimeSpan.Zero, TimeSpan.FromMinutes(1));

        Assert.That(stale, Is.Empty);
    }

    [Test]
    public void TheExe_IsTheOverrideElseTheReleaseFoldersInstall()
    {
        var installed = Path.Combine(@"R:\Apps", "ClaudeCliLite", "ClaudeCliLite.exe");
        Assert.That(ClaudeCliLiteLaunch.Exe(_ => null, f => f == installed, @"R:\Apps"), Is.EqualTo(installed));
        Assert.That(ClaudeCliLiteLaunch.Exe(_ => @"D:\dev\ClaudeCliLite.exe", _ => true, @"R:\Apps"), Is.EqualTo(@"D:\dev\ClaudeCliLite.exe"));
        Assert.That(ClaudeCliLiteLaunch.Exe(_ => null, _ => false, @"R:\Apps"), Is.Null);
    }

    [Test]
    public void TheFlags_NameTheRepoAndLogin_AndOnlyTheModelAndPromptGiven()
    {
        Assert.That(ClaudeCliLiteLaunch.Arguments("jr@example.com", @"D:\R", " sonnet ", "go"),
            Is.EqualTo(new[] { "--repo", @"D:\R", "--login", "jr@example.com", "--model", "sonnet", "--prompt", "go" }));
        Assert.That(ClaudeCliLiteLaunch.Arguments("", @"D:\R"), Is.EqualTo(new[] { "--repo", @"D:\R" }));
    }
}
