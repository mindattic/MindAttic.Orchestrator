using System.Text.Json.Serialization;

namespace MindAttic.Orchestrator.Term;

/// <summary>A hosted CLI's <see cref="TermSessionRecord.State"/>.</summary>
public static class TermSessionStates
{
    /// <summary>The CLI is running.</summary>
    public const string Running = "running";

    /// <summary>The CLI has exited (or never started): <see cref="TermSessionRecord.ExitCode"/> says how. The host lingers for a
    /// viewer to see it, then ends and its record goes.</summary>
    public const string Exited = "exited";
}

/// <summary>
/// One live TermHost session (M.ORCH-T925): what its registry file,
/// <c>%LOCALAPPDATA%\MindAttic\MindAttic.Orchestrator\terms\&lt;id&gt;.json</c>, holds and what a <c>term-session</c> bus message
/// carries (<see cref="TermSessionEvent"/>). The host writes it when it starts, rewrites it when its title, size or state
/// changes, and deletes it when it exits. <see cref="HostPid"/> with <see cref="HostStartUtc"/> names the host process exactly, so
/// a reader can tell a dead host, or a reused pid, from a live one (<see cref="TermSessions.Enumerate()"/>).
/// <para>A field added keeps <see cref="TermBus.Version"/>; property names are read case-insensitively.</para>
/// </summary>
public record TermSessionRecord
{
    /// <summary>The session id, which names its pipe, log and registry file.</summary>
    [JsonPropertyName("id")] public string Id { get; init; } = "";

    /// <summary>The TermHost process's pid.</summary>
    [JsonPropertyName("hostPid")] public int HostPid { get; init; }

    /// <summary>When the TermHost process started (UTC), as Windows reports it: a process with <see cref="HostPid"/> that started
    /// at another time is a reused pid, not this host.</summary>
    [JsonPropertyName("hostStartUtc")] public DateTime HostStartUtc { get; init; }

    /// <summary>The pipe a viewer attaches to (<see cref="TermProtocol.PipeName"/>).</summary>
    [JsonPropertyName("pipe")] public string Pipe { get; init; } = "";

    /// <summary>The window title: the CLI's last OSC 0/2, else the host's <c>--title</c>.</summary>
    [JsonPropertyName("title")] public string? Title { get; init; }

    /// <summary>The login it runs on (an email), when the launcher said (<c>--login</c>); null for the global login.</summary>
    [JsonPropertyName("login")] public string? Login { get; init; }

    /// <summary>The CLI's <c>CLAUDE_CONFIG_DIR</c>, when it has one.</summary>
    [JsonPropertyName("configDir")] public string? ConfigDir { get; init; }

    /// <summary>What it runs for (<c>--repo</c>), the tab's name without badge and provider.</summary>
    [JsonPropertyName("repo")] public string? Repo { get; init; }

    /// <summary>The folder the CLI runs in.</summary>
    [JsonPropertyName("cwd")] public string? Cwd { get; init; }

    /// <summary>The command line the host started the CLI with. Never a secret: variables go through the environment.</summary>
    [JsonPropertyName("commandLine")] public string CommandLine { get; init; } = "";

    /// <summary>The terminal's width in columns.</summary>
    [JsonPropertyName("cols")] public int Cols { get; init; }
    /// <summary>The terminal's height in rows.</summary>
    [JsonPropertyName("rows")] public int Rows { get; init; }

    /// <summary><see cref="TermSessionStates.Running"/> or <see cref="TermSessionStates.Exited"/>.</summary>
    [JsonPropertyName("state")] public string State { get; init; } = TermSessionStates.Running;

    /// <summary>The CLI's exit code once <see cref="State"/> is <see cref="TermSessionStates.Exited"/>; null while it runs.</summary>
    [JsonPropertyName("exitCode")] public int? ExitCode { get; init; }

    /// <summary>When the host started the session (UTC).</summary>
    [JsonPropertyName("startedUtc")] public DateTime StartedUtc { get; init; }

    /// <summary>The pipe protocol the host speaks (<see cref="TermProtocol.Version"/>): a viewer opens with this in its Hello.</summary>
    [JsonPropertyName("protocol")] public int Protocol { get; init; } = TermProtocol.Version;

    /// <summary>This is the Launcher's own menu, not a CLI it opened (<c>--menu</c>, M.LNCH-T77, M.ORCH-T1256): the Team Wall
    /// includes or excludes it per the ExcludeLauncherFromTeamWall setting. A field added since a reader may not have it yet,
    /// so it's read case-insensitively and defaults false, same as every other optional field here.</summary>
    [JsonPropertyName("isMenu")] public bool IsMenu { get; init; }

