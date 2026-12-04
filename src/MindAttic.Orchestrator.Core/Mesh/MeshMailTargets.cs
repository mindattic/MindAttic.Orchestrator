using MindAttic.Orchestrator.Sessions;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// Who <c>orchestrator tell</c> reaches on another machine (M.ORCH-T2717, docs/plans/mesh-collaboration-plan.md F2): a name as
/// <see cref="MailTargets"/> takes it (agent id, login, session id, folder), or <c>machine:name</c>, which also takes a process id,
/// looked up in the shared agent directory (<see cref="MeshAgents"/>). Without a machine only the other machines' rows count, since
/// this machine's own CLIs are found locally first.
/// </summary>
public static class MeshMailTargets
{
    /// <summary>The machine and the name in <paramref name="target"/> written <c>machine:name</c>; no machine otherwise (a drive
    /// letter's colon, at index 1, is not one).</summary>
    public static (string? Machine, string Name) Split(string target)
    {
        var t = target.Trim();
        var colon = t.IndexOf(':');
        return colon > 1 && colon < t.Length - 1 ? (t[..colon].Trim(), t[(colon + 1)..].Trim()) : (null, t);
    }

    /// <summary>
    /// The one directory row <paramref name="target"/> names among <paramref name="rows"/>, leaving out machine
    /// <paramref name="here"/> unless the target names it. Null with <paramref name="error"/> when none matches, or when the matches
    /// are more than one agent, listed in <paramref name="candidates"/> (one agent in two CLIs on one machine is one recipient).
    /// </summary>
    public static MeshAgents.Row? Resolve(string target, string here, IReadOnlyList<MeshAgents.Row> rows,
        out IReadOnlyList<MeshAgents.Row> candidates, out string? error)
    {
        var (machine, name) = Split(target);
        var pool = rows.Where(r => r.AgentId is not null && (machine is null
            ? !r.Machine.Equals(here, StringComparison.OrdinalIgnoreCase)
            : r.Machine.Equals(machine, StringComparison.OrdinalIgnoreCase))).ToList();
        var isPid = machine is not null && int.TryParse(name, out var pid) ? pid : (int?)null;
        var matches = new Func<MeshAgents.Row, bool>[]
            {
                r => string.Equals(r.AgentId, name, StringComparison.OrdinalIgnoreCase),
                r => isPid is { } p && r.Pid == p,
                r => MailTargets.LoginMatches(r.Login, name),
                r => name.Length >= MailTargets.MinSessionPrefix && r.SessionId.StartsWith(name, StringComparison.OrdinalIgnoreCase),
                r => string.Equals(r.Folder, name, StringComparison.OrdinalIgnoreCase),
            }
            .Select(match => pool.Where(match).ToList())
            .FirstOrDefault(found => found.Count > 0) ?? [];
        candidates = [.. matches
            .GroupBy(r => (r.Machine.ToLowerInvariant(), r.AgentId!.ToLowerInvariant()))
            .Select(g => g.MaxBy(r => r.LastSeenUtc)!)
            .OrderBy(r => r.Machine, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Folder, StringComparer.OrdinalIgnoreCase)];
        error = null;
        if (candidates.Count == 1) return candidates[0];
        error = candidates.Count == 0
            ? $"No CLI on {(machine ?? "another mesh machine")} is \"{name}\"."
            : $"{candidates.Count} CLIs in the mesh are \"{target.Trim()}\"; name one as machine:agent-id: " +
              string.Join(", ", candidates.Select(Describe)) + ".";
        return null;
    }

    /// <summary>One directory row as it's said: its agent, machine, folder and login.</summary>
    public static string Describe(MeshAgents.Row r) =>
        $"{r.Machine}:{r.AgentId} ({r.Folder ?? "?"}, {r.Login ?? "global login"})";
}
