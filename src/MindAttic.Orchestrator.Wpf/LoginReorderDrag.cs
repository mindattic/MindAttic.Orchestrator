using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using MindAttic.Orchestrator.Wpf.ViewModels;

namespace MindAttic.Orchestrator.Wpf;

/// <summary>
/// Drag a login up or down within its machine's group in the sidebar to reorder it, for every node in the mesh (M.ORCH-T3172): a
/// plain press on a login's own row (its header, not one of its CLIs, family groups or buttons) moved past the system drag threshold
/// starts it, a line shows where it lands, and the drop writes the shared order (<see cref="MainViewModel.MoveSidebarLogin"/> over
/// <c>MeshSidebar.MoveLogin</c>), so the login sits there on every node. This machine's own logins move within the tree
/// (<c>LoginTree</c>), another machine's within its own pane (<c>MeshMachineGroups</c>); a login never leaves its machine's group.
/// <para>A Ctrl press is <see cref="LoginDragDrop"/>'s quick-switch drag: its window-level tunnel marks the press handled first, so
/// this never sees it. A CLI row's own reorder/transfer drag starts on the CLI's row, which this leaves alone.</para>
/// </summary>
internal static class LoginReorderDrag
{
    private const string Format = "MindAttic.Orchestrator.LoginReorder";

    /// <summary>What is dragged: <see cref="Login"/> among <see cref="Machine"/>'s logins (null: this machine's own).</summary>
    private sealed record Dragged(string? Machine, string Login);