    /// <summary>The Windows account the host runs under (<c>DOMAIN\user</c>), as the host itself reports it (hub phase 2b,
    /// M.ORCH-T1667). A display hint only: whether a session runs under a member's own account, the gateway takes from its own launch
    /// ledger (<see cref="TermMemberHosts"/>), which only the host's user writes, never from this field. Null from an older host.</summary>
    [JsonPropertyName("account")] public string? Account { get; init; }

    /// <summary>The agent this session's CLI is (M.ORCH-T1743, <see cref="AgentIds"/>): its stable id, which outlives the CLI's
    /// pid, a <c>/clear</c> and a restart, as the host found it in its own environment (<see cref="AgentIds.EnvVar"/>). Null for a
    /// session the orchestrator didn't start as an agent, or from an older host.</summary>
    [JsonPropertyName("agent")] public string? AgentId { get; init; }

    /// <summary>What has passed through the host so far (M.ORCH-T3930), in a message only, never the registry file. Null from an
    /// older host: its flow is unknown.</summary>
    [JsonPropertyName("flow")] public TermFlowCounts? Flow { get; init; }

    /// <summary>True once the session's process has exited.</summary>
    [JsonIgnore] public bool Exited => State == TermSessionStates.Exited;
}

/// <summary>What happened to a session: <see cref="TermSessionEvent.Event"/>'s values.</summary>
public static class TermSessionEvents
{
    /// <summary>A host registered: its CLI is starting.</summary>
    public const string Started = "started";

    /// <summary>Its title, size or state changed (the CLI exiting is a change to <see cref="TermSessionStates.Exited"/>).</summary>
    public const string Changed = "changed";

    /// <summary>The host is ending and its registry file is gone: close any viewer of it.</summary>
    public const string Ended = "ended";

    /// <summary>Drop its tab but leave the host and CLI running (M.ORCH-T1448, <c>orchestrator undock</c>); <see cref="Started"/>
    /// re-sent docks it again.</summary>
    public const string Undock = "undock";

    /// <summary>Bring up the next of <see cref="TermSessionRecord.Login"/>'s Launcher tabs, or open one when it has none
    /// (M.ORCH-T1487, <c>orchestrator launcher</c>, the <c>/launcher</c> skill); its tab is untouched.</summary>
    public const string Launcher = "launcher";

    /// <summary>Bring the session's own window (TermViewer <c>--own</c>, M.ORCH-T3329) up: restored if minimized, and activated.
    /// Only a viewer of the session acts on it; nothing else changes.</summary>
    public const string Focus = "focus";

    /// <summary>The session's own window (TermViewer <c>--own</c>, M.ORCH-T3329) was activated by the person: said so the
    /// dashboard can select the CLI. Nothing else changes.</summary>
    public const string Activated = "activated";

    /// <summary>Only <see cref="TermSessionRecord.Flow"/> is news (M.ORCH-T3930): the host's totals, sent while they move.
    /// Nothing else about the session changed.</summary>
    public const string Flow = "flow";
}

/// <summary>The <c>term-session</c> bus payload (<see cref="TermBus.Kind"/>, v1): the session's record as it stands, plus
/// <see cref="Event"/>.</summary>
public sealed record TermSessionEvent : TermSessionRecord
{
    /// <summary>An empty event, for the JSON reader to fill.</summary>
    public TermSessionEvent() { }

    /// <summary>The event <paramref name="sessionEvent"/> carrying a copy of <paramref name="session"/>'s record.</summary>
    public TermSessionEvent(TermSessionRecord session, string sessionEvent) : base(session) => Event = sessionEvent;

    /// <summary><see cref="TermSessionEvents.Started"/>, <see cref="TermSessionEvents.Changed"/>, <see cref="TermSessionEvents.Ended"/>,
    /// <see cref="TermSessionEvents.Undock"/>, <see cref="TermSessionEvents.Launcher"/>, <see cref="TermSessionEvents.Focus"/>,
    /// <see cref="TermSessionEvents.Activated"/> or <see cref="TermSessionEvents.Flow"/>.</summary>
    [JsonPropertyName("event")] public string Event { get; init; } = "";

    /// <summary>The record alone, without the event.</summary>
    public TermSessionRecord ToRecord() => new TermSessionRecord() with
    {
        Id = Id, HostPid = HostPid, HostStartUtc = HostStartUtc, Pipe = Pipe, Title = Title, Login = Login, ConfigDir = ConfigDir,
        Repo = Repo, Cwd = Cwd, CommandLine = CommandLine, Cols = Cols, Rows = Rows, State = State, ExitCode = ExitCode,
        StartedUtc = StartedUtc, Protocol = Protocol, IsMenu = IsMenu, Account = Account, AgentId = AgentId,
    };
}
