using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MindAttic.Orchestrator.WpfShell.Shell.Commands;

namespace MindAttic.Orchestrator.WpfShell.Shell;

/// <summary>
/// The menu bar (M.ORCH-T4377). Each item's Tag names a <see cref="ShellCommand"/>: choosing the item runs it, the item
/// shows the command's key, and it is disabled while the command can't run or no module registered it. A command's key
/// runs it anywhere in the window.
/// </summary>
public partial class MenuBar : UserControl
{
    private readonly CommandRegistry _commands = ((App)Application.Current).Modules.Commands;
    private readonly Navigator _navigator = ((App)Application.Current).Navigator;
    private readonly List<KeyBinding> _keys = [];
    private Window? _window;

    public MenuBar()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        OnUnloaded(sender, e);
        _navigator.Changed += Refresh;
        Refresh();
        _window = Window.GetWindow(this);
        if (_window is null) return;
        var gestures = new KeyGestureConverter();
        foreach (var command in _commands.All)
        {
            if (command.Accelerator is null) continue;
            var binding = new KeyBinding(new RunCommand(_commands, command.Id), (KeyGesture)gestures.ConvertFromInvariantString(command.Accelerator)!);
            _keys.Add(binding);
            _window.InputBindings.Add(binding);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _navigator.Changed -= Refresh;
        foreach (var binding in _keys) _window?.InputBindings.Remove(binding);
        _keys.Clear();
        _window = null;
    }

    private void OnSubmenuOpened(object sender, RoutedEventArgs e) => Refresh();

    /// <summary>Sets every item's enabled state and key from its command.</summary>
    private void Refresh()
    {
        foreach (var menu in Bar.Items.OfType<MenuItem>())
            foreach (var item in menu.Items.OfType<MenuItem>())
            {
                if (item.Tag is not string id) continue;
                item.IsEnabled = _commands.CanRun(id);
                item.InputGestureText = _commands.Find(id)?.Accelerator ?? "";
            }
    }

    private void OnItemClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is MenuItem { Tag: string id }) _commands.Run(id);
    }

    private sealed class RunCommand(CommandRegistry commands, string id) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }

        public bool CanExecute(object? parameter) => commands.CanRun(id);

        public void Execute(object? parameter) => commands.Run(id);
    }
}
