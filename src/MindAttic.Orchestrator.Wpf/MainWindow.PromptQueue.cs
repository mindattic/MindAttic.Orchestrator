using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Wpf.ViewModels;

namespace MindAttic.Orchestrator.Wpf;

/// <summary>The prompt queue under the terminal (M.ORCH-T3167, PromptQueueList): drag or Alt+Up/Alt+Down reorders, double-click or F2
/// edits an item's text in place (Enter keeps it, Esc or leaving the box drops it), Delete or the item's right-click menu cancels it.
/// Every change goes through the selected pane's <see cref="PromptQueueViewModel"/>, which refuses an item already being sent.</summary>
public partial class MainWindow
{
    private Point? queueDragStart;

    private PromptQueueViewModel? SelectedQueue => PromptQueueList.DataContext as PromptQueueViewModel;

    private ListBoxItem? QueueContainerAt(DependencyObject? source) =>
        source is null ? null : ItemsControl.ContainerFromElement(PromptQueueList, source) as ListBoxItem;

    private void PromptQueueList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox || SelectedQueue is not { } queue || PromptQueueList.SelectedItem is not QueuedPrompt item) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        if (alt && key is Key.Up or Key.Down)
        {
            e.Handled = true;
            if (queue.MoveBy(item, key == Key.Up ? -1 : 1)) ReselectQueueItem(item.Id);
        }
        else if (!alt && key == Key.F2)
        {
            e.Handled = true;
            BeginQueueEdit(item);
        }
        else if (!alt && key == Key.Delete)
        {
            e.Handled = true;
            queue.Cancel(item);
        }
    }

    /// <summary>Selects and focuses the item <paramref name="id"/> again after a move replaced its row.</summary>
    private void ReselectQueueItem(string id)
    {
        if (PromptQueueList.Items.OfType<QueuedPrompt>().FirstOrDefault(p => p.Id == id) is not { } moved) return;
        PromptQueueList.SelectedItem = moved;
        PromptQueueList.ScrollIntoView(moved);
        Dispatcher.BeginInvoke(() => (PromptQueueList.ItemContainerGenerator.ContainerFromItem(moved) as ListBoxItem)?.Focus(), DispatcherPriority.Input);
    }

    private void PromptQueueList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        queueDragStart = null;
        if (e.OriginalSource is DependencyObject source && FindAncestor<TextBox>(source) is not null) return;
        if (QueueContainerAt(e.OriginalSource as DependencyObject) is not { DataContext: QueuedPrompt item }) return;
        if (e.ClickCount == 2)
        {
            e.Handled = true;
            BeginQueueEdit(item);
            return;
        }
        queueDragStart = e.GetPosition(PromptQueueList);
    }

    private void PromptQueueList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (queueDragStart is not { } start || e.LeftButton != MouseButtonState.Pressed) { queueDragStart = null; return; }
        var moved = e.GetPosition(PromptQueueList) - start;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        queueDragStart = null;
        if (SelectedQueue is not { } queue || QueueContainerAt(e.OriginalSource as DependencyObject) is not { DataContext: QueuedPrompt item }
            || !queue.CanChange(item)) return;
        DragDrop.DoDragDrop(PromptQueueList, item, DragDropEffects.Move);
    }

    private void PromptQueueList_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetData(typeof(QueuedPrompt)) is QueuedPrompt ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    /// <summary>Drops the dragged item at the row it lands on (taking that row's place), or last when it lands below every row.</summary>
    private void PromptQueueList_Drop(object sender, DragEventArgs e)
    {
        if (SelectedQueue is not { } queue || e.Data.GetData(typeof(QueuedPrompt)) is not QueuedPrompt item) return;
        e.Handled = true;
        var index = QueueContainerAt(e.OriginalSource as DependencyObject) is { DataContext: QueuedPrompt target }
            ? queue.Items.IndexOf(target)
            : queue.Items.Count;
        if (index >= 0 && queue.Move(item, index)) ReselectQueueItem(item.Id);
    }

    private void PromptQueueList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (SelectedQueue is not { } queue || QueueContainerAt(e.OriginalSource as DependencyObject) is not { DataContext: QueuedPrompt item } container) return;
        e.Handled = true;
        PromptQueueList.SelectedItem = item;
        var changeable = queue.CanChange(item);
        var menu = DropdownMenu(container, "Queued prompt", e.CursorLeft < 0 ? PlacementMode.Bottom : PlacementMode.MousePoint);
        var edit = DropdownItem("", "Edit");
        edit.InputGestureText = "F2";
        edit.IsEnabled = changeable;
        edit.Click += (_, _) => BeginQueueEdit(item);
        menu.Items.Add(edit);
        var cancel = DropdownItem("", "Cancel");
        cancel.InputGestureText = "Del";
        cancel.IsEnabled = changeable;
        cancel.ToolTip = changeable ? "Take this prompt out of the queue before it's sent" : "Being sent now; it can no longer be cancelled";
        cancel.Click += (_, _) => queue.Cancel(item);
        menu.Items.Add(cancel);
        menu.IsOpen = true;
    }

    /// <summary>Swaps <paramref name="item"/>'s text for its TextBox, all selected; nothing when it is already being sent.</summary>
    private void BeginQueueEdit(QueuedPrompt item)
    {
        if (SelectedQueue is not { } queue || !queue.CanChange(item)
            || PromptQueueList.ItemContainerGenerator.ContainerFromItem(item) is not ListBoxItem container
            || FindDescendant<TextBox>(container, "PromptQueueItemEdit") is not { } box
            || FindDescendant<TextBlock>(container, "PromptQueueItemText") is not { } text) return;
        box.Tag = item;
        box.Text = item.Text;
        text.Visibility = Visibility.Collapsed;
        box.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(() =>
        {
            if (!ReferenceEquals(box.Tag, item)) return;
            box.Focus();
            Keyboard.Focus(box);
            box.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void PromptQueueItemEdit_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box || e.Key is not (Key.Enter or Key.Return or Key.Escape)) return;
        e.Handled = true;
        EndQueueEdit(box, commit: e.Key != Key.Escape);
    }

    private void PromptQueueItemEdit_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox box) EndQueueEdit(box, commit: false);
    }

    private void EndQueueEdit(TextBox box, bool commit)
    {
        if (box.Tag is not QueuedPrompt item) return;
        box.Tag = null; // first: hiding the focused box raises LostKeyboardFocus, which must find no edit left to end
        try { if (commit) SelectedQueue?.Edit(item, box.Text); }
        finally
        {
            box.Visibility = Visibility.Collapsed;
            if (box.Parent is Grid cell) foreach (var text in cell.Children.OfType<TextBlock>()) text.Visibility = Visibility.Visible;
            if (commit) ReselectQueueItem(item.Id);
        }
    }

    private static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node is not null and not T) node = node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        return node as T;
    }

    private static T? FindDescendant<T>(DependencyObject node, string name) where T : FrameworkElement
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (child is T { } match && match.Name == name) return match;
            if (FindDescendant<T>(child, name) is { } deeper) return deeper;
        }
        return null;
    }
}
