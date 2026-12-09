using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MindAttic.Orchestrator.Ui.Contract;

namespace MindAttic.Orchestrator.WpfShell.Code.Tabs;

/// <summary>
/// Rename tab (M.ORCH-T4473), as WPF's RenameTabModal: the CLI's name, selected; Save or Enter sends cmd.tab.rename with the
/// typed name unless it is blank or unchanged (Electron's renameCall), Reset sends the name built from its repo (Core takes
/// it as clearing the CLI's own), Cancel or Esc changes nothing.
/// </summary>
public partial class RenameTabModal : UserControl
{
    private readonly TabEntry _tab;
    private readonly Action _close;

    public RenameTabModal(TabEntry tab, Action close)
    {
        InitializeComponent();
        _tab = tab;
        _close = close;
        NameBox.Text = tab.Title;
        Reset.IsEnabled = !string.IsNullOrWhiteSpace(tab.Repo);
        Loaded += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            Keyboard.Focus(NameBox);
            NameBox.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void OnSave(object sender, RoutedEventArgs e) => Rename(NameBox.Text);

    private void OnReset(object sender, RoutedEventArgs e) => Rename(_tab.Repo);

    private void OnCancel(object sender, RoutedEventArgs e) => _close();

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            Rename(NameBox.Text);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _close();
        }
    }

    private void Rename(string? typed)
    {
        var title = typed?.Trim() ?? "";
        if (title.Length > 0 && title != _tab.Title)
            TabActions.Send(this, OrchestratorMethodNames.CmdTabRename, new CmdTabRenameParams(_tab.Id, title), $"Couldn't rename {_tab.Title}.");
        _close();
    }
}
