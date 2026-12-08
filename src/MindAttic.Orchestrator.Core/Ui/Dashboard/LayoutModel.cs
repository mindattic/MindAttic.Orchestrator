using System.Globalization;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Ui.Contract;

namespace MindAttic.Orchestrator.Ui.Dashboard;

/// <summary>Sets the sidebar's width in pixels on every mesh node (M.ORCH-T4064).</summary>
public sealed record SetSidebarWidthCommand(int Width)
{
    public const string Name = "cmd.layout.sidebarWidth";
}

/// <summary>Turns Compact layout, the phone layout at any width, on or off on every mesh node (M.ORCH-T4060).</summary>
public sealed record SetCompactLayoutCommand(bool On)
{
    public const string Name = "cmd.layout.compact";
}

/// <summary>
/// The window layout every mesh node shares (M.ORCH-T4064): the sidebar's width, kept in the shared UI state's
/// <see cref="MeshUiKeys.SidebarWidth"/> row and published at the layout slice, so a drag on one node's splitter moves every node's,
/// and whether Compact layout is on (<see cref="MeshUiKeys.SidebarCompact"/>, M.ORCH-T4060).
/// WPF never synced either (its MainWindow only works out a minimum width and goes compact by the window's size), so they are
/// Electron's alone. A row pushed from another node republishes the slice.
/// </summary>
public sealed class LayoutModel
{
    /// <summary>The narrowest and widest sidebar a command may set, in pixels.</summary>
    public const int MinWidth = 120, MaxWidth = 1600;

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DashboardModel, LayoutModel> Owned = [];

    private readonly MeshUiReplica? replica;
    private readonly Dictionary<string, string> local = new(StringComparer.Ordinal);

    /// <summary>The layout over <paramref name="replica"/>; with none (no shared state), kept in this process only.</summary>
    public LayoutModel(MeshUiReplica? replica)
    {
        this.replica = replica;
        if (replica is not null)
            replica.Changed += (_, change) =>
            {
                if (change.Key is MeshUiKeys.SidebarWidth or MeshUiKeys.SidebarCompact) Publish();
            };
        Publish();
    }

    /// <summary><paramref name="model"/>'s one layout model over its shared UI state; made on first use.</summary>
    public static LayoutModel For(DashboardModel model) => Owned.GetValue(model, m => new(m.MeshUi.Replica));

    /// <summary>The layout slice.</summary>
    public UiSliceValue<LayoutSlice> Source { get; } = new(OrchestratorStatePaths.Layout, new(null, false));

    /// <summary>Handles <see cref="SetSidebarWidthCommand"/> and <see cref="SetCompactLayoutCommand"/> on <paramref name="commands"/>.</summary>
    internal static void Add(DashboardCommands commands, DashboardModel model)
    {
        commands.Declare<SetSidebarWidthCommand, bool>(SetSidebarWidthCommand.Name, "the sidebar's splitter (Electron)", Problems);
        commands.Handle<SetSidebarWidthCommand, bool>(SetSidebarWidthCommand.Name, p => For(model).SetSidebarWidth(p.Width));
        commands.Declare<SetCompactLayoutCommand, bool>(SetCompactLayoutCommand.Name, "Dashboard > Compact layout (Electron)");
        commands.Handle<SetCompactLayoutCommand, bool>(SetCompactLayoutCommand.Name, p => For(model).SetCompact(p.On));
    }

    /// <summary>Why <paramref name="p"/>'s width can't be set: outside <see cref="MinWidth"/>..<see cref="MaxWidth"/>.</summary>
    public static IEnumerable<string> Problems(SetSidebarWidthCommand p) =>
        p.Width is >= MinWidth and <= MaxWidth ? [] : [$"A sidebar is {MinWidth} to {MaxWidth} pixels wide, not {p.Width}."];

    /// <summary>The shared sidebar width in pixels, or null while no node has set one (or the row isn't a width).</summary>
    public int? SidebarWidth =>
        int.TryParse(Raw(MeshUiKeys.SidebarWidth), NumberStyles.None, CultureInfo.InvariantCulture, out var width) && width is >= MinWidth and <= MaxWidth ? width : null;

    /// <summary>Writes <paramref name="width"/> (clamped to <see cref="MinWidth"/>..<see cref="MaxWidth"/>) as every node's sidebar
    /// width; whether it changed.</summary>
    public bool SetSidebarWidth(int width)
    {
        var text = Math.Clamp(width, MinWidth, MaxWidth).ToString(CultureInfo.InvariantCulture);
        if (Raw(MeshUiKeys.SidebarWidth) == text) return false;
        Write(MeshUiKeys.SidebarWidth, text);
        return true;
    }

    /// <summary>Whether Compact layout is on for every node; off while no node has turned it on.</summary>
    public bool Compact => Raw(MeshUiKeys.SidebarCompact) == "true";

    /// <summary>Turns Compact layout <paramref name="on"/> or off on every node; whether it changed.</summary>
    public bool SetCompact(bool on)
    {
        if (Compact == on) return false;
        Write(MeshUiKeys.SidebarCompact, on ? "true" : "false");
        return true;
    }

    private string? Raw(string key) => replica is not null ? replica.Value(key) : local.GetValueOrDefault(key);

    private void Write(string key, string text)
    {
        if (replica is not null) replica.Edit(key, text);
        else local[key] = text;
        Publish();
    }

    private void Publish()
    {
        if (Source.Value.SidebarWidth != SidebarWidth || Source.Value.Compact != Compact) Source.Set(new(SidebarWidth, Compact));
    }
}
