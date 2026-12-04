using System.Text.RegularExpressions;

namespace MindAttic.Orchestrator.Term;

/// <summary>
/// The line <c>orchestrator start</c> prints for the CLI it started (M.ORCH-T2715): <c>Session &lt;id&gt;, agent &lt;agt-...|?&gt;, host
/// pid &lt;n&gt;.</c>, written plainly (never wrapped) so the gateway, which runs it for a mesh peer, can tell that peer what it started.
/// </summary>
public static partial class TermStartedLine
{
    /// <summary>The line for <paramref name="started"/>.</summary>
    public static string For(TermSessionRecord started) => $"Session {started.Id}, agent {started.AgentId ?? "?"}, host pid {started.HostPid}.";

    /// <summary>The session, agent (null when it had none) and pid the first such line in <paramref name="output"/> names; null when none does.</summary>
    public static (string Session, string? Agent, int Pid)? Parse(string? output)
    {
        if (output is null || Line().Match(output) is not { Success: true } m) return null;
        var agent = m.Groups["agent"].Value;
        return (m.Groups["session"].Value, agent == "?" ? null : agent, int.Parse(m.Groups["pid"].Value, System.Globalization.CultureInfo.InvariantCulture));
    }

    [GeneratedRegex(@"^Session (?<session>[A-Za-z0-9._-]{1,100}), agent (?<agent>[A-Za-z0-9._-]{1,100}|\?), host pid (?<pid>\d{1,9})\.\r?$", RegexOptions.Multiline)]
    private static partial Regex Line();
}
