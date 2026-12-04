using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Sessions;

/// <summary>A running CLI that can take mail (M.ORCH-T2704): its process, the agent it runs as, its newest session, the login it
/// runs on (null: the global login), its folder and whether it's idle.</summary>
public sealed record LiveCli(int Pid, string Agent, string SessionId, string? Login, string? Cwd, bool Idle, DateTime TurnUtc)
{
    /// <summary>The last segment of <see cref="Cwd"/>: the repo, or the workspace root's own name.</summary>
    public string? Folder => string.IsNullOrWhiteSpace(Cwd) ? null : Path.GetFileName(Path.TrimEndingDirectorySeparator(Cwd));
}

/// <summary>
/// Who mail can be addressed to (M.ORCH-T2704): any running CLI with an agent id, on any Claude login, named by whatever is to
/// hand - its agent id, its process id, its login (email or the part before the @), its session id, or its repo folder. The
/// mailbox itself stays keyed by agent id (<see cref="Mailbox"/>); this only turns a name into one.
/// </summary>
public static class MailTargets
{
    /// <summary>The shortest session id prefix taken, so a stray word doesn't match one by chance.</summary>
    public const int MinSessionPrefix = 8;

    /// <summary>Every running CLI, of any product, that has an agent id: each live process's newest session
    /// (<see cref="ContextCycler.Newest"/>, so one a <c>/clear</c> just started counts before its first turn).</summary>
    public static IReadOnlyList<LiveCli> Live(ContextCycler cycler, AccountDirs dirs, Func<SessionContext, bool>? isAlive = null)
    {
        isAlive ??= IsRunning;
        var own = cycler.OnOwnLogin();
        return [.. cycler.Load()
            .Where(s => s.Pid is not null && s.Agent is not null)
            .GroupBy(s => s.Pid!.Value)
            .Select(g => g.MaxBy(cycler.Newest)!)
            .Where(isAlive)
            .Select(s => new LiveCli(s.Pid!.Value, s.Agent!, s.SessionId,
                own.TryGetValue(s.SessionId, out var dir) ? dirs.Of(dir)?.Email : null, s.Cwd, s.Idle, s.TurnUtc))
            .OrderBy(c => c.Login ?? "", StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Pid)];
    }

    /// <summary>
    /// The agent <paramref name="target"/> names among <paramref name="live"/>: an <c>agt-</c> id as is (live or not, its mail
    /// waits for it), else the CLIs whose process id, login, session id (or a prefix of at least <see cref="MinSessionPrefix"/>)
    /// or repo folder it is, the first of those that matches any. Null with <paramref name="error"/> when nothing matches or the
    /// matches run as more than one agent (CLIs sharing one agent, as a restarted Launcher CLI does, are one recipient).
    /// </summary>
    public static string? Resolve(string target, IReadOnlyList<LiveCli> live, out string? error)
    {
        error = null;
        var t = target.Trim();
        if (t.Length == 0) { error = "No one named."; return null; }
        if (t.StartsWith(AgentIds.Prefix, StringComparison.OrdinalIgnoreCase))
        {
            if (AgentIds.Normalize(t) is { } id) return id.ToLowerInvariant();
            error = $"\"{t}\" isn't an agent id.";
            return null;
        }

        var isPid = int.TryParse(t, out var pid);
        var matches = new Func<LiveCli, bool>[]
            {
                c => isPid && c.Pid == pid,
                c => LoginMatches(c.Login, t),
                c => t.Length >= MinSessionPrefix && c.SessionId.StartsWith(t, StringComparison.OrdinalIgnoreCase),
                c => string.Equals(c.Folder, t, StringComparison.OrdinalIgnoreCase),
            }
            .Select(match => live.Where(match).ToList())
            .FirstOrDefault(found => found.Count > 0) ?? [];
        var agents = matches.Select(c => c.Agent.ToLowerInvariant()).Distinct(StringComparer.Ordinal).ToList();
        if (agents.Count == 1) return agents[0];
        error = agents.Count == 0
            ? $"No running CLI is \"{t}\" (orchestrator mail who lists them)."
            : $"{matches.Count} running CLIs are \"{t}\"; name one by its process id: " +
              string.Join(", ", matches.Select(c => $"{c.Pid} ({c.Folder ?? "?"}, {c.Login ?? "global"})")) + ".";
        return null;
    }

    /// <summary>Whether <paramref name="session"/>'s CLI process still runs (<see cref="ContextCycler.IsCliRunning"/>).</summary>
    public static bool IsRunning(SessionContext session) => session.Pid is { } pid && ContextCycler.IsCliRunning(pid, session.TurnUtc);

    internal static bool LoginMatches(string? login, string target)
    {
        if (string.IsNullOrEmpty(login)) return false;
        if (string.Equals(login, target, StringComparison.OrdinalIgnoreCase)) return true;
        var at = login.IndexOf('@');
        return !target.Contains('@') && at > 0 && string.Equals(login[..at], target, StringComparison.OrdinalIgnoreCase);
    }
}
