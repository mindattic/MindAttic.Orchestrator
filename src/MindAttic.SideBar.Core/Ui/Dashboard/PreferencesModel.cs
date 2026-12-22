using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Ui.Contract;

namespace MindAttic.SideBar.Ui.Dashboard;

/// <summary>
/// The dashboard's theme and font as the settings hold them (M.ORCH-T4086), published at the preferences slice so a page follows a
/// change made in WPF, the Vault or on another mesh node. The model reads the settings again as a <see cref="BackgroundPoll"/> and at
/// once when a <c>setting/</c> row reaches this machine's shared UI state; the daemon's <see cref="MeshSettings.Follow"/> writes
/// that row into the settings, so the slice changes as it catches up.
/// </summary>
public sealed class PreferencesModel
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DashboardModel, PreferencesModel> Owned = [];

    private readonly JsonStore store;
    private BackgroundPoll? poll;

    /// <summary>The preferences in <paramref name="store"/>'s settings, read again on <paramref name="replica"/>'s setting rows.</summary>
    public PreferencesModel(JsonStore store, MeshUiReplica? replica = null)
    {
        this.store = store;
        if (replica is not null)
            replica.Changed += (_, change) =>
            {
                if (change.Key.StartsWith(MeshUiKeys.Setting, StringComparison.Ordinal)) Tick();
            };
        Tick();
    }

    /// <summary><paramref name="model"/>'s one preferences model, reading again as a <see cref="BackgroundPoll"/>; made on first use.</summary>
    public static PreferencesModel For(DashboardModel model) => Owned.GetValue(model, m =>
    {
        var made = new PreferencesModel(m.Store, m.MeshUi.Replica);
        made.poll = Repeat(new WeakReference<PreferencesModel>(made));
        return made;
    });

    /// <summary>A poll ticking <paramref name="model"/> for as long as it lives. The poll holds
    /// it weakly and ends itself once the model is collected (M.ORCH-T4312): a callback holding the model kept it and its timer
    /// forever, so every dashboard model ever made, one per test in a test run, went on reading the settings every few seconds.</summary>
    private static BackgroundPoll Repeat(WeakReference<PreferencesModel> model)
    {
        BackgroundPoll? poll = null;
        poll = new(() =>
        {
            if (model.TryGetTarget(out var live)) live.Tick();
            else poll?.Dispose();
        }, now: false);
        return poll;
    }

    /// <summary>The preferences slice.</summary>
    public UiSliceValue<PreferencesSlice> Source { get; } = new(OrchestratorStatePaths.Preferences, Of(new()));

    /// <summary>The slice <paramref name="settings"/> come to: "Light" or "Dark" (anything but Light), the font, and whether the
    /// login bars are labelled Σ/λ or wk/5h (SymbolTabLabels, M.ORCH-T4923), and Show CLI windows with each login's own choice
    /// (M.ORCH-T4926), the tooltip delay (M.ORCH-T5236) and the poll interval (M.ORCH-T5539), sorted by email so the same settings make an equal slice.</summary>
    public static PreferencesSlice Of(OrchestratorSettings settings) =>
        new(settings.Theme == "Light" ? "Light" : "Dark", string.IsNullOrWhiteSpace(settings.Font) ? OrchestratorSettings.DefaultFont : settings.Font,
            settings.SymbolTabLabels, settings.ShowCliWindows,
            [.. settings.ShowCliWindowsByLogin.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).Select(kv => new LoginCliWindows(kv.Key, kv.Value))],
            Math.Clamp(settings.CliTooltipDelayMs, 0, 2000),
            OrchestratorSettings.SecondsSpan(settings.SideBarPollSeconds > 0 ? settings.SideBarPollSeconds : OrchestratorSettings.DefaultSideBarPollSeconds, 0.1).TotalSeconds);

    /// <summary>Whether <paramref name="a"/> and <paramref name="b"/> say the same, the per-login list compared item by item.</summary>
    public static bool Same(PreferencesSlice a, PreferencesSlice b) =>
        a with { CliWindowsByLogin = [] } == b with { CliWindowsByLogin = [] } && a.CliWindowsByLogin.SequenceEqual(b.CliWindowsByLogin);

    /// <summary>One pass: reads the settings and publishes the slice when it differs. Never throws.</summary>
    public PreferencesSlice Tick()
    {
        try
        {
            if (store.TryLoadSettings(out var settings) && Of(settings) is var next && !Same(next, Source.Value)) Source.Set(next);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "The theme and font couldn't be read");
        }
        return Source.Value;
    }

    /// <summary>Handles <see cref="OpenVaultCommand"/> on <paramref name="commands"/>.</summary>
    internal static void Add(DashboardCommands commands, DashboardModel model)
    {
        commands.Declare<OpenVaultCommand, bool>(OpenVaultCommand.Name, "the cog: Settings in MindAttic Vault (OpenSettingsCommand)");
        commands.Handle<OpenVaultCommand, bool>(OpenVaultCommand.Name, p => OpenVault(() => OrchestratorVaultSettings.OpenInVault(p.Setting)));
    }

    /// <summary>Why <paramref name="p"/> can't colour a tab: no tab named, or a colour that isn't "#RRGGBB".</summary>
    public static IEnumerable<string> TabColourProblems(SetTabColourCommand p)
    {
        if (string.IsNullOrWhiteSpace(p.TabId)) yield return "The tab is blank.";
        if (p.Colour is not null && LoginLook.CleanColor(p.Colour) is null) yield return $"Not a colour: \"{p.Colour}\" (#RRGGBB).";
    }

    /// <summary>Runs <paramref name="open"/> (Vault.Desktop at the Orchestrator tab); false, with why logged, when Vault.Desktop
    /// isn't installed and isn't running, or opening it failed.</summary>
    public static bool OpenVault(Func<bool> open)
    {
        var log = OrchestratorLog.For("Dashboard");
        try
        {
            if (open()) return true;
            log.Warning("Settings live in MindAttic Vault, and MindAttic.Vault.Desktop isn't installed");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log.Warning(ex, "Opening MindAttic Vault's settings failed");
        }
        return false;
    }
}
