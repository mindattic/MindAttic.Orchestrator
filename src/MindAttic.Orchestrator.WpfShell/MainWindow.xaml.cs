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
        ShowConnection();
        foreach (var item in ((App)Application.Current).Modules.CreateStatusItems()) StatusItems.Children.Add(item);
    }

    private void OnHostChanged() => Dispatcher.BeginInvoke(ShowConnection);

    private void ShowConnection()
    {
        Title = _host.WindowTitle();
        ConnectionStatus.Text = _host.StatusText();
    }
}
