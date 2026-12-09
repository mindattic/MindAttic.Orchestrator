using System.IO;
using System.Windows;
using MindAttic.Components.Wpf.WebShell;
using MindAttic.Orchestrator.Client.Routing;
using MindAttic.Orchestrator.WebShell;
using MindAttic.Orchestrator.WebShell.Native;
using MindAttic.Orchestrator.WpfShell.Hosting;
using MindAttic.Orchestrator.WpfShell.Shell;

namespace MindAttic.Orchestrator.WpfShell;

public partial class App : Application
{
    /// <summary>The single-instance lock's name: a second launch hands its command line to the first and exits.</summary>
    private const string InstanceName = "MindAttic.Orchestrator.WpfShell";

    /// <summary>The folder beside the exe the shared renderer's bundle (src\MindAttic.Orchestrator.WebView\dist) is copied to.</summary>
    private const string RendererFolder = "renderer";

    /// <summary>The WebView2 user data folder, the shell's own so the MAUI app (same AppName) can run beside it (M.ORCH-T4606).</summary>
    private static readonly string UserDataFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MindAttic", "Orchestrator", "WebView2", "WpfShell");

    private WebShellSingleInstance? _instance;

    /// <summary>The tray (M.ORCH-T4531): closing or minimizing the main window hides it there; only its Exit quits.</summary>
    private AppTray? _tray;
    private bool _quitting;

    /// <summary>
    /// The open windows, the main one first while it is open: closing it leaves the others open, as in Electron, and a
    /// later launch's link or route goes to the first that is left (M.ORCH-T4609).
    /// </summary>
    private readonly List<WebShellWindow> _windows = [];

    /// <summary>The shell's services, built before the window opens (M.ORCH-T4368).</summary>
    public ShellHost Host { get; private set; } = null!;

    /// <summary>What the native screens' modules registered (M.ORCH-T4369); not built since the window is the shared renderer (M.ORCH-T4588).</summary>
    public ShellRegistry Modules { get; private set; } = null!;

    /// <summary>Where the native screens were (M.ORCH-T4372); not built since the window is the shared renderer (M.ORCH-T4588).</summary>
    public Navigator Navigator { get; private set; } = null!;

    /// <summary>
    /// The window is the WPF kit's WebShellWindow on the shared renderer (M.ORCH-T4588), as Electron's and Tauri's are, with
    /// the Orchestrator's relays and native calls registered once its WebView2 is ready. UiHost is found or started as before;
    /// the page reaches it through the relays, which hold the token. A route or orchestrator:// link given as the first
    /// argument is the page's start route; one a later launch hands over is opened in the page.
    /// </summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _instance = WebShellSingleInstance.Acquire(InstanceName, () => _windows.FirstOrDefault(), (args, _) => RouteSecondLaunch(args));
        if (_instance is null)
        {
            Shutdown();
            return;
        }

        Host = new ShellHost();
        Host.Start();

        var route = OrchestratorRoute.Parse(e.Args.FirstOrDefault());
        var window = new WebShellWindow(new WebShellWindowOptions
        {
            BundleFolder = Path.Combine(AppContext.BaseDirectory, RendererFolder),
            StartPath = route is null ? "index.html" : $"index.html#{route.Path()}",
            AppName = "MindAttic Orchestrator",
            UserDataFolder = UserDataFolder,
            Title = Host.WindowTitle(),
            DeepLinkScheme = OrchestratorRoute.DeepLinkScheme,
            SecondaryWindows = true,
#if DEBUG
            DevTools = true,
#endif
        });
        _tray = new AppTray(id => Dispatcher.BeginInvoke(() => OnTray(id)));
        Attach(window);
        window.WindowOpened += (_, opened) => Attach(opened);
        window.Closing += (_, closing) =>
        {
            if (_quitting) return;
            closing.Cancel = true;
            window.Hide();
        };
        window.StateChanged += (_, _) =>
        {
            if (window.WindowState == WindowState.Minimized) window.Hide();
        };
        MainWindow = window;
        window.Show();
    }

    /// <summary>A tray click (M.ORCH-T4531): Show brings the main window back, New CLI and Restart Daemon show it and run the
    /// page's command as an orchestrator://command link, as Electron's tray does, and Exit quits.</summary>
    private void OnTray(string id)
    {
        if (id == AppTray.Exit)
        {
            _quitting = true;
            Shutdown();
            return;
        }
        if (MainWindow is not WebShellWindow main) return;
        main.Show();
        if (main.WindowState == WindowState.Minimized) main.WindowState = WindowState.Normal;
        main.Activate();
        if (id is AppTray.NewCli or AppTray.RestartDaemon) main.RouteDeepLink($"{OrchestratorRoute.DeepLinkScheme}://command/{id}");
    }

    /// <summary>
    /// Registers the Orchestrator's relays and native calls on a window's host once its WebView2 is ready, and drops them
    /// when it closes: the main window and each one the page opens on a route (Open in own window, M.ORCH-T4600).
    /// </summary>
    private void Attach(WebShellWindow window)
    {
        IDisposable? webShell = null;
        window.HostAttached += (_, host) => webShell = OrchestratorWebShell.Register(host, window.WebView.CoreWebView2, window,
            new OrchestratorWebShellOptions { RelayHost = Host.Relay, Platform = "WPF", TrayDaemon = _tray is { } tray ? tray.SetDaemon : null });
        window.HostFailed += (_, ex) => MessageBox.Show(window, ex.Message, "WebView2 did not start");
        window.Closed += (_, _) =>
        {
            webShell?.Dispose();
            _windows.Remove(window);
        };
        _windows.Add(window);
    }

    /// <summary>
    /// A later launch's orchestrator:// link reaches the page through the kit (M.ORCH-T4601), as in Electron; a bare route
    /// (#/tickets, /code/cli/abc) is handed over as the link it names.
    /// </summary>
    private void RouteSecondLaunch(IReadOnlyList<string> args)
    {
        var window = _windows.FirstOrDefault();
        var first = args.FirstOrDefault();
        if (window is null || first is null || first.StartsWith(OrchestratorRoute.DeepLinkScheme + ":", StringComparison.OrdinalIgnoreCase)) return;
        if (OrchestratorRoute.Parse(first) is { } route) window.RouteDeepLink(route.DeepLink());
    }

    /// <summary>Closes the socket off the UI thread, waiting no longer than a hello may take; UiHost keeps running.</summary>
    protected override void OnExit(ExitEventArgs e)
    {
        if (Host is not null) Task.Run(async () => await Host.DisposeAsync()).Wait(Host.Options.HelloTimeoutMs);
        _tray?.Dispose();
        _instance?.Dispose();
        base.OnExit(e);
    }
}
