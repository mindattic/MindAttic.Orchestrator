using System.Windows;
using System.Windows.Controls;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.Slices;

namespace MindAttic.Orchestrator.WpfShell.Shell;

/// <summary>
/// The status bar's host.info (M.ORCH-T4369), as Electron's HostInfoStatus.tsx: UiHost's version and build, the node when
/// this machine is in a mesh, the machine as its tooltip; nothing before the slice arrives. It shows at the bar's end, at
/// statusItems.ts's order for host-info.
/// </summary>
public sealed class HostInfoModule : IShellModule
{
    public void Register(ShellRegistry registry) => registry.StatusItem(() => Create(registry), order: 30, side: StatusSide.End);

    /// <summary>"v884 · Release · node 1a2b" (the node part only when this machine is enrolled in a mesh), as hostInfo.ts.</summary>
    public static string Describe(HostInfo info) =>
        string.Join(" · ", [info.AppVersion, info.Build.ToString(), .. info.NodeId is { Length: > 0 } node ? [$"node {node}"] : Array.Empty<string>()]);

    private static FrameworkElement Create(ShellRegistry registry)
    {
        var text = new TextBlock { Margin = new Thickness(8, 2, 8, 2), Visibility = Visibility.Collapsed };
        text.SetResourceReference(TextBlock.ForegroundProperty, "MaMuted");
        var slice = new SliceViewModel<HostInfo>(registry.Host.Client, OrchestratorStatePaths.HostInfo, text.Dispatcher);
        slice.PropertyChanged += (_, _) =>
        {
            text.Text = slice.Value is { } info ? Describe(info) : "";
            text.ToolTip = slice.Value?.Machine;
            text.Visibility = slice.Value is null ? Visibility.Collapsed : Visibility.Visible;
        };
        text.Loaded += (_, _) =>
        {
            if (Window.GetWindow(text) is { } window) window.Closed += (_, _) => slice.Dispose();
        };
        return text;
    }
}
