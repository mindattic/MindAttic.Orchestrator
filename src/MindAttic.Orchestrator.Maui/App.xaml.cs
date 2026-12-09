using MindAttic.Components.Maui.WebShell;
using MindAttic.Orchestrator.Client.Hosting;
using MindAttic.Orchestrator.Client.Routing;
using MindAttic.Orchestrator.Client.WebRelay;
using MindAttic.Orchestrator.WebShell;
using MindAttic.Orchestrator.WebShell.Native;

namespace MindAttic.Orchestrator.Maui;

public partial class App : Application
{
    /// <summary>The single-instance lock's name: a second launch hands its command line to the first and exits.</summary>
    private const string InstanceName = "MindAttic.Orchestrator.Maui";

    /// <summary>The folder beside the exe the shared renderer's bundle (src\MindAttic.Orchestrator.WebView\dist) is copied to.</summary>
    private const string RendererFolder = "renderer";

    /// <summary>The WebView2 user data folder, the app's own so the WPF shell (same AppName) can run beside it (M.ORCH-T4606).</summary>
    private static readonly string UserDataFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MindAttic", "Orchestrator", "WebView2", "Maui");

    private readonly HostConnection _host;
    private readonly RelayHost _relay;
    private readonly WebShellSingleInstance? _instance;
    private string? _version;

    /// <summary>The tray (M.ORCH-T4244): closing or minimizing the main window hides it there; only its Exit quits.</summary>
    private readonly AppTray _tray;
    private WebShellWindow? _main;
    private bool _quitting;

    /// <summary>
    /// The open windows, the main one first while it is open: closing it leaves the others open, as in Electron, and a
    /// later launch's link or route goes to the first that is left (M.ORCH-T4609).
    /// </summary>
    private readonly List<WebShellWindow> _windows = [];

    public App(HostConnection host, RelayHost relay)
    {
        InitializeComponent();
        _host = host;
        _relay = relay;
        _instance = WebShellSingleInstance.Acquire(InstanceName, () => _windows.FirstOrDefault(), (args, _) => RouteSecondLaunch(args));
        if (_instance is null) Environment.Exit(0);
        _tray = new AppTray(id => MainThread.BeginInvokeOnMainThread(() => OnTray(id)));
    }

    /// <summary>
    /// The window is the MAUI kit's WebShellWindow on the shared renderer (M.ORCH-T4589), as the WPF shell's is (M.ORCH-T4588),
    /// with the Orchestrator's relays and native calls registered once its WebView2 is ready. UiHost is found or started as
    /// before; the page reaches it through the relays, which hold the token. A route or orchestrator:// link given as the
    /// first argument is the page's start route; one a later launch hands over is opened in the page.
    /// </summary>
    protected override Window CreateWindow(IActivationState? activationState)
    {
        var route = OrchestratorRoute.Parse(Environment.GetCommandLineArgs().Skip(1).FirstOrDefault());
        var window = new WebShellWindow(new WebShellWindowOptions
        {
            BundleFolder = Path.Combine(AppContext.BaseDirectory, RendererFolder),
            StartPath = route is null ? "index.html" : $"index.html#{route.Path()}",
            AppName = "MindAttic Orchestrator",
            UserDataFolder = UserDataFolder,
            Title = WindowTitle(),
            DeepLinkScheme = OrchestratorRoute.DeepLinkScheme,
            SecondaryWindows = true,
#if DEBUG
            DevTools = true,
#endif
        });
        Attach(window);
        window.WindowOpened += (_, opened) => Attach(opened);
        _main = window;
        window.HandlerChanged += (_, _) => HideToTray(window);
        return window;
    }

    /// <summary>The main window's close and minimize hide it in the tray, as Electron's do (M.ORCH-T4244).</summary>
    private void HideToTray(WebShellWindow window)
    {
#if WINDOWS
        if (window.Handler?.PlatformView is not Microsoft.UI.Xaml.Window native) return;
        var app = native.AppWindow;
        app.Closing += (sender, closing) =>
        {
            if (_quitting) return;
            closing.Cancel = true;
            sender.Hide();
        };
        app.Changed += (sender, _) =>
        {
            if (sender.Presenter is Microsoft.UI.Windowing.OverlappedPresenter { State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized }) sender.Hide();
        };
#endif
    }

    /// <summary>A tray click (M.ORCH-T4244): Show brings the main window back, New CLI and Restart Daemon show it and run the
    /// page's command as an orchestrator://command link, as Electron's tray does, and Exit quits.</summary>
    private void OnTray(string id)
    {
        if (id == AppTray.Exit)
        {
            _quitting = true;
            _tray.Dispose();
            Quit();
            return;
        }
        if (_main is not { } main) return;
#if WINDOWS
        if (main.Handler?.PlatformView is Microsoft.UI.Xaml.Window native)
        {
            if (native.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter
                && presenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized) presenter.Restore();
            native.AppWindow.Show();
            native.Activate();
        }
#endif
        if (id is AppTray.NewCli or AppTray.RestartDaemon) main.RouteDeepLink($"{OrchestratorRoute.DeepLinkScheme}://command/{id}");
    }

    /// <summary>
    /// Registers the Orchestrator's relays and native calls on a window's host once its WebView2 is ready, and drops them
    /// when it goes: the main window and each one the page opens on a route (Open in own window, M.ORCH-T4603).
    /// </summary>
    private void Attach(WebShellWindow window)
    {
        IDisposable? webShell = null;
        window.HostAttached += (_, host) => webShell = OrchestratorWebShell.Register(host, window.WebView!.CoreWebView2, window,
            new OrchestratorWebShellOptions { RelayHost = _relay, Platform = "MAUI", TrayDaemon = _tray.SetDaemon });
        window.HostFailed += (_, ex) => window.Page?.DisplayAlertAsync("WebView2 did not start", ex.Message, "OK");
        window.Destroying += (_, _) =>
        {
            webShell?.Dispose();
            _windows.Remove(window);
            // The app ends with its last window, as Electron's does; free the lock for the next launch.
            if (_windows.Count == 0) _instance?.Dispose();
        };
        _windows.Add(window);
    }

    /// <summary>
    /// A later launch's orchestrator:// link reaches the page through the kit (M.ORCH-T4604), as in Electron; a bare route
    /// (#/tickets, /code/cli/abc) is handed over as the link it names.
    /// </summary>
    private void RouteSecondLaunch(IReadOnlyList<string> args)
    {
        var window = _windows.FirstOrDefault();
        var first = args.FirstOrDefault();
        if (window is null || first is null || first.StartsWith(OrchestratorRoute.DeepLinkScheme + ":", StringComparison.OrdinalIgnoreCase)) return;
        if (OrchestratorRoute.Parse(first) is { } route) window.RouteDeepLink(route.DeepLink());
    }

    /// <summary>"MindAttic Orchestrator v1052 (MAUI)": N is the connected UiHost's version, kept once seen and left out before (M.ORCH-T4299).</summary>
    private string WindowTitle()
    {
        _version = _host.Endpoint?.HostVersion.Split('.')[0] ?? _version;
        return _version is null ? "MindAttic Orchestrator (MAUI)" : $"MindAttic Orchestrator v{_version} (MAUI)";
    }
}
