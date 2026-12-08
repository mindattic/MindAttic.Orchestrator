using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Contract;

namespace MindAttic.Orchestrator.Ui.Dashboard;

/// <summary>
/// The dashboard's theme and font as the settings hold them (M.ORCH-T4086), published at the preferences slice so a page follows a
/// change made in WPF, the Vault or on another mesh node. The model reads the settings again every <see cref="Every"/> and at
/// once when a <c>setting/</c> row reaches this machine's shared UI state; the daemon's <see cref="MeshSettings.Follow"/> writes
/// that row into the settings, so the slice changes as it catches up.
/// </summary>
public sealed class PreferencesModel
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DashboardModel, PreferencesModel> Owned = [];

    private readonly JsonStore store;
    private Timer? timer;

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

    /// <summary><paramref name="model"/>'s one preferences model, reading again every <see cref="Every"/>; made on first use.</summary>
    public static PreferencesModel For(DashboardModel model) => Owned.GetValue(model, m =>
    {
        var made = new PreferencesModel(m.Store, m.MeshUi.Replica);
        made.timer = Repeat(new WeakReference<PreferencesModel>(made), made.Every);
        return made;
    });

    /// <summary>A timer ticking <paramref name="model"/> every <paramref name="every"/> for as long as it lives. The timer holds
    /// it weakly and ends itself once the model is collected (M.ORCH-T4312): a callback holding the model kept it and its timer
    /// forever, so every dashboard model ever made, one per test in a test run, went on reading the settings every few seconds.</summary>
    private static Timer Repeat(WeakReference<PreferencesModel> model, TimeSpan every)
    {
        Timer? timer = null;
        timer = new Timer(_ =>
        {
            if (model.TryGetTarget(out var live)) live.Tick();
            else timer?.Dispose();
        }, null, every, every);
        return timer;
    }

    /// <summary>How often <see cref="For"/>'s model reads the settings again.</summary>
    public TimeSpan Every { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>The preferences slice.</summary>
    public UiSliceValue<PreferencesSlice> Source { get; } = new(OrchestratorStatePaths.Preferences, Of(new()));

    /// <summary>The slice <paramref name="settings"/> come to: "Light" or "Dark" (anything but Light), and the font.</summary>
    public static PreferencesSlice Of(OrchestratorSettings settings) =>
        new(settings.Theme == "Light" ? "Light" : "Dark", string.IsNullOrWhiteSpace(settings.Font) ? OrchestratorSettings.DefaultFont : settings.Font);

    /// <summary>One pass: reads the settings and publishes the slice when it differs. Never throws.</summary>
    public PreferencesSlice Tick()
    {
        try
        {
            if (store.TryLoadSettings(out var settings)) Source.Set(Of(settings));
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
