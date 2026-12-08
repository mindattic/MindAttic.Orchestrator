namespace MindAttic.Orchestrator.Flow;

/// <summary>A Flow edge's stable id, <c>&lt;kind&gt;:&lt;from&gt;&gt;&lt;to&gt;[:&lt;sub&gt;]</c> (docs/electron/flow.md section 1), so a
/// patch can address it.</summary>
public readonly record struct FlowEdgeId(string Value)
{
    /// <summary>The id of the <paramref name="kind"/> edge from <paramref name="from"/> to <paramref name="to"/>, with
    /// <paramref name="sub"/> (a mesh channel, a session) when one pair carries several.</summary>
    public static FlowEdgeId Of(string kind, string from, string to, string? sub = null) =>
        new(string.IsNullOrEmpty(sub) ? $"{kind}:{from}>{to}" : $"{kind}:{from}>{to}:{sub}");

    public override string ToString() => Value;
}
