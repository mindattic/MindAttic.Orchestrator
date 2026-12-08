using MindAttic.Orchestrator.Billing;
using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.People;
using MindAttic.Orchestrator.Ui.Dashboard.Sessions;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>
/// The dashboard commands Core declares but this window runs (M.ORCH-T3786): quick save and load, the usage report, signing logins
/// in and out, renaming them, their cutoffs, the org shown and billing, each on the same code its button, menu item or tray item
/// already ran. Work that belongs to the tab on screen runs there; a login's own runs on its tab.
/// </summary>
public sealed partial class MainViewModel
{
    private void HandleHostCommands(DashboardCommands commands)
    {
        commands.Handle<SessionsQuicksaveShownCommand, bool>(SessionsQuicksaveShownCommand.Name, (p, _) => Shown.QuicksaveShownAsync(p.SessionId));
        commands.Handle<SessionsQuickSaveAllCommand, bool>(SessionsQuickSaveAllCommand.Name, async (_, _) =>
            (await QuickSaveAllAsync()).Note != SessionsModel.SaveRunning);
        commands.Handle<SessionsQuickLoadAllCommand, bool>(SessionsQuickLoadAllCommand.Name, async (_, _) =>
            (await QuickLoadAllAsync()).Note != SessionsModel.LoadRunning);
        commands.Handle<WriteUsageReportCommand, HostInstruction?>(WriteUsageReportCommand.Name, async (_, _) =>
            await Shown.WriteUsageReportAsync() is { } path ? new HostInstruction(HostInstruction.OpenFile, path) : null);

        commands.Handle<AddLoginCommand, bool>(AddLoginCommand.Name, (p, _) => Shown.AddLoginAsync(p.Email));
        commands.Handle<SignInCommand, bool>(SignInCommand.Name, async (p, _) =>
        {
            if (p.Email is null)
            {
                await Shown.SignInAllAsync();
                return true;
            }
            if (TabOf(p.Email) is { } tab) return await tab.LoginAsync();
            return await Shown.AddLoginAsync(p.Email);
        });
        commands.Handle<SignOutCommand, bool>(SignOutCommand.Name, p => TabOf(p.Email) is { } tab && tab.LogOut());
        commands.Handle<RenameLoginCommand, bool>(RenameLoginCommand.Name, async (p, _) =>
        {
            var folder = TabOf(p.Email)?.OwnLogin() is { } own && string.Equals(own.Email, p.Email, StringComparison.OrdinalIgnoreCase)
                ? own.Folder : OwnLoginDirs().For(p.Email).Directory;
            Shown.AccountsMessage = SaveAlias(OwnLoginDirs(), folder, p.Email, p.NewName, null, aggregator.Db);
            NoteLocalChange();
            await RefreshAsync();
            return true;
        });
        commands.Handle<SetOrgLimitCommand, bool>(SetOrgLimitCommand.Name, async (p, _) =>
        {
            var name = TabOf(p.Email)?.TabTitle ?? p.Email;
            var set = p.Reset ? UsageCutoffs.Reset(store, p.Email, name)
                : UsageCutoffs.Set(store, p.Email, name, Percent(p.WeeklyPercent), Percent(p.FiveHourPercent));
            cutoffs = UsageCutoffs.Load(store);
            foreach (var tab in LoginTabs) tab.RaiseOwnNumbers();
            Shown.AccountsMessage = $"{name}'s cutoffs: {UsageCutoffs.Text(set, weeklyStopPercent, (int)paceTargetPercent)}.";
            NoteLocalChange();
            await RefreshAsync();
            return true;
        });
        commands.Handle<SwitchOrgCommand, bool>(SwitchOrgCommand.Name, p =>
        {
            if (!orgItems.Any(o => o.Id == p.OrgId)) return false;
            SelectOrg(p.OrgId);
            return true;
        });
        // Only ever the mode a person's own command names: nothing here picks the API key on its own.
        commands.Handle<SetBillingCommand, bool>(SetBillingCommand.Name, async (p, ct) =>
        {
            var mode = BillingModes.Parse(p.Mode)!;
            var options = aggregator.Options;
            var result = await Task.Run(() => new BillingSwitch().Switch(mode, "dashboard", new HostSessionScanner(options).Scan(), DateTime.UtcNow), ct);
            if (result.Error is { } error)
                Shown.Toasts.Insert(0, new ToastViewModel($"Couldn't bill {BillingModes.Name(mode)}", error, Palette.Over, null));
            await RefreshAsync();
            return result.Error is null;
        });
    }

    /// <summary>The tab of <paramref name="email"/>'s login: its own tab, or the global login's when it's signed in as it.</summary>
    private MainViewModel? TabOf(string email) =>
        LoginTabs.FirstOrDefault(t => string.Equals(t.ScopeEmail, email, StringComparison.OrdinalIgnoreCase))
        ?? (string.Equals(workspace?.GlobalEmail, email, StringComparison.OrdinalIgnoreCase) ? this : null);

    private static int? Percent(double? percent) => percent is { } p ? (int)Math.Round(p) : null;
}
