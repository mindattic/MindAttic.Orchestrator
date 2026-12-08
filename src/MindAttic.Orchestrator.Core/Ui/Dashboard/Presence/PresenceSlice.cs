namespace MindAttic.Orchestrator.Ui.Dashboard.Presence;

/// <summary>Another mesh node that has a CLI on screen (M.ORCH-T2961): its machine key, its display name and its presence colour.</summary>
public sealed record PresenceMarkInfo(string Machine, string Name, string? Colour);

/// <summary>The presence slice (M.ORCH-T3682): every other live node's mark on each CLI it has on screen, by session key.</summary>
public sealed record PresenceSlice(IReadOnlyDictionary<string, IReadOnlyList<PresenceMarkInfo>> Viewers)
{
    public static PresenceSlice Empty { get; } = new(new Dictionary<string, IReadOnlyList<PresenceMarkInfo>>(StringComparer.Ordinal));
}

/// <summary>The mesh as the last read saw it, for the marks: this machine's key, the members, every machine with a login row, and the
/// NodeColours setting.</summary>
public sealed record PresenceMesh(string Self, IReadOnlyList<string> Members, IReadOnlyList<string> Machines, string? NodeColours);

/// <summary>Expands or collapses a sidebar node on every mesh node: <paramref name="Login"/>'s node under <paramref name="Machine"/>,
/// or the machine's pane when <paramref name="Login"/> is null. Which CLI is selected stays per machine and is never replicated.</summary>
public sealed record SetExpandedCommand(string Machine, string? Login, bool Expanded)
{
    public const string Name = "cmd.sidebar.setExpanded";
}
