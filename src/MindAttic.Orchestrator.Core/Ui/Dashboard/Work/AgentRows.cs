using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Ui.Dashboard.Work;

/// <summary>One row of a login's Agents panel (M.ORCH-T1747): an agent's id, role, state, the unit it's on ("" for none), its last
/// heartbeat ("2m ago", "no heartbeat" before its first), whether it's running, the row's line ("running · M.ORCH-T12 · 2m ago"),
/// its hover tip and the key that names it across refreshes.</summary>
public sealed record AgentEntry(
    string Id,
    string Role,
    string State,
    string Unit,
    string Heartbeat,
    bool IsRunning,
    string Line,
    string Tip,
    string Key);

/// <summary>One login's agents, running first, each group newest first.</summary>
public sealed record LoginAgents(string Login, IReadOnlyList<AgentEntry> Agents);

/// <summary>The agents slice: each login with its agents.</summary>
public sealed record AgentsSlice(IReadOnlyList<LoginAgents> Logins)
{
    public static AgentsSlice Empty { get; } = new([]);
}

/// <summary>
/// The Agents panel's rows (M.ORCH-T3687, from the WPF login tree, M.ORCH-T1747): every agent the <c>agents</c> table
/// (<see cref="AgentBook"/>) holds that isn't retired, spread over the logins by owner.
/// </summary>
public static class AgentRows
{
    /// <summary>Every agent not retired; null when the table can't be read (not made yet, the database down). Never throws.</summary>
    public static IReadOnlyList<Agent>? Read(OrchestratorDb db)
    {
        try { return [.. new AgentBook(db).All().Where(a => !a.Terminated)]; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    /// <summary><paramref name="agent"/>'s row as of <paramref name="nowUtc"/>.</summary>
    public static AgentEntry Of(Agent agent, DateTime nowUtc)
    {
        var heartbeat = agent.HeartbeatUtc is { } h ? Formatting.Ago(h, nowUtc) : "no heartbeat";
        return new(
            agent.Id,
            agent.Role,
            agent.State,
            agent.Unit ?? "",
            heartbeat,
            agent.State == AgentBook.Running,
            string.Join(" · ", new[] { agent.State, agent.Unit, heartbeat }.Where(p => !string.IsNullOrEmpty(p))),
            string.Join(". ", new[]
            {
                $"Agent {agent.Id}", $"Role: {agent.Role}", $"State: {agent.State}", $"Runtime: {agent.Runtime}",
                agent.Unit is { Length: > 0 } unit ? $"On {unit}" : "On no unit",
                agent.HeartbeatUtc is { } last ? $"Last heartbeat {Formatting.Ago(last, nowUtc)}" : "No heartbeat yet",
            }),
            $"{agent.Id}|{agent.State}|{agent.Unit}|{agent.Role}|{agent.HeartbeatUtc:O}");
    }

    /// <summary>Where <paramref name="state"/> sorts: <see cref="AgentBook.States"/>' order, running first; an unknown one last.</summary>
    public static int StateOrder(string state)
    {
        for (var i = 0; i < AgentBook.States.Count; i++) if (AgentBook.States[i] == state) return i;
        return AgentBook.States.Count;
    }

    /// <summary>The agents on <paramref name="login"/>'s login, running first, each group newest first; none for no login.</summary>
    public static IReadOnlyList<AgentEntry> For(IEnumerable<Agent> agents, string? login, DateTime nowUtc)
    {
        var owner = AccountDirs.Normalize(login) ?? "\0";
        return [.. agents.Where(a => string.Equals(AccountDirs.Normalize(a.Owner) ?? "", owner, StringComparison.OrdinalIgnoreCase))
            .OrderBy(a => StateOrder(a.State)).ThenByDescending(a => a.CreatedUtc)
            .Select(a => Of(a, nowUtc))];
    }

    /// <summary>The agents slice: each of <paramref name="logins"/> with its agents.</summary>
    public static IReadOnlyList<LoginAgents> Slice(IEnumerable<Agent> agents, IEnumerable<string> logins, DateTime nowUtc)
    {
        var all = agents as IReadOnlyCollection<Agent> ?? [.. agents];
        return [.. logins.Select(l => new LoginAgents(l, For(all, l, nowUtc)))];
    }
}
