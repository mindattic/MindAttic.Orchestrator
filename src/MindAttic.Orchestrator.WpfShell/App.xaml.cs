using System.IO;
using System.Windows;
using MindAttic.Components.Wpf.WebShell;
using MindAttic.Orchestrator.Client.Routing;
using MindAttic.Orchestrator.WebShell;
using MindAttic.Orchestrator.WpfShell.Hosting;
using MindAttic.Orchestrator.WpfShell.Shell;

namespace MindAttic.Orchestrator.WpfShell;

public partial class App : Application
{
    /// <summary>The single-instance lock's name: a second launch hands its command line to the first and exits.</summary>
    private const string InstanceName = "MindAttic.Orchestrator.WpfShell";

    /// <summary>The folder beside the exe the shared renderer's bundle (src\MindAttic.Orchestrator.WebView\dist) is copied to.</summary>
    private const string RendererFolder = "renderer";

    private WebShellSingleInstance? _instance;
    private IDisposable? _webShell;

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
    /// argument is the page's start route.
    /// </summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        WebShellWindow? window = null;
        _instance = WebShellSingleInstance.Acquire(InstanceName, () => window);
        if (_instance is null)
        {
            Shutdown();
            return;
        }

        Host = new ShellHost();
        Host.Start();

        var route = OrchestratorRoute.Parse(e.Args.FirstOrDefault());
        window = new WebShellWindow(new WebShellWindowOptions
        {
            BundleFolder = Path.Combine(AppContext.BaseDirectory, RendererFolder),
            StartPath = route is null ? "index.html" : $"index.html#{route.Path()}",
            AppName = "MindAttic Orchestrator",
            Title = Host.WindowTitle(),
#if DEBUG
            DevTools = true,
#endif
        });
        window.HostAttached += (_, host) => _webShell = OrchestratorWebShell.Register(host, window.WebView.CoreWebView2, window,
            new OrchestratorWebShellOptions { RelayHost = Host.Relay, Platform = "WPF" });
        window.HostFailed += (_, ex) => MessageBox.Show(window, ex.Message, "WebView2 did not start");
        window.Closed += (_, _) => _webShell?.Dispose();
        MainWindow = window;
        window.Show();
    }

    /// <summary>Closes the socket off the UI thread, waiting no longer than a hello may take; UiHost keeps running.</summary>
    protected override void OnExit(ExitEventArgs e)
    {
        if (Host is not null) Task.Run(async () => await Host.DisposeAsync()).Wait(Host.Options.HelloTimeoutMs);
        _instance?.Dispose();
        base.OnExit(e);
    }
}