    /// <param name="window">The dashboard, whose view model takes the drop.</param>
    /// <param name="hereTree">This machine's login tree (items: <see cref="MainViewModel"/>).</param>
    /// <param name="remoteGroups">Every other machine's pane (items: <see cref="MeshSidebarMachine"/>, each listing <see cref="MeshSidebarLogin"/>s).</param>
    public static void Attach(Window window, ItemsControl hereTree, ItemsControl remoteGroups)
    {
        Dragged? pressed = null;
        Point pressedAt = default;
        FrameworkElement? lineRow = null;
        LineAdorner? line = null;

        void ClearLine()
        {
            if (line is { } l && lineRow is { } r) AdornerLayer.GetAdornerLayer(r)?.Remove(l);
            line = null;
            lineRow = null;
        }

        void ShowLine(FrameworkElement row, bool below)
        {
            if (ReferenceEquals(row, lineRow) && line?.Below == below) return;
            ClearLine();
            if (AdornerLayer.GetAdornerLayer(row) is not { } layer) return;
            line = new LineAdorner(row, below, (window.TryFindResource("MaAccent") as Brush) ?? SystemColors.HighlightBrush);
            lineRow = row;
            layer.Add(line);
        }

        void Wire(ItemsControl list, bool here)
        {
            list.AllowDrop = true;
            list.PreviewMouseLeftButtonDown += (_, e) =>
            {
                pressed = e.OriginalSource is DependencyObject hit ? SourceOf(list, hit, here) : null;
                pressedAt = e.GetPosition(window);
            };
            list.PreviewMouseLeftButtonUp += (_, _) => pressed = null;
            list.PreviewMouseMove += (_, e) =>
            {
                if (pressed is not { } dragged || e.LeftButton != MouseButtonState.Pressed) return;
                var now = e.GetPosition(window);
                if (Math.Abs(now.X - pressedAt.X) < SystemParameters.MinimumHorizontalDragDistance
                    && Math.Abs(now.Y - pressedAt.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                pressed = null;
                try { DragDrop.DoDragDrop(list, new DataObject(Format, dragged), DragDropEffects.Move); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { OrchestratorLog.For("Dashboard").Error(ex, "Starting a login reorder drag failed; contained"); }
                finally { ClearLine(); }
            };
            list.PreviewDragOver += (_, e) =>
            {
                // Any other drag (LoginDragDrop's quick switch, a CLI row's reorder or transfer) is left to its own handlers.
                if (e.Data.GetData(Format) is not Dragged dragged) return;
                e.Handled = true;
                if (e.OriginalSource is DependencyObject hit && TargetOf(list, hit, here, dragged) is { } target)
                {
                    e.Effects = DragDropEffects.Move;
                    ShowLine(target.Row, Below(target.Row, e));
                }
                else
                {
                    e.Effects = DragDropEffects.None;
                    ClearLine();
                }
            };
            list.PreviewDragLeave += (_, e) => { if (e.Data.GetDataPresent(Format)) ClearLine(); };
            list.PreviewDrop += (_, e) =>
            {
                if (e.Data.GetData(Format) is not Dragged dragged) return;
                e.Handled = true;
                ClearLine();
                if (e.OriginalSource is not DependencyObject hit || TargetOf(list, hit, here, dragged) is not { } target
                    || window.DataContext is not MainViewModel model) return;
                if (Dropped(target.Shown, dragged.Login, target.Login, Below(target.Row, e)) is { } order)
                    model.MoveSidebarLogin(dragged.Machine, order, dragged.Login);
            };
        }

        Wire(hereTree, here: true);
        Wire(remoteGroups, here: false);
    }

    /// <summary>The login a press on <paramref name="hit"/> would drag: one whose own row it is (the nearest data context is the login
    /// itself, so a CLI row, a family group or a presence mark under it doesn't count) and not a button's press. The global login's
    /// tab is dragged as that login's email (<see cref="MainViewModel.MeshLogin"/>, M.ORCH-T3552), as every other node lists it.</summary>
    private static Dragged? SourceOf(ItemsControl list, DependencyObject hit, bool here)
    {
        if (ElementOf(hit) is not { } element || InsideButton(element, list)) return null;
        return element.DataContext switch
        {
            MainViewModel { MeshLogin: { Length: > 0 } email } tab when here
                && ItemsControl.ContainerFromElement(list, element) is FrameworkElement { DataContext: var owner } && ReferenceEquals(owner, tab) => new(null, email),
            MeshSidebarLogin { Login.Length: > 0 } login when !here => new(login.Machine, login.Login),
            _ => null,
        };
    }

    /// <summary>Where a drag over <paramref name="hit"/> would land: the login row it is over (anywhere in that login's node) in the
    /// same machine's group as <paramref name="dragged"/>, with that group's logins as listed; null anywhere else.</summary>
    private static (FrameworkElement Row, string Login, IReadOnlyList<string> Shown)? TargetOf(ItemsControl list, DependencyObject hit, bool here, Dragged dragged)
    {
        if (here)
        {
            if (dragged.Machine is not null || ItemsControl.ContainerFromElement(list, hit) is not FrameworkElement { DataContext: MainViewModel tab } row) return null;
            return (row, tab.MeshLogin ?? "", [.. list.Items.OfType<MainViewModel>().Select(t => t.MeshLogin ?? "")]);
        }
        if (dragged.Machine is null) return null;
        for (var node = ElementOf(hit); node is not null; node = Parent(node) as FrameworkElement)
        {
            if (node.DataContext is MeshSidebarMachine) return null;
            if (node.DataContext is not MeshSidebarLogin login) continue;
            if (!login.Machine.Equals(dragged.Machine, StringComparison.OrdinalIgnoreCase)
                || ItemsControl.ContainerFromElement(null!, node) is not FrameworkElement row
                || ItemsControl.ContainerFromElement(list, row) is not FrameworkElement { DataContext: MeshSidebarMachine group }) return null;
            return (row, login.Login, [.. group.Logins.Select(l => l.Login)]);
        }
        return null;
    }

    /// <summary><paramref name="shown"/> (a group's logins as listed) with <paramref name="moved"/> taken out and put back just above
    /// <paramref name="target"/>, or just below it when <paramref name="below"/>; null when that changes nothing.</summary>
    internal static IReadOnlyList<string>? Dropped(IReadOnlyList<string> shown, string moved, string target, bool below)
    {
        if (moved.Equals(target, StringComparison.OrdinalIgnoreCase)) return null;
        var list = shown.ToList();
        var from = list.FindIndex(l => l.Equals(moved, StringComparison.OrdinalIgnoreCase));
        if (from < 0) return null;
        list.RemoveAt(from);
        var at = list.FindIndex(l => l.Equals(target, StringComparison.OrdinalIgnoreCase));
        if (at < 0) return null;
        list.Insert(below ? at + 1 : at, moved);
        return list.SequenceEqual(shown, StringComparer.OrdinalIgnoreCase) ? null : list;
    }

    private static bool Below(FrameworkElement row, DragEventArgs e) => e.GetPosition(row).Y >= row.ActualHeight / 2;

    /// <summary>The nearest framework element at or above <paramref name="hit"/> (a run of text has none of its own).</summary>
    private static FrameworkElement? ElementOf(DependencyObject? hit)
    {
        for (var node = hit; node is not null; node = Parent(node))
            if (node is FrameworkElement element) return element;
        return null;
    }

    private static DependencyObject? Parent(DependencyObject node) =>
        node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);

    private static bool InsideButton(DependencyObject source, DependencyObject stop)
    {
        for (var node = source; node is not null && !ReferenceEquals(node, stop); node = Parent(node))
            if (node is System.Windows.Controls.Primitives.ButtonBase) return true;
        return false;
    }

    /// <summary>The 2px line across the row a dragged login lands above or below.</summary>
    private sealed class LineAdorner : Adorner
    {
        private readonly Brush brush;

        public LineAdorner(UIElement row, bool below, Brush brush) : base(row)
        {
            Below = below;
            this.brush = brush;
            IsHitTestVisible = false;
        }

        public bool Below { get; }

        protected override void OnRender(DrawingContext dc)
        {
            var size = AdornedElement.RenderSize;
            dc.DrawRectangle(brush, null, new Rect(0, Below ? size.Height - 1 : -1, size.Width, 2));
        }
    }
}
