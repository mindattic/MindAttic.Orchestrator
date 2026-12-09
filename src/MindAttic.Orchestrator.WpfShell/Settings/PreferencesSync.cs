using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Client;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.Shell;
using MindAttic.Orchestrator.WpfShell.Slices;

namespace MindAttic.Orchestrator.WpfShell.Settings;

/// <summary>Starts <see cref="PreferencesSync"/> before the window opens (M.ORCH-T4518).</summary>
public sealed class PreferencesModule : IShellModule
{
    public void Register(ShellRegistry registry) => PreferencesSync.Start(registry.Host.Client);
}

/// <summary>
/// The dashboard's preferences (M.ORCH-T4518), as Electron's app\PreferencesSync.tsx and preferences.ts: the preferences
/// slice's theme is applied live with the kit's <see cref="MaTheme.Set(MaThemeMode)"/> and its font swapped into the
/// Application resource <see cref="FontKey"/>, which every window, context menu and tooltip takes its FontFamily from, so a
/// theme or font changed in Electron, the Vault or on another mesh node shows here. A change made here (<see cref="SetFont"/>,
/// or a theme switch anywhere in the app) goes to Core as cmd.settings.set Font or Theme, unless the settings already hold
/// it; following the slice sends nothing back, so opening the shell overwrites nothing. A save Core refuses says "Not saved".
/// Everything here runs on the UI thread except the slice read and the call, which run on pool threads.
/// </summary>
public sealed class PreferencesSync
{
    /// <summary>The Application resource holding the dashboard's FontFamily.</summary>
    public const string FontKey = "OrchestratorFontFamily";

    public const string SegoeUi = "Segoe UI", Outfit = "Outfit";

    /// <summary>Core's Font choices (OrchestratorVaultSettings.Font), in the order preferences.ts's FONTS lists them.</summary>
    public static IReadOnlyList<string> Fonts { get; } = [SegoeUi, Outfit];

    private static readonly FontFamily SegoeFamily = new(SegoeUi);

    // Pack URI with the assembly named; Segoe UI behind it for any glyph Outfit lacks, as fontStack.
    private static readonly Lazy<FontFamily> OutfitFamily = new(() =>
        new FontFamily(new Uri("pack://application:,,,/MindAttic.Orchestrator.WpfShell;component/Fonts/"), "./#Outfit, " + SegoeUi));

    private readonly OrchestratorClient _client;
    private readonly Application _app;
    private readonly SliceViewModel<PreferencesSlice> _held;

    private PreferencesSync(OrchestratorClient client, Application app)
    {
        _client = client;
        _app = app;
        app.Resources[FontKey] = SegoeFamily;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnShown));
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler(OnShown));
        EventManager.RegisterClassHandler(typeof(FrameworkElement), ToolTip.OpenedEvent, new RoutedEventHandler(OnShown));
        MaTheme.Changed += OnThemeChanged;
        _held = new SliceViewModel<PreferencesSlice>(client, OrchestratorStatePaths.Preferences, app.Dispatcher);
        _held.PropertyChanged += (_, _) => Follow();
    }

    /// <summary>The one instance, made by <see cref="PreferencesModule"/>; null before the modules load.</summary>
    public static PreferencesSync? Current { get; private set; }

    /// <summary>This window's font choice: <see cref="SegoeUi"/> or <see cref="Outfit"/>.</summary>
    public string Font { get; private set; } = SegoeUi;

    /// <summary>The theme in force.</summary>
    public MaThemeMode Theme => MaTheme.Current;

    /// <summary>The theme or the font changed here; raised on the UI thread.</summary>
    public event Action? Changed;

    public static void Start(OrchestratorClient client) => Current ??= new PreferencesSync(client, Application.Current);

    /// <summary>The font choice for what the settings hold, as fontChoice: Outfit when it names Outfit (any case), else Segoe UI.</summary>
    public static string FontChoice(string? font) =>
        string.Equals(font?.Trim(), Outfit, StringComparison.OrdinalIgnoreCase) ? Outfit : SegoeUi;

    /// <summary>The family a font choice draws in.</summary>
    public static FontFamily FamilyOf(string? font) => FontChoice(font) == Outfit ? OutfitFamily.Value : SegoeFamily;

    /// <summary>Core's Theme for a kit theme: Light or Dark.</summary>
    public static string ThemeSetting(MaThemeMode theme) => theme == MaThemeMode.Light ? "Light" : "Dark";

    /// <summary>The kit theme for the settings' Theme: Light for "Light", else Dark, as themeToFollow.</summary>
    public static MaThemeMode ThemeOf(string? setting) => setting == "Light" ? MaThemeMode.Light : MaThemeMode.Dark;

    /// <summary>Switches the font here and sends it to Core when the settings hold another.</summary>
    public void SetFont(string font)
    {
        var next = FontChoice(font);
        if (next == Font) return;
        ApplyFont(next);
        if (_held.Value is not { } held || FontChoice(held.Font) != next) Save("Font", next);
    }

    /// <summary>Switches the theme here; <see cref="OnThemeChanged"/> sends it to Core.</summary>
    public void SetTheme(MaThemeMode theme) => MaTheme.Set(theme);

    /// <summary>Takes the slice's theme and font; the theme switch this makes finds the settings already hold it and sends nothing.</summary>
    private void Follow()
    {
        if (_held.Value is not { } held) return;
        MaTheme.Set(ThemeOf(held.Theme));
        var font = FontChoice(held.Font);
        if (font != Font) ApplyFont(font);
    }

    private void ApplyFont(string font)
    {
        Font = font;
        _app.Resources[FontKey] = FamilyOf(font);
        Changed?.Invoke();
    }

    /// <summary>A theme switch of the Application's (this sync's or a theme toggle's) goes to Core unless the settings hold it.</summary>
    private void OnThemeChanged(object? sender, MaThemeChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Resources, _app.Resources)) return;
        Changed?.Invoke();
        var setting = ThemeSetting(e.Theme);
        if (_held.Value is not { } held || ThemeSetting(ThemeOf(held.Theme)) != setting) Save("Theme", setting);
    }

    /// <summary>cmd.settings.set on a pool thread; "Not saved" when Core answers false or the call fails.</summary>
    private void Save(string setting, string value) => _ = Task.Run(async () =>
    {
        string? failed = null;
        try
        {
            if (!await _client.CallAsync<bool>(OrchestratorMethodNames.CmdSettingsSet, new CmdSettingsSetParams(setting, value)).ConfigureAwait(false))
                failed = $"The {setting.ToLowerInvariant()} wasn't saved to the settings.";
        }
        catch (Exception error)
        {
            failed = error.Message;
        }
        if (failed is not null)
            _ = _app.Dispatcher.BeginInvoke(() =>
                MaMessageBox.Show(_app.MainWindow, failed, "Not saved", MessageBoxButton.OK, MessageBoxImage.Warning));
    });

    /// <summary>Points a window's, context menu's or tooltip's FontFamily at <see cref="FontKey"/> as it loads or opens.</summary>
    private static void OnShown(object sender, RoutedEventArgs e)
    {
        if (sender is Control element && ReferenceEquals(sender, e.OriginalSource))
            element.SetResourceReference(Control.FontFamilyProperty, FontKey);
    }
}
