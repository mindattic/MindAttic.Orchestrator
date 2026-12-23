namespace MindAttic.SideBar.Foreman;

/// <summary>One hosted CLI as the Foreman last saw it (M.ORCH-T5553).</summary>
public sealed record ForemanCli
{
    /// <summary>Its CliHost session's id.</summary>
    public string Session { get; init; } = "";
    /// <summary>Its Claude process; null when it has none.</summary>
    public int? Pid { get; init; }
    /// <summary>The repo it works, or what it was opened for.</summary>
    public string? Repo { get; init; }
    /// <summary><c>working</c>, <c>idle</c> or <c>left alone</c>.</summary>
    public string State { get; init; } = "";
    /// <summary>Since when nothing of its has run; null while it works.</summary>
    public DateTime? IdleSinceUtc { get; init; }
    /// <summary>Why it is left alone (a <see cref="ForemanReason"/>) or gets nothing (a <see cref="Scheduling.NextHold"/>), by name.</summary>
    public string? Reason { get; init; }
    /// <summary>The same in words.</summary>
    public string? Why { get; init; }
    /// <summary>The ticket it would be handed, or its own claim it would be told to start.</summary>
    public string? NextTicket { get; init; }
    /// <summary>When the Foreman last queued it a prompt; null when it hasn't.</summary>
    public DateTime? PromptedUtc { get; init; }
    /// <summary>What came of that prompt.</summary>
    public string? Result { get; init; }
    /// <summary>How many of its prompts in a row led to no claim; each doubles how long it is left alone.</summary>
    public int Failures { get; init; }
}

/// <summary>The <c>foreman</c> state row (M.ORCH-T5553): what the Foreman of this machine decided at its last pass, and today's idle
/// time past the limit. Read by <c>orchestrator foreman</c> and the UI; written only by the daemon that holds its lease.</summary>
public sealed record ForemanStatus
{
    /// <summary>The mode it ran in (<see cref="ForemanModes"/>).</summary>
    public string Mode { get; init; } = ForemanModes.Off;
    /// <summary>When it was written: a pass that decides nothing new is written every status heartbeat, not every pass.</summary>
    public DateTime AtUtc { get; init; }
    /// <summary>Every hosted CLI, the longest idle first.</summary>
    public IReadOnlyList<ForemanCli> Clis { get; init; } = [];
    /// <summary>The local day the idle times are of.</summary>
    public DateOnly Day { get; init; }
    /// <summary>That day's seconds CLIs sat idle past the limit, all together, by what kept them so.</summary>
    public IReadOnlyDictionary<string, double> IdleSecondsByReason { get; init; } = new Dictionary<string, double>();

    /// <summary>All of <see cref="IdleSecondsByReason"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double IdleSeconds => IdleSecondsByReason.Values.Sum();
}
