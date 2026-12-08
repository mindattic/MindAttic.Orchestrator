using System.Runtime.CompilerServices;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Ui.Contract;

namespace MindAttic.Orchestrator.Ui.Dashboard;

/// <summary>Lists the Launcher's providers, each with its model and the models to offer, and the default one.</summary>
public sealed record ListProvidersCommand
{
    public const string Name = "cmd.providers.list";
}

/// <summary>Sets <paramref name="Provider"/>'s model in its Launcher run command, or clears it (null: the CLI's default).</summary>
public sealed record SetProviderModelCommand(string Provider, string? Model = null)
{
    public const string Name = "cmd.providers.setModel";
}

/// <summary>Makes <paramref name="Provider"/> the one General Prompt and projects open on.</summary>
public sealed record SetDefaultProviderCommand(string Provider)
{
    public const string Name = "cmd.providers.setDefault";
}

/// <summary>Opens the Launcher's settings file for CLI tab <paramref name="TabId"/>'s project.</summary>
public sealed record OpenProjectSettingsCommand(string TabId)
{
    public const string Name = "cmd.project.settings";
}

/// <summary>
/// The Settings menu's Provider and Model pickers and Project settings without a window (M.ORCH-T4083): the Launcher's providers
/// (<see cref="LauncherProviders.All"/>), a model written into a provider's run command (<see cref="LauncherProviders.SetModel"/>),
/// the provider General Prompt and projects open on, kept while this model lives as WPF's OpenProjectWindow.ProviderKey is, and
/// the Launcher's settings file opened for a tab whose project is on its roster. The WPF host keeps its own menu.
/// </summary>
public static class ProviderCommands
{
    private static readonly ConditionalWeakTable<DashboardModel, StrongBox<string>> Defaults = [];

    /// <summary>Handles the four commands on <paramref name="commands"/>.</summary>
    internal static void Add(DashboardCommands commands, DashboardModel model)
    {
        commands.Declare<ListProvidersCommand, ProviderChoices>(ListProvidersCommand.Name, "Settings > Provider and Model (ProviderMenu, ModelMenu)");
        commands.Handle<ListProvidersCommand, ProviderChoices>(ListProvidersCommand.Name, (_, ct) => Task.Run(() => List(model), ct));
        commands.Declare<SetProviderModelCommand, bool>(SetProviderModelCommand.Name, "Settings > Model > a provider's model (ModelItem)",
            p => string.IsNullOrWhiteSpace(p.Provider) ? ["The provider is blank."] : []);
        commands.Handle<SetProviderModelCommand, bool>(SetProviderModelCommand.Name, (p, ct) => Task.Run(() => SetModel(p), ct));
        commands.Declare<SetDefaultProviderCommand, bool>(SetDefaultProviderCommand.Name, "Settings > Provider (ProviderMenu)",
            p => string.IsNullOrWhiteSpace(p.Provider) ? ["The provider is blank."] : []);
        commands.Handle<SetDefaultProviderCommand, bool>(SetDefaultProviderCommand.Name, (p, ct) => Task.Run(() => SetDefault(model, p.Provider), ct));
        commands.Declare<OpenProjectSettingsCommand, ProjectSettingsAnswer>(OpenProjectSettingsCommand.Name, "Settings > Project settings (OpenProjectSettingsCommand)",
            p => string.IsNullOrWhiteSpace(p.TabId) ? ["The tab is blank."] : []);
        commands.Handle<OpenProjectSettingsCommand, ProjectSettingsAnswer>(OpenProjectSettingsCommand.Name, (p, ct) => Task.Run(() =>
        {
            var repo = model.Tabs.Get(p.TabId)?.Repo;
            return ProjectSettings(repo, LauncherProjectSettings.SettingFor(repo), OpenFile, ProjectRoster.SettingsPath);
        }, ct));
    }

    /// <summary>The provider <paramref name="model"/> opens General Prompt and projects on: Claude until one is chosen.</summary>
    public static string DefaultOf(DashboardModel model) => Defaults.GetValue(model, _ => new(Providers.Claude)).Value!;

    /// <summary>The Launcher's providers in <paramref name="settingsPath"/> (null: the Launcher's own) and <paramref name="model"/>'s default.</summary>
    public static ProviderChoices List(DashboardModel model, string? settingsPath = null) =>
        new(DefaultOf(model), [.. LauncherProviders.All(settingsPath).Select(p => new ProviderChoice(p.Key, p.Name, LauncherProviders.ModelsFor(p), p.Model))]);

    /// <summary>Makes <paramref name="provider"/> the default; false when the Launcher has no such provider or it is the default already.</summary>
    public static bool SetDefault(DashboardModel model, string provider, string? settingsPath = null)
    {
        var key = LauncherProviders.All(settingsPath).FirstOrDefault(p => p.Key.Equals(provider.Trim(), StringComparison.OrdinalIgnoreCase))?.Key;
        if (key is null || key == DefaultOf(model)) return false;
        Defaults.GetOrCreateValue(model).Value = key;
        return true;
    }

    /// <summary>Writes <paramref name="p"/>'s model (blank: none) into the provider's run command; false, with why logged, when it
    /// couldn't.</summary>
    public static bool SetModel(SetProviderModelCommand p, string? settingsPath = null)
    {
        if (LauncherProviders.SetModel(p.Provider.Trim(), string.IsNullOrWhiteSpace(p.Model) ? null : p.Model.Trim(), settingsPath) is not { } error) return true;
        OrchestratorLog.For("Dashboard").Warning("{Error}", error);
        return false;
    }

    /// <summary>What Project settings does: <paramref name="open"/> on <paramref name="settingsFile"/> when
    /// <paramref name="setting"/> (the project's roster entry, <see cref="LauncherProjectSettings.SettingFor"/>) exists, and why
    /// not when there's no such entry or nothing opened the file, as WPF's OpenProjectSettingsWith words it.</summary>
    public static ProjectSettingsAnswer ProjectSettings(string? projectName, string? setting, Func<string, bool> open, string settingsFile)
    {
        if (setting is null)
            return new(false, projectName is { Length: > 0 }
                ? $"{projectName} isn't on the Launcher's project roster, so it has no alias, description, color or scheme to set. Add it with Discover projects first."
                : "Select a project's CLI tab first: its alias, description, color and scheme are on the Launcher's project roster.");
        bool opened;
        try { opened = open(settingsFile); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "Opening agent-settings.json for {Project} failed", projectName);
            opened = false;
        }
        return opened ? new(true) : new(false, $"No editor took {settingsFile}. Open it by hand to change a project's alias, description, color and scheme.");
    }

    private static bool OpenFile(string file) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = true }) is not null;
}
