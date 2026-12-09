using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Client.Routing;
using MindAttic.Orchestrator.WpfShell.Shell;

namespace MindAttic.Orchestrator.WpfShell.Settings;

/// <summary>Registers the Variants page, <c>code/variants</c> (M.ORCH-T4518).</summary>
public sealed class VariantsModule : IShellModule
{
    public void Register(ShellRegistry registry) => registry.Page<OrchestratorRoute.Variants>(_ => new VariantsPage());
}

/// <summary>A task state: its label and the kit brush it is drawn in.</summary>
public sealed record TaskStateSpec(string Name, string Label, string BrushKey);

/// <summary>
/// A tab status's badge: its label (the badge's name and tooltip), its brush, and its mark: a spinner of
/// <see cref="Spinner"/>'s kind, a <see cref="Glyph"/> in the kit's icon font, or <see cref="Text"/>.
/// </summary>
public sealed record TabStatusSpec(string Name, string Label, string BrushKey, MaSpinnerKind? Spinner = null, string? Glyph = null, string? Text = null);

/// <summary>
/// What only the Orchestrator draws (M.ORCH-T4518), as Electron's theme\variants.ts: the tab-status badges, the colour of each
/// task state (on the kit's brushes, as orchestrator.css's --orch-task-*) and the mesh node colours in slot order. Everything
/// else is the kit's.
/// </summary>
public static class Variants
{
    /// <summary>The tab statuses that draw a badge, in the order the variants page shows them.</summary>
    public static IReadOnlyList<TabStatusSpec> TabStatuses { get; } =
    [
        new("busy", "Working", "MaGood", Spinner: MaSpinnerKind.Glyph),
        new("goal", "Working toward a goal", "MaGood", Spinner: MaSpinnerKind.Infinity),
        new("asking", "Waiting on you", "MaWarn", Text: "?"),
        new("idle", "Idle", "MaMuted", Text: "zzz"),
        new("locked", "Locked", "MaBad", Glyph: ""),
    ];

    public static IReadOnlyList<TaskStateSpec> TaskStates { get; } =
    [
        new("working", "Working", "MaGood"),
        new("waiting", "Waiting on you", "MaWarn"),
        new("tickets", "Open tickets", "MaLink"),
        new("quiet", "Quiet", "MaMuted"),
        new("over", "Over a limit", "MaBad"),
        new("other", "Other", "MaOther"),
    ];

    /// <summary>The mesh's default node colours in slot order, as MeshNodeColours.Palette hands them out.</summary>
    public static IReadOnlyList<string> NodeColours { get; } =
    [
        "#4FC3F7",
        "#FFB74D",
        "#81C784",
        "#F06292",
        "#BA68C8",
        "#FFF176",
        "#4DB6AC",
        "#E57373",
        "#7986CB",
        "#AED581",
        "#FF8A65",
        "#9575CD",
    ];

    /// <summary>The colour of palette slot <paramref name="slot"/>, wrapping.</summary>
    public static string NodeColour(int slot)
    {
        var count = NodeColours.Count;
        return NodeColours[((slot % count) + count) % count];
    }
}
