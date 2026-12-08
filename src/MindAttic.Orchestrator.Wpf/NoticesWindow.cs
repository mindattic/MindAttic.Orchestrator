using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Ui.Dashboard.Notices;
using MindAttic.Orchestrator.Wpf.ViewModels;

namespace MindAttic.Orchestrator.Wpf;

/// <summary>
/// The status bar's notifications icon's window (M.ORCH-T2723): every red and orange status-bar message in full, with what its
/// tooltip says (the workspace problems' whole list), as selectable text, and a Copy all for the lot. The bar cuts them off.
/// </summary>
internal sealed class NoticesWindow : Window
{
    internal NoticesWindow(IReadOnlyList<StatusNotice> notices, Action<StatusNotice>? dismiss = null)
    {
        Title = "Notifications";
        Width = 720;
        Height = 480;
        MinWidth = 360;
        MinHeight = 240;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        MaWindow.SetThemedTitleBar(this, true);
        SetResourceReference(BackgroundProperty, "MaChrome");
        SetResourceReference(ForegroundProperty, "MaText");

        var list = new StackPanel();
        if (notices.Count == 0)
        {
            var none = new TextBlock { Text = "No problems or warnings." };
            none.SetResourceReference(StyleProperty, "MaMutedText");
            list.Children.Add(none);
        }
        foreach (var notice in notices)
        {
            var item = new StackPanel();
            var text = new TextBox
            {
                Text = notice.Text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold,
                BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent, Padding = new Thickness(0),
            };
            text.SetResourceReference(ForegroundProperty, notice.IsError ? "MaBad" : "MaWarn");
            item.Children.Add(text);
            if (notice.Detail.Length > 0)
            {
                var detail = new TextBox
                {
                    Text = notice.Detail, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
                    BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent, Padding = new Thickness(0),
                };
                detail.SetResourceReference(ForegroundProperty, "MaText");
                item.Children.Add(detail);
            }
            // Dismissed on every node until its message changes (M.ORCH-T2953).
            if (dismiss is not null && notice.Id.Length > 0)
            {
                var button = new Button { Content = "Dismiss", HorizontalAlignment = HorizontalAlignment.Left, ToolTip = "Hides this message on every machine in the mesh until it changes" };
                button.SetResourceReference(StyleProperty, "MaButton");
                button.SetResourceReference(MarginProperty, "SpaceTS");
                button.Click += (_, _) =>
                {
                    dismiss(notice);
                    list.Children.Remove(item);
                };
                item.Children.Add(button);
            }
            item.Children.Add(new Border { Height = 12 });
            list.Children.Add(item);
        }
        var scroll = new ScrollViewer
        {
            Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };

        var copy = new Button { Content = "_Copy all", IsEnabled = notices.Count > 0, ToolTip = "Copies every message and its detail to the clipboard" };
        copy.SetResourceReference(StyleProperty, "MaButton");
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(MainViewModel.NoticesText(notices)); }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or InvalidOperationException) { /* the clipboard is held: nothing copied */ }
        };
        var close = new Button { Content = "_Close", IsCancel = true, IsDefault = true };
        close.SetResourceReference(StyleProperty, "MaPrimaryButton");
        close.SetResourceReference(MarginProperty, "SpaceLS");

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        footer.SetResourceReference(MarginProperty, "SpaceTS");
        footer.Children.Add(copy);
        footer.Children.Add(close);

        var panel = new DockPanel();
        panel.SetResourceReference(MarginProperty, "SpaceL");
        DockPanel.SetDock(footer, Dock.Bottom);
        panel.Children.Add(footer);
        panel.Children.Add(scroll);
        Content = panel;

        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
    }
}
