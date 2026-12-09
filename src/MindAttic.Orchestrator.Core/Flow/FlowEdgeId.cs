namespace MindAttic.Orchestrator.Flow;

/// <summary>A Flow edge's stable id, <c>&lt;kind&gt;:&lt;from&gt;&gt;&lt;to&gt;[:&lt;sub&gt;]</c> (docs/electron/flow.md section 1), so a
/// patch can address it. It keeps its parts, since an end's own id holds colons and <see cref="Value"/> alone can't be split
/// back into them (M.ORCH-T3948).</summary>
public readonly record struct FlowEdgeId(string Kind, string From, string To, string? Sub = null)
{
    /// <summary>The id of the <paramref name="kind"/> edge from <paramref name="from"/> to <paramref name="to"/>, with
    /// <paramref name="sub"/> (a mesh channel, a session) when one pair carries several.</summary>
    public static FlowEdgeId Of(string kind, string from, string to, string? sub = null) =>
        new(kind, from, to, string.IsNullOrEmpty(sub) ? null : sub);

    public string Value => Sub is null ? $"{Kind}:{From}>{To}" : $"{Kind}:{From}>{To}:{Sub}";

    public override string ToString() => Value;
}
