using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MindAttic.Orchestrator.Ui.Contract;

namespace MindAttic.Orchestrator.WpfShell.Code.Tabs;

/// <summary>
/// Close CLI? (M.ORCH-T4473), as WPF's CloseCliModal and Electron's confirm before cmd.tab.close: "Close {name}?" with Cancel
/// focused; Close sends cmd.tab.close and closes the modal, anything else keeps the CLI.
/// </summary>
public partial class CloseCliModal : UserControl
{
    private readonly TabEntry _tab;
    private readonly Action _close;

    public CloseCliModal(TabEntry tab, Action close)
    {
        InitializeComponent();
        _tab = tab;
        _close = close;
        Question.Text = $"Close {tab.Title}?";
        Loaded += (_, _) => Dispatcher.BeginInvoke(() => Keyboard.Focus(Cancel), DispatcherPriority.Input);
    }

    private void OnCancel(object sender, RoutedEventArgs e) => _close();

    private void OnClose(object sender, RoutedEventArgs e)
    {
        TabActions.Send(this, OrchestratorMethodNames.CmdTabClose, new CmdTabCloseParams(_tab.Id), $"Couldn't close {_tab.Title}.");
        _close();
    }
}
