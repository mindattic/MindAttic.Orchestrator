using System.Text.Json;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.People;
using MindAttic.Orchestrator.Ui.Dashboard.Sessions;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The commands the window runs (M.ORCH-T3786): Core leaves them to the host, the host attaches handlers of the types
/// the WPF view model does, and they then run by name with their params; billing is only ever the mode a command names.</summary>
[TestFixture]
public sealed class DashboardHostCommandsTests
{
    private static readonly string[] HostRun =
    [
        SessionsQuicksaveShownCommand.Name, SessionsQuickSaveAllCommand.Name, SessionsQuickLoadAllCommand.Name, WriteUsageReportCommand.Name,
        AddLoginCommand.Name, SignInCommand.Name, SignOutCommand.Name, RenameLoginCommand.Name,
        SetOrgLimitCommand.Name, SwitchOrgCommand.Name, SetBillingCommand.Name,
    ];

    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private DashboardCommands NewCommands()
    {
        var dir = temps.New();
        return new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir }).Commands;
    }

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    [Test]
    public void Core_declares_the_host_run_commands_and_leaves_them_to_the_window()
    {
        var commands = NewCommands();

        Assert.That(HostRun.Select(n => commands.Find(n)?.Handled), Has.All.EqualTo(false));
    }

    [Test]
    public async Task Handled_as_the_window_handles_them_they_run_by_name()
    {
        var commands = NewCommands();
        var ran = new List<string>();
        commands.Handle<SessionsQuicksaveShownCommand, bool>(SessionsQuicksaveShownCommand.Name, (p, _) => { ran.Add($"save {p.SessionId}"); return Task.FromResult(true); });
        commands.Handle<SessionsQuickSaveAllCommand, bool>(SessionsQuickSaveAllCommand.Name, (_, _) => { ran.Add("save all"); return Task.FromResult(true); });
        commands.Handle<SessionsQuickLoadAllCommand, bool>(SessionsQuickLoadAllCommand.Name, (_, _) => { ran.Add("load all"); return Task.FromResult(true); });
        commands.Handle<WriteUsageReportCommand, HostInstruction?>(WriteUsageReportCommand.Name, (_, _) =>
            Task.FromResult<HostInstruction?>(new(HostInstruction.OpenFile, @"C:\reports\usage.html")));
        commands.Handle<SignInCommand, bool>(SignInCommand.Name, (p, _) => { ran.Add($"sign in {p.Email ?? "all"}"); return Task.FromResult(true); });
        commands.Handle<SignOutCommand, bool>(SignOutCommand.Name, p => { ran.Add($"sign out {p.Email}"); return true; });
        commands.Handle<SwitchOrgCommand, bool>(SwitchOrgCommand.Name, p => { ran.Add($"org {p.OrgId}"); return true; });

        await commands.InvokeAsync(SessionsQuicksaveShownCommand.Name, Json("""{"sessionId":"abc"}"""));
        await commands.InvokeAsync(SessionsQuickSaveAllCommand.Name);
        await commands.InvokeAsync(SessionsQuickLoadAllCommand.Name);
        var report = await commands.InvokeAsync(WriteUsageReportCommand.Name);
        await commands.InvokeAsync(SignInCommand.Name, new SignInCommand(null));
        await commands.InvokeAsync(SignInCommand.Name, Json("""{"email":"a@b.com"}"""));
        await commands.InvokeAsync(SignOutCommand.Name, new SignOutCommand("a@b.com"));
        await commands.InvokeAsync(SwitchOrgCommand.Name, new SwitchOrgCommand("org-2"));

        Assert.That(ran, Is.EqualTo(new[] { "save abc", "save all", "load all", "sign in all", "sign in a@b.com", "sign out a@b.com", "org org-2" }));
        Assert.That(report.ResultAs<HostInstruction>(), Is.EqualTo(new HostInstruction(HostInstruction.OpenFile, @"C:\reports\usage.html")));
    }

    [Test]
    public async Task Billing_is_only_the_mode_a_command_names()
    {
        var commands = NewCommands();
        var modes = new List<string>();
        commands.Handle<SetBillingCommand, bool>(SetBillingCommand.Name, p => { modes.Add(p.Mode); return true; });

        var none = await commands.InvokeAsync(SetBillingCommand.Name, Json("{}"));
        var blank = await commands.InvokeAsync(SetBillingCommand.Name, new SetBillingCommand(""));
        var team = await commands.InvokeAsync(SetBillingCommand.Name, new SetBillingCommand("team"));

        Assert.That(none.Ok, Is.False);
        Assert.That(blank.Ok, Is.False);
        Assert.That(team.Ok, Is.True);
        Assert.That(modes, Is.EqualTo(new[] { "team" }));
    }
}
