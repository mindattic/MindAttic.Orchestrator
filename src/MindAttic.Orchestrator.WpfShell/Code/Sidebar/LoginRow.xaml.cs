using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using MindAttic.Components.Wpf.Controls;

namespace MindAttic.Orchestrator.WpfShell.Code.Sidebar;

/// <summary>
/// A login's row in the tree (M.ORCH-T4409): its <see cref="Card"/> is the login's <see cref="LoginCardView"/> from the logins
/// and charts slices, looked up by its email whenever the node's row changes. A bar's tip counts down to its reset afresh
/// each time it opens.
/// </summary>
public partial class LoginRow : UserControl
{
    public static readonly DependencyProperty CardProperty = DependencyProperty.Register(
        nameof(Card), typeof(LoginCardView), typeof(LoginRow));

    private SidebarRow? _row;

    public LoginRow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Watch((DataContext as MaTreeNode)?.Tag as SidebarRow);
    }

    public LoginCardView? Card
    {
        get => (LoginCardView?)GetValue(CardProperty);
        set => SetValue(CardProperty, value);
    }

    private void Watch(SidebarRow? row)
    {
        if (_row is not null) _row.PropertyChanged -= OnRowChanged;
        _row = row;
        if (_row is not null) _row.PropertyChanged += OnRowChanged;
        Look();
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SidebarRow.Item)) Look();
    }

    private void Look() => Card = _row?.Item.Login is { } login ? LoginCards.Shared.Of(login.Email) : null;

    private void OnBarToolTipOpening(object sender, ToolTipEventArgs e) =>
        ((sender as FrameworkElement)?.DataContext as UsageBarView)?.Refresh();
}
