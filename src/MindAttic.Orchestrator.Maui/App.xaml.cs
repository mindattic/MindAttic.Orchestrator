using MindAttic.Orchestrator.Client.Hosting;

namespace MindAttic.Orchestrator.Maui;

public partial class App : Application
{
    private readonly HostConnection _host;
    private string? _version;

    public App(HostConnection host)
    {
        InitializeComponent();
        _host = host;
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var window = new Window(new MainPage());
        _host.StateChanged += _ => window.Dispatcher.Dispatch(() => window.Title = WindowTitle());
        window.Title = WindowTitle();
        return window;
    }

    /// <summary>"MindAttic Orchestrator v1052 (MAUI)": N is the connected UiHost's version, kept once seen and left out before (M.ORCH-T4299).</summary>
    private string WindowTitle()
    {
        _version = _host.Endpoint?.HostVersion.Split('.')[0] ?? _version;
        return _version is null ? "MindAttic Orchestrator (MAUI)" : $"MindAttic Orchestrator v{_version} (MAUI)";
    }
}