using System.IO;
using System.Text.Json;
using MindAttic.Orchestrator.Ui.Contract;

namespace MindAttic.Orchestrator.WpfShell.Code.Sidebar;

/// <summary>
/// The sidebar's shared state (M.ORCH-T4466): a machine's or a login's expansion is the mesh's, sent with
/// cmd.sidebar.setExpanded and drawn from the sidebar slice, as Electron's expansionChanges; the width is the layout slice's,
/// a drag sending cmd.layout.sidebarWidth.
/// </summary>
public static class SidebarState
{
    /// <summary>cmd.layout.sidebarWidth's bounds, in pixels.</summary>
    public const double MinWidth = 120;

    public const double MaxWidth = 1600;

    /// <summary>The width before the layout slice holds one.</summary>
    public const double DefaultWidth = 260;

    /// <summary>The layout slice's width in bounds, or the default when it holds none.</summary>
    public static double WidthOf(LayoutSlice? layout) =>
        layout?.SidebarWidth is { } width ? Math.Clamp(width, MinWidth, MaxWidth) : DefaultWidth;

    /// <summary>
    /// The cmd.sidebar.setExpanded call that makes <paramref name="item"/>'s node <paramref name="open"/>, or null when the
    /// slice already says so or the row is not a machine or a login.
    /// </summary>
    public static CmdSidebarSetExpandedParams? ChangeOf(SidebarItem item, bool open) =>
        open == item.Expanded ? null
        : item.Kind == SidebarRowKind.Machine ? new(item.Machine.NodeId, open)
        : item is { Kind: SidebarRowKind.Login, Login: { } login } ? new(item.Machine.NodeId, open, login.Email)
        : null;
}

/// <summary>
/// The order of the sidebar's panels and the ones collapsed (M.ORCH-T4466), kept on this machine as Electron's shell keeps
/// its sidebar layout in local storage.
/// </summary>
public sealed record SidebarPanels(IReadOnlyList<string> Order, IReadOnlyList<string> Collapsed)
{
    public static readonly SidebarPanels Default = new([], []);

    private static string File => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MindAttic", "Orchestrator.WpfShell", "orchestrator.sidebar.panels.json");

    /// <summary>The kept layout; anything unreadable is the default.</summary>
    public static SidebarPanels Read()
    {
        try
        {
            using var json = JsonDocument.Parse(System.IO.File.ReadAllText(File));
            return new(Strings(json.RootElement, "order"), Strings(json.RootElement, "collapsed"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return Default;
        }
    }

    private static List<string> Strings(JsonElement root, string name) =>
        root.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? [.. list.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!)]
            : [];

    /// <summary>Keeps the layout; when it can't be written it is kept for this run only.</summary>
    public void Keep()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File)!);
            System.IO.File.WriteAllText(File, JsonSerializer.Serialize(new { order = Order, collapsed = Collapsed }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
