using MindAttic.Orchestrator.Billing;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Ui.Dashboard.People;

namespace MindAttic.Orchestrator.Ui.Dashboard;

/// <summary>
/// A login's Change Color and the org strip's switch without a window (M.ORCH-T4044): <see cref="SetLoginColourCommand"/> writes the
/// login's colour into its login folders (<see cref="LoginLook.SetTabColor(AccountDirs, string, string, string?, Settings.OrchestratorDb?)"/>,
/// as WPF's ChangeTabColorAsync does), shares it across the mesh and re-runs the login cards pass; <see cref="SwitchOrgCommand"/>
/// shows another org (<see cref="OrgsModel.Select"/>) and publishes the orgs slice. Each is refused for a login or org this model
/// doesn't show. The WPF host handles both with its own view models instead.
/// </summary>
public static class LookCommands
{
    /// <summary>Handles <see cref="SetLoginColourCommand"/> and <see cref="SwitchOrgCommand"/> on <paramref name="commands"/>.</summary>
    internal static void Add(DashboardCommands commands, DashboardModel model)
    {
        commands.Handle<SetLoginColourCommand, bool>(SetLoginColourCommand.Name, (p, ct) => Task.Run(() => SetColour(model, p.Login, p.Colour), ct));
        commands.Handle<SwitchOrgCommand, bool>(SwitchOrgCommand.Name, p => SwitchOrg(model, p.OrgId));
    }

    /// <summary>Gives <paramref name="login"/> the colour <paramref name="colour"/> (null: back to its own); false, with why logged, for
    /// the API key, a login the login cards don't show, or a folder that couldn't be written.</summary>
    public static bool SetColour(DashboardModel model, string login, string? colour, AccountDirs? dirs = null)
    {
        var log = OrchestratorLog.For("Dashboard");
        if (ApiKeyPerson.Is(login) || AccountDirs.Normalize(login) is not { } email
            || !model.Logins.Logins.Any(c => string.Equals(c.Email, email, StringComparison.OrdinalIgnoreCase)))
        {
            log.Warning("Change Color: {Login:l} isn't a login shown here", login);
            return false;
        }
        dirs ??= new AccountDirs();
        var global = string.Equals(AccountDirs.Normalize(LoginLook.GlobalEmail(dirs)), email, StringComparison.Ordinal);
        try { LoginLook.SetTabColor(dirs, global ? dirs.ClaudeDir : dirs.For(email).Directory, email, colour, model.Aggregator.Db); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.Data.Common.DbException)
        {
            log.Warning("Change Color: {Login:l} not changed: {Why:l}", login, ex.Message);
            return false;
        }
        if (Mesh.MeshConfig.Load() is not null)
        {
            model.MeshUi.Replica.Edit(SharedColors.LoginKey(email), SharedColors.ValueOf(colour));
            model.MeshUi.Tick();
        }
        model.LoginsFeed.Tick();
        return true;
    }

    /// <summary>Shows org <paramref name="orgId"/>; false for an org this model doesn't know. Showing the one already shown is true.</summary>
    public static bool SwitchOrg(DashboardModel model, string orgId)
    {
        var orgs = model.Orgs;
        if (orgs.Directory.Find(orgId) is null)
        {
            OrchestratorLog.For("Dashboard").Warning("Org switch: {Org:l} isn't an org here", orgId);
            return false;
        }
        orgs.Select(orgId);
        orgs.Source.Set(orgs.Source.Value with { SelectedId = orgs.SelectedId });
        return true;
    }
}
