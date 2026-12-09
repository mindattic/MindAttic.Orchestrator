using System.Windows;
using MindAttic.Orchestrator.WpfShell.Hosting;

namespace MindAttic.Orchestrator.WpfShell;

public partial class MainWindow : Window
{
    private readonly ShellHost _host = ((App)Application.Current).Host;

    public MainWindow()
    {
        InitializeComponent();
        _host.Changed += OnHostChanged;
        Closed += (_, _) => _host.Changed -= OnHostChanged;
        ShowTitle();
    }

    private void OnHostChanged() => Dispatcher.BeginInvoke(ShowTitle);

    private void ShowTitle() => Title = _host.WindowTitle();
}
