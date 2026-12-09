using System.Windows;
using System.Windows.Controls;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.Shell;
using MindAttic.Orchestrator.WpfShell.Slices;

namespace MindAttic.Orchestrator.WpfShell.Code;

/// <summary>
/// Home (M.ORCH-T4372), as Electron's HomePage.tsx: the machine over UiHost's version, build and node from the host.info
/// slice, and "Connecting to the backend..." before it arrives.
/// </summary>
public partial class HomePage : UserControl, IDisposable
{
    private readonly SliceViewModel<HostInfo> _info;

    public HomePage()
    {
        InitializeComponent();
        _info = new SliceViewModel<HostInfo>(((App)Application.Current).Host.Client, OrchestratorStatePaths.HostInfo, Dispatcher);
        _info.PropertyChanged += (_, _) => Show();
    }

    public void Dispose() => _info.Dispose();

    private void Show()
    {
        Readout.Title = _info.Value?.Machine ?? "MindAttic Orchestrator";
        Readout.Description = _info.Value is { } info ? HostInfoModule.Describe(info) : "Connecting to the backend...";
    }
}
