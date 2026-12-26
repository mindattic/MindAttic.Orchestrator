using System.Text.Json;
using System.Text.Json.Serialization;

namespace MindAttic.SideBar.Settings;

/// <summary>What you tell the orchestrator. Everything has a working default.</summary>
public sealed record OrchestratorSettings
{
    /// <summary>The folder holding every repo, resolved (M.ORCH-T1328): the orchestrator's own override in Vault, else Vault
    /// Global's workspace root. Null uses MindAttic.Tickets's default; the first run asks for one when that doesn't exist on this
    /// machine. The hooks read it from the database row, so the row always holds the resolved folder.</summary>
    [MachineLocal]
    public string? WorkspaceRoot { get; init; }

    /// <summary>The orchestrator's own workspace root in Vault, as set there (M.ORCH-T1328): blank follows Vault Global. Null
    /// (a row from before, or a value set straight on <see cref="WorkspaceRoot"/>) means <see cref="WorkspaceRoot"/> is the
    /// override itself. Set by <see cref="OrchestratorVaultSettings.ApplyTo"/>; see <see cref="OrchestratorVaultSettings.WithWorkspaceRoot"/>.</summary>
    [MachineLocal]
    public string? WorkspaceRootOverride { get; init; }

    /// <summary>Uncached tokens (input + cache write + output) allowed per 5-hour usage block.
    /// Null measures blocks against your own peak block in the last 7 days instead.</summary>
    [MeshShared]
    public long? BlockBudget { get; init; }

    /// <summary>How fresh Claude's own 5-hour report must be to pace straight off its percent exactly, with nothing added
    /// (M.ORCH-T788): past this many minutes old (nothing redraws <c>claude-usage.json</c> while no interactive session
    /// is open), the local tokens spent since that report are added back in so the hard cutoff isn't blind to real spend
    /// during a quiet statusline (M.ORCH-T783).</summary>
    [MeshShared]
    public int ReportFreshMinutes { get; init; } = 2;

    /// <summary>Uncached tokens allowed per week. Null means no weekly line.</summary>
    [MeshShared]
    public long? WeeklyBudget { get; init; }

    /// <summary>When the week resets, as "Monday 09:00" local time (see <see cref="Budget.WeeklyReset"/>).
    /// Null means the week is a rolling 7 days.</summary>
    [MeshShared]
    public string? WeeklyReset { get; init; }

    /// <summary>Percent of a budget at which the dashboard warns. Without pacing, the scheduler also stops proposing here.</summary>
    [MeshShared]
    public int WarnPercent { get; init; } = 80;

    /// <summary>Where the week actually warns for a given login (M.ORCH-T707 follow-up, bughunt 2026-11-01): <see cref="WarnPercent"/>
    /// by default, but <see cref="Budget.UsageCutoffs.Apply"/> moves it with that member's own weekly cutoff, the same number of
    /// points short of it that the org-wide default keeps short of <see cref="WeeklyStopPercent"/>'s own default. Without this, a
    /// member who raised their cutoff well past <see cref="WarnPercent"/> (<c>org limit --weekly</c>) still warned, and was held
    /// while unpaced, at the org-wide line as if they hadn't.</summary>
    [MeshShared]
    public int WeeklyWarnPercent { get; init; } = 80;

    /// <summary>The same, for the 5-hour window and <see cref="PaceTargetPercent"/>.</summary>
    [MeshShared]
    public int FiveHourWarnPercent { get; init; } = 80;

    /// <summary>On: with a limit to pace against (set or learned), the scheduler caps sessions so
    /// spend lands on <see cref="PaceTargetPercent"/> at the reset instead of holding at the warn line. Always on (M.ORCH-T5374): a
    /// stored false reads as on, because a CLI opened later is paced whatever the switch said; the switch marks the CLIs open then
    /// (<see cref="Sessions.PacingSwitch"/>).</summary>
    [MeshShared]
    public bool Pacing { get => true; init { } }

    /// <summary>How much of each limit pacing aims to use by the reset; the rest is margin for usage
    /// the orchestrator can't see (claude.ai, other machines). M.ORCH-T1462 lowered this to 96% (2026-11-05) as a
    /// burst-overshoot safety margin, since a single tool call's size can't be predicted before it runs; M.ORCH-T1750
    /// (2026-11-17) put it back to 98% at the user's explicit, repeated request ("ending almost perfectly on 98%...
    /// nothing else is acceptable"), now that the restored per-call hold (<see cref="ThrottleAgents"/>) slows a CLI
    /// down throughout the window again, not just at this target.</summary>
    [MeshShared]
    public int PaceTargetPercent { get; init; } = 98;

    /// <summary>A login's 5-hour or weekly use (percent) under which the pace guards are dormant (M.ORCH-T1592): no pace holds,
    /// no subagent allowance cap and no cool-off, so work runs full speed until either window reaches it. The hard stops
    /// (the pace target, the weekly stop, a wall Claude reports) and the memory guard are untouched.</summary>
    [MeshShared]
    public double PaceGuardStartPercent { get; init; } = DefaultPaceGuardStartPercent;

    /// <summary>The default <see cref="PaceGuardStartPercent"/>.</summary>
    public const double DefaultPaceGuardStartPercent = 90;

    /// <summary>The points of the 5-hour window one more subagent is assumed to spend before the stop can reach it
    /// (M.ORCH-T959: four subagents started together at 88% burned the window to Claude's 100% in the 7 minutes the 99%
    /// stop needed to land; M.ORCH-T2336 made it a setting).</summary>
    [MeshShared]
    public double HeadroomPerSubagentPercent { get; init; } = DefaultHeadroomPerSubagentPercent;

    /// <summary>The default <see cref="HeadroomPerSubagentPercent"/>.</summary>
    public const double DefaultHeadroomPerSubagentPercent = 3;

    /// <summary>Hours of a login's own live weekly burn kept as headroom under its weekly cutoff (M.ORCH-T4542): inside it the
    /// login starts nothing new while the work in flight finishes (<see cref="Budget.Pacer.WeeklyWindDown"/>), so the week
    /// coasts to its cutoff at the reset without passing it.</summary>
    [MeshShared]
    public double WeeklyWindDownHours { get; init; } = DefaultWeeklyWindDownHours;

    /// <summary>The default <see cref="WeeklyWindDownHours"/>.</summary>
    public const double DefaultWeeklyWindDownHours = 1;

    /// <summary>The fewest week points <see cref="WeeklyWindDownHours"/>' headroom is, however slow the live burn reads.</summary>
    [MeshShared]
    public double WeeklyWindDownMinPercent { get; init; } = DefaultWeeklyWindDownMinPercent;

    /// <summary>The default <see cref="WeeklyWindDownMinPercent"/>.</summary>
    public const double DefaultWeeklyWindDownMinPercent = 0.5;

    /// <summary>The 5-hour use (percent) at which a login winds down (M.ORCH-T5421, owner 2026-12-17): it finishes what's in hand
    /// and starts no new ticket, subagent or session (<see cref="Budget.Pacer.CapByStopHeadroom"/>). It is the line for a stop at or
    /// above <see cref="BurstMarginFromPercent"/>, never past the stop itself; a lower, member-set cutoff keeps the headroom-derived
    /// line (<see cref="HeadroomPerSubagentPercent"/> under its stop) when that comes first.</summary>
    [MeshShared]
    public double WindDownPercent { get; init; } = DefaultWindDownPercent;

    /// <summary>The default <see cref="WindDownPercent"/>.</summary>
    public const double DefaultWindDownPercent = 96;

    /// <summary>The lowest 5-hour stop that gets <see cref="StopBurstMarginPercent"/>: the old 96% default
    /// (M.ORCH-T1462; M.ORCH-T2336 made it a setting).</summary>
    [MeshShared]
    public double BurstMarginFromPercent { get; init; } = DefaultBurstMarginFromPercent;

    /// <summary>The default <see cref="BurstMarginFromPercent"/>.</summary>
    public const double DefaultBurstMarginFromPercent = 96;

    /// <summary>The burst-overshoot margin M.ORCH-T1462 built by lowering the default stop to 96%, under the 98% line
    /// (M.ORCH-T1608: the subagent headroom counts it as room, not a second margin). M.ORCH-T1750 (2026-11-17) put the
    /// default stop back to 98% at the user's explicit request, now that the restored per-call hold (ThrottleAgents)
    /// is the real defense against a burst throughout the window; this margin is kept from <see cref="BurstMarginFromPercent"/>
    /// (the old 96% stop) so a 5-hour cutoff at or above it keeps the same ±2-point room up to the hooks' hard line
    /// (M.ORCH-T2336 made it a setting).</summary>
    [MeshShared]
    public double StopBurstMarginPercent { get; init; } = DefaultStopBurstMarginPercent;

    /// <summary>The default <see cref="StopBurstMarginPercent"/>.</summary>
    public const double DefaultStopBurstMarginPercent = 98 - DefaultBurstMarginFromPercent;

    /// <summary>How long a CLI moved (or one its tab refused) is left where it is before it can be moved again. (M.ORCH-T2364 made it a setting).</summary>
    [MeshShared]
    public int RebalanceCoolDownMinutes { get; init; } = DefaultRebalanceCoolDownMinutes;

    /// <summary>The default <see cref="RebalanceCoolDownMinutes"/>.</summary>
    public const int DefaultRebalanceCoolDownMinutes = 30;

    /// <summary>The fewest points of headroom a move must gain: a target barely better than the source isn't worth a restart. (M.ORCH-T2364 made it a setting).</summary>
    [MeshShared]
    public double RebalanceMinGainPercent { get; init; } = DefaultRebalanceMinGainPercent;

    /// <summary>The default <see cref="RebalanceMinGainPercent"/>.</summary>
    public const double DefaultRebalanceMinGainPercent = 10;

    /// <summary>How long a failover asked for at once has to show the CLI billing the key before it's counted as dropped. (M.ORCH-T2364 made it a setting).</summary>
    [MeshShared]
    public int FailoverConfirmMinutes { get; init; } = DefaultFailoverConfirmMinutes;

    /// <summary>The default <see cref="FailoverConfirmMinutes"/>.</summary>
    public const int DefaultFailoverConfirmMinutes = 2;

    /// <summary>The same for a failover asked for at the CLI's next idle point (a long turn can hold it that long). (M.ORCH-T2364 made it a setting).</summary>
    [MeshShared]
    public int FailoverIdleConfirmMinutes { get; init; } = DefaultFailoverIdleConfirmMinutes;

    /// <summary>The default <see cref="FailoverIdleConfirmMinutes"/>.</summary>
    public const int DefaultFailoverIdleConfirmMinutes = 30;

    /// <summary>How long a failed-over CLI can go unseen (ended, or restarting) before it's forgotten. (M.ORCH-T2364 made it a setting).</summary>
    [MeshShared]
    public int FailoverGoneMinutes { get; init; } = DefaultFailoverGoneMinutes;

    /// <summary>The default <see cref="FailoverGoneMinutes"/>.</summary>
    public const int DefaultFailoverGoneMinutes = 10;

    /// <summary>How long before a move back the tab couldn't take is asked again. (M.ORCH-T2364 made it a setting).</summary>
    [MeshShared]
    public int FailoverBackRetryMinutes { get; init; } = DefaultFailoverBackRetryMinutes;

    /// <summary>The default <see cref="FailoverBackRetryMinutes"/>.</summary>
    public const int DefaultFailoverBackRetryMinutes = 5;

    /// <summary>The share of each account's week kept back (M.ORCH-T609): every CLI on an account stops at
    /// <see cref="WeeklyStopPercent"/> (100 minus this) of that account's week instead of burning it all. 0 to
    /// <see cref="MaxWeeklyReservePercent"/>; applies to each login on its own.</summary>
    [MeshShared]
    public int WeeklyReservePercent { get; init; } = DefaultWeeklyReservePercent;

    /// <summary>The default <see cref="WeeklyReservePercent"/>, and the most it may be set to.</summary>
    public const int DefaultWeeklyReservePercent = 10, MaxWeeklyReservePercent = 50;

    /// <summary>The pace gate starts no new subagent for a login at or past this percent of its 5-hour window or its week (only
    /// the week for a login with no 5-hour window), pacing on or off (M.ORCH-T5030). Subagents already running go on.</summary>
    [MeshShared]
    public int NoNewSubagentsPastPercent { get; init; } = DefaultNoNewSubagentsPastPercent;

    /// <summary>The default <see cref="NoNewSubagentsPastPercent"/>.</summary>
    public const int DefaultNoNewSubagentsPastPercent = 90;

    /// <summary>Minutes a login just picked for a new CLI is held from the next pick, until that CLI's hooks record it (M.ORCH-T2839).</summary>
    [MeshShared]
    public int LoginClaimMinutes { get; init; } = DefaultLoginClaimMinutes;

    /// <summary>The default <see cref="LoginClaimMinutes"/>, and the most it may be set to.</summary>
    public const int DefaultLoginClaimMinutes = 3, MaxLoginClaimMinutes = 60;

    /// <summary>The percent of an account's week at which its CLIs stop: 100 minus <see cref="WeeklyReservePercent"/>
    /// (kept to 0–<see cref="MaxWeeklyReservePercent"/>, so a hand-edited value can't stop it at nothing).</summary>
    [JsonIgnore]
    public int WeeklyStopPercent => WeeklyStopFor(WeeklyReservePercent);

    /// <summary>The weekly stop percent for <paramref name="reservePercent"/>: 100 minus it, the reserve kept to 0–<see cref="MaxWeeklyReservePercent"/>.</summary>
    public static int WeeklyStopFor(int reservePercent) => 100 - Math.Clamp(reservePercent, 0, MaxWeeklyReservePercent);

    /// <summary>What's wrong with the weekly target as typed (50-100), or null.</summary>
    public static string? WeeklyTargetError(int target) =>
        target is < 100 - MaxWeeklyReservePercent or > 100 ? $"Weekly target: {100 - MaxWeeklyReservePercent} to 100." : null;

    /// <summary>The curve the 5-hour window is paced along (M.ORCH-T234): <see cref="LinearProfile"/> (the default) spreads what's
    /// left of the target evenly to the reset; <see cref="FrontLoadedProfile"/> aims at <see cref="PaceTargetPercent"/> ×
    /// elapsed^<see cref="PaceCurveK"/>, spending faster early and easing off toward the reset. Read on every pace check, so a switch mid-window applies at once.</summary>
    [JsonIgnore]
    public string PaceProfile => LinearProfile;

    /// <summary>The front-loaded curve's exponent: under 1 bends it up early (0.55 by default); 1 is a straight line.</summary>
    [MeshShared]
    public double PaceCurveK { get; init; } = 0.55;

    /// <summary>The two <see cref="PaceProfile"/> names, as saved and typed.</summary>
    public const string LinearProfile = "linear", FrontLoadedProfile = "front-loaded";

    /// <summary>Every <see cref="PaceProfile"/> name, linear first.</summary>
    public static IReadOnlyList<string> PaceProfiles { get; } = [LinearProfile, FrontLoadedProfile];

    /// <summary>A typed profile ("Front-Loaded", "frontloaded", "front") as saved, or null when it's neither.</summary>
    public static string? ParsePaceProfile(string? text) =>
        text?.Trim().ToLowerInvariant().Replace("-", "").Replace("_", "").Replace(" ", "") switch
        {
            "linear" => LinearProfile,
            "frontloaded" or "front" => FrontLoadedProfile,
            _ => null,
        };

    /// <summary>The front-loaded curve is on (anything else, a hand-edited typo included, paces linearly).</summary>
    [JsonIgnore]
    public bool FrontLoaded => ParsePaceProfile(PaceProfile) == FrontLoadedProfile;

    /// <summary>The exponent the pace and the chart use: the front-loaded <see cref="PaceCurveK"/> (kept to 0.1–1, so the curve
    /// never dips below the straight line), 1 for linear.</summary>
    [JsonIgnore]
    public double PaceExponent => FrontLoaded && double.IsFinite(PaceCurveK) ? Math.Clamp(PaceCurveK, 0.1, 1) : 1;

    /// <summary>On (the default, restored M.ORCH-T1750): while the forecast says the burn won't last until the reset,
    /// running Claude Code agents wait before each tool call (the pace-gate hook, up to <see cref="MaxAgentDelaySeconds"/>),
    /// so they slow down instead of running the window well past its pace curve before the hard stop at
    /// <see cref="PaceTargetPercent"/> even notices. M.ORCH-T706 hard-coded this off (2026-10-23, "run to the cutoff,
    /// nothing throttled or held before it"); found live 2026-11-17: with no per-call hold, a lone CLI with no subagents to
    /// cap (<see cref="Budget.Pacer.SubagentAllowance"/> only governs subagents) ran a window from ~20% to 91.6% while its
    /// pace line sat at 34%, since nothing but the final stop could have caught it. Weekly-aware pacing, the front-loaded
    /// profile and API-key failover stay hard-coded off, as the owner asked when only this one was restored.</summary>
    [MeshShared]
    public bool ThrottleAgents { get; init; } = true;

    /// <summary>The slash commands exempt from orchestration pacing (M.ORCH-T198): a turn whose prompt starts with one skips
    /// every pacing gate (no pace delay, no subagent hold) until it ends, and a Skill call naming one is let through anywhere;
    /// the hard 5-hour and weekly stops still refuse its tool calls (bughunt 2026-10-27). The pace gate reads this live from
    /// settings.json; its spend is still counted.</summary>
    // A saved list still naming the retired /throttle or /unthrottle reads as /pacing, which replaced them (M.ORCH-T483).
    [MeshShared]
    public List<string> ExemptCommands { get => exemptCommands; init => exemptCommands = RenameRetired(value); }
    private readonly List<string> exemptCommands = [.. DefaultExemptCommands];

    /// <summary>The <see cref="ExemptCommands"/> a fresh install starts with.</summary>
    public static IReadOnlyList<string> DefaultExemptCommands { get; } = ["/pacing", "/deploy", "/run", "/allocate", "/commit", "/quicksave", "/quickload"];

    private static List<string> RenameRetired(List<string>? commands) =>
        commands is null ? [] : [.. commands.Where(c => c is not null).Select(c => c!.Trim().TrimStart('/').ToLowerInvariant() is "throttle" or "unthrottle" ? "/pacing" : c!).Distinct()];

    /// <summary>Normalizes typed command names ("deploy, /Run") to "/deploy", "/run"; blanks and repeats dropped.</summary>
    public static List<string> ParseCommands(string text) =>
        [.. text.Split([',', ' ', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(c => "/" + c.TrimStart('/').ToLowerInvariant()).Where(c => c.Length > 1).Distinct()];

    /// <summary>The longest one tool call is held while throttling.</summary>
    [MeshShared]
    public int MaxAgentDelaySeconds { get; init; } = 300;

    /// <summary>The projection ceiling (M.ORCH-T5422, owner 2026-12-17): while a login's 5-hour window is on course past this percent
    /// at its reset, running agents wait between tool calls (<see cref="Budget.Pacer.AgentDelay"/>, up to <see cref="MaxAgentDelaySeconds"/>)
    /// just enough to land it here, and run free once it's back under. <see cref="PaceTargetPercent"/> stays the hard stop.</summary>
    [MeshShared]
    public double DragCeilingPercent { get; init; } = DefaultDragCeilingPercent;

    /// <summary>The default <see cref="DragCeilingPercent"/>.</summary>
    public const double DefaultDragCeilingPercent = 100;

    /// <summary>The most subagents that may run at once across every CLI, however much room the pace has; under it,
    /// the allowance is worked out live from the pace (<see cref="Budget.Pace.SubagentAllowance"/>).</summary>
    [MeshShared]
    public int MaxSubagents { get; init; } = 16;

    /// <summary>The last-resort cool-off (M.ORCH-T786, <see cref="Scheduling.AgentAbort"/>): when a login's live 5-hour trend stays
    /// on course past its pace line with new subagents already slowed (<see cref="Budget.Pacer.CoolOff"/>) for
    /// <see cref="AgentAbortAfterMinutes"/>, the orchestrator aborts just enough of that login's ticket subagents to bend it back
    /// under, their claims released and their tickets put first in the queue. Off leaves the cool-off to slow new starts only.</summary>
    [MeshShared]
    public bool AgentAbort { get; init; } = true;

    /// <summary>How long the new-start cool-off gets to bend a login's trend back under before <see cref="AgentAbort"/> steps in (0-60).</summary>
    [MeshShared]
    public int AgentAbortAfterMinutes { get; init; } = 3;

    /// <summary>Advisory per-path edit claims (M.ORCH-T1193, <see cref="Setup.AgentGate.EditClaimsPython"/>): two agents editing the
    /// same file in a shared checkout. "Warn" (the default) tells the second who else has the file; "Block" also refuses a subagent's
    /// edit of a file another live agent claimed (a CLI's own main thread is only ever warned, so the user's edits can't deadlock);
    /// "Off" records nothing.</summary>
    [MeshShared]
    public string EditClaims { get; init; } = DefaultEditClaims;

    /// <summary>The default <see cref="EditClaims"/>.</summary>
    public const string DefaultEditClaims = "Warn";

    /// <summary>Minutes a file's edit claim stands after its agent's last edit of it (M.ORCH-T1193), so a crashed agent's claim lapses;
    /// a commit naming the file, the subagent's stop or its CLI's exit releases it sooner.</summary>
    [MeshShared]
    public double EditClaimMinutes { get; init; } = DefaultEditClaimMinutes;

    /// <summary>The default <see cref="EditClaimMinutes"/>.</summary>
    public const double DefaultEditClaimMinutes = 30;

    /// <summary>Context fill at which a session is wrapped up and cycled; high enough to use most of the
    /// window, low enough that the wrap-up turn fits before Claude Code compacts on its own.</summary>
    [MeshShared]
    public int ContextCyclePercent { get; init; } = 80;

    /// <summary>Sessions the scheduler will fill up to (working + waiting both occupy a slot).</summary>
    [MachineLocal]
    public int MaxConcurrentSessions { get; init; } = 4;

    /// <summary>The master switch for <c>/allocate</c>: on, every CLI where <c>/allocate</c> was typed is fed its
    /// repos' next story whenever it's idle and the pace allows; off pauses all of them (their marks stay).</summary>
    [MeshShared]
    public bool Allocate { get; init; } = true;

    /// <summary>Hours without a transcript write or open tab where a ticket was dispatched before it
    /// goes back in the queue as stale. 0 keeps assignments until the ticket closes or is released.</summary>
    [MeshShared]
    public int StaleAfterHours { get; init; } = 12;

    /// <summary>Hours a ticket a CLI claimed and released itself is held back from that CLI, unless the ticket changes first
    /// (M.ORCH-T5582, <see cref="Scheduling.ReleasedTickets"/>). 0 hands it straight back.</summary>
    [MeshShared]
    public int ReleasedHoldHours { get; init; } = DefaultReleasedHoldHours;

    /// <summary>The default <see cref="ReleasedHoldHours"/>.</summary>
    public const int DefaultReleasedHoldHours = 24;

    /// <summary>Dispatch follows the build waterfall (M.ORCH-T2695): below an explicit priority and the milestone tier, a ticket's
    /// build wave (0 with no open prerequisite, else one past its deepest open prerequisite's) orders the queue, lowest first,
    /// ahead of graph weight and recency. False leaves graph weight and newest-first to order them.</summary>
    [MeshShared]
    public bool WaveOrder { get; init; } = true;

    /// <summary>Seconds the keyboard holder of a shared CLI must be idle before another viewer's keys take it (M.ORCH-T2558).</summary>
    [MeshShared]
    public int InputHandoffSeconds { get; init; } = Term.TermProtocol.DefaultInputHandoffSeconds;

    /// <summary>Minutes a claim in the shared mesh database lasts (M.ORCH-T2565); the claimant's daemon renews it every third of that.</summary>
    [MeshShared]
    public int ClaimLeaseMinutes { get; init; } = 10;

    /// <summary>Minutes past a lapsed mesh lease, or past the shared database's recovery from an outage, before its ticket can be
    /// claimed again (M.ORCH-T2565).</summary>
    [MeshShared]
    public int ClaimOrphanGraceMinutes { get; init; } = 30;

    /// <summary>Seconds a ticket this machine claimed may wait for its subagent to start while <see cref="Activity.NodeAdmission"/>
    /// holds before the daemon releases it, its local assignment and its mesh lease, so a peer with headroom claims it
    /// (M.ORCH-T3140); 0 never releases. A claim whose subagent started is never released this way.</summary>
    [MeshShared]
    public int ClaimStartGraceSeconds { get; init; } = 300;

    /// <summary>Seconds the daemon's background mesh pass waits to reach the shared database (M.ORCH-T2581).</summary>
    [MeshShared]
    public int MeshConnectTimeoutSeconds { get; init; } = 5;

    /// <summary>Minutes the shared mesh database stays unreachable before the daemon alerts and texts the owner (M.ORCH-T2625).</summary>
    [MeshShared]
    public int MeshServerDownAlertMinutes { get; init; } = 10;

    /// <summary>Minutes a mesh claim's CLI may show no progress (transcript output, hook or tool events, a commit naming the ticket)
    /// before its daemon stops renewing the lease and reports it stalled (M.ORCH-T2633); 0 renews regardless.</summary>
    [MeshShared]
    public int MeshLeaseProgressMinutes { get; init; } = 45;

    /// <summary>Hours after its assignment started that a mesh claim's lease is no longer renewed, progress or not (M.ORCH-T2633);
    /// 0 sets no cap.</summary>
    [MeshShared]
    public int MeshMaxLeaseHours { get; init; } = 12;

    /// <summary>Seconds <c>orchestrator mesh serve</c> waits for the gateway to come up on its Tailscale address (M.ORCH-T2588).</summary>
    [MeshShared]
    public int MeshServeWaitSeconds { get; init; } = 60;

    /// <summary>Seconds <c>orchestrator node invite</c> waits for the invited PC's sshd to answer on port 22 (M.ORCH-T2732).</summary>
    [MeshShared]
    public int MeshInviteWaitSeconds { get; init; } = 600;

    /// <summary>How many nodes <c>orchestrator mesh deploy</c> updates at once (M.ORCH-T2739).</summary>
    [MeshShared]
    public int MeshDeployParallel { get; init; } = 4;

    /// <summary>Minutes <c>orchestrator mesh deploy</c> gives one node's update before it stops it and reports it failed (M.ORCH-T2739).</summary>
    [MeshShared]
    public int MeshDeployTimeoutMinutes { get; init; } = 30;

    /// <summary>Days a node certificate an issuer signs at enrolment lasts (M.ORCH-T3695); renewed at two thirds of it.</summary>
    [MeshShared]
    public int MeshNodeCertDays { get; init; } = 90;

    /// <summary>Minutes a join code from <c>orchestrator mesh invite</c> stays valid, which also bounds its approval prompt (M.ORCH-T3695).</summary>
    [MeshShared]
    public int MeshJoinCodeMinutes { get; init; } = 15;

    /// <summary>Wrong join-code tries after which every live join code is burned (M.ORCH-T3695).</summary>
    [MeshShared]
    public int MeshJoinCodeAttempts { get; init; } = 5;

    /// <summary>Minutes a client pairing code from <c>orchestrator mesh client pair</c> stays valid (M.ORCH-T3912).</summary>
    [MeshShared]
    public int ClientPairCodeMinutes { get; init; } = 10;

    /// <summary>Wrong pairing-code tries after which every live client pairing code is burned (M.ORCH-T3912).</summary>
    [MeshShared]
    public int ClientPairCodeAttempts { get; init; } = 5;

    /// <summary>Hours a node's old key stays valid after <c>orchestrator mesh rotate-key</c>, so open links drain (M.ORCH-T3696).</summary>
    [MeshShared]
    public int MeshRotateGraceHours { get; init; } = 24;

    /// <summary>How many previous Orchestrator builds run.ps1 keeps under <c>&lt;install&gt;\Previous</c> (M.ORCH-T2757).</summary>
    [MeshShared]
    public int KeepPreviousBuilds { get; init; } = 2;

    /// <summary>Characters in the random password <c>orchestrator mesh db grant</c> makes for a peer's login (M.ORCH-T2718).</summary>
    [MeshShared]
    public int MeshDbCredentialChars { get; init; } = 40;

    /// <summary>Minutes a join nonce on <c>mesh_members</c> stays good for a peer's <c>/mesh/join</c> (M.ORCH-T2589).</summary>
    [MeshShared]
    public int MeshJoinNonceMinutes { get; init; } = 10;

    /// <summary>Minutes a mesh peer's previous key keeps working after the gateway admits it again (M.ORCH-T2849).</summary>
    [MeshShared]
    public int MeshPeerKeyGraceMinutes { get; init; } = 15;

    /// <summary>Seconds of skew between this machine's clock and the shared database's, or of a jump in it between two checks,
    /// that make <see cref="Mesh.MeshClock"/> warn (M.ORCH-T2638).</summary>
    [MeshShared]
    public int MeshClockOffsetAlertSeconds { get; init; } = 5;

    /// <summary>Milliseconds a database connection may take to open before <c>orchestrator mesh doctor</c> calls it slow (M.ORCH-T2709).</summary>
    [MeshShared]
    public int MeshDoctorSlowConnectMilliseconds { get; init; } = 1500;

    /// <summary>Minutes between the daemon's own runs of the mesh doctor, whose warnings the dashboard lists; 0 turns it off (M.ORCH-T2710).</summary>
    [MeshShared]
    public int MeshDoctorIntervalMinutes { get; init; } = 10;

    /// <summary>Seconds <c>orchestrator mesh join</c> waits for each peer's <c>/mesh/join</c> to answer (M.ORCH-T2590).</summary>
    [MeshShared]
    public int MeshJoinTimeoutSeconds { get; init; } = 30;

    /// <summary>Seconds each check of <c>orchestrator release smoke</c> gets before it fails (M.ORCH-T2756).</summary>
    [MeshShared]
    public int ReleaseSmokeTimeoutSeconds { get; init; } = 90;

    /// <summary>Seconds <c>orchestrator mesh handshake</c> keeps trying a node before it fails (M.ORCH-T2755).</summary>
    [MeshShared]
    public int MeshHandshakeTimeoutSeconds { get; init; } = 180;

    /// <summary>Seconds each step of <c>orchestrator mesh mirror-check</c> gets before it fails (M.ORCH-T2783).</summary>
    [MeshShared]
    public int MirrorCheckTimeoutSeconds { get; init; } = 30;

    /// <summary>The most milliseconds a mirror check's typed nonce may take to echo back to the viewer that typed it (M.ORCH-T2783).</summary>
    [MeshShared]
    public int MirrorEchoMaxMs { get; init; } = 2000;

    /// <summary>Seconds a request for the dashboard's own capture waits for it (<c>orchestrator mesh capture</c> and <c>mesh compare</c>,
    /// a peer's <c>GET /mesh/capture</c>; M.ORCH-T2792).</summary>
    [MeshShared]
    public int MeshCaptureTimeoutSeconds { get; init; } = 30;

    /// <summary>Seconds <c>orchestrator mesh store-cutover</c> waits for the peer's <c>db cutover</c>, and that peer's gateway lets it run
    /// (M.ORCH-T3299): the migrate can take minutes.</summary>
    [MeshShared]
    public int MeshStoreCutoverTimeoutSeconds { get; init; } = 900;

    /// <summary>Times a mesh claim whose answer was lost is sent again under its request ID (M.ORCH-T2637).</summary>
    [MeshShared]
    public int MeshClaimRetries { get; init; } = 2;

    /// <summary>Seconds after its last heartbeat a mesh member counts as lost: greyed on every dashboard, its protocol no longer the mesh's (M.ORCH-T2567, M.ORCH-T2568).</summary>
    [MeshShared]
    public int MeshPeerStaleSeconds { get; init; } = 600;

    /// <summary>Seconds between the daemon's looks for new mesh members to pair with (M.ORCH-T2592).</summary>
    [MeshShared]
    public int MeshPairCheckSeconds { get; init; } = 300;

    /// <summary>Seconds a machine waits for a member whose name sorts lower to pair with it before it pairs itself (M.ORCH-T2600).</summary>
    [MeshShared]
    public int MeshPairYieldSeconds { get; init; } = 900;

    /// <summary>Minutes between the daemon's re-pairings of one peer that refused this machine's peer key (M.ORCH-T2602).</summary>
    [MeshShared]
    public int MeshRepairMinutes { get; init; } = 30;

    /// <summary>Seconds a machine's published burn counts toward a login's cluster pace (M.ORCH-T2571).</summary>
    [MeshShared]
    public int MeshPaceStaleSeconds { get; init; } = 120;

    /// <summary>The fewest points below each cutoff new work stops at while the cluster's burn can't be read (M.ORCH-T2571); the
    /// margin itself is derived from the login's peak burn per window (M.ORCH-T2636, <see cref="Mesh.MeshPace.Margin"/>).</summary>
    [MeshShared]
    public int MeshOfflinePaceMarginPercent { get; init; } = 3;

    /// <summary>The most points below each cutoff the derived offline margin stops new work at (M.ORCH-T2636).</summary>
    [MeshShared]
    public int MeshOfflinePaceMarginMaxPercent { get; init; } = 15;

    /// <summary>Days of pulled shared database backups <c>tools\mesh-backup-pull.ps1</c> keeps (M.ORCH-T2594).</summary>
    [MeshShared]
    public int MeshBackupKeepDays { get; init; } = 14;

    /// <summary>Seconds each ssh call of <c>tools\mesh-backup-pull.ps1</c> may take before it is killed and the run fails (M.ORCH-T2882).</summary>
    [MeshShared]
    public int MeshBackupSshTimeoutSeconds { get; init; } = 1800;

    /// <summary>Where <c>tools\mesh-backup-log.ps1</c> writes the shared databases' backups when they live on this Windows node
    /// (M.ORCH-T2720); best on another physical disk than the data files. Empty: Backup\MindAttic\mesh-host under the Temp folder.</summary>
    [MachineLocal]
    public string MeshHostBackupFolder { get; init; } = "";

    /// <summary>Seconds one attempt of <c>tools\mesh-backup-log.ps1</c> to connect to the local SQL Server may take (M.ORCH-T5019).</summary>
    [MeshShared]
    public int MeshBackupConnectTimeoutSeconds { get; init; } = 60;

    /// <summary>Times <c>tools\mesh-backup-log.ps1</c> tries to connect before it gives up.</summary>
    [MeshShared]
    public int MeshBackupConnectAttempts { get; init; } = 4;

    /// <summary>Seconds <c>tools\mesh-backup-log.ps1</c> waits between two attempts to connect.</summary>
    [MeshShared]
    public int MeshBackupConnectRetrySeconds { get; init; } = 30;

    /// <summary>Seconds one SQL command of <c>tools\mesh-backup-log.ps1</c>, a backup or its check, may take.</summary>
    [MeshShared]
    public int MeshBackupCommandTimeoutSeconds { get; init; } = 1800;

    /// <summary>Seconds one run of <c>tools\mesh-backup-log.ps1</c> may spend sending to one mesh member.</summary>
    [MeshShared]
    public int MeshBackupPushTimeoutSeconds { get; init; } = 900;

    /// <summary>Minutes between the daemon's looks at the shared databases' backups on their host (<see cref="Mesh.MeshBackupWatch"/>).</summary>
    [MeshShared]
    public int MeshBackupCheckMinutes { get; init; } = 15;

    /// <summary>Hours after which the newest full backup of a shared database counts as old, and the owner is told.</summary>
    [MeshShared]
    public int MeshBackupFullAlertHours { get; init; } = 30;

    /// <summary>Minutes after which the newest log backup of a shared database counts as old.</summary>
    [MeshShared]
    public int MeshBackupLogAlertMinutes { get; init; } = 60;

    /// <summary>Hours copies to a mesh member may keep failing before the owner is told.</summary>
    [MeshShared]
    public int MeshBackupCopyAlertHours { get; init; } = 6;

    /// <summary>Hours before a backup problem that is still there is said again.</summary>
    [MeshShared]
    public int MeshBackupAlertRepeatHours { get; init; } = 24;

    /// <summary>The folder on mindattic-01 that <c>orchestrator db host-store</c> puts a node store's data and log files in
    /// (M.ORCH-T3220).</summary>
    [MeshShared]
    public string OrchestratorRemoteDataPath { get; init; } = DefaultOrchestratorRemoteDataPath;

    public const string DefaultOrchestratorRemoteDataPath = "/mnt/orchestrator";

    /// <summary>Seconds each attempt to reach this node's SQL Server store waits before it fails (M.ORCH-T3222): the configured
    /// connection's <c>Connect Timeout</c>, so an unreachable mindattic-01 fails within this x (1 + <see cref="OrchestratorSqlRetries"/>).</summary>
    [MachineLocal]
    public int OrchestratorSqlConnectTimeoutSeconds { get; init; } = DefaultOrchestratorSqlConnectTimeoutSeconds;

    /// <summary>30, not 5 (M.ORCH-T3301): a cold TLS connect to mindattic-01 over the tailnet takes 3-6 s, so 5 failed every fresh
    /// process's first settings read and it ran on defaults. Also the bound a process opens with before its settings are read.</summary>
    public const int DefaultOrchestratorSqlConnectTimeoutSeconds = 30;

    /// <summary>Times opening this node's SQL Server store is tried again after a transient error (M.ORCH-T3222); 0 tries once.</summary>
    [MachineLocal]
    public int OrchestratorSqlRetries { get; init; } = 2;

    /// <summary>Mesh nodes' presence colours the owner pinned, <c>machine=#RRGGBB</c> entries split by <c>;</c> (M.ORCH-T2957); a node
    /// not named takes its default from its name (<see cref="Mesh.MeshNodeColours"/>).</summary>
    [MeshShared]
    public string MeshNodeColours { get; init; } = "";

    /// <summary>Seconds between the dashboard's reads of the shared mesh database for its machine x login grid (M.ORCH-T2593).</summary>
    [MeshShared]
    public int MeshDashboardReadSeconds { get; init; } = 30;

    /// <summary>Seconds between the dashboard's reads of each roster member's stored email-account credential state for the users
    /// slice (M.ORCH-T4025); never the password.</summary>
    [MeshShared]
    public int UsersCredentialReadSeconds { get; init; } = 60;

    /// <summary>Seconds between the daemon's publishes of this machine's live CLIs to the shared <c>mesh_agents</c> directory (M.ORCH-T2716).</summary>
    [MeshShared]
    public int MeshAgentPublishSeconds { get; init; } = 30;

    /// <summary>Seconds between the daemon's reads of each core app's <c>.publish.json</c> for <c>mesh_builds</c> (M.ORCH-T2737).</summary>
    [MeshShared]
    public int MeshBuildReportSeconds { get; init; } = 60;

    /// <summary>Seconds between the daemon's measurements of this machine's RAM, CPU and volumes for <c>mesh_resources</c> (M.ORCH-T2771).</summary>
    [MeshShared]
    public int MeshResourcePublishSeconds { get; init; } = 30;

    /// <summary>Whether this node announces itself to, and listens for, mesh nodes on its local network (M.ORCH-T3699).</summary>
    [MeshShared]
    public bool MeshLanDiscovery { get; init; } = true;

    /// <summary>Seconds between this node's signed LAN announcements (M.ORCH-T3699).</summary>
    [MeshShared]
    public int MeshLanAnnounceSeconds { get; init; } = 5;

    /// <summary>KB of credit each stream of a mesh link's WebSocket carrier grants its sender before the reader catches up (M.ORCH-T3702).</summary>
    [MeshShared]
    public int MeshChannelWindowKb { get; init; } = 256;

    /// <summary>Largest message, in KB, a mesh link channel carries (M.ORCH-T3702).</summary>
    [MeshShared]
    public int MeshChannelMessageKb { get; init; } = 2048;

    /// <summary>Seconds a mesh link channel's open and its answer may take (M.ORCH-T3702).</summary>
    [MeshShared]
    public int MeshChannelOpenSeconds { get; init; } = 10;

    /// <summary>Channels a mesh peer may hold open on one link at once (M.ORCH-T3702).</summary>
    [MeshShared]
    public int MeshChannelsPerLink { get; init; } = 256;

    /// <summary>KB of each chunk a mesh file transfer sends, each SHA-256 checked (M.ORCH-T3703).</summary>
    [MeshShared]
    public int MeshFileChunkKb { get; init; } = 1024;

    /// <summary>Largest file, in MB, this node takes over a mesh file transfer (M.ORCH-T3703).</summary>
    [MeshShared]
    public int MeshFileMaxMb { get; init; } = 4096;

    /// <summary>Seconds a mesh file transfer waits for its next chunk or answer before it stops; it resumes later (M.ORCH-T3703).</summary>
    [MeshShared]
    public int MeshFileStallSeconds { get; init; } = 60;

    /// <summary>Largest build, in MB, another mesh node may deploy to this one over the deploy channel (M.ORCH-T3703).</summary>
    [MeshShared]
    public int MeshDeployMaxMb { get; init; } = 4096;

    /// <summary>UDP port of this node's QUIC peer links (M.ORCH-T3700).</summary>
    [MeshShared]
    public int MeshQuicPort { get; init; } = 7445;

    /// <summary>Seconds without traffic before a mesh peer link is dropped and redialled (M.ORCH-T3700).</summary>
    [MeshShared]
    public int MeshLinkIdleSeconds { get; init; } = 30;

    /// <summary>Seconds between keep-alives on an idle mesh peer link (M.ORCH-T3700).</summary>
    [MeshShared]
    public int MeshLinkKeepAliveSeconds { get; init; } = 10;

    /// <summary>Seconds a mesh peer link's mutual-TLS handshake may take (M.ORCH-T3700).</summary>
    [MeshShared]
    public int MeshLinkHandshakeSeconds { get; init; } = 10;

    /// <summary>Milliseconds before the first redial of a dropped mesh peer link; doubles per failure (M.ORCH-T3700).</summary>
    [MeshShared]
    public int MeshLinkRetryMinMs { get; init; } = 500;

    /// <summary>Longest wait, in seconds, between redials of a mesh peer link (M.ORCH-T3700).</summary>
    [MeshShared]
    public int MeshLinkRetryMaxSeconds { get; init; } = 30;

    /// <summary>Seconds before a mesh peer is dialled again after a dial to it failed; doubles per failure in a row, reset when a
    /// link to it comes up or a newer roster is applied (M.ORCH-T5025).</summary>
    [MeshShared]
    public int MeshLinkDialRetryMinSeconds { get; init; } = 8;

    /// <summary>Longest wait, in minutes, between dials of a mesh peer that keeps failing (M.ORCH-T5025).</summary>
    [MeshShared]
    public int MeshLinkDialRetryMaxMinutes { get; init; } = 10;

    /// <summary>Whether a link on a rotated key is closed, and its node no longer dialled, once its grace ends with no newer roster
    /// (M.ORCH-T5469); off keeps it until the roster changes.</summary>
    [MeshShared]
    public bool MeshCloseRetiredKeys { get; init; } = true;

    /// <summary>This node's mesh data path (M.ORCH-T5165, docs/contracts/HUB_STORE.md decision 5): <c>sql</c> (today's SQL) or
    /// <c>hub</c>, which makes it a spoke that asks <see cref="MeshHubMachine"/>'s gateway over the mesh link.</summary>
    [MachineLocal]
    public string MeshStoreAccess { get; init; } = "sql";

    /// <summary>The hub's roster machine name (M.ORCH-T5165); empty names no hub. The node it names keeps <c>sql</c>. Local to each
    /// machine: a spoke needs it before it can read anything shared.</summary>
    [MachineLocal]
    public string MeshHubMachine { get; init; } = "";

    /// <summary>KB one hub store call's params may take before it is refused with <c>too-large</c> (M.ORCH-T5165).</summary>
    [MeshShared]
    public int MeshHubMaxRequestKb { get; init; } = 256;

    /// <summary>Rows in one hub store batch (M.ORCH-T5165).</summary>
    [MeshShared]
    public int MeshHubMaxBatchRows { get; init; } = 500;

    /// <summary>Hub store calls per caller node per minute before <c>busy</c> (M.ORCH-T5165).</summary>
    [MeshShared]
    public int MeshHubCallsPerMinute { get; init; } = 600;

    /// <summary>Seconds a spoke waits for one hub store answer, and the hub's SQL command timeout for it (M.ORCH-T5165).</summary>
    [MeshShared]
    public int MeshHubCallTimeoutSeconds { get; init; } = 15;

    /// <summary>Minutes a hub store request id's answer is kept (M.ORCH-T5165).</summary>
    [MeshShared]
    public int MeshHubRequestKeepMinutes { get; init; } = 60;

    /// <summary>Seconds the direct and punched paths to a mesh peer get before the link falls back to the relay (M.ORCH-T3701).</summary>
    [MeshShared]
    public int MeshPunchTimeoutSeconds { get; init; } = 8;

    /// <summary>Seconds between tries of a direct path while a mesh peer link rides the relay (M.ORCH-T3701).</summary>
    [MeshShared]
    public int MeshDirectRetrySeconds { get; init; } = 60;

    /// <summary>UDP port this node hole-punches from and registers its public address for (M.ORCH-T3701).</summary>
    [MeshShared]
    public int MeshPunchPort { get; init; } = 7448;

    /// <summary>Milliseconds between hole-punch probes to each of a peer's addresses (M.ORCH-T3701).</summary>
    [MeshShared]
    public int MeshPunchProbeMs { get; init; } = 200;

    /// <summary>The mesh rendezvous this node registers with and punches through, as host or host:port, or several of
    /// them comma-separated, the first that answers used (M.ORCH-T5477); empty for none, when peers are dialled on the overlay
    /// (M.ORCH-T3793).</summary>
    [MeshShared]
    public string MeshRendezvous { get; init; } = "";

    /// <summary>The rendezvous's TCP port (HTTPS) and UDP port (its address echo) when <see cref="MeshRendezvous"/> names none (M.ORCH-T3793).</summary>
    [MeshShared]
    public int MeshRendezvousPort { get; init; } = 7446;

    /// <summary>Seconds between this node's registrations with the mesh rendezvous (M.ORCH-T3793).</summary>
    [MeshShared]
    public int MeshRendezvousRegisterSeconds { get; init; } = 25;

    /// <summary>Seconds one of several rendezvous hosts has to take a registration before the next is tried (M.ORCH-T5477).</summary>
    [MeshShared]
    public int MeshRendezvousAnswerSeconds { get; init; } = 10;

    /// <summary>Seconds between tries of the rendezvous hosts listed before the one in use (M.ORCH-T5477).</summary>
    [MeshShared]
    public int MeshRendezvousReturnSeconds { get; init; } = 300;

    /// <summary>GB of RAM a mesh node must have free to be placed a ready leaf (M.ORCH-T3775, <see cref="Mesh.LeafPlacement"/>).</summary>
    [MachineLocal]
    public double MeshPlacementMinFreeRamGb { get; init; } = 4;

    /// <summary>The CPU load above which a mesh node is placed no ready leaf (M.ORCH-T3775).</summary>
    [MachineLocal]
    public double MeshPlacementMaxCpuPercent { get; init; } = 90;

    /// <summary>Minutes the Electron dashboard's UiHost keeps running with no client connected before it exits (M.ORCH-T3643).</summary>
    [MeshShared]
    public int UiHostIdleExitMinutes { get; init; } = 10;

    /// <summary>Milliseconds UiHost gathers a burst of changes to one dashboard slice into one state patch (M.ORCH-T3646).</summary>
    [MeshShared]
    public int UiHostSliceCoalesceMs { get; init; } = 33;

    /// <summary>Milliseconds UiHost first waits before reaching ChatHost again after losing it; each failed try doubles it up to
    /// <see cref="ChatHostReconnectMaxMs"/> (M.ORCH-T4678).</summary>
    [MeshShared]
    public int ChatHostReconnectMinMs { get; init; } = 500;

    /// <summary>The longest UiHost waits between tries to reach ChatHost (M.ORCH-T4678).</summary>
    [MeshShared]
    public int ChatHostReconnectMaxMs { get; init; } = 10000;

    /// <summary>Seconds between UiHost's <c>chat.list</c> calls to ChatHost, so chats made elsewhere appear (M.ORCH-T4678).</summary>
    [MeshShared]
    public int ChatHostListPollSeconds { get; init; } = 5;

    /// <summary>Seconds an idle open chat may stay a twin of another open chat over the same Claude session before UiHost closes
    /// it in ChatHost (archived, reopenable; <see cref="Ui.Dashboard.Chats.ChatSweep"/>, M.ORCH-T5146); zero: never.</summary>
    [MeshShared]
    public int StaleChatGraceSeconds { get; init; } = 120;

    /// <summary>Minutes an idle open chat may go with nothing sent or done in it before UiHost closes it in ChatHost (archived,
    /// reopenable; <see cref="Ui.Dashboard.Chats.ChatSweep.Unused"/>, M.ORCH-T5215); zero: never.</summary>
    [MeshShared]
    public int IdleChatCloseMinutes { get; init; } = DefaultIdleChatCloseMinutes;

    /// <summary>The default <see cref="IdleChatCloseMinutes"/>.</summary>
    public const int DefaultIdleChatCloseMinutes = 30;

    /// <summary>The longest <see cref="IdleChatCloseMinutes"/> (a week).</summary>
    public const int MaxIdleChatCloseMinutes = 10080;

    /// <summary>Milliseconds between ChatHost's <c>flow.report</c> calls to UiHost, so its flow shows in <c>flow.metrics</c> (M.ORCH-T4697).</summary>
    [MeshShared]
    public int ChatHostFlowReportMs { get; init; } = 2000;

    /// <summary>Seconds between the daemon's passes taking this machine's cross-machine mail (<c>mesh_mail</c>) into its local
    /// mailbox and sending read receipts back (M.ORCH-T2717).</summary>
    [MeshShared]
    public int MeshMailRelaySeconds { get; init; } = 15;

    /// <summary>Seconds between <c>orchestrator tell --wait</c>'s looks at whether its message was delivered and read (M.ORCH-T2717).</summary>
    [MeshShared]
    public int MeshMailWaitPollSeconds { get; init; } = 2;

    /// <summary>Seconds after the dashboard's last good read of the shared mesh database and the peer gateways that its sidebar view of
    /// the other machines is labelled stale, with its age (M.ORCH-T2655); 0 never labels it.</summary>
    [MeshShared]
    public int MeshMirrorStaleSeconds { get; init; } = 120;

    /// <summary>Milliseconds a peer link's round trip may run (the median of its last <see cref="MeshSlowLinkSamples"/> samples)
    /// before its machine row in the sidebar says the link is slow, with a notice (M.ORCH-T5206).</summary>
    [MeshShared]
    public int MeshSlowLinkWarnMs { get; init; } = 300;

    /// <summary>How many of a peer link's latest round trips <see cref="MeshSlowLinkWarnMs"/> is judged on, so one spike
    /// never warns (M.ORCH-T5206).</summary>
    [MeshShared]
    public int MeshSlowLinkSamples { get; init; } = 5;

    /// <summary>Seconds between the dashboard's reads of its gateway's link round trips for the slow-link warning (M.ORCH-T5206).</summary>
    [MeshShared]
    public int MeshSlowLinkSampleSeconds { get; init; } = 10;

    /// <summary>Seconds a poke to another mesh machine's gateway may take before it's given up (M.ORCH-T2693).</summary>
    [MeshShared]
    public int MeshPokeTimeoutSeconds { get; init; } = 3;

    /// <summary>Milliseconds a burst of changes is gathered into one poke to the other mesh machines (M.ORCH-T2693).</summary>
    [MeshShared]
    public int MeshPokeDebounceMs { get; init; } = 1000;

    /// <summary>Days the shared database remembers a UI write's op id after a later write replaced its row, so a late retry
    /// is still answered with its first revision (M.ORCH-T3019).</summary>
    [MeshShared]
    public int MeshUiOpsSeenDays { get; init; } = 7;

    /// <summary>Days this machine's kept copy of the shared UI state holds on to a removed toast or notice (M.ORCH-T5569).</summary>
    [MeshShared]
    public int MeshUiTombstoneDays { get; init; } = 7;

    /// <summary>Milliseconds shared-UI writes are gathered into one hint poke to the other mesh machines (M.ORCH-T3021); never behind
    /// <see cref="MeshPokeDebounceMs"/>.</summary>
    [MeshShared]
    public int MeshUiPokeCoalesceMs { get; init; } = 50;

    /// <summary>Milliseconds before the first retry of a shared-UI edit the shared database didn't take; each failure doubles it, with
    /// jitter (M.ORCH-T3023).</summary>
    [MeshShared]
    public int MeshUiOutboxBackoffMs { get; init; } = 500;

    /// <summary>The longest wait in milliseconds between retries of a shared-UI edit (M.ORCH-T3023).</summary>
    [MeshShared]
    public int MeshUiOutboxBackoffMaxMs { get; init; } = 30000;

    /// <summary>The most shared-UI rows (or digest keys) one ui-sync message carries between mesh peers (M.ORCH-T3704).</summary>
    [MeshShared]
    public int MeshUiPeerBatchRows { get; init; } = 500;

    /// <summary>Milliseconds between the peer ui-sync's looks at the rows this machine's other processes kept, so they reach the
    /// mesh peers (M.ORCH-T3704).</summary>
    [MeshShared]
    public int MeshUiPeerSyncMs { get; init; } = 1000;

    /// <summary><c>replica.sync</c>: how shared-UI rows travel between nodes, sql, peer or both (M.ORCH-T3803,
    /// <see cref="Mesh.Transport.ReplicaSyncChoice"/>).</summary>
    [MeshShared]
    public string MeshUiReplicaSync { get; init; } = Mesh.Transport.ReplicaSyncChoice.Default;

    /// <summary>Into how many key ranges the ui-sync splits a range whose hash differs from the peer's (M.ORCH-T3915).</summary>
    [MeshShared]
    public int MeshUiDigestFanout { get; init; } = 16;

    /// <summary>The most entries a ui-sync key range holds on one side before its keys are listed instead of split (M.ORCH-T3915).</summary>
    [MeshShared]
    public int MeshUiDigestLeafKeys { get; init; } = 64;

    /// <summary>Seconds a hosted CLI must have stayed idle, and since the last queued prompt typed into it, before the next one
    /// is delivered (M.ORCH-T3134).</summary>
    [MeshShared]
    public int PromptQueueSettleSeconds { get; init; } = 3;

    /// <summary>What the Foreman does (M.ORCH-T5547, <see cref="Foreman.ForemanModes"/>): off, watch (decides and shows, types
    /// nothing) or on.</summary>
    [MeshShared]
    public string ForemanMode { get; init; } = Foreman.ForemanModes.Default;

    /// <summary>How long an open CLI may sit idle before the Foreman counts it as over the limit (M.ORCH-T5547).</summary>
    [MeshShared]
    public int ForemanIdleLimitSeconds { get; init; } = DefaultForemanIdleLimitSeconds;

    /// <summary>The default <see cref="ForemanIdleLimitSeconds"/>.</summary>
    public const int DefaultForemanIdleLimitSeconds = 60;

    /// <summary>How long a CLI has been idle when the Foreman acts on it (M.ORCH-T5547).</summary>
    [MeshShared]
    public int ForemanActAfterSeconds { get; init; } = DefaultForemanActAfterSeconds;

    /// <summary>The default <see cref="ForemanActAfterSeconds"/>.</summary>
    public const int DefaultForemanActAfterSeconds = 40;

    /// <summary>How often the Foreman looks at every open CLI (M.ORCH-T5547).</summary>
    [MeshShared]
    public int ForemanTickSeconds { get; init; } = DefaultForemanTickSeconds;

    /// <summary>The default <see cref="ForemanTickSeconds"/>.</summary>
    public const int DefaultForemanTickSeconds = 5;

    /// <summary>The most CLIs the Foreman sets to work in one minute (M.ORCH-T5547).</summary>
    [MeshShared]
    public int ForemanStartsPerMinute { get; init; } = DefaultForemanStartsPerMinute;

    /// <summary>The default <see cref="ForemanStartsPerMinute"/>.</summary>
    public const int DefaultForemanStartsPerMinute = 2;

    /// <summary>The least time between two of the Foreman's prompts to one CLI (M.ORCH-T5547).</summary>
    [MeshShared]
    public int ForemanCooldownSeconds { get; init; } = DefaultForemanCooldownSeconds;

    /// <summary>The default <see cref="ForemanCooldownSeconds"/>.</summary>
    public const int DefaultForemanCooldownSeconds = 120;

    /// <summary>How long a CLI is left alone after a Foreman prompt that led to no claim; it doubles each time (M.ORCH-T5547).</summary>
    [MeshShared]
    public int ForemanBackoffSeconds { get; init; } = DefaultForemanBackoffSeconds;

    /// <summary>The default <see cref="ForemanBackoffSeconds"/>.</summary>
    public const int DefaultForemanBackoffSeconds = 600;

    /// <summary>The longest <see cref="ForemanBackoffSeconds"/> grows to (M.ORCH-T5547).</summary>
    [MeshShared]
    public int ForemanBackoffMaxSeconds { get; init; } = DefaultForemanBackoffMaxSeconds;

    /// <summary>The default <see cref="ForemanBackoffMaxSeconds"/>.</summary>
    public const int DefaultForemanBackoffMaxSeconds = 3600;

    /// <summary>How long after the owner's last key in a CLI the Foreman leaves it alone (M.ORCH-T5547).</summary>
    [MeshShared]
    public int ForemanTypingQuietSeconds { get; init; } = DefaultForemanTypingQuietSeconds;

    /// <summary>The default <see cref="ForemanTypingQuietSeconds"/>.</summary>
    public const int DefaultForemanTypingQuietSeconds = 120;

    /// <summary>A CLI whose own scheduled wake is due within this isn't idle (M.ORCH-T5547).</summary>
    [MeshShared]
    public int ForemanWakeWaitSeconds { get; init; } = DefaultForemanWakeWaitSeconds;

    /// <summary>The default <see cref="ForemanWakeWaitSeconds"/>.</summary>
    public const int DefaultForemanWakeWaitSeconds = 300;

    /// <summary>How often the Foreman reviews the stories of each repo with an open CLI (M.ORCH-T5559).</summary>
    [MeshShared]
    public int ForemanReviewHours { get; init; } = DefaultForemanReviewHours;

    /// <summary>The default <see cref="ForemanReviewHours"/>.</summary>
    public const int DefaultForemanReviewHours = 6;

    /// <summary>The least time between two reviews of one repo, which a repo out of approved work is held to too (M.ORCH-T5559).</summary>
    [MeshShared]
    public int ForemanReviewMinMinutes { get; init; } = DefaultForemanReviewMinMinutes;

    /// <summary>The default <see cref="ForemanReviewMinMinutes"/>.</summary>
    public const int DefaultForemanReviewMinMinutes = 30;

    /// <summary>How long one review may run before it is stopped (M.ORCH-T5559).</summary>
    [MeshShared]
    public int ForemanReviewTimeoutSeconds { get; init; } = DefaultForemanReviewTimeoutSeconds;

    /// <summary>The default <see cref="ForemanReviewTimeoutSeconds"/>.</summary>
    public const int DefaultForemanReviewTimeoutSeconds = 600;

    /// <summary>How often a review also asks a small model about a repo's doubtful tickets (M.ORCH-T5559).</summary>
    [MeshShared]
    public int ForemanJudgeHours { get; init; } = DefaultForemanJudgeHours;

    /// <summary>The default <see cref="ForemanJudgeHours"/>.</summary>
    public const int DefaultForemanJudgeHours = 24;

    /// <summary>The most tickets one review closes (M.ORCH-T5559).</summary>
    [MeshShared]
    public int ForemanCloseMax { get; init; } = DefaultForemanCloseMax;

    /// <summary>The default <see cref="ForemanCloseMax"/>.</summary>
    public const int DefaultForemanCloseMax = 10;

    /// <summary>The most tickets one review asks the model about (M.ORCH-T5559).</summary>
    [MeshShared]
    public int ForemanJudgeMax { get; init; } = DefaultForemanJudgeMax;

    /// <summary>The default <see cref="ForemanJudgeMax"/>.</summary>
    public const int DefaultForemanJudgeMax = 40;

    /// <summary>How long no new commit may have named a ticket before its commits count as finished work (M.ORCH-T5559).</summary>
    [MeshShared]
    public int ForemanDoneQuietHours { get; init; } = DefaultForemanDoneQuietHours;

    /// <summary>The default <see cref="ForemanDoneQuietHours"/>.</summary>
    public const int DefaultForemanDoneQuietHours = 24;

    /// <summary>How long nothing has happened to a ticket when it becomes worth a judgement (M.ORCH-T5559).</summary>
    [MeshShared]
    public int ForemanStaleDays { get; init; } = DefaultForemanStaleDays;

    /// <summary>The default <see cref="ForemanStaleDays"/>.</summary>
    public const int DefaultForemanStaleDays = 30;

    /// <summary>The model a review asks (M.ORCH-T5559); empty is the provider's smallest.</summary>
    [MeshShared]
    public string ForemanJudgeModel { get; init; } = "";

    /// <summary>How long, in minutes, a CLI must have been idle with no approved work in its repos before the Foreman, when it is on,
    /// parks it: closes it and keeps its row to resume the conversation (M.ORCH-T5558). 0 never parks one.</summary>
    [MeshShared]
    public int ForemanParkAfterMinutes { get; init; }

    /// <summary>The largest image, in KB, a queued prompt may carry (M.ORCH-T3333, <see cref="Mesh.PromptImages"/>).</summary>
    [MeshShared]
    public int PromptImageMaxKB { get; init; } = 5120;

    /// <summary>How long, in milliseconds, delivering a queued prompt waits after pasting an image's path for the CLI's new
    /// <c>[Image #N]</c> chip before counting that image as not taken (M.ORCH-T3334, <see cref="Sessions.TermSendKeys"/>).</summary>
    [MeshShared]
    public int PromptImageChipTimeoutMs { get; init; } = 3000;

    /// <summary>Whether an image whose pasted path got no chip is tried again through the clipboard and Alt+V (M.ORCH-T3334);
    /// off leaves the path typed in the prompt as text.</summary>
    [MeshShared]
    public bool PromptImageReplay { get; init; } = true;

    /// <summary>Seconds a repo's first clone may take when opening it clones it (M.ORCH-T3345, <c>Sessions.RepoCheckout</c>).</summary>
    [MeshShared]
    public int CloneTimeoutSeconds { get; init; } = 600;

    /// <summary>Whether this machine shows each hosted CLI in its own top-level window, the dashboard only navigating to it,
    /// instead of as a tab inside the dashboard (M.ORCH-T3331); off by default, every CLI headless in its tab (M.ORCH-T3454, T3469); the phone layout and old hosts keep tabs.</summary>
    [MachineLocal]
    public bool CliWindows { get; init; }

    /// <summary>Milliseconds a CLI's window flashes a ring around itself after a sidebar click focuses it (M.ORCH-T5235); 0: no flash.</summary>
    [MachineLocal]
    public int CliFlashMilliseconds { get; init; } = 900;

    /// <summary>The focus flash ring's thickness in pixels (M.ORCH-T5235).</summary>
    [MachineLocal]
    public int CliFlashThickness { get; init; } = 6;

    /// <summary>Whether a sidebar click that focuses a CLI's window also moves the pointer onto it, over its input line (M.ORCH-T5235).</summary>
    [MachineLocal]
    public bool CliFocusWarpPointer { get; init; } = true;

    /// <summary>Whether every shared CLI on another mesh machine opens as a tab of the dashboard on its own (M.ORCH-T2694).</summary>
    [MeshShared]
    public bool MeshMirrorPeerTabs { get; init; } = true;

    /// <summary>Whether a member's own machine installs the updates the owner's deploys announce without asking its keeper (M.ORCH-T5007).
    /// This machine's own, so no other can turn it on.</summary>
    [MachineLocal]
    public bool MemberAutoUpdate { get; init; }

    /// <summary>Seconds after a mirrored tab whose stream ended is replaced before it may be replaced again (M.ORCH-T2694).</summary>
    [MeshShared]
    public int MeshMirrorRetrySeconds { get; init; } = 30;

    /// <summary>Minutes without input after which this dashboard stops publishing which CLI it has selected (M.ORCH-T2959).</summary>
    [MeshShared]
    public int PresenceIdleMinutes { get; init; } = 10;

    /// <summary>Seconds a node's published selection stands without renewal before others drop it (M.ORCH-T2959).</summary>
    [MeshShared]
    public int PresenceExpirySeconds { get; init; } = 60;

    /// <summary>UTF-8 bytes typed into a mirrored tab while its stream is down that are held and sent on reattach; 0 drops them (M.ORCH-T2872).</summary>
    [MeshShared]
    public int MirrorPendingInputMaxBytes { get; init; } = 4096;

    /// <summary>Seconds one try at opening a peer tab's stream through its machine's gateway may take, the first and each again after a drop (M.ORCH-T4248).</summary>
    [MeshShared]
    public int PeerTermConnectTimeoutSeconds { get; init; } = 5;

    /// <summary>Seconds a peer tab whose stream dropped waits before trying again without a mesh read; 0 tries only after each mesh read (M.ORCH-T4248).</summary>
    [MeshShared]
    public int PeerTermReattachSeconds { get; init; } = 5;

    /// <summary>Most seconds a peer CLI's own window waits between tries once its link is lost; the waits double from PeerTermReattachSeconds up to this (M.ORCH-T5572).</summary>
    [MeshShared]
    public int PeerAttachReattachMaxSeconds { get; init; } = 60;

    /// <summary>Minutes a peer CLI's own window waits for a lost link before it stops trying and says so (M.ORCH-T5572).</summary>
    [MeshShared]
    public int PeerAttachGiveUpMinutes { get; init; } = 1440;

    /// <summary>How often a peer attach whose stream ended asks whether its CLI is gone before it counts as a lost link (M.ORCH-T5572).</summary>
    [MeshShared]
    public int PeerAttachGoneTries { get; init; } = 5;

    /// <summary>Milliseconds between those checks (M.ORCH-T5572).</summary>
    [MeshShared]
    public int PeerAttachGoneWaitMilliseconds { get; init; } = 1000;

    /// <summary>How often a peek, answer or reply to a peer's CLI is sent when its link's rpc channel is taken (M.ORCH-T5480).</summary>
    [MeshShared]
    public int PeerCliTries { get; init; } = 4;

    /// <summary>Milliseconds before the second of those tries; each later one waits that much longer (M.ORCH-T5480).</summary>
    [MeshShared]
    public int PeerCliRetryMilliseconds { get; init; } = 150;

    /// <summary>The provider dispatched tickets run on when a dispatch names none: "Claude" (the default), "Codex", "Gemini" or "Kimi".</summary>
    [MeshShared]
    public string DefaultProvider { get; init; } = "Claude";

    /// <summary>Where the daemon's automatic dispatch goes while every Claude login is at its cutoff (M.ORCH-T5632,
    /// <see cref="Scheduling.ProviderChoice"/>): "Off" (the default, tickets wait for Claude) or "Codex".</summary>
    [MeshShared]
    public string ProviderSpillover { get; init; } = Scheduling.ProviderChoice.Off;

    /// <summary>Where the tools' own clean worktrees of origin/main live (MainlineTests' main-tests, deploy, /test's verify-main),
    /// outside the workspace root so they never show up as repos of their own. Tickets got a worktree each here before
    /// M.ORCH-T1122; now every ticket is worked in its repo's own checkout on main, and the sweep only tidies those old ones.</summary>
    [MachineLocal]
    public string WorktreeRoot { get; init; } = Term.SetupConfig.Current.WorktreeRoot;

    /// <summary>Where every temp file goes (M.ORCH-T2219): the daemon, dashboard and each CliHost move TEMP/TMP under it at start
    /// when they aren't (<see cref="Term.TempRoot"/>), so every CLI, git, dotnet and hook they spawn inherits it; the machine probe
    /// warns when the user, machine or SYSTEM TEMP isn't under it. A root that doesn't exist leaves TEMP alone.</summary>
    [MachineLocal]
    public string TempRoot { get; init; } = Term.TempRoot.Default;

    /// <summary>The deployed Launcher: its one Release build in the setup's Release folder (R:\Apps\MindAttic.Launcher on the
    /// rig, MAT-T550).</summary>
    public static string DefaultLauncherExe => Term.SetupConfig.Current.ReleaseExe("MindAttic.Launcher", "MindAttic.Launcher.exe");

    /// <summary>Retired (M.ORCH-T3326, M.ORCH-T3433): nothing starts the Launcher now. Still read and written so an older
    /// settings file keeps its value, but ignored.</summary>
    [MachineLocal]
    public string LauncherExe { get; init; } = DefaultLauncherExe;

    /// <summary>The claude.exe this machine runs (M.ORCH-T3320): a file, or a folder holding it; empty finds it on PATH,
    /// %USERPROFILE%\.local\bin or %APPDATA%\npm (<see cref="Sessions.ClaudeExe"/>).</summary>
    [MachineLocal]
    public string ClaudeExe { get; init; } = "";

    /// <summary>Per-member "until" dates (M.ORCH-T1401): <c>email=date</c> entries joined by ";" (a date is yyyy-MM-dd, that day's end,
    /// or yyyy-MM-ddTHH:mm, local). Once a member's date has passed the dashboard drops that member's tab from the roster, so none of
    /// its CLI tabs are auto-started or respawned; the member, login folder, credentials and data stay, and clearing the entry brings
    /// the tab back. See <see cref="Budget.MemberUntil"/>.</summary>
    [MeshShared]
    public string MemberUntil { get; init; } = Budget.MemberUntil.Default;

    /// <summary>Percent of the 5-hour limit one repo may spend in a block before it gets no new sessions
    /// (repo name → percent), so one greedy repo can't eat the block. Missing means no cap.</summary>
    [MeshShared]
    public Dictionary<string, int> RepoBudgetPercent { get; init; } = [];

    /// <summary>For a provider other than Claude: its own reported 5-hour used percent at which dispatching to it holds. 0 means never.</summary>
    [MeshShared]
    public int ProviderCapPercent { get; init; } = 90;

    /// <summary>Legacy (M.ORCH-T762): reservations the orchestrator kept before MindAttic.Tickets owned them (ticket → tokens). Never
    /// written or read for scheduling any more; the ticket database holds them (<c>tickets ticket reserve</c>), which the scheduler reads.</summary>
    [MeshShared]
    public Dictionary<string, long> Reservations { get; init; } = [];

    /// <summary>Local-time windows when allocate pauses, like "22:00-07:00". Manual starts still work.</summary>
    [MeshShared]
    public List<string> QuietHours { get; init; } = [];

    /// <summary>Legacy (M.ORCH-T762): blocks set by hand before MindAttic.Tickets owned them (ticket → the tickets it waits for).
    /// Never written or read for scheduling any more; the ticket database holds them as 'requires' links (<c>tickets ticket block</c>).</summary>
    [MeshShared]
    public Dictionary<string, List<string>> BlockedBy { get; init; } = [];

    /// <summary>Sessions one repo may run at once (all in its own checkout, M.ORCH-T1122), unless <see cref="RepoMaxSessions"/> says otherwise.</summary>
    [MeshShared]
    public int MaxSessionsPerRepo { get; init; } = 2;

    /// <summary>The most Claude CLIs <c>orchestrator start</c> opens on one login of its own (M.ORCH-T1736); 0 is no limit. A
    /// login's quota caps its throughput, not its CLI count, and each CLI holds about 1.2 GB, so at the limit a start with a
    /// prompt goes to that login's CLI in the same repo or at the workspace root instead. A tab opened by hand in the dashboard
    /// is never limited.</summary>
    [MeshShared]
    public int MaxClisPerLogin { get; init; }

    /// <summary>Sessions a named repo may run at once, in place of <see cref="MaxSessionsPerRepo"/>; repo names match ignoring case (<see cref="ForRepo"/>).</summary>
    [MeshShared]
    public Dictionary<string, int> RepoMaxSessions { get; init; } = [];

    /// <summary><paramref name="repo"/>'s entry in a per-repo map, its name matched ignoring case as everywhere else repos are
    /// named (typed as "prose", saved as such, it still applies to Prose); <paramref name="otherwise"/> when it has none.</summary>
    public static int ForRepo(IReadOnlyDictionary<string, int> map, string repo, int otherwise) =>
        map.TryGetValue(repo, out var exact) ? exact
            : map.FirstOrDefault(kv => kv.Key.Equals(repo, StringComparison.OrdinalIgnoreCase)) is { Key: not null } kv ? kv.Value
            : otherwise;

    /// <summary>Keep development going without you: a CLI whose turn ends asking whether to go on while its repo still has
    /// open tickets is told to carry on (the context gate's Stop hook). False lets it stop and ask.</summary>
    [MeshShared]
    public bool KeepGoing { get; init; } = true;

    /// <summary>Whether a new CLI starts with pacing on (M.ORCH-T5772). Off, the default: it starts as if <c>/pacing off</c> was typed
    /// and <c>/pacing on</c> turns it on. The stops at its login's cutoffs hold either way.</summary>
    public bool NewClisPaced { get; init; }

    /// <summary>Whether a CLI with /allocate on whose repos have nothing it can take is handed another repo's approved tickets
    /// (M.ORCH-T5653) instead of going idle: one repo at a time, its own asked first every time. False keeps it to its own repos.</summary>
    [MeshShared]
    public bool AllocateSwitchRepos { get; init; } = true;

    /// <summary>Once the window a CLI stopped for has reset, type a resume prompt into it (a Launcher tab) so it carries on
    /// (<see cref="Sessions.LimitWaker"/>). False only alerts you that it's waiting; so does a CLI in a plain terminal.</summary>
    [MeshShared]
    public bool ResumeAfterReset { get; init; } = true;

    /// <summary>How many times the daemon redispatches a ticket whose session went dark (M.ORCH-T748: its CLI or tab exited
    /// mid-task, the ticket still open) before it stops and says the ticket keeps dying (<see cref="Scheduling.OrphanWatch"/>).
    /// 0 only shows it as orphaned.</summary>
    [MeshShared]
    public int OrphanRedispatches { get; init; } = 3;

    /// <summary>Minutes a dispatch's owner must be gone with nothing written for its ticket before it counts as orphaned.</summary>
    [MeshShared]
    public int OrphanQuietMinutes { get; init; } = 10;

    /// <summary>The dashboard's person tabs (M.ORCH-T757): a busy login's green play arrow blinks once for every this many tokens
    /// it spends (uncached), so busy tabs blink at their own rate. <see cref="MinTabBlinkTokens"/> to <see cref="MaxTabBlinkTokens"/>.</summary>
    [MeshShared]
    public int TabBlinkTokens { get; init; } = DefaultTabBlinkTokens;

    /// <summary>The default <see cref="TabBlinkTokens"/> and its bounds.</summary>
    public const int DefaultTabBlinkTokens = 1000, MinTabBlinkTokens = 1, MaxTabBlinkTokens = 10_000_000;

    /// <summary>The size of one task, one unit of work, in uncached tokens (M.ORCH-T1905): a dispatched agent aims to finish
    /// its ticket within it. <see cref="MinUnitTokenBudget"/> to <see cref="MaxUnitTokenBudget"/>; read it clamped through
    /// <see cref="Scheduling.WorkUnits.Budget"/>.</summary>
    [MeshShared]
    public int UnitTokenBudget { get; init; } = DefaultUnitTokenBudget;

    /// <summary>The default <see cref="UnitTokenBudget"/> and its bounds.</summary>
    public const int DefaultUnitTokenBudget = 80_000, MinUnitTokenBudget = 20_000, MaxUnitTokenBudget = 400_000;

    /// <summary>How long the dashboard's first load waits on the ticket database before it lifts its loader anyway (M.ORCH-T1936):
    /// a pegged database held it on the full-screen loader for 20 minutes (M.ORCH-T1922). Past it the dashboard shows and says
    /// tickets are loading until the read lands. <see cref="MinFirstLoadWaitSeconds"/> to <see cref="MaxFirstLoadWaitSeconds"/>;
    /// read it clamped through <see cref="FirstLoadWait"/>.</summary>
    [MeshShared]
    public int FirstLoadWaitSeconds { get; init; } = DefaultFirstLoadWaitSeconds;

    /// <summary>The default <see cref="FirstLoadWaitSeconds"/> and its bounds.</summary>
    public const int DefaultFirstLoadWaitSeconds = 20, MinFirstLoadWaitSeconds = 1, MaxFirstLoadWaitSeconds = 600;

    /// <summary>The first load's wait (M.ORCH-T1936), clamped to its bounds; the default when no settings were read.</summary>
    public static TimeSpan FirstLoadWait(OrchestratorSettings? s) =>
        TimeSpan.FromSeconds(Math.Clamp(s?.FirstLoadWaitSeconds ?? DefaultFirstLoadWaitSeconds, MinFirstLoadWaitSeconds, MaxFirstLoadWaitSeconds));

    /// <summary>The dashboard's tab trailing text (M.ORCH-T1255): symbols, "Σ: 15% | λ: 29%" (the default, M.ORCH-T1251), or
    /// words, "wk: 15% | 5h: 29%" -- same figures and the same omit-the-5-hour-part-while-it's-unknown rule either way.</summary>
    [MeshShared]
    public bool SymbolTabLabels { get; init; } = true;

    /// <summary>Whether a CLI started on this machine opens its own window as well as running headless (owner, 2026-12-13,
    /// M.ORCH-T4926): off by default, so a CLI runs headless and shows only in its CLIProxy page. A login's own entry in
    /// <see cref="ShowCliWindowsByLogin"/> wins over it (<see cref="ShowsCliWindow"/>). Not mesh-shared: it opens windows on
    /// this machine's screen.</summary>
    [MachineLocal]
    public bool ShowCliWindows { get; init; }

    /// <summary>Per-login overrides of <see cref="ShowCliWindows"/>, by email (matched ignoring case), set in the login's
    /// User Settings (M.ORCH-T4926). A login with no entry follows the global setting.</summary>
    [MachineLocal]
    public Dictionary<string, bool> ShowCliWindowsByLogin { get; init; } = [];

    /// <summary>Whether a CLI started on <paramref name="login"/> opens its own window: the login's override when it has one,
    /// else <see cref="ShowCliWindows"/>.</summary>
    public bool ShowsCliWindow(string? login) => CliWindowOverride(login) ?? ShowCliWindows;

    /// <summary><paramref name="login"/>'s own <see cref="ShowCliWindowsByLogin"/> entry, matched ignoring case; null with none.</summary>
    public bool? CliWindowOverride(string? login) =>
        string.IsNullOrWhiteSpace(login) ? null
            : ShowCliWindowsByLogin.FirstOrDefault(kv => kv.Key.Equals(login.Trim(), StringComparison.OrdinalIgnoreCase)) is { Key: not null } kv ? kv.Value
            : null;

    /// <summary>The dashboard's login sidebar (M.ORCH-T1759): on (the default), a collapsible tree -- each login a node with
    /// a chevron that expands to its own Usage entry and open CLI/Launcher panes, right there in the sidebar, and the body
    /// (terminal, stats, 5-hour chart, tickets) takes the whole right side of the window. Off: the old flat person-tab strip
    /// plus a fixed, always-shown CLI tab bar under the selected person.</summary>
    [MeshShared]
    public bool TreeMenuLayout { get; init; } = true;

    /// <summary>The sidebar panel group's order as the user dragged it (M.ORCH-T2174): panel keys such as "orgs", "users",
    /// "host", "tickets", first to last. Empty (the default) is the order the sidebar declares. UI state the dashboard saves
    /// itself, not a tunable.</summary>
    [MeshShared]
    public List<string> SidebarPanelOrder { get; init; } = [];

    /// <summary>The sidebar panels the user collapsed (M.ORCH-T2174), by panel key, nested ones dotted under their parent
    /// ("tickets.pending"). Empty (the default) is every panel expanded. UI state the dashboard saves itself, not a tunable.</summary>
    [MeshShared]
    public List<string> SidebarCollapsedPanels { get; init; } = [];

    /// <summary>The gap below each login's whole tree node (its header and, expanded, its open panes) in the sidebar
    /// (M.ORCH-T1824, the owner's mockup): enough that one person's section visibly ends before the next one's colour
    /// stripe begins, instead of the old 2px row gap every sibling row already had.</summary>
    [MeshShared]
    public double LoginTreeGutterPx { get; init; } = DefaultLoginTreeGutterPx;

    /// <summary>The default <see cref="LoginTreeGutterPx"/>.</summary>
    public const double DefaultLoginTreeGutterPx = 10;

    /// <summary>How often the daemon reads the ticket database's change version, reading its change feed only when it moved
    /// (M.ORCH-T2401); a ticket change from a local writer on the app bus has it read at once, so this is the safety net
    /// (M.ORCH-T2974).</summary>
    [MeshShared]
    public int TicketFeedPollSeconds { get; init; } = DefaultTicketFeedPollSeconds;

    /// <summary>The default <see cref="TicketFeedPollSeconds"/>.</summary>
    public const int DefaultTicketFeedPollSeconds = 20;

    /// <summary>Whether the Team Wall (M.ORCH-T936) leaves out the Launcher's own menu pane (M.ORCH-T1256): off by default
    /// (included, as it always was before this setting existed), since the Launcher is itself a live CLI someone may want to
    /// watch like any other.</summary>
    [MeshShared]
    public bool ExcludeLauncherFromTeamWall { get; init; }

    /// <summary>One CLI per account (M.ORCH-T605): a Claude tab started without a login chosen for it (dashboard Start on
    /// Auto, <c>orchestrator start</c> without <c>--account</c>, Queue and allocate starts, <c>orchestrator accounts pick</c>)
    /// goes on a signed-in per-CLI login no live CLI runs on, the one with the most headroom first
    /// (<see cref="Sessions.LoginPicker"/>), else the global login. False starts every such tab on the global login.</summary>
    [MeshShared]
    public bool AutoLogin { get; init; } = true;

    /// <summary>Rebalance when an account runs low (M.ORCH-T608): a CLI whose login crosses its 5-hour pace target or its weekly
    /// stop line is moved by the daemon to a signed-in per-CLI login with no CLI and more headroom, restarting with
    /// <c>claude --resume</c> at its next idle point, and you're toasted (<see cref="Sessions.AccountRebalancer"/>).
    /// False leaves every CLI on its login.</summary>
    [MeshShared]
    public bool RebalanceLogins { get; init; } = true;

    /// <summary>How long a CLI has been idle before /allocate or its mail wakes it (M.ORCH-T2838 made it a setting).</summary>
    [MeshShared]
    public int AllocateSettleMinutes { get; init; } = DefaultAllocateSettleMinutes;

    /// <summary>The default <see cref="AllocateSettleMinutes"/>.</summary>
    public const int DefaultAllocateSettleMinutes = 2;

    /// <summary>The least minutes between two wakes of the same /allocate CLI (M.ORCH-T2838 made it a setting).</summary>
    [MeshShared]
    public int AllocateCooldownMinutes { get; init; } = DefaultAllocateCooldownMinutes;

    /// <summary>The default <see cref="AllocateCooldownMinutes"/>.</summary>
    public const int DefaultAllocateCooldownMinutes = 10;

    /// <summary>How long a claimed ticket goes with no subagent on it before its CLI is told to start it (M.ORCH-T2838 made it a setting).</summary>
    [MeshShared]
    public int AllocateClaimIdleMinutes { get; init; } = DefaultAllocateClaimIdleMinutes;

    /// <summary>The default <see cref="AllocateClaimIdleMinutes"/>.</summary>
    public const int DefaultAllocateClaimIdleMinutes = 5;

    /// <summary>Emergency failover to the API key (M.ORCH-T664): when a CLI's login runs out (its 5-hour or weekly limit, or its
    /// pace says stop) and no signed-in login has room to rebalance it onto, the daemon moves that one CLI onto the Vault key,
    /// resuming its session (at once when a limit error ended its turn), with the billing mode left as it is, and moves it back
    /// once its login resets. A CLI on someone's own per-CLI login goes straight to the key at its 5-hour pace target or weekly
    /// target, never to another person's login, while the fallback is the API key (M.ORCH-T681). Hard-coded off (M.ORCH-T706): API billing is for
    /// real emergencies and only the owner switches it on, so the daemon never moves a CLI onto the key by itself.</summary>
    [JsonIgnore]
    public bool FailoverToApiKey => false;

    /// <summary>Who an urgent owner alert (a login reaching its own cutoff, M.ORCH-T742) is texted to through Psst: a Psst
    /// contact ("ryan") or a US number; blank texts nobody (blank, not null: a null isn't written, so it would read back as
    /// the default).
    /// <para>Resolved (M.ORCH-T1328): the orchestrator's own override in Vault, else Vault Global's alert recipient, else
    /// <see cref="DefaultPsstAlertTo"/>; the override <c>none</c> texts nobody. The database row holds the resolved value.</para></summary>
    [MeshShared]
    public string? PsstAlertTo { get; init; } = DefaultPsstAlertTo;

    /// <summary>The orchestrator's own alert recipient in Vault, as set there (M.ORCH-T1328): blank follows Vault Global,
    /// <c>none</c> texts nobody. Null (a row from before, or a value set straight on <see cref="PsstAlertTo"/>) means
    /// <see cref="PsstAlertTo"/> stands for the override itself; see <see cref="OrchestratorVaultSettings.WithPsstAlertTo"/>.</summary>
    [MeshShared]
    public string? PsstAlertToOverride { get; init; }

    /// <summary>Whether a new item in the owner inbox (M.ORCH-T1689, <see cref="Status.OwnerInbox"/>: a ticket to approve, one
    /// parked on the owner, a stale or orphaned one nobody picked up, a login to sign in again) is texted to
    /// <see cref="PsstAlertTo"/> through Psst, once per item. Off, new items are still noted as seen, so turning it on later
    /// texts no backlog.</summary>
    [MeshShared]
    public bool InboxAlerts { get; init; } = true;

    /// <summary>Whether a reminder that nags (M.ORCH-T1864, <see cref="Reminders.NagBook"/>) is also texted to
    /// <see cref="PsstAlertTo"/> through Psst each time it comes due on its backoff (M.ORCH-T1934). Off, it's still toasted on
    /// the dashboard and pushed to <see cref="NotifyUrl"/>.</summary>
    [MeshShared]
    public bool NagAlerts { get; init; } = true;

    /// <summary>Local-time windows, like "22:00-07:00", when a message to the owner that isn't urgent is held and sent as one when
    /// they end (M.ORCH-T4998, <see cref="Reminders.OwnerMessages"/>). Empty (the default) holds nothing. Not
    /// <see cref="QuietHours"/>, which pauses allocate.</summary>
    [MeshShared]
    public List<string> OwnerQuietHours { get; init; } = [];

    /// <summary>Minutes in which the same message to the owner isn't sent again unless it's urgent (M.ORCH-T4998); 0 (the default)
    /// sends every one.</summary>
    [MeshShared]
    public int OwnerDedupeMinutes { get; init; }

    /// <summary>How many of the messages held over <see cref="OwnerQuietHours"/> the one sent when they end spells out.</summary>
    [MeshShared]
    public int OwnerDigestLines { get; init; } = DefaultOwnerDigestLines;

    /// <summary>The default <see cref="OwnerDigestLines"/>.</summary>
    public const int DefaultOwnerDigestLines = 5;

    /// <summary>The default <see cref="PsstAlertTo"/>.</summary>
    public const string DefaultPsstAlertTo = "ryan";

    /// <summary>The API key person's starting credit in US dollars (M.ORCH-T906): what its burndown starts from, entered by you with
    /// <c>orchestrator billing credit &lt;usd&gt;</c> (Anthropic exposes no balance to read; its cost report, M.ORCH-T953, gives
    /// only what's spent). Null: none set, so its page
    /// shows only what's been spent.</summary>
    [MeshShared]
    public double? ApiCreditUsd { get; init; }

    /// <summary>When <see cref="ApiCreditUsd"/> was entered: spend is counted against it from then on.</summary>
    [MeshShared]
    public DateTime? ApiCreditSinceUtc { get; init; }

    /// <summary>Minutes between two reads of Anthropic's cost report (M.ORCH-T953), made by the daemon only while an Admin API key
    /// is in the Vault (<see cref="Billing.OrchestratorKeys.AdminKey"/>); 0 never reads it. What's spent against
    /// <see cref="ApiCreditUsd"/> is then Anthropic's own figures up to the last read and the list-price estimate since.</summary>
    [MeshShared]
    public double ApiCostReadMinutes { get; init; } = DefaultApiCostReadMinutes;

    /// <summary>The default <see cref="ApiCostReadMinutes"/>.</summary>
    public const double DefaultApiCostReadMinutes = 15;

    /// <summary>What each Standard Team seat adds to the month's API credit, in US dollars (M.ORCH-T5356, <see cref="Billing.TeamApiCredit"/>).</summary>
    [MeshShared]
    public double TeamCreditStandardSeatUsd { get; init; } = DefaultTeamCreditStandardSeatUsd;

    /// <summary>The default <see cref="TeamCreditStandardSeatUsd"/>.</summary>
    public const double DefaultTeamCreditStandardSeatUsd = 20;

    /// <summary>What each Premium Team seat adds to the month's API credit, in US dollars (M.ORCH-T5356).</summary>
    [MeshShared]
    public double TeamCreditPremiumSeatUsd { get; init; } = DefaultTeamCreditPremiumSeatUsd;

    /// <summary>The default <see cref="TeamCreditPremiumSeatUsd"/>.</summary>
    public const double DefaultTeamCreditPremiumSeatUsd = 100;

    /// <summary>The most the month's pooled Team API credit comes to, in US dollars (M.ORCH-T5356).</summary>
    [MeshShared]
    public double TeamCreditCapUsd { get; init; } = DefaultTeamCreditCapUsd;

    /// <summary>The default <see cref="TeamCreditCapUsd"/>.</summary>
    public const double DefaultTeamCreditCapUsd = 500;

    /// <summary>The day of the month (1 to 28) the Team API credit is deposited, starting a new cycle (M.ORCH-T5356).</summary>
    [MeshShared]
    public int TeamCreditDepositDay { get; init; } = DefaultTeamCreditDepositDay;

    /// <summary>The default <see cref="TeamCreditDepositDay"/>.</summary>
    public const int DefaultTeamCreditDepositDay = 1;

    /// <summary>The Team's claude.ai usage credits balance, in US dollars (M.ORCH-T5367, <see cref="Billing.UsageCredits"/>): the
    /// extra usage Team seats spend past their plan limit, as claude.ai's Billing page shows it. No API reads it, so it's typed in.</summary>
    [MeshShared]
    public double UsageCreditsUsd { get; init; } = DefaultUsageCreditsUsd;

    /// <summary>The default <see cref="UsageCreditsUsd"/>.</summary>
    public const double DefaultUsageCreditsUsd = 49.66;

    /// <summary>When the purchased usage credits expire, as yyyy-MM-dd (M.ORCH-T5367); blank or unreadable shows no expiry.</summary>
    [MeshShared]
    public string? UsageCreditsExpires { get; init; } = DefaultUsageCreditsExpires;

    /// <summary>The default <see cref="UsageCreditsExpires"/>.</summary>
    public const string DefaultUsageCreditsExpires = "2027-10-23";

    /// <summary>The dashboard's theme (M.ORCH-T678): "Light" or "Dark", as its sun/moon switch saved it. Null (never switched),
    /// or anything else, is dark, the default; the dashboard reads it at start and writes it at each switch.</summary>
    [MeshShared]
    public string? Theme { get; init; }

    /// <summary>The dashboard's font (M.ORCH-T1274): "Segoe UI", the font it always had and the default, or "Outfit", bundled in
    /// the dashboard (Fonts/). Every window, menu and tooltip follows it, live; the terminal panes keep their monospace font.</summary>
    [MeshShared]
    public string Font { get; init; } = DefaultFont;

    /// <summary>The default <see cref="Font"/>.</summary>
    public const string DefaultFont = "Segoe UI";

    /// <summary>Minutes since a repo's own CLI last ended a turn that it still counts as worked by hand, so allocate
    /// leaves the repo alone through the pauses between your prompts. 0 counts only a CLI that's mid-turn.</summary>
    [MeshShared]
    public int AllocateHandMinutes { get; init; } = 15;

    /// <summary>Repos <c>/allocate</c> never starts agents in, even when named or their CLI is open.</summary>
    [MeshShared]
    public List<string> AllocateSkip { get; init; } = [];

    /// <summary>The org each repo's tickets belong to (M.ORCH-T753), repo name (any case) → org id: they're dispatched only to that
    /// org's members' logins and paced on them. A repo not named here is the default org's (<c>orchestrator orgs repo</c> sets it).</summary>
    [MeshShared]
    public Dictionary<string, string> RepoOrgs { get; init; } = [];

    /// <summary>Approvals as settings.json kept them before the ticket database's queue held them (M.ORCH-T384): moved into
    /// <c>ticket_queue</c> once and never read here. Approval is read from and written to the database alone, where <c>tickets ticket approve</c> and the Tickets Desktop write it.</summary>
    [MeshShared]
    public List<string>? Approved { get; set; }

    /// <summary>Open tickets older than this many days with nobody on them are listed for grooming. 0 means never.</summary>
    [MeshShared]
    public int GroomAfterDays { get; init; } = 30;

    /// <summary>Days the shared MindAttic.Log database keeps this app's entries (M.ORCH-T1611: the library's own default is 365,
    /// ~3,500 rows a day). 0 keeps them for good.</summary>
    [MeshShared]
    public int LogKeepDays { get; init; } = 30;

    /// <summary>Rows each batch of the log prune deletes, its own transaction, so the WAL stays small (M.ORCH-T5026).</summary>
    [MeshShared]
    public int LogPruneBatchRows { get; init; } = 5000;

    /// <summary>Seconds one log prune may spend deleting; what's left waits for the next prune (M.ORCH-T5026).</summary>
    [MeshShared]
    public double LogPruneMaxSeconds { get; init; } = 20;

    /// <summary>Milliseconds the log prune waits for another writer's lock on the log database before giving up (M.ORCH-T5026).</summary>
    [MeshShared]
    public int LogBusyTimeoutMs { get; init; } = 30000;

    /// <summary>MB of WAL the log database keeps after a checkpoint (SQLite's <c>journal_size_limit</c>; M.ORCH-T5026).</summary>
    [MeshShared]
    public int LogWalLimitMb { get; init; } = 64;

    /// <summary>Days of recent entries the move of the old <c>MindAttic.Log.db</c> into SQL Server copies; older ones stay only in the
    /// file renamed aside (M.ORCH-T5036).</summary>
    [MeshShared]
    public int LogMoveKeepDays { get; init; } = 14;

    /// <summary>Log entries a process holds in memory for the background writer; past it new entries are dropped (M.ORCH-T5036).</summary>
    [MeshShared]
    public int LogQueueMaxEvents { get; init; } = 10000;

    /// <summary>Milliseconds a CLI command waits at exit for its last log entries to be written; what is left then is dropped, so a
    /// slow log store never keeps a finished command (or a closing tab's supervisor) alive (M.ORCH-T5563).</summary>
    [MeshShared]
    public int LogExitWaitMs { get; init; } = 2000;

    /// <summary>Entries of one repeating event written per <see cref="LogFloodSeconds"/> before the rest are only counted
    /// (M.ORCH-T5568). 0 writes every one.</summary>
    [MeshShared]
    public int LogFloodBurst { get; init; } = 5;

    /// <summary>Seconds of a log flood interval: a suppressed event gets one line saying how many per interval. 0 writes every one.</summary>
    [MeshShared]
    public double LogFloodSeconds { get; init; } = 60;

    /// <summary>Distinct events a process tracks for flood collapsing; past it a new event is written unlimited.</summary>
    [MeshShared]
    public int LogFloodKeys { get; init; } = 1000;

    /// <summary>Days a finished terminal host's own log file (terms\&lt;id&gt;.log) is kept (M.ORCH-T1611). 0 keeps them for good.</summary>
    [MeshShared]
    public int TermLogKeepDays { get; init; } = 7;

    /// <summary>KB <c>disk-cleanup.log</c> may grow to before the hourly prune rotates it to <c>disk-cleanup.1.log</c> (M.ORCH-T1681).
    /// 0 never rotates it.</summary>
    [MeshShared]
    public int DiskCleanupLogMaxKb { get; init; } = 1024;

    /// <summary>Rotated copies of <c>disk-cleanup.log</c> kept (<c>.1</c> newest); older ones are deleted (M.ORCH-T1681).</summary>
    [MeshShared]
    public int DiskCleanupLogKeep { get; init; } = 3;

    /// <summary>Hours between the orchestrator database's maintenance runs: its age-prune, then a SQLite VACUUM when enough of the
    /// file is free pages (M.ORCH-T1681). 0 turns it off.</summary>
    [MeshShared]
    public double DbMaintenanceHours { get; init; } = 24;

    /// <summary>Days the database keeps its event rows (<c>term_audit</c>, the pace gate's <c>gate_events</c>) before maintenance
    /// deletes older ones (M.ORCH-T1681). 0 keeps them for good.</summary>
    [MeshShared]
    public int DbEventKeepDays { get; init; } = 90;

    /// <summary>Days the database keeps its token history (<c>usage_history</c> by day, <c>ticket_costs</c> by last use) before
    /// maintenance deletes older rows (M.ORCH-T1681). 0, the default, keeps them for good.</summary>
    [MeshShared]
    public int DbHistoryKeepDays { get; init; }

    /// <summary>Percent of the SQLite file that must be free pages before maintenance VACUUMs it (M.ORCH-T1681): high enough that a
    /// file with little to reclaim isn't rewritten, so its committed copy isn't churned for nothing. 0 VACUUMs every run.</summary>
    [MeshShared]
    public double DbVacuumMinFreePercent { get; init; } = 20;

    /// <summary>Days Claude Code keeps session transcripts: written into each login's <c>cleanupPeriodDays</c> (M.ORCH-T843, a
    /// setting since M.ORCH-T1681). 0 leaves each login's own value alone.</summary>
    [MeshShared]
    public int TranscriptKeepDays { get; init; } = Setup.AgentGate.TranscriptKeepDays;

    /// <summary>Seconds the context gate's Stop hook lets its slow asks run in all, under its hook timeout (M.ORCH-T2829).</summary>
    [MeshShared]
    public int StopHookBudgetSeconds { get; init; } = Setup.AgentGate.StopHookBudgetSeconds;

    /// <summary>The longest, in seconds, the pace gate holds a prompt before letting it through (M.ORCH-T2829).</summary>
    [MeshShared]
    public int MaxHoldSeconds { get; init; } = Setup.AgentGate.MaxHoldSeconds;

    /// <summary>How often, in seconds, Claude Code re-runs the status line, written as its <c>refreshInterval</c> when unset (M.ORCH-T2829).</summary>
    [MeshShared]
    public int StatusLineRefreshSeconds { get; init; } = Setup.AgentGate.StatusLineRefreshSeconds;

    /// <summary>Seconds a stop from an orchestrator that didn't say when its window resets stays latched (M.ORCH-T2829).</summary>
    [MeshShared]
    public int StopLatchFallbackSeconds { get; init; } = Setup.AgentGate.StopLatchFallbackSeconds;

    /// <summary>Seconds the orchestrator's status may stay stale before the hooks ignore its stop latch, unless Claude's own meter holds the login at a cutoff (M.ORCH-T3560).</summary>
    [MeshShared]
    public int StaleStopLatchSeconds { get; init; } = Setup.AgentGate.StaleStopLatchSeconds;

    /// <summary>Seconds the pace gate goes on asking for a CLI's /crossrepo and /allocate marks when the database doesn't answer, before it refuses work in another repo (M.ORCH-T5576).</summary>
    [MeshShared]
    public int GrantReadSeconds { get; init; } = Setup.AgentGate.GrantReadSeconds;

    /// <summary>Seconds a subagent slot let through without its SubagentStart is kept before it's taken as unused (M.ORCH-T2829).</summary>
    [MeshShared]
    public int SlotLifeSeconds { get; init; } = Setup.AgentGate.SlotLifeSeconds;

    /// <summary>Seconds a held Agent call's want mark lasts unrefreshed before it's taken as no longer waiting (M.ORCH-T2829).</summary>
    [MeshShared]
    public int WantLifeSeconds { get; init; } = Setup.AgentGate.WantLifeSeconds;

    /// <summary>How often, in seconds, the fallback viewers check the dashboard and the sessions while it is down (M.ORCH-T2896).</summary>
    [MeshShared]
    public int FallbackViewerCheckSeconds { get; init; } = 1;

    /// <summary>While the dashboard is up, the most seconds between the fallback viewers' looks (M.ORCH-T2896).</summary>
    [MeshShared]
    public int FallbackViewerUpBackstopSeconds { get; init; } = 5;

    /// <summary>Seconds a started fallback viewer has to claim its slot before the session counts as unviewed again (M.ORCH-T2896).</summary>
    [MeshShared]
    public int FallbackViewerLaunchGraceSeconds { get; init; } = 20;

    /// <summary>Crashes in a row after which a session's fallback viewer is not reopened this time round (M.ORCH-T2896).</summary>
    [MeshShared]
    public int FallbackViewerMaxCrashes { get; init; } = 6;

    /// <summary>The longest wait, in seconds, before reopening a crashed fallback viewer (M.ORCH-T2896).</summary>
    [MeshShared]
    public int FallbackViewerMaxCrashDelaySeconds { get; init; } = 60;

    /// <summary>Seconds a fallback viewer must run before a crash starts its count over (M.ORCH-T2896).</summary>
    [MeshShared]
    public int FallbackViewerStableRunSeconds { get; init; } = 120;

    /// <summary>Days the file of a CLI's answered questions is kept, so one isn't answered twice (M.ORCH-T5574).</summary>
    [MeshShared]
    public int AnsweredQuestionKeepDays { get; init; } = 1;

    /// <summary>Seconds each step of sending keys to a hosted CLI (connect, attach, final writes) may take (M.ORCH-T2897).</summary>
    [MeshShared]
    public int TermSendKeysTimeoutSeconds { get; init; } = 5;

    /// <summary>Milliseconds sending keys waits once attached for a frame the host already had queued (M.ORCH-T2897).</summary>
    [MeshShared]
    public int TermSendKeysTrailingFrameMs { get; init; } = 300;

    /// <summary>Seconds a session found running must stay running before it is trusted as up (M.ORCH-T2897).</summary>
    [MeshShared]
    public int TermSessionStillUpSeconds { get; init; } = 5;

    /// <summary>How often, in seconds, the registry is polled while waiting for a session to first show as running (M.ORCH-T2897).</summary>
    [MeshShared]
    public int TermSessionPollSeconds { get; init; } = 1;

    /// <summary>Seconds starting a hosted CLI waits, by default, for its host to register (M.ORCH-T2897).</summary>
    [MeshShared]
    public int TermLauncherRegisterWaitSeconds { get; init; } = 5;

    /// <summary>Seconds a look at a gateway's /sessions may take before it counts as offline (M.ORCH-T2898).</summary>
    [MeshShared]
    public int GatewayListSeconds { get; init; } = 6;

    /// <summary>Seconds opening a stream through a gateway may take (M.ORCH-T2898).</summary>
    [MeshShared]
    public int GatewayConnectSeconds { get; init; } = 10;

    /// <summary>Minutes a token minted with a gateway key lasts (the gateway's most is 60) (M.ORCH-T2898).</summary>
    [MeshShared]
    public int GatewayMintMinutes { get; init; } = 60;

    /// <summary>Minutes a tickets command run on the host through its gateway may take, end to end (M.ORCH-T2898).</summary>
    [MeshShared]
    public int GatewayTicketsMinutes { get; init; } = 4;

    /// <summary>Minutes the gateway supervisor waits before its first restart of an exited gateway (M.ORCH-T2898).</summary>
    [MeshShared]
    public int GatewayFirstRetryMinutes { get; init; } = 1;

    /// <summary>The longest, in minutes, the gateway supervisor waits between restarts (M.ORCH-T2898).</summary>
    [MeshShared]
    public int GatewayMaxRetryMinutes { get; init; } = 30;

    /// <summary>Minutes a gateway must run to count as healthy, so its restart wait starts over (M.ORCH-T2898).</summary>
    [MeshShared]
    public int GatewayHealthyMinutes { get; init; } = 10;

    /// <summary>Seconds before its mark a background job's shell may have started (M.ORCH-T2899).</summary>
    [MeshShared]
    public int BackgroundJobStartedBeforeSeconds { get; init; } = 300;

    /// <summary>Seconds after its mark a background job's shell may have started (M.ORCH-T2899).</summary>
    [MeshShared]
    public int BackgroundJobStartedAfterSeconds { get; init; } = 10;

    /// <summary>Hours after which a background job mark never counts and is deleted (M.ORCH-T2899).</summary>
    [MeshShared]
    public int BackgroundJobMarkLifeHours { get; init; } = 48;

    /// <summary>Hours after which a subagent mark is a stop that never came (M.ORCH-T2899).</summary>
    [MeshShared]
    public int SubagentMarkLifeHours { get; init; } = Setup.AgentGate.SubagentMarkLifeHours;

    /// <summary>Minutes a subagent may write nothing before it counts as gone (M.ORCH-T2899).</summary>
    [MeshShared]
    public int SubagentIdleLifeMinutes { get; init; } = 20;

    /// <summary>Minutes an interact grant lasts when no --for is given (M.ORCH-T2899).</summary>
    [MeshShared]
    public int TermGrantDefaultInteractMinutes { get; init; } = 60;

    /// <summary>The longest, in days, a grant may be given for (M.ORCH-T2899).</summary>
    [MeshShared]
    public int TermGrantMaxForDays { get; init; } = 30;

    /// <summary>Seconds each git command of a project commit may run before it's given up on (M.ORCH-T2899).</summary>
    [MeshShared]
    public int ProjectCommitGitSeconds { get; init; } = 120;

    /// <summary>Seconds each git command of a machine handoff, connect or pull may run before it's given up on (M.ORCH-T2906).</summary>
    [MeshShared]
    public int MachineSetupGitSeconds { get; init; } = 120;

    /// <summary>Minutes a machine handoff's <c>orchestrator db back</c> and <c>tickets db server back</c> may each run (M.ORCH-T2906).</summary>
    [MeshShared]
    public int MachineSetupDbBackMinutes { get; init; } = 10;

    /// <summary>Minutes a machine handoff's <c>tickets db sync</c> may run (M.ORCH-T2906).</summary>
    [MeshShared]
    public int MachineSetupDbSyncMinutes { get; init; } = 5;

    /// <summary>Seconds each netsh call opening the host's gateway firewall rule may run (M.ORCH-T2906).</summary>
    [MeshShared]
    public int MachineSetupNetshSeconds { get; init; } = 20;

    /// <summary>Seconds each winget ask of the daily SQL Server check may run (M.ORCH-T2906).</summary>
    [MeshShared]
    public int SqlFreshnessWingetSeconds { get; init; } = 180;

    /// <summary>Seconds each git command of the daily SQL Server check may run (M.ORCH-T2906).</summary>
    [MeshShared]
    public int SqlFreshnessGitSeconds { get; init; } = 120;

    /// <summary>Where alerts go off the desktop: a URL that takes a plain-text POST, like an ntfy.sh topic
    /// (https://ntfy.sh/your-topic) for phone pushes. Null sends nothing.</summary>
    [MeshShared]
    public string? NotifyUrl { get; init; }

    /// <summary>Hours between audits the daemon runs by itself (it alerts on anything new). 0 means only on demand.</summary>
    [MeshShared]
    public int AuditEveryHours { get; init; } = 24;

    /// <summary>Free GB on any drive the work writes to (the system drive, the <see cref="WorktreeRoot"/>'s, and the workspace, Temp and Release folders') under which the daemon alerts with the
    /// biggest folders in %TEMP% and the biggest files agents left under %TEMP%\claude (M.ORCH-T471). 0 turns the watch off.</summary>
    [MachineLocal]
    public double DiskWarnGb { get; init; } = 20;

    /// <summary>Free GB under which the disk alert is urgent (see <see cref="Activity.DiskWatch"/>).</summary>
    [MachineLocal]
    public double DiskCriticalGb { get; init; } = 5;

    /// <summary>Free GB on %TEMP%'s drive under which ended sessions' %TEMP%\claude folders are deleted right away, rather than at
    /// the daemon's next look (M.ORCH-T1449), by session liveness, never age (M.ORCH-T1467); a running session's scratch is only
    /// named. 0 turns it off.</summary>
    [MachineLocal]
    public double DiskCleanupGb { get; init; } = 30;

    /// <summary>The hard disk floor (M.ORCH-T1679): free GB on any drive the work writes to (the system drive, the <see cref="WorktreeRoot"/>'s, and the workspace, Temp and Release folders') under
    /// which no new work starts, once a self-cleanup has run and the drive is still under it (<see cref="Activity.DiskGuard"/>).
    /// Running work is never stopped for it. 0 turns the hold off.</summary>
    [MachineLocal]
    public double DiskHoldGb { get; init; } = 5;

    /// <summary>GB a held drive must be clear of <see cref="DiskHoldGb"/> before new work starts again, so a drive hovering on
    /// the floor doesn't flap: at the defaults new work resumes at 7 GB free, not 5.</summary>
    [MachineLocal]
    public double DiskHoldResumeMarginGb { get; init; } = 2;

    /// <summary>Hours a %TEMP%\claude session folder is kept, whatever the free space (M.ORCH-T1466): one created longer ago than
    /// this, with nothing in it created or written for as long, goes once its session isn't running (an ended one goes anyway, see
    /// <see cref="Sessions.SessionTempPruner"/>); a running session keeps its folder and only its scratchpad entries that old and
    /// that quiet go. 0 turns it off.</summary>
    [MeshShared]
    public double TempRetentionHours { get; init; } = DefaultTempRetentionHours;

    /// <summary>The default <see cref="TempRetentionHours"/>.</summary>
    public const double DefaultTempRetentionHours = 48;

    /// <summary>Hours a claimed ticket's own scratch dir (<see cref="Activity.TicketScratch"/>, its agent's <c>ORCH_SCRATCH</c>) is
    /// leased for in the resource ledger (M.ORCH-T1676); claiming it again renews the lease. Past it, a sweeper may reclaim it
    /// even if its ticket's claim never ended. 0 means no expiry: it's kept until released.</summary>
    [MeshShared]
    public double ScratchLeaseHours { get; init; } = DefaultScratchLeaseHours;

    /// <summary>The default <see cref="ScratchLeaseHours"/>.</summary>
    public const double DefaultScratchLeaseHours = 48;

    /// <summary>Whether the ledger sweep (M.ORCH-T1677, <see cref="Activity.LedgerSweeper"/>) deletes nothing and only writes
    /// what it would delete, with bytes, to the disk-cleanup log. On by default: the sweep is new, so it's watched first.
    /// <c>orchestrator disk-cleanup --ledger-run</c> runs it for real whatever this says.</summary>
    [MeshShared]
    public bool LedgerSweepDryRun { get; init; } = true;

    /// <summary>Minutes nothing may have been created or written in a ledger entry's folder before the sweep deletes it, even
    /// once its owner is gone or its ticket delivered: an agent closing its ticket may still be copying something out. 0: no wait.</summary>
    [MeshShared]
    public double LedgerSweepQuietMinutes { get; init; } = 30;

    /// <summary>Hours a crash leftover in %TEMP% that no ledger row covers (<c>orchestrator-review-*.txt</c>,
    /// <c>mindattic-token-check-*</c>) must be old and quiet before the sweep deletes it. 0 turns that sweep off.</summary>
    [MeshShared]
    public double LedgerSweepLeftoverHours { get; init; } = 24;

    /// <summary>Hours the <c>bin</c>/<c>obj</c> folders of a daemon worktree (main-tests, main-bisect, local-tests, merge-main,
    /// branch-*) must have gone unwritten, with no build or test running there, before the sweep deletes them. 0 turns it off.</summary>
    [MeshShared]
    public double LedgerSweepBuildOutputHours { get; init; } = 72;

    /// <summary>Days a released ledger row whose folder is gone is kept as history before the sweep drops it. 0 keeps them.</summary>
    [MeshShared]
    public double LedgerSweepHistoryDays { get; init; } = 30;

    /// <summary>Seconds the background daemon waits before starting its loop again after it died (M.ORCH-T1615); doubles with each
    /// consecutive failure up to <see cref="DaemonRestartMaxSeconds"/> (M.ORCH-T1619).</summary>
    [MeshShared]
    public double DaemonRestartSeconds { get; init; } = 15;

    /// <summary>The longest the daemon waits between restarts of its loop (seconds).</summary>
    [MeshShared]
    public double DaemonRestartMaxSeconds { get; init; } = 300;

    /// <summary>How long whoever asks Scheduler's job for the daemon waits for it to be up before starting it directly
    /// (seconds, M.ORCH-T4999).</summary>
    [MeshShared]
    public double DaemonAskWaitSeconds { get; init; } = 30;

    /// <summary>Seconds between UiHost's and the gateway's checks that a daemon runs; one missing at two checks in a row is asked
    /// for (M.ORCH-T4999).</summary>
    [MeshShared]
    public double DaemonWatchSeconds { get; init; } = 30;

    /// <summary>How many extra times a database write retries after SQL Server's write lock stayed busy (M.ORCH-T1620; was the
    /// const <see cref="OrchestratorDb.BusyRetries"/>, 3 then 6 under M.ORCH-T1617). A live store pushes it into that static.</summary>
    [MeshShared]
    public int DbBusyRetries { get; init; } = 6;

    /// <summary>How many heavy processes (a game player, a Unity/Unreal/s&amp;box build or editor, a long soak) may run on the
    /// machine at once (M.ORCH-T1680): the pace gate makes a shell command matching the heavy pattern list take a machine-wide
    /// lease first and refuses it while that many are held (<see cref="Setup.HeavyGate"/>, <see cref="Scheduling.HeavyLease"/>).
    /// 0 turns the lease off.</summary>
    [MachineLocal]
    public int HeavyProcessLimit { get; init; } = DefaultHeavyProcessLimit;

    /// <summary>What <see cref="HeavyProcessLimit"/> is until it's set: the agent standard's one heavy process per machine.</summary>
    public const int DefaultHeavyProcessLimit = 1;

    /// <summary>More heavy commands for the heavy-process lease (M.ORCH-T1680), added to <see cref="Setup.HeavyGate.DefaultPatternsJson"/>
    /// and a repo's own <see cref="Setup.HeavyGate.RepoPatternsFile"/>, never replacing them: JSON in the same shape
    /// (<c>{"patterns":[{"name":..,"regex":..,"at":..}]}</c>, or the bare list). Empty adds nothing.</summary>
    [MeshShared]
    public string HeavyProcessPatterns { get; init; } = "";

    /// <summary>Seconds a heavy lease just taken counts as held before a process running its command must be found (M.ORCH-T1680):
    /// the time between the hook letting the call through and the command's process existing.</summary>
    [MeshShared]
    public int HeavyProcessGraceSeconds { get; init; } = DefaultHeavyProcessGraceSeconds;

    /// <summary>What <see cref="HeavyProcessGraceSeconds"/> is until it's set.</summary>
    public const int DefaultHeavyProcessGraceSeconds = 60;

    /// <summary>Seconds a heavy lease past its grace still counts as held while the machine's processes can't be listed (M.ORCH-T1680).</summary>
    [MeshShared]
    public int HeavyProcessUnknownMaxSeconds { get; init; } = DefaultHeavyProcessUnknownMaxSeconds;

    /// <summary>What <see cref="HeavyProcessUnknownMaxSeconds"/> is until it's set.</summary>
    public const int DefaultHeavyProcessUnknownMaxSeconds = 900;

    /// <summary>Seconds a heavy lease's process may have started before the lease's own time and still count as its process
    /// (clocks read apart, M.ORCH-T1680).</summary>
    [MeshShared]
    public int HeavyProcessSlackSeconds { get; init; } = DefaultHeavyProcessSlackSeconds;

    /// <summary>What <see cref="HeavyProcessSlackSeconds"/> is until it's set.</summary>
    public const int DefaultHeavyProcessSlackSeconds = 5;

    /// <summary>The memory guard (M.ORCH-T1494): when RAM runs low, new work stops (subagents, CLIs, main-line tests) and running
    /// work finishes, the way the 5-hour and weekly stops scale back; past <see cref="MemoryCriticalGb"/> the newest subagent is
    /// shed, past <see cref="MemoryEmergencyGb"/> tool calls are refused. /pacing off doesn't turn it off; only this does.</summary>
    [MachineLocal]
    public bool MemoryGuard { get; init; } = true;

    /// <summary>Physical RAM in use (percent) under which the guard is dormant (M.ORCH-T1591): no holds and no subagent cap by
    /// free RAM, so everything runs full speed until the machine is near the edge. Windows 11 keeps RAM as full as it can on
    /// purpose, so at this line the guard first collects garbage and trims working sets (<see cref="Activity.MemoryReclaim"/>)
    /// rather than holding work; 98 (was 90).</summary>
    [MachineLocal]
    public double MemoryGuardStartPercent { get; init; } = 98;

    /// <summary>Percent of all RAM kept free for running work and the machine itself (M.ORCH-T5722): under it no new work starts
    /// (<see cref="Activity.MemoryLevel.Tight"/>), judged always, below <see cref="MemoryGuardStartPercent"/> too. 0 turns it off.</summary>
    [MachineLocal]
    public double MemoryReservePercent { get; init; } = 15;

    /// <summary>How many points past <see cref="MemoryReservePercent"/> must be free before new work starts again.</summary>
    [MachineLocal]
    public double MemoryReserveResumePercent { get; init; } = 2;

    /// <summary>Free RAM (GB) under which no new work starts (<see cref="Activity.MemoryLevel.Tight"/>).</summary>
    [MachineLocal]
    public double MemoryTightGb { get; init; } = 4;

    /// <summary>Free RAM (GB) under which the newest /allocate subagent is shed (<see cref="Activity.MemoryLevel.Critical"/>).</summary>
    [MachineLocal]
    public double MemoryCriticalGb { get; init; } = 2;

    /// <summary>Free RAM (GB) under which every tool call is refused until memory recovers (<see cref="Activity.MemoryLevel.Emergency"/>).</summary>
    [MachineLocal]
    public double MemoryEmergencyGb { get; init; } = 1;

    /// <summary>RAM (GB) one more subagent is assumed to take: a new one starts only while free RAM less this stays above
    /// <see cref="MemoryTightGb"/>.</summary>
    [MachineLocal]
    public double MemoryPerSubagentGb { get; init; } = 1;

    /// <summary>Commit charge (percent of a fixed commit limit: RAM + a fixed pagefile) at or past which
    /// <see cref="Activity.MemoryLevel.Tight"/> holds even with free RAM over <see cref="MemoryTightGb"/>.</summary>
    [MachineLocal]
    public double MemoryTightCommitPercent { get; init; } = 80;

    /// <summary>Commit charge percent for <see cref="Activity.MemoryLevel.Critical"/>.</summary>
    [MachineLocal]
    public double MemoryCriticalCommitPercent { get; init; } = 88;

    /// <summary>Commit charge percent for <see cref="Activity.MemoryLevel.Emergency"/>.</summary>
    [MachineLocal]
    public double MemoryEmergencyCommitPercent { get; init; } = 94;

    /// <summary>How far clear of a level's free-GB line a reading must be before the guard steps back down from it.</summary>
    [MachineLocal]
    public double MemoryResumeMarginGb { get; init; } = 2;

    /// <summary>How far clear of a level's commit-percent line (in points) a reading must be before the guard steps back
    /// down from it.</summary>
    [MachineLocal]
    public double MemoryResumeMarginCommit { get; init; } = 5;

    // ── Node admission (M.ORCH-T3155): commit charge and kernel handles judged always, a hard cutoff only near exhaustion ──

    /// <summary>Commit charge (percent of the commit limit as it stands now) at or past which no new work starts
    /// (<see cref="Activity.MemoryLevel.Tight"/>), judged always: below <see cref="MemoryGuardStartPercent"/> and with a
    /// system-managed pagefile too, where the <see cref="MemoryTightCommitPercent"/> lines don't count (12-04: commit ran out
    /// past the dormant guard). Near the edge only, so it never holds work back while there's room.</summary>
    [MachineLocal]
    public double AdmissionCommitTightPercent { get; init; } = 95;

    /// <summary>Always-judged commit charge percent for <see cref="Activity.MemoryLevel.Critical"/>.</summary>
    [MachineLocal]
    public double AdmissionCommitCriticalPercent { get; init; } = 97;

    /// <summary>Always-judged commit charge percent for <see cref="Activity.MemoryLevel.Emergency"/>.</summary>
    [MachineLocal]
    public double AdmissionCommitEmergencyPercent { get; init; } = 99;

    /// <summary>Kernel handles open on the whole machine at or past which no new work starts
    /// (<see cref="Activity.MemoryLevel.Tight"/>), judged always.</summary>
    [MachineLocal]
    public int AdmissionHandleTightCount { get; init; } = 2_000_000;

    /// <summary>Machine-wide kernel handles for <see cref="Activity.MemoryLevel.Critical"/>.</summary>
    [MachineLocal]
    public int AdmissionHandleCriticalCount { get; init; } = 2_500_000;

    /// <summary>Machine-wide kernel handles for <see cref="Activity.MemoryLevel.Emergency"/>.</summary>
    [MachineLocal]
    public int AdmissionHandleEmergencyCount { get; init; } = 3_000_000;

    /// <summary>How far under a level's handle line a reading must be before the guard steps back down from it.</summary>
    [MachineLocal]
    public int AdmissionResumeMarginHandles { get; init; } = 100_000;

    /// <summary>Commit charge (GB) one more subagent is assumed to take, for how many more fit under the commit hold line.</summary>
    [MachineLocal]
    public double AdmissionPerSubagentCommitGb { get; init; } = 1.5;

    /// <summary>Kernel handles one more subagent is assumed to open, for how many more fit under the handle hold line.</summary>
    [MachineLocal]
    public int AdmissionPerSubagentHandles { get; init; } = 20_000;

    // ── Learned per-agent cost (M.ORCH-T3159): the daemon measures what an agent costs this machine, held within these bounds ──

    /// <summary>Whether the daemon learns what one running agent costs this machine (<see cref="Activity.AgentCostLearning"/>)
    /// and admission counts with that, held between the min and max settings below; off, admission counts with
    /// <see cref="MemoryPerSubagentGb"/>, <see cref="AdmissionPerSubagentCommitGb"/> and <see cref="AdmissionPerSubagentHandles"/>.</summary>
    [MachineLocal]
    public bool AgentCostLearn { get; init; } = true;

    /// <summary>How far each new reading moves the learned per-agent cost (0-1, an exponential moving average's weight).</summary>
    [MachineLocal]
    public double AgentCostLearnWeight { get; init; } = 0.2;

    /// <summary>The least RAM (GB) the learned per-agent cost may be counted at.</summary>
    [MachineLocal]
    public double MemoryPerSubagentMinGb { get; init; } = 0.25;

    /// <summary>The most RAM (GB) the learned per-agent cost may be counted at.</summary>
    [MachineLocal]
    public double MemoryPerSubagentMaxGb { get; init; } = 4;

    /// <summary>The least commit charge (GB) the learned per-agent cost may be counted at.</summary>
    [MachineLocal]
    public double AdmissionPerSubagentCommitMinGb { get; init; } = 0.5;

    /// <summary>The most commit charge (GB) the learned per-agent cost may be counted at.</summary>
    [MachineLocal]
    public double AdmissionPerSubagentCommitMaxGb { get; init; } = 6;

    /// <summary>The fewest kernel handles the learned per-agent cost may be counted at.</summary>
    [MachineLocal]
    public int AdmissionPerSubagentHandlesMin { get; init; } = 2_000;

    /// <summary>The most kernel handles the learned per-agent cost may be counted at.</summary>
    [MachineLocal]
    public int AdmissionPerSubagentHandlesMax { get; init; } = 100_000;

    // ── Live-dialed intervals, caps and thresholds (M.ORCH-T1595): each was a constant; its value then is its default ──

    /// <summary>How often the memory guard reads the machine (seconds); readings in between reuse the last
    /// (was <see cref="Activity.MemoryGuard.SampleEvery"/>).</summary>
    [MeshShared]
    public double MemorySampleSeconds { get; init; } = 5;

    /// <summary>How long a reading must stay clear of a level's line before the guard steps down from it (seconds; was
    /// <see cref="Activity.MemoryGuard.SettleFor"/>).</summary>
    [MeshShared]
    public double MemorySettleSeconds { get; init; } = 60;

    /// <summary>How often the daemon scans for tool processes dead agents left behind (seconds; was
    /// 60 before M.ORCH-T2825 removed the const): each scan is a WMI query WmiPrvSE pays for (M.ORCH-T117).</summary>
    [MeshShared]
    public double ReapEverySeconds { get; init; } = 60;

    /// <summary>Handles past which a tool process under a live agent is reaped as runaway (was
    /// <see cref="Sessions.ProcessReaper.MaxHandleCount"/>).</summary>
    [MeshShared]
    public int ReapMaxHandles { get; init; } = (int)Sessions.ProcessReaper.MaxHandleCount;

    /// <summary>Minutes past which a search (find, rg, grep) under a live agent is reaped as runaway (was
    /// <see cref="Sessions.ProcessReaper.MaxAge"/>).</summary>
    [MeshShared]
    public double ReapSearchMaxMinutes { get; init; } = 30;

    /// <summary>Minutes between the daemon's cleanups of unused side-by-side CliHost, Gateway and TermViewer versions.</summary>
    [MeshShared]
    public double TermHostCleanupMinutes { get; init; } = 30; // legacy runtime name, kept so live CLIs and v163 peers keep working

    /// <summary>Minutes until a failed cleanup of old side-by-side versions is tried again.</summary>
    [MeshShared]
    public double TermHostCleanupRetryMinutes { get; init; } = 5; // legacy runtime name, kept so live CLIs and v163 peers keep working

    /// <summary>Hours between prunes of the CLI cycler's old marks (the logon daemon runs for weeks, M.ORCH-T330).</summary>
    [MeshShared]
    public double CliMarksPruneHours { get; init; } = 24;

    /// <summary>Minutes between looks for ended sessions' %TEMP%\claude folders to delete (was
    /// 10 minutes before M.ORCH-T2825 removed the const).</summary>
    [MeshShared]
    public double SessionTempPruneMinutes { get; init; } = 10;

    /// <summary>Seconds the daemon's temp pruning, ledger sweep and disk cleanup share one whole-machine process scan before
    /// another is run; a Claude CLI starting or exiting runs a new one sooner (M.ORCH-T2976). 0 scans for each job.</summary>
    [MeshShared]
    public double LivenessScanCacheSeconds { get; init; } = 45;

    /// <summary>Minutes a move of a CLI to another login may wait for the CLI to show up there before it has failed; a move
    /// restarts the CLI at its next idle point, which can wait out a long turn (was <see cref="Sessions.MoveLocks.Timeout"/>; M.ORCH-T2825).</summary>
    [MeshShared]
    public double MoveTimeoutMinutes { get; init; } = 30;

    /// <summary>Minutes a move whose CLI has ended may take to come back on the new login before it has failed (was
    /// <see cref="Sessions.MoveLocks.GoneAfter"/>; M.ORCH-T2825).</summary>
    [MeshShared]
    public double MoveGoneAfterMinutes { get; init; } = 5;

    /// <summary>Seconds between the Team Wall's looks at this machine's and each gateway's sessions (was
    /// <see cref="Sessions.TeamWall.RefreshEvery"/>; M.ORCH-T2825).</summary>
    [MeshShared]
    public double TeamWallRefreshSeconds { get; init; } = 10;
    /// <summary>Minutes past a window's reset before a CLI that stopped for it is woken, so the meter probe and the status catch up first (was <see cref="Sessions.LimitWaker.Grace"/>; M.ORCH-T2840).</summary>
    [MeshShared]
    public double LimitWakeGraceMinutes { get; init; } = 1;

    /// <summary>Hours past a window's reset (or the pace's hold) after which a stop is forgotten rather than woken late (was <see cref="Sessions.LimitWaker.Forget"/>; M.ORCH-T2840).</summary>
    [MeshShared]
    public double LimitWakeForgetHours { get; init; } = 6;

    /// <summary>Minutes past the reset a resume recorded at the wall is due (was <see cref="Sessions.LimitWaker.ResumeDelay"/>; M.ORCH-T2840).</summary>
    [MeshShared]
    public double LimitResumeDelayMinutes { get; init; } = 1;

    /// <summary>Minutes a new estimate of the reset may move from a resume already recorded before it is rewritten (was <see cref="Sessions.LimitWaker.ResetDrift"/>; M.ORCH-T2840).</summary>
    [MeshShared]
    public double LimitResetDriftMinutes { get; init; } = 15;

    /// <summary>Seconds past its window's reset a hosted CLI frozen mid-work at its login's stop is sent <c>/do</c> (<see cref="Sessions.StopResumer"/>, M.ORCH-T5033).</summary>
    [MeshShared]
    public int ResumeAfterStopDelaySeconds { get; init; } = 60;

    /// <summary>Minutes past a ScheduleWakeup's due time it still counts as pending for the park check (was
    /// <see cref="Sessions.ParkCheck.WakeGrace"/>; M.ORCH-T2841).</summary>
    [MeshShared]
    public double ParkWakeGraceMinutes { get; init; } = 2;

    /// <summary>Days a CronCreate counts as pending for the park check; Claude Code expires a session's recurring jobs after seven (was
    /// <see cref="Sessions.ParkCheck.CronLife"/>; M.ORCH-T2841).</summary>
    [MeshShared]
    public double ParkCronLifeDays { get; init; } = 7;

    /// <summary>Hours a ScheduleWakeup whose delay can't be read counts as pending for the park check (was
    /// <see cref="Sessions.ParkCheck.UnknownWakeLife"/>; M.ORCH-T2841).</summary>
    [MeshShared]
    public double ParkUnknownWakeLifeHours { get; init; } = 24;

    /// <summary>The least minutes between two disk self-cleanups while %TEMP%'s drive is under <see cref="DiskCleanupGb"/>.</summary>
    [MeshShared]
    public double DiskCleanupEveryMinutes { get; init; } = 5;

    /// <summary>Seconds between two looks of the daemon's machine care (M.ORCH-T4996, <see cref="MachineCare"/>): each starts the
    /// housekeeping jobs that are due.</summary>
    [MeshShared]
    public double MachineCareSeconds { get; init; } = 15;

    /// <summary>Seconds a published reading of machine care counts for (<see cref="MachineCareReadings"/>); a reader of an older one
    /// measures for itself.</summary>
    [MeshShared]
    public double MachineCareStaleSeconds { get; init; } = 60;

    /// <summary>Minutes a machine care job may run before it is said to be stuck; the others run on meanwhile.</summary>
    [MeshShared]
    public double MachineCareStuckMinutes { get; init; } = 10;

    /// <summary>Seconds between the daemon's machine-health samples (handles, commit charge, free RAM).</summary>
    [MeshShared]
    public double HealthSampleSeconds { get; init; } = 30;

    /// <summary>Milliseconds each Flow rate is taken over, and between the Flow sampler's samples (M.ORCH-T3907).</summary>
    [MeshShared]
    public int FlowSampleMs { get; init; } = 1000;

    /// <summary>Minutes of Flow rates each edge keeps in its history ring (M.ORCH-T3907).</summary>
    [MeshShared]
    public int FlowHistoryMinutes { get; init; } = 15;

    /// <summary>Seconds an edge may hold queued data with nothing sent before flow.health reads it degraded (M.ORCH-T3964).</summary>
    [MeshShared]
    public int FlowStallDegradedSeconds { get; init; } = 10;

    /// <summary>Seconds an edge may hold queued data with nothing sent before flow.health reads it unhealthy (M.ORCH-T3964).</summary>
    [MeshShared]
    public int FlowStallUnhealthySeconds { get; init; } = 30;

    /// <summary>Minutes a chat turn may run with no chat event before flow.health reads it degraded (M.ORCH-T3964).</summary>
    [MeshShared]
    public int FlowChatSilentDegradedMinutes { get; init; } = 5;

    /// <summary>Minutes a chat turn may run with no chat event before flow.health reads it unhealthy (M.ORCH-T3964).</summary>
    [MeshShared]
    public int FlowChatSilentUnhealthyMinutes { get; init; } = 15;

    /// <summary>Percentage points under a login's cutoff at which flow.health reads it degraded (M.ORCH-T3964).</summary>
    [MeshShared]
    public int FlowLoginMarginPercent { get; init; } = 5;

    /// <summary>Seconds after a host starts during which flow.health reads it restarting, degraded (M.ORCH-T3964).</summary>
    [MeshShared]
    public int FlowHostRestartSeconds { get; init; } = 60;

    /// <summary>Seconds a Flow node, edge or login must stay unhealthy before the person gets a notice about it (M.ORCH-T3982).</summary>
    [MeshShared]
    public int FlowNoticeAfterSeconds { get; init; } = 30;

    /// <summary>Seconds UiHost waits after starting ChatHost before it starts one again, the first restart's wait (M.ORCH-T4723).</summary>
    [MeshShared]
    public int ChatHostRestartSeconds { get; init; } = 30;

    /// <summary>Longest wait in seconds between ChatHost restarts while each one exits soon after starting; a ChatHost that runs longer
    /// than this resets the wait to <see cref="ChatHostRestartSeconds"/> (M.ORCH-T4723).</summary>
    [MeshShared]
    public int ChatHostRestartMaxSeconds { get; init; } = 300;

    /// <summary>The most times a second the team wall reads one watched terminal tab's screen text (M.ORCH-T4072).</summary>
    [MeshShared]
    public int WallReadsPerSecond { get; init; } = 4;

    /// <summary>Growth per day (MB) in a machine-health figure such as the daemon's working set that <see cref="Health.LeakTrend"/> flags as a leak; 0 turns the test off.</summary>
    [MeshShared]
    public double LeakGrowthMbPerDay { get; init; } = 200;

    /// <summary>Growth per day in a handle count that <see cref="Health.LeakTrend"/> flags as a leak; 0 turns the test off.</summary>
    [MeshShared]
    public double LeakGrowthHandlesPerDay { get; init; } = 5000;

    /// <summary>Hours between the daemon's checks for a system-managed pagefile (M.ORCH-T1493).</summary>
    [MeshShared]
    public double PagefileCheckHours { get; init; } = 24;

    // ── Health check thresholds (M.ORCH-T2035): the lines the health probes grade each reading against ──

    /// <summary>Free physical RAM (GB) under which the machine probe grades RAM degraded.</summary>
    [MachineLocal]
    public double HealthRamDegradedGb { get; init; } = 4;

    /// <summary>Free physical RAM (GB) under which the machine probe grades RAM unhealthy.</summary>
    [MachineLocal]
    public double HealthRamUnhealthyGb { get; init; } = 2;

    /// <summary>Commit charge (percent of the commit limit) at or past which the machine probe grades commit degraded.</summary>
    [MachineLocal]
    public double HealthCommitDegradedPercent { get; init; } = 80;

    /// <summary>Commit charge percent at or past which the machine probe grades commit unhealthy.</summary>
    [MachineLocal]
    public double HealthCommitUnhealthyPercent { get; init; } = 90;

    /// <summary>Free space (GB) on any one drive under which the machine probe grades that disk degraded.</summary>
    [MachineLocal]
    public double HealthDiskFreeDegradedGb { get; init; } = 20;

    /// <summary>Free space (GB) on any one drive under which the machine probe grades that disk unhealthy.</summary>
    [MachineLocal]
    public double HealthDiskFreeUnhealthyGb { get; init; } = 5;

    /// <summary>Round-trip milliseconds at or past which the links probe grades a link (dashboard, daemon, CliHost, ticket DB,
    /// Azure) degraded.</summary>
    [MachineLocal]
    public double HealthLinkLatencyDegradedMs { get; init; } = 1000;

    /// <summary>Round-trip milliseconds at or past which the links probe grades a link unhealthy.</summary>
    [MachineLocal]
    public double HealthLinkLatencyUnhealthyMs { get; init; } = 5000;

    // ── Health line self-correction (M.ORCH-T2057): each line above is the tightest it goes; the bounds below the loosest ──

    /// <summary>Whether the daemon learns the health lines from the probes' history (<see cref="Health.HealthLearning"/>): a line
    /// the machine's normal reading sits past moves just past it, never looser than its bound; false grades on the lines as set.</summary>
    [MeshShared]
    public bool HealthLearn { get; init; } = true;

    /// <summary>The fewest readings of a check the daemon learns its lines from (60 is half an hour at the 30 s sample).</summary>
    [MeshShared]
    public int HealthLearnMinSamples { get; init; } = 60;

    /// <summary>How far past the machine's normal reading (percent of it) a learned degraded line is put.</summary>
    [MeshShared]
    public double HealthLearnMarginPercent { get; init; } = 5;

    /// <summary>Which reading of the history counts as the machine's normal one: this percentile of the readings, worst first
    /// (the mirror percentile, 100 minus it, for a lower-is-worse line).</summary>
    [MeshShared]
    public double HealthLearnPercentile { get; init; } = 90;

    /// <summary>How many line moves the daemon keeps to read back with their reasons.</summary>
    [MeshShared]
    public int HealthLearnChangesKept { get; init; } = 200;

    /// <summary>Seconds a daemon tick may run before daemon:tick reads degraded (the daemon logs a tick this long as slow).</summary>
    [MeshShared]
    public double HealthTickDegradedSeconds { get; init; } = 60;

    /// <summary>Seconds a daemon tick may run before daemon:tick reads unhealthy (the pace gates' stale line).</summary>
    [MeshShared]
    public double HealthTickUnhealthySeconds { get; init; } = 180;

    /// <summary>The lowest free-RAM (GB) a learned RAM line may go.</summary>
    [MachineLocal]
    public double HealthRamLearnFloorGb { get; init; } = 1;

    /// <summary>The highest commit percent a learned commit line may go.</summary>
    [MachineLocal]
    public double HealthCommitLearnCeilingPercent { get; init; } = 97;

    /// <summary>The lowest free GB a learned disk line may go.</summary>
    [MachineLocal]
    public double HealthDiskFreeLearnFloorGb { get; init; } = 2;

    /// <summary>The highest round-trip milliseconds a learned link line may go.</summary>
    [MachineLocal]
    public double HealthLinkLatencyLearnCeilingMs { get; init; } = 15000;

    // ── Probe runs (M.ORCH-T2037): the daemon launches each probe CLI on its own interval; 0 turns that probe off ──

    /// <summary>Seconds between the daemon's runs of <c>orchestrator probe machine</c> (0: never).</summary>
    [MeshShared]
    public double HealthProbeMachineSeconds { get; init; } = 30;

    /// <summary>Seconds between the daemon's runs of <c>orchestrator probe links</c> (0: never).</summary>
    [MeshShared]
    public double HealthProbeLinksSeconds { get; init; } = 30;

    // ── Alerts (M.ORCH-T2039): change-only, after N in a row; degraded never alerts ──

    /// <summary>Whether a check turning unhealthy, and its recovery, is texted to <see cref="PsstAlertTo"/> through Psst. Off,
    /// it's still logged, toasted and pushed to <see cref="NotifyUrl"/>.</summary>
    [MeshShared]
    public bool HealthAlerts { get; init; } = true;

    /// <summary>Unhealthy results in a row before a check alerts unhealthy (Kubernetes' <c>failureThreshold</c>; at least 1).</summary>
    [MeshShared]
    public int HealthFailureThreshold { get; init; } = 2;

    /// <summary>Non-unhealthy results in a row before an alerted check alerts its recovery (<c>successThreshold</c>; at least 1).</summary>
    [MeshShared]
    public int HealthSuccessThreshold { get; init; } = 1;

    /// <summary>Minutes between prunes of old log entries and finished terminal hosts' logs (was <see cref="LogPruner.Every"/>).</summary>
    [MeshShared]
    public double LogPruneMinutes { get; init; } = 60;

    /// <summary>Seconds between the daemon's copies of SQL Server's settings, assignments and state into data/orchestrator.db.</summary>
    [MeshShared]
    public double MirrorSeconds { get; init; } = 60;

    /// <summary>Longest the daemon's start spends moving the rows left in data/orchestrator.db and orchestrator.local.db into SQL
    /// Server before it gives up for this start, leaving both files as they are (M.ORCH-T5097).</summary>
    [MachineLocal]
    public double SqliteRetireSeconds { get; init; } = 120;

    /// <summary>Minutes between tries of <c>tickets db sync</c> when the ticket database has changed.</summary>
    [MeshShared]
    public double TicketsDbSyncMinutes { get; init; } = 10;

    /// <summary>Minutes between commits of data/orchestrator.db (and its dump) when it has changed (M.ORCH-T490).</summary>
    [MeshShared]
    public double OrchestratorDbSyncMinutes { get; init; } = 10;

    /// <summary>Minutes between GitHub intakes while <see cref="GitHubIntake"/> is on.</summary>
    [MeshShared]
    public double GitHubIntakeMinutes { get; init; } = 60;

    /// <summary>Seconds between two passes of anything SideBar polls: login cards, charts, resources, the ticket tree, the wall and the
    /// rest (M.ORCH-T5539, <see cref="Ui.Dashboard.BackgroundPoll"/>). A poll with a setting of its own uses that when it's longer.</summary>
    [MeshShared]
    public double SideBarPollSeconds { get; init; } = DefaultSideBarPollSeconds;

    /// <summary>The default <see cref="SideBarPollSeconds"/>.</summary>
    public const double DefaultSideBarPollSeconds = 20;

    /// <summary>The thread priority SideBar's polls run at (M.ORCH-T5539): Lowest, BelowNormal or Normal.</summary>
    [MeshShared]
    public string SideBarPollPriority { get; init; } = DefaultSideBarPollPriority;

    /// <summary>The default <see cref="SideBarPollPriority"/>.</summary>
    public const string DefaultSideBarPollPriority = "Lowest";

    /// <summary>Milliseconds a SideBar feed gathers change notices for before it reads once for all of them (M.ORCH-T5727,
    /// <see cref="Ui.Dashboard.PushedRead"/>).</summary>
    [MeshShared]
    public int SideBarPushGatherMs { get; init; } = DefaultSideBarPushGatherMs;

    /// <summary>The default <see cref="SideBarPushGatherMs"/>.</summary>
    public const int DefaultSideBarPushGatherMs = 50;

    /// <summary>Seconds between the login cards' passes, when that is longer than <see cref="SideBarPollSeconds"/>.</summary>
    [MeshShared]
    public double DashboardPollSeconds { get; init; } = 5;

    /// <summary>Seconds between the dashboard's refreshes while minimized with no daemon status stream: nobody is looking.</summary>
    [MeshShared]
    public double DashboardHiddenPollSeconds { get; init; } = 60;

    /// <summary>Seconds between the dashboard's refreshes while minimized but holding the status lease (no daemon running): the
    /// daemon's own pace, since rl-status.json and allocate depend on it.</summary>
    [MeshShared]
    public double DashboardHiddenHolderPollSeconds { get; init; } = 15;

    /// <summary>Seconds between the dashboard's rereads of the hosted-session registry, for a host whose bus announcement was
    /// lost (M.ORCH-T1001).</summary>
    [MeshShared]
    public double TermResyncSeconds { get; init; } = 45;

    /// <summary>The least seconds between two Launchers opened for one person (M.ORCH-T1150), so one that exits at once can't loop.</summary>
    [MeshShared]
    public double LauncherRespawnSeconds { get; init; } = 30;

    /// <summary>The default of <see cref="ElevatedTermWaitSeconds"/>: long enough for a human to answer the UAC prompt.</summary>
    public const double DefaultElevatedTermWaitSeconds = 120;

    /// <summary>Seconds an elevated (Administrator) CLI tab waits for its CliHost to register, the UAC prompt included
    /// (M.ORCH-T1656; <c>TermLauncher.StartElevated</c>).</summary>
    [MeshShared]
    public double ElevatedTermWaitSeconds { get; init; } = DefaultElevatedTermWaitSeconds;

    /// <summary>Seconds UiHost waits for the daemon's engine.cli.start to answer (M.ORCH-T5045): a start may clone its repo first or
    /// wait out a UAC prompt.</summary>
    [MeshShared]
    public double EngineCliStartWaitSeconds { get; init; } = 600;

    /// <summary>Seconds UiHost waits for the daemon's engine.cli.list on each tabs pass (M.ORCH-T5049) before it reads the
    /// CliHosts' registry itself instead.</summary>
    [MeshShared]
    public double EngineCliListWaitSeconds { get; init; } = 5;

    /// <summary>Minutes a login's sign-in (engine.logins.signIn, M.ORCH-T5057) stays open for the person to finish it in the browser, its
    /// long-lived token's page included, before the daemon closes it.</summary>
    [MeshShared]
    public double SignInWaitMinutes { get; init; } = 20;

    /// <summary>Seconds between UiHost's reads of an open sign-in's state (engine.logins.signInState, M.ORCH-T5057).</summary>
    [MeshShared]
    public double SignInPollSeconds { get; init; } = 2;

    /// <summary>Seconds between the dashboard's rereads of each login's meter state (when it was last read, who must sign in again).</summary>
    [MeshShared]
    public double MeterStatesSeconds { get; init; } = 30;

    /// <summary>Unused since M.ORCH-T2207 (the busy/subagent-sum figures are raised where their inputs change); kept so stored
    /// settings and the Vault's page still load it. Was the seconds between the dashboard's re-raises of them (M.ORCH-T1838).</summary>
    [MeshShared]
    public double BusyCountRefreshSeconds { get; init; } = 5;

    /// <summary>Milliseconds the dashboard's UI thread may keep input waiting before the stall is logged with the work it was in
    /// (M.ORCH-T1733, <c>UiStallProbe</c>); 0 turns the probe off.</summary>
    [MeshShared]
    public double UiStallLogMs { get; init; } = 100;

    /// <summary>Milliseconds a tab's share of a dashboard refresh holds the UI thread before giving the turn up to input
    /// (M.ORCH-T3013, M.ORCH-T3034: UiSlices); 1 to 1000.</summary>
    [MachineLocal]
    public double UiApplySliceMs { get; init; } = DefaultUiApplySliceMs;

    /// <summary>The default <see cref="UiApplySliceMs"/>: a frame.</summary>
    public const double DefaultUiApplySliceMs = 16;

    /// <summary>The most toasts the dashboard shows at once and the notifications list keeps; the oldest go first (M.ORCH-T3194); 1 to 100.</summary>
    [MachineLocal]
    public int MaxToasts { get; init; } = DefaultMaxToasts;

    /// <summary>The default <see cref="MaxToasts"/>.</summary>
    public const int DefaultMaxToasts = 4;

    /// <summary>The most status-bar notices the notifications icon counts and its window lists, the red ones first (M.ORCH-T3194); 1 to 1000.</summary>
    [MachineLocal]
    public int MaxNotices { get; init; } = DefaultMaxNotices;

    /// <summary>The default <see cref="MaxNotices"/>.</summary>
    public const int DefaultMaxNotices = 50;

    // ── The rest of the sweep (M.ORCH-T1624): each was a constant; its value then is its default ──

    /// <summary>Minutes between the daemon's sweeps for CliHosts a test run leaked (M.ORCH-T1623; was
    /// TestCliHostReaper.Every).</summary>
    [MeshShared]
    public double TestTermHostSweepMinutes { get; init; } = 5; // legacy runtime name, kept so live CLIs and v163 peers keep working

    /// <summary>The least minutes between two tabs org-reach opens for the same org (was <see cref="Scheduling.OrgReach"/>'s Spacing).</summary>
    [MeshShared]
    public double OrgReachSpacingMinutes { get; init; } = 5;

    /// <summary>On (the default): the daemon starts each task of a branch the owner assigned to a user (M.ORCH-T2397) in its own
    /// CLI tab on that user's login (<see cref="Scheduling.AssignedDispatch"/>).</summary>
    [MeshShared]
    public bool AssignedDispatchEnabled { get; init; } = true;

    /// <summary>The most assigned-branch task CLIs open at once on one user's login (M.ORCH-T2397).</summary>
    [MeshShared]
    public double AssignedDispatchMaxPerLogin { get; init; } = 10;

    /// <summary>Seconds between the daemon's looks for assigned-branch tasks to start (M.ORCH-T2397).</summary>
    [MeshShared]
    public double AssignedDispatchCheckSeconds { get; init; } = 60;

    /// <summary>Seconds between the feature test gate's looks for an assigned branch whose tasks are all done (M.ORCH-T2398).</summary>
    [MeshShared]
    public double FeatureGateCheckSeconds { get; init; } = 60;

    /// <summary>Minutes one feature-gate suite may run before it's ended and counted as not completed (M.ORCH-T2398).</summary>
    [MeshShared]
    public double FeatureGateTimeoutMinutes { get; init; } = 90;

    /// <summary>Seconds the daemon's gate runner waits for one repo gate's step before the other gates go on without it (M.ORCH-T4995).</summary>
    [MeshShared]
    public double GateStepWaitSeconds { get; init; } = 300;

    /// <summary>Minutes a repo gate's step may run before it's taken for hung and the gates' lease is let go for another daemon (M.ORCH-T4995).</summary>
    [MeshShared]
    public double GateHungMinutes { get; init; } = 180;

    /// <summary>Readings of the 5-hour chart closer together than this many seconds are thinned to one point (was
    /// UtilizationSeries.MinSpacing).</summary>
    [MeshShared]
    public double UtilizationMinSpacingSeconds { get; init; } = 60;

    /// <summary>Seconds a published status-snapshot part the latest snapshot no longer names is kept before it's deleted, for a
    /// reader that read the snapshot before to finish with it (M.ORCH-T2971).</summary>
    [MeshShared]
    public int SnapshotPartKeepSeconds { get; init; } = 120;

    /// <summary>Seconds <c>tickets db sync</c> and the orchestrator.db commit's git calls may run before they're killed, so a
    /// hung push can't stall the daemon's loop (was Daemon.SyncTimeout).</summary>
    [MeshShared]
    public double SyncTimeoutSeconds { get; init; } = 120;

    /// <summary>The soonest (seconds) a signal (a turn ending, a usage report rewritten) brings the daemon's next refresh forward
    /// after the last one (was Daemon.MinGap).</summary>
    [MeshShared]
    public double RefreshMinGapSeconds { get; init; } = 10;

    /// <summary>The shortest gap (milliseconds) from one tab blink to the next, so each still reads as a blink (was
    /// TabBlinker.MinSpacing).</summary>
    [MeshShared]
    public double TabBlinkMinSpacingMs { get; init; } = 320;

    /// <summary>Minutes a read of the Open Project menu's roster is kept before opening the menu reads it again.</summary>
    [MeshShared]
    public double ProjectsRefreshMinutes { get; init; } = 10;

    /// <summary>Seconds a read of the projects' uncommitted file counts is kept before opening the Open Project menu reads them again.</summary>
    [MeshShared]
    public double ProjectChangesRefreshSeconds { get; init; } = 30;

    /// <summary>Seconds between the dashboard's rereads of the recently closed tickets while ticket changes aren't pushed.</summary>
    [MeshShared]
    public double ClosedTicketsReadSeconds { get; init; } = 60;

    /// <summary>Minutes between the same rereads while the status stream is up and ticket changes are pushed (a safety net only).</summary>
    [MeshShared]
    public double ClosedTicketsReadLiveMinutes { get; init; } = 15;

    /// <summary>A setting's seconds as a <see cref="TimeSpan"/>, kept finite and at least <paramref name="minSeconds"/>, so a hand
    /// edit (negative, NaN, huge) can't throw or spin a timer. No allocation: read it straight off the settings each time.</summary>
    public static TimeSpan SecondsSpan(double seconds, double minSeconds = 0) =>
        TimeSpan.FromSeconds(double.IsFinite(seconds) ? Math.Clamp(seconds, minSeconds, 1e9) : minSeconds);

    /// <summary>A setting's minutes as a <see cref="TimeSpan"/>; <paramref name="fallback"/> when it isn't a positive finite number.</summary>
    public static TimeSpan MinutesSpan(double minutes, TimeSpan fallback) =>
        double.IsFinite(minutes) && minutes > 0 ? TimeSpan.FromMinutes(Math.Min(minutes, 1e6)) : fallback;

    /// <summary>Off by default (M.ORCH-T2103, was on since M.ORCH-T1951): on, every login signed in as itself keeps exactly one
    /// General Prompt CLI (a Claude CLI at the workspace root) open on it, reopened when it closes or exits. Off: none is opened
    /// or reopened; the login's '+ Add' node opens one by hand.</summary>
    [MeshShared]
    public bool AutoOpenGeneralPrompts { get; init; }

    /// <summary>On by default (M.ORCH-T1442): closing a CLI tab by hand (its X) whose CLI is still running asks first, in the
    /// dashboard's own modal. A tab whose CLI already ended closes unasked either way.</summary>
    [MeshShared]
    public bool ConfirmCliClose { get; init; } = true;

    /// <summary>Whether the dashboard window exposes its controls to UI Automation clients (screen readers, UI test tools).
    /// Off by default (M.ORCH-T1738): with any such client listening, WPF re-walks the window's whole control tree after every
    /// layout pass, which made showing a CLI tab freeze typing for 4 to 40 seconds. Read when the dashboard starts.</summary>
    [MeshShared]
    public bool UiAutomation { get; init; }

    /// <summary>On by default (M.ORCH-T534, M.ORCH-T1913): the dashboard captures its own window every 15 minutes while open and
    /// stitches each 5-hour window's frames into a GIF at its reset. Off: no frame is captured and no GIF is made.</summary>
    [MeshShared]
    public bool Timelapse { get; init; } = true;

    /// <summary>The timelapse GIF's frame rate: 2 (the default) or 4 frames per second; read through <see cref="TimelapseFrameRate"/>.</summary>
    [MeshShared]
    public int TimelapseFps { get; init; } = DefaultTimelapseFps;

    /// <summary>The default <see cref="TimelapseFps"/>.</summary>
    public const int DefaultTimelapseFps = 2;

    /// <summary><see cref="TimelapseFps"/> as one of the two rates offered: 4 from 4 up, else 2.</summary>
    public int TimelapseFrameRate => TimelapseFps >= 4 ? 4 : DefaultTimelapseFps;

    /// <summary>Minutes between two timelapse frames of the dashboard window (M.ORCH-T1940).</summary>
    [MeshShared]
    public double TimelapseIntervalMinutes { get; init; } = DefaultTimelapseIntervalMinutes;

    /// <summary>The default <see cref="TimelapseIntervalMinutes"/>.</summary>
    public const double DefaultTimelapseIntervalMinutes = 15;

    /// <summary>How many times the Desktop may restart itself into session restore after its render thread failed, inside
    /// <see cref="RenderRestartWindowMinutes"/> (M.ORCH-T3041); past it the window is left up, dead, as before. 0 never restarts.</summary>
    [MachineLocal]
    public int RenderRestartMax { get; init; } = 3;

    /// <summary>The window, in minutes, <see cref="RenderRestartMax"/> counts restarts over (M.ORCH-T3041).</summary>
    [MachineLocal]
    public double RenderRestartWindowMinutes { get; init; } = 60;

    /// <summary>Seconds a render-fault restart waits before relaunching while the commit charge is at or past
    /// <see cref="MemoryCriticalCommitPercent"/>, so the new Desktop isn't started into the same shortage (M.ORCH-T3041).</summary>
    [MachineLocal]
    public double RenderRestartCommitWaitSeconds { get; init; } = 20;

    /// <summary>The smallest font, in points, a mirrored CLI tab (one whose session's size another viewer owns) scales its font
    /// down to so the session's whole grid fits its pane (M.ORCH-T2870, MirrorFontFit); 3 to 72.</summary>
    [MeshShared]
    public int MirrorFontMinPt { get; init; } = DefaultMirrorFontMinPt;

    /// <summary>The default <see cref="MirrorFontMinPt"/>.</summary>
    public const int DefaultMirrorFontMinPt = 6;

    /// <summary>The largest font, in points, a mirrored CLI tab scales its font up to so the session's grid fills its pane
    /// (M.ORCH-T2870); 3 to 72.</summary>
    [MeshShared]
    public int MirrorFontMaxPt { get; init; } = DefaultMirrorFontMaxPt;

    /// <summary>The default <see cref="MirrorFontMaxPt"/>.</summary>
    public const int DefaultMirrorFontMaxPt = 14;

    /// <summary>Minutes an ended terminal tab stays, for its last lines, before it's closed unasked (M.ORCH-T1599; was a fixed
    /// 24 hours, M.ORCH-T1177): each holds its native renderer (~50 MB) until then.</summary>
    [MeshShared]
    public double EndedTabMinutes { get; init; } = DefaultEndedTabMinutes;

    /// <summary>The default <see cref="EndedTabMinutes"/>.</summary>
    public const double DefaultEndedTabMinutes = 60;

    /// <summary>Minutes a CLI tab may stay hidden before its native terminal renderer (~50 MB) is released (M.ORCH-T1737): its
    /// connection to the host stays, paused, and a new renderer is made and given the host's screen when the tab is shown
    /// again. 0 never releases one.</summary>
    [MeshShared]
    public double HiddenRendererMinutes { get; init; } = DefaultHiddenRendererMinutes;

    /// <summary>The default <see cref="HiddenRendererMinutes"/>.</summary>
    public const double DefaultHiddenRendererMinutes = 10;

    /// <summary>Minutes a CLI's turn must have been idle before the dashboard parks it (M.ORCH-T2074, part of M.ORCH-T1739): closes
    /// its claude process (about 1.2 GB) and keeps its tab as a stub that resumes the conversation when shown. Only a CLI the park
    /// check passes (<see cref="Sessions.ParkCheck"/>: /allocate off, no pending ScheduleWakeup, CronCreate or /loop, no pace hold,
    /// nothing running, not on a /goal) and whose tab isn't the one on screen is parked. 0 never parks one.</summary>
    [MeshShared]
    public int ParkIdleCliMinutes { get; init; } = DefaultParkIdleCliMinutes;

    /// <summary>The default <see cref="ParkIdleCliMinutes"/>.</summary>
    public const int DefaultParkIdleCliMinutes = 60;

    /// <summary>The longest <see cref="ParkIdleCliMinutes"/> (a week).</summary>
    public const int MaxParkIdleCliMinutes = 10080;

    /// <summary>Hours a ChatHost chat may sit idle, measured from its transcript's last event, before ChatHost archives it
    /// (M.ORCH-T5106): closed as <c>chat.close</c> closes one, its transcript kept, <c>chat.reopen</c> bringing it back. A chat
    /// with a turn running or a message held is never archived. 0 never archives one.</summary>
    [MeshShared]
    public int ArchiveIdleChatHours { get; init; } = DefaultArchiveIdleChatHours;

    /// <summary>The default <see cref="ArchiveIdleChatHours"/>.</summary>
    public const int DefaultArchiveIdleChatHours = 72;

    /// <summary>The longest <see cref="ArchiveIdleChatHours"/> (a year).</summary>
    public const int MaxArchiveIdleChatHours = 8760;

    /// <summary>Minutes between the dashboard's passes that name a workspace CLI tab ("General", "MindAttic") for what its CLI
    /// is doing (M.ORCH-T1817, <c>AutoTabName</c>): the first pass comes this long after the tab is first seen, and a tab not
    /// renamed by hand is reconsidered at every one. 0 never renames a tab.</summary>
    [MeshShared]
    public double AutoTabNameMinutes { get; init; } = DefaultAutoTabNameMinutes;

    /// <summary>The default <see cref="AutoTabNameMinutes"/>.</summary>
    public const double DefaultAutoTabNameMinutes = 5;

    /// <summary>The most characters an auto-given tab name has (M.ORCH-T1817).</summary>
    [MeshShared]
    public double AutoTabNameMaxChars { get; init; } = DefaultAutoTabNameMaxChars;

    /// <summary>The default <see cref="AutoTabNameMaxChars"/>.</summary>
    public const double DefaultAutoTabNameMaxChars = 32;

    /// <summary>Milliseconds before the CLI row's hover tooltip (its usage chart, M.ORCH-T1814) opens (<c>ToolTipService.InitialShowDelay</c>
    /// on the owning tab/row, M.ORCH-T1823): 0 opens it the instant the pointer lands, with no hover-delay wait.</summary>
    [MeshShared]
    public double CliTooltipDelayMs { get; init; } = DefaultCliTooltipDelayMs;

    /// <summary>The default <see cref="CliTooltipDelayMs"/>: 0, opening at once as the old hardcoded delay did (M.ORCH-T1823).</summary>
    public const double DefaultCliTooltipDelayMs = 0;

    /// <summary>The folder, under the workspace root and under each repo, whose markdown files are the saved plans the
    /// dashboard's Plans button lists (M.ORCH-T1826, <see cref="Status.PlanCatalog"/>): half-formed ideas and features not
    /// ready for an implementation ticket yet.</summary>
    [MachineLocal]
    public string PlansFolder { get; init; } = DefaultPlansFolder;

    /// <summary>The default <see cref="PlansFolder"/>.</summary>
    public const string DefaultPlansFolder = @"docs\plans";

    /// <summary>The most characters of a plan's summary (and of its status) the Plans list shows (M.ORCH-T1826); a longer one
    /// is cut at a word and ended with an ellipsis.</summary>
    [MeshShared]
    public int PlanSummaryMaxChars { get; init; } = DefaultPlanSummaryMaxChars;

    /// <summary>The default <see cref="PlanSummaryMaxChars"/>.</summary>
    public const int DefaultPlanSummaryMaxChars = 200;
    /// <summary>The least <see cref="PlanSummaryMaxChars"/>.</summary>
    public const int MinPlanSummaryMaxChars = 20;
    /// <summary>The most <see cref="PlanSummaryMaxChars"/>.</summary>
    public const int MaxPlanSummaryMaxChars = 2000;

    /// <summary>KB read from the start of each plan file to find its title, status and summary (M.ORCH-T1826): the rest of a
    /// very large file is never read.</summary>
    [MeshShared]
    public int PlanHeadKb { get; init; } = DefaultPlanHeadKb;

    /// <summary>The default <see cref="PlanHeadKb"/>.</summary>
    public const int DefaultPlanHeadKb = 8;
    /// <summary>The least <see cref="PlanHeadKb"/>.</summary>
    public const int MinPlanHeadKb = 1;
    /// <summary>The most <see cref="PlanHeadKb"/>.</summary>
    public const int MaxPlanHeadKb = 1024;

    /// <summary>Minutes a CliHost running in an orch-test-* temp folder may live before the daemon ends it (M.ORCH-T1623): a test that
    /// opened a real hosted tab and never closed it (it failed first) leaves one running all night. One whose folder is gone is ended
    /// at once; a host in any other folder is never touched.</summary>
    [MeshShared]
    public double TestTermHostMaxMinutes { get; init; } = DefaultTestCliHostMaxMinutes; // legacy runtime name, kept so live CLIs and v163 peers keep working

    /// <summary>The default <see cref="TestTermHostMaxMinutes"/>.</summary>
    public const double DefaultTestCliHostMaxMinutes = 60;

    /// <summary>Seconds after an Enter typed in a CLI tab that a status read still saying idle ends its presumed busy (M.ORCH-T1413):
    /// the context gate marks a submitted prompt busy within a hook's first moments, so a read this much later that says idle is real.</summary>
    [MeshShared]
    public double PresumeBusyConfirmSeconds { get; init; } = DefaultPresumeBusyConfirmSeconds;

    /// <summary>The default <see cref="PresumeBusyConfirmSeconds"/>.</summary>
    public const double DefaultPresumeBusyConfirmSeconds = 8;

    /// <summary>The grace period (M.ORCH-T1413): the longest, in seconds, an Enter typed in a CLI tab keeps it and its person's tab
    /// presumed busy with no status read at all.</summary>
    [MeshShared]
    public double PresumeBusyMaxSeconds { get; init; } = DefaultPresumeBusyMaxSeconds;

    /// <summary>The default <see cref="PresumeBusyMaxSeconds"/>.</summary>
    public const double DefaultPresumeBusyMaxSeconds = 60;

    /// <summary>Minutes an idle CLI may go unseen before its Team Wall activity line ages to stale and is drawn dimmed (M.ORCH-T965);
    /// 0 never ages one. A CLI waiting on you never ages.</summary>
    [MeshShared]
    public double ActivityStaleMinutes { get; init; } = DefaultActivityStaleMinutes;

    /// <summary>The default <see cref="ActivityStaleMinutes"/>.</summary>
    public const double DefaultActivityStaleMinutes = 20;

    /// <summary>The least seconds between two activity bus messages for one CLI session (M.ORCH-T962): a busy CLI's newer pictures
    /// inside the gap are held and the latest goes out when it passes. 0 sends each at once.</summary>
    [MeshShared]
    public double ActivityCoalesceSeconds { get; init; } = DefaultActivityCoalesceSeconds;

    /// <summary>The default <see cref="ActivityCoalesceSeconds"/>.</summary>
    public const double DefaultActivityCoalesceSeconds = 0.5;

    /// <summary>Seconds between the daemon's slow rescans of the activity records folder (M.ORCH-T962): a change its file watcher
    /// missed is read then, and silent sessions are checked for an end.</summary>
    [MeshShared]
    public double ActivityRescanSeconds { get; init; } = DefaultActivityRescanSeconds;

    /// <summary>The default <see cref="ActivityRescanSeconds"/>.</summary>
    public const double DefaultActivityRescanSeconds = 30;

    /// <summary>Minutes a CLI session may send no activity, with its process gone, before the bus says it ended and stops keeping it
    /// (M.ORCH-T962).</summary>
    [MeshShared]
    public double ActivityEndedMinutes { get; init; } = DefaultActivityEndedMinutes;

    /// <summary>The default <see cref="ActivityEndedMinutes"/>.</summary>
    public const double DefaultActivityEndedMinutes = 10;

    /// <summary>How many more times a main-line suite's build is tried when it fails copying a file another process held (MSB3027/MSB3021),
    /// ending that worktree's own leftover test processes first (M.ORCH-T1632; was MainlineTests.FileLockRetries).</summary>
    [MeshShared]
    public double MainTestsLockRetries { get; init; } = DefaultMainTestsLockRetries;

    /// <summary>The default <see cref="MainTestsLockRetries"/>.</summary>
    public const double DefaultMainTestsLockRetries = 2;

    /// <summary>Seconds waited before each such retry (M.ORCH-T1632; was a fixed 30).</summary>
    [MeshShared]
    public double MainTestsLockRetrySeconds { get; init; } = DefaultMainTestsLockRetrySeconds;

    /// <summary>The default <see cref="MainTestsLockRetrySeconds"/>.</summary>
    public const double DefaultMainTestsLockRetrySeconds = 30;

    /// <summary>Whether the daemon starts test runs of its own: the main-line suites, their bisect and the feature gate's
    /// (M.ORCH-T4325). Off, none starts; a run in flight finishes and finished runs are still reported.
    /// <c>orchestrator branches test</c>, started by a person, isn't the daemon's and runs either way.</summary>
    [MeshShared]
    public bool MainTestsEnabled { get; init; } = true;

    /// <summary>Minutes one suite may run before it's ended and counted as not completed: the main-line suites and
    /// <c>orchestrator branches test</c> (M.ORCH-T1662; was a fixed 90).</summary>
    [MeshShared]
    public double MainTestsTimeoutMinutes { get; init; } = DefaultMainTestsTimeoutMinutes;

    /// <summary>The default <see cref="MainTestsTimeoutMinutes"/>.</summary>
    public const double DefaultMainTestsTimeoutMinutes = 90;

    /// <summary>GB of private memory the processes of one daemon suite run (its <c>dotnet test</c> and everything that started)
    /// may hold together before the run is ended and counted as not completed (M.ORCH-T4312: a test host that held 38 GB took the
    /// machine's commit charge to 99%). 0 turns the ceiling off.</summary>
    [MachineLocal]
    public double MainTestsMemoryCeilingGb { get; init; } = DefaultMainTestsMemoryCeilingGb;

    /// <summary>The default <see cref="MainTestsMemoryCeilingGb"/>.</summary>
    public const double DefaultMainTestsMemoryCeilingGb = 16;

    /// <summary>Seconds between two readings of that memory (M.ORCH-T4312).</summary>
    [MeshShared]
    public double MainTestsMemorySampleSeconds { get; init; } = DefaultMainTestsMemorySampleSeconds;

    /// <summary>The default <see cref="MainTestsMemorySampleSeconds"/>.</summary>
    public const double DefaultMainTestsMemorySampleSeconds = 5;

    /// <summary>The most suite runs a red main line's bisect makes to find the commit that broke it, after the two that check the
    /// failure reproduces at the red head and not at the last green commit (M.ORCH-T1687). 0 turns the bisect off.</summary>
    [MeshShared]
    public double MainBisectMaxSteps { get; init; } = DefaultMainBisectMaxSteps;

    /// <summary>The default <see cref="MainBisectMaxSteps"/>.</summary>
    public const double DefaultMainBisectMaxSteps = 8;

    /// <summary>Minutes a red main line's bisect may take in all before it stops and blames no one (M.ORCH-T1687).</summary>
    [MeshShared]
    public double MainBisectTimeoutMinutes { get; init; } = DefaultMainBisectTimeoutMinutes;

    /// <summary>The default <see cref="MainBisectTimeoutMinutes"/>.</summary>
    public const double DefaultMainBisectTimeoutMinutes = 240;

    /// <summary>Minutes <c>orchestrator branches test</c> waits for the memory guard to clear before each branch's run; past it the
    /// branch is skipped, nothing reported (M.ORCH-T1662).</summary>
    [MeshShared]
    public double BranchTestsMemoryWaitMinutes { get; init; } = DefaultBranchTestsMemoryWaitMinutes;

    /// <summary>The default <see cref="BranchTestsMemoryWaitMinutes"/>.</summary>
    public const double DefaultBranchTestsMemoryWaitMinutes = 30;

    /// <summary>Minutes <c>orchestrator branches test</c> waits for the disk floor (<see cref="DiskHoldGb"/>) to lift before each
    /// branch's run, as it does on RAM; past it the branch is skipped, nothing reported (M.ORCH-T1692).</summary>
    [MeshShared]
    public double BranchTestsDiskWaitMinutes { get; init; } = DefaultBranchTestsDiskWaitMinutes;

    /// <summary>The default <see cref="BranchTestsDiskWaitMinutes"/>.</summary>
    public const double DefaultBranchTestsDiskWaitMinutes = 30;

    /// <summary>Off by default, since it commits setup-host.ps1 and texts the admin (M.ORCH-T1488): once a day at
    /// <see cref="SqlFreshnessCheckAt"/>, the daemon asks winget for the newest SQL Server Developer and Express (LocalDB) packages,
    /// writes a newer version or bootstrapper URL into setup-host.ps1, commits and pushes it, and texts
    /// <see cref="PsstAlertTo"/> that the host stack's dependencies changed (see <see cref="Setup.SqlServerFreshness"/>).</summary>
    [MeshShared]
    public bool SqlFreshnessCheck { get; init; }

    /// <summary>The local time of day (HH:mm) the daily SQL Server check runs; a day the daemon was off at that time runs it at
    /// its next tick that day.</summary>
    [MeshShared]
    public string SqlFreshnessCheckAt { get; init; } = DefaultSqlFreshnessCheckAt;

    /// <summary>The default <see cref="SqlFreshnessCheckAt"/>.</summary>
    public const string DefaultSqlFreshnessCheckAt = "04:00";

    /// <summary>Off by default (M.ORCH-T1501): on the remote host, build each <c>origin/work/*</c> branch in a worktree of its own
    /// and queue the ones that build for the user's local test run (<see cref="Scheduling.BranchBuilds"/>). Off, nothing changes:
    /// work lands on main as it always has.</summary>
    [MeshShared]
    public bool RemoteBranchBuilds { get; init; }

    /// <summary>Work-branch builds at once across every repo (M.ORCH-T1501): the host's extra RAM decides it.</summary>
    [MeshShared]
    public double BranchBuildsMaxRunning { get; init; } = DefaultBranchBuildsMaxRunning;

    /// <summary>The default <see cref="BranchBuildsMaxRunning"/>.</summary>
    public const double DefaultBranchBuildsMaxRunning = 2;

    /// <summary>Minutes one work-branch build may run before it's stopped and recorded failed (M.ORCH-T1501).</summary>
    [MeshShared]
    public double BranchBuildsTimeoutMinutes { get; init; } = DefaultBranchBuildsTimeoutMinutes;

    /// <summary>The default <see cref="BranchBuildsTimeoutMinutes"/>.</summary>
    public const double DefaultBranchBuildsTimeoutMinutes = 30;

    /// <summary>Seconds between the daemon's looks at the work branches for heads that moved (M.ORCH-T1501).</summary>
    [MeshShared]
    public double BranchBuildsCheckSeconds { get; init; } = DefaultBranchBuildsCheckSeconds;

    /// <summary>The default <see cref="BranchBuildsCheckSeconds"/>.</summary>
    public const double DefaultBranchBuildsCheckSeconds = 60;

    /// <summary>Minutes between the client's Scheduler job's fetches of its host's ready-to-test queue (M.ORCH-T1634,
    /// <see cref="Scheduling.BranchQueue"/>); only on a client with <see cref="RemoteBranchBuilds"/> on.</summary>
    [MeshShared]
    public double BranchQueueFetchMinutes { get; init; } = DefaultBranchQueueFetchMinutes;

    /// <summary>The default <see cref="BranchQueueFetchMinutes"/>.</summary>
    public const double DefaultBranchQueueFetchMinutes = 10;

    /// <summary>On the host (hub phase 1, M.ORCH-T1640): how many minutes after its gateway last saw an invited member (a token
    /// minted, sessions listed, a tickets command) they still count as connected, for the dashboard's connected-members readout
    /// and <c>orchestrator machine members</c>.</summary>
    [MeshShared]
    public double MemberConnectedMinutes { get; init; } = DefaultMemberConnectedMinutes;

    /// <summary>The default <see cref="MemberConnectedMinutes"/>.</summary>
    public const double DefaultMemberConnectedMinutes = 3;

    /// <summary>Off by default (hub phase 2, M.ORCH-T1641): on the host, org members start, stop and type into their own CLIs (the
    /// session's owner is the member whose login it runs on), and another member's interact grant needs the owner's consent. Off,
    /// or on any machine but the host, the gateway decides exactly as before (<see cref="Setup.HubPolicy"/>).</summary>
    [MeshShared]
    public bool HubMemberSessions { get; init; }

    /// <summary>Off by default (hub phase 2): with <see cref="HubMemberSessions"/>, the org accepts that members' CLIs run as the
    /// host's one Windows user (which can read every login's credentials), so members may type into them without per-member
    /// Windows users.</summary>
    [MeshShared]
    public bool HubTrustedOrg { get; init; }

    /// <summary>Off by default (hub phase 2): with <see cref="HubMemberSessions"/>, members' CLIs run under their own Windows accounts
    /// (<c>orchestrator machine isolate</c>; the accounts themselves are made by an admin, docs/REMOTE_HOST.md).</summary>
    [MachineLocal]
    public bool HubMemberWindowsUsers { get; init; }

    /// <summary>Hub phase 2: how many seconds a consent request waits for the session owner's answer before the viewer is left
    /// watching.</summary>
    [MeshShared]
    public double HubConsentSeconds { get; init; } = DefaultHubConsentSeconds;

    /// <summary>The default <see cref="HubConsentSeconds"/>.</summary>
    public const double DefaultHubConsentSeconds = Term.TermHubPolicy.DefaultConsentSeconds;

    /// <summary>Hub phase 2b (M.ORCH-T1667): how many seconds the gateway waits for a CliHost it started under a member's own
    /// Windows account to register before answering the member's start.</summary>
    [MeshShared]
    public double HubMemberStartWaitSeconds { get; init; } = DefaultHubMemberStartWaitSeconds;

    /// <summary>The default <see cref="HubMemberStartWaitSeconds"/>.</summary>
    public const double DefaultHubMemberStartWaitSeconds = Term.TermHubPolicy.DefaultStartWaitSeconds;

    /// <summary>Hub phase 2: on a member's client, how often (seconds) the dashboard asks the host for consent requests on the
    /// member's own CLIs, to show each as a toast.</summary>
    [MeshShared]
    public double HubConsentPollSeconds { get; init; } = DefaultHubConsentPollSeconds;

    /// <summary>The default <see cref="HubConsentPollSeconds"/>.</summary>
    public const double DefaultHubConsentPollSeconds = 5;

    /// <summary>The max server memory (MB) the daemon keeps localhost's SQL Server at (M.ORCH-T1621): 0 (the default) leaves SQL
    /// Server's own setting alone; any other value under <see cref="SqlServerMaxMemoryFloorMb"/> is raised to it, never applied
    /// lower, since 1024 MB crashed the instance (error 17300) and only an admin restart in minimal mode recovered it.</summary>
    [MachineLocal]
    public double SqlServerMaxMemoryMb { get; init; } = DefaultSqlServerMaxMemoryMb;

    /// <summary>The default <see cref="SqlServerMaxMemoryMb"/>.</summary>
    public const double DefaultSqlServerMaxMemoryMb = 0;

    /// <summary>The least <see cref="SqlServerMaxMemoryMb"/> ever applied: a lower value set is raised to this.</summary>
    public const int SqlServerMaxMemoryFloorMb = 4096;

    /// <summary>Minutes an ended Launcher menu tab stays (M.ORCH-T1599): 0 closes it at once, since it has nothing to read.</summary>
    [MeshShared]
    public double EndedLauncherTabMinutes { get; init; }

    /// <summary>Off by default, since it writes tickets into every repo's log: hourly, file GitHub issues
    /// labelled "orchestrator" and CI runs that failed on main as tickets (see <see cref="Tickets.GitHubIntake"/>).</summary>
    [MeshShared]
    public bool GitHubIntake { get; init; }

    /// <summary>The team gateway (M.ORCH-T933): off by default; when on, the daemon keeps it running as a per-user process
    /// (see <see cref="Sessions.GatewaySupervisor"/>). <c>orchestrator gateway</c> shows and changes it.</summary>
    [MachineLocal]
    public GatewaySettings Gateway { get; init; } = new();

    /// <summary>Manual priorities as settings.json kept them before the ticket database (M.ORCH-T384): moved into
    /// <c>ticket_queue</c> once and never read here, like <see cref="Approved"/>.</summary>
    [MeshShared]
    public Dictionary<string, int>? Priorities { get; set; }

    /// <summary>Approvals the orchestrator kept for tickets the ticket database didn't hold (M.ORCH-T441). Approval lives in the
    /// database's queue alone now, through the MindAttic.Tickets engine (M.ORCH-T761): nothing writes or reads this any more.</summary>
    [MeshShared]
    public List<string> StoryApproved { get; init; } = [];

    /// <summary>Manual priorities kept for tickets the ticket database didn't hold, moved into it like <see cref="StoryApproved"/>.</summary>
    [MeshShared]
    public Dictionary<string, long> StoryPriorities { get; init; } = [];

    /// <summary>The model a ticket's subagent runs on, by ticket id or repo (a name or a wildcard like <c>GTFO.*</c>) → "sonnet"
    /// or "opus" (M.ORCH-T563). A ticket's entry wins over its repo's; with neither, <see cref="Scheduling.ModelChoice"/> picks.</summary>
    [MeshShared]
    public Dictionary<string, string> ModelOverrides { get; init; } = [];

    /// <summary>Legacy (M.ORCH-T762): assignments the orchestrator kept before MindAttic.Tickets owned them (M.ORCH-T668), ticket id →
    /// that user's login. Never written or read for scheduling any more; the ticket
    /// database holds them (<c>tickets ticket assign</c>), which <see cref="Scheduling.TicketPins"/> reads through the
    /// snapshot.</summary>
    [MeshShared]
    public Dictionary<string, string> Assignees { get; init; } = [];

    /// <summary>Lines changed (added + removed) past which a Sonnet ticket's diff gets one Opus review before it lands. 0 reviews
    /// every Sonnet diff; a negative number none for size (risky files still are).</summary>
    [MeshShared]
    public int ReviewDiffLines { get; init; } = 300;

    /// <summary>The most diff text the reviewer is sent; past it the rest is cut, and it's told so (M.ORCH-T2365 made it a setting).</summary>
    [MeshShared]
    public int ReviewDiffMaxChars { get; init; } = DefaultReviewDiffMaxChars;

    /// <summary>The default <see cref="ReviewDiffMaxChars"/>.</summary>
    public const int DefaultReviewDiffMaxChars = 400_000;

    /// <summary>How long the Opus reviewer process may run before it's stopped (M.ORCH-T2365 made it a setting).</summary>
    [MeshShared]
    public int ReviewTimeoutMinutes { get; init; } = DefaultReviewTimeoutMinutes;

    /// <summary>Whether the daemon has the vendor that didn't write a ticket's commits review them when it closes (M.ORCH-T5636,
    /// <see cref="Scheduling.CrossReviews"/>): Codex reads Claude's work and Claude reads Codex's. Off by default: every closed
    /// ticket spends the other vendor's usage.</summary>
    [MeshShared]
    public bool CrossReviewOnClose { get; init; }

    /// <summary>The default <see cref="ReviewTimeoutMinutes"/>.</summary>
    public const int DefaultReviewTimeoutMinutes = 15;

    /// <summary>The fewest independent streams on one login (CLIs, or one CLI's running subagents) for the pace cool-off to apply
    /// (M.ORCH-T785/T1767; M.ORCH-T2365 made it a setting).</summary>
    [MeshShared]
    public int CoolOffMinClis { get; init; } = DefaultCoolOffMinClis;

    /// <summary>The default <see cref="CoolOffMinClis"/>.</summary>
    public const int DefaultCoolOffMinClis = 2;

    /// <summary>How much of the end of a CLI's screen is read for its usage meter. (M.ORCH-T3235 made it a setting).</summary>
    [MeshShared]
    public int ScreenUsageTailChars { get; init; } = DefaultScreenUsageTailChars;

    /// <summary>The default <see cref="ScreenUsageTailChars"/>.</summary>
    public const int DefaultScreenUsageTailChars = 24 * 1024;

    /// <summary>The most one turn is assumed to cost when the stop lead is sized. (M.ORCH-T3235 made it a setting).</summary>
    [MeshShared]
    public long BudgetTurnCap { get; init; } = DefaultBudgetTurnCap;

    /// <summary>The default <see cref="BudgetTurnCap"/>.</summary>
    public const long DefaultBudgetTurnCap = 400_000;

    /// <summary>How long a session's ticket cost is kept after its last use. (M.ORCH-T3235 made it a setting).</summary>
    [MeshShared]
    public int TicketCostsKeepDays { get; init; } = DefaultTicketCostsKeepDays;

    /// <summary>The default <see cref="TicketCostsKeepDays"/>.</summary>
    public const int DefaultTicketCostsKeepDays = 180;

    /// <summary>The weekly allowance log entries kept. (M.ORCH-T3235 made it a setting).</summary>
    [MeshShared]
    public int WeeklyAllowanceKeepLog { get; init; } = DefaultWeeklyAllowanceKeepLog;

    /// <summary>The default <see cref="WeeklyAllowanceKeepLog"/>.</summary>
    public const int DefaultWeeklyAllowanceKeepLog = 200;

    /// <summary>The login lock log entries kept. (M.ORCH-T3235 made it a setting).</summary>
    [MeshShared]
    public int LoginLockKeepLog { get; init; } = DefaultLoginLockKeepLog;

    /// <summary>The default <see cref="LoginLockKeepLog"/>.</summary>
    public const int DefaultLoginLockKeepLog = 200;

    /// <summary>How many of the most recent complete limit hits of each kind the learned limit is the median of. (M.ORCH-T3235 made it a setting).</summary>
    [MeshShared]
    public int LimitCalibrationRecentHits { get; init; } = DefaultLimitCalibrationRecentHits;

    /// <summary>The default <see cref="LimitCalibrationRecentHits"/>.</summary>
    public const int DefaultLimitCalibrationRecentHits = 5;

    /// <summary>How recently a looping session must have written to be reported. (M.ORCH-T2366 made it a setting).</summary>
    [MeshShared]
    public int WatchdogRecentMinutes { get; init; } = DefaultWatchdogRecentMinutes;

    /// <summary>The default <see cref="WatchdogRecentMinutes"/>.</summary>
    public const int DefaultWatchdogRecentMinutes = 10;

    /// <summary>How recently a transcript was written for it to be read on every poll. (M.ORCH-T2366 made it a setting).</summary>
    [MeshShared]
    public int TranscriptHotMinutes { get; init; } = DefaultTranscriptHotMinutes;

    /// <summary>The default <see cref="TranscriptHotMinutes"/>.</summary>
    public const int DefaultTranscriptHotMinutes = 10;

    /// <summary>How often every transcript is opened regardless of its age. (M.ORCH-T2366 made it a setting).</summary>
    [MeshShared]
    public int TranscriptFullCheckMinutes { get; init; } = DefaultTranscriptFullCheckMinutes;

    /// <summary>The default <see cref="TranscriptFullCheckMinutes"/>.</summary>
    public const int DefaultTranscriptFullCheckMinutes = 5;

    /// <summary>How long one reading of every session-context state file is reused by the next callers (M.ORCH-T5531).</summary>
    [MeshShared]
    public int ContextLoadCacheMilliseconds { get; init; } = DefaultContextLoadCacheMilliseconds;

    /// <summary>The default <see cref="ContextLoadCacheMilliseconds"/>.</summary>
    public const int DefaultContextLoadCacheMilliseconds = 1000;

    /// <summary>How many times in one second an arranged window is put back in its cell before it's let go (M.ORCH-T5534).</summary>
    [MachineLocal]
    public int ArrangeHoldMaxSnaps { get; init; } = DefaultArrangeHoldMaxSnaps;

    /// <summary>The default <see cref="ArrangeHoldMaxSnaps"/>.</summary>
    public const int DefaultArrangeHoldMaxSnaps = 5;

    /// <summary>The narrowest an arranged CLI window may be, in pixels (M.ORCH-T5538): Windows Terminal won't go narrower, so
    /// narrower cells would overlap.</summary>
    [MachineLocal]
    public int ArrangeMinWidth { get; init; } = DefaultArrangeMinWidth;

    /// <summary>The default <see cref="ArrangeMinWidth"/>.</summary>
    public const int DefaultArrangeMinWidth = 466;

    /// <summary>The shortest an arranged CLI window may be, in pixels (M.ORCH-T5538).</summary>
    [MachineLocal]
    public int ArrangeMinHeight { get; init; } = DefaultArrangeMinHeight;

    /// <summary>The default <see cref="ArrangeMinHeight"/>.</summary>
    public const int DefaultArrangeMinHeight = 200;

    /// <summary>The last tool calls looked at for a loop. (M.ORCH-T2366 made it a setting).</summary>
    [MeshShared]
    public int LoopDetectorWindow { get; init; } = DefaultLoopDetectorWindow;

    /// <summary>The default <see cref="LoopDetectorWindow"/>.</summary>
    public const int DefaultLoopDetectorWindow = 12;

    /// <summary>Identical calls among the window that make a loop. (M.ORCH-T2366 made it a setting).</summary>
    [MeshShared]
    public int LoopDetectorThreshold { get; init; } = DefaultLoopDetectorThreshold;

    /// <summary>The default <see cref="LoopDetectorThreshold"/>.</summary>
    public const int DefaultLoopDetectorThreshold = 5;

    /// <summary>How long past due a reminder is sent before it is called late. (M.ORCH-T2366 made it a setting).</summary>
    [MeshShared]
    public int ReminderLateMinutes { get; init; } = DefaultReminderLateMinutes;

    /// <summary>The default <see cref="ReminderLateMinutes"/>.</summary>
    public const int DefaultReminderLateMinutes = 5;

    /// <summary>How long the sender holds after a Psst timeout. (M.ORCH-T2366 made it a setting).</summary>
    [MeshShared]
    public int ReminderAfterTimeoutMinutes { get; init; } = DefaultReminderAfterTimeoutMinutes;

    /// <summary>The default <see cref="ReminderAfterTimeoutMinutes"/>.</summary>
    public const int DefaultReminderAfterTimeoutMinutes = 10;

    /// <summary>How long sent reminders are kept. (M.ORCH-T2366 made it a setting).</summary>
    [MeshShared]
    public int ReminderKeepSentDays { get; init; } = DefaultReminderKeepSentDays;

    /// <summary>The default <see cref="ReminderKeepSentDays"/>.</summary>
    public const int DefaultReminderKeepSentDays = 30;

    /// <summary>The window the API spend rate is measured over. (M.ORCH-T2366 made it a setting).</summary>
    [MeshShared]
    public int ApiSpendRateWindowHours { get; init; } = DefaultApiSpendRateWindowHours;

    /// <summary>The default <see cref="ApiSpendRateWindowHours"/>.</summary>
    public const int DefaultApiSpendRateWindowHours = 24;

    /// <summary>How long hourly API spend is kept. (M.ORCH-T2366 made it a setting).</summary>
    [MeshShared]
    public int ApiSpendKeepDays { get; init; } = DefaultApiSpendKeepDays;

    /// <summary>The default <see cref="ApiSpendKeepDays"/>.</summary>
    public const int DefaultApiSpendKeepDays = 120;

    /// <summary>How long before a billing switch asks again. (M.ORCH-T2366 made it a setting).</summary>
    [MeshShared]
    public int BillingSwitchRetryMinutes { get; init; } = DefaultBillingSwitchRetryMinutes;

    /// <summary>The default <see cref="BillingSwitchRetryMinutes"/>.</summary>
    public const int DefaultBillingSwitchRetryMinutes = 5;

    /// <summary>How often the status stream sends a heartbeat. (M.ORCH-T2366 made it a setting).</summary>
    [MeshShared]
    public int StatusHeartbeatSeconds { get; init; } = DefaultStatusHeartbeatSeconds;

    /// <summary>The default <see cref="StatusHeartbeatSeconds"/>.</summary>
    public const int DefaultStatusHeartbeatSeconds = 20;

    /// <summary>How long a silent status stream is waited on. (M.ORCH-T2366 made it a setting).</summary>
    [MeshShared]
    public int StatusSilentSeconds { get; init; } = DefaultStatusSilentSeconds;

    /// <summary>The default <see cref="StatusSilentSeconds"/>.</summary>
    public const int DefaultStatusSilentSeconds = 65;

    /// <summary>The longest wait between tries to connect to the status stream again (M.ORCH-T5727); the first wait is 1 second,
    /// doubled after each failed try.</summary>
    [MeshShared]
    public int StatusReconnectMaxSeconds { get; init; } = DefaultStatusReconnectMaxSeconds;

    /// <summary>The default <see cref="StatusReconnectMaxSeconds"/>.</summary>
    public const int DefaultStatusReconnectMaxSeconds = 10;

    /// <summary>How old a hook's taken mail is before it is stale. (M.ORCH-T2366 made it a setting).</summary>
    [MeshShared]
    public int MailStaleMinutes { get; init; } = DefaultMailStaleMinutes;

    /// <summary>The default <see cref="MailStaleMinutes"/>.</summary>
    public const int DefaultMailStaleMinutes = 20;

    /// <summary>How often the daemon looks at the mailbox. (M.ORCH-T2366 made it a setting).</summary>
    [MeshShared]
    public int MailEverySeconds { get; init; } = DefaultMailEverySeconds;

    /// <summary>The default <see cref="MailEverySeconds"/>.</summary>
    public const int DefaultMailEverySeconds = 15;

    /// <summary>The fewest repos holding a file for it to count as a convention. (M.ORCH-T2366 made it a setting).</summary>
    [MeshShared]
    public int ConventionAuditMinRepos { get; init; } = DefaultConventionAuditMinRepos;

    /// <summary>The default <see cref="ConventionAuditMinRepos"/>.</summary>
    public const int DefaultConventionAuditMinRepos = 3;

    /// <summary>The share of eligible repos that must have a file for it to be a convention. (M.ORCH-T2366 made it a setting).</summary>
    [MeshShared]
    public double ConventionAuditMissingThreshold { get; init; } = DefaultConventionAuditMissingThreshold;

    /// <summary>The default <see cref="ConventionAuditMissingThreshold"/>.</summary>
    public const double DefaultConventionAuditMissingThreshold = 0.6;

    /// <summary>The most ticket events one look at the activity feed reads; a burst past it is read on the next look. (M.ORCH-T3234 made it a setting).</summary>
    [MeshShared]
    public int TicketActivityFeedBatch { get; init; } = DefaultTicketActivityFeedBatch;

    /// <summary>The default <see cref="TicketActivityFeedBatch"/>.</summary>
    public const int DefaultTicketActivityFeedBatch = 500;

    /// <summary>The most ticket histories one closed-ticket read opens, newest first. (M.ORCH-T3234 made it a setting).</summary>
    [MeshShared]
    public int ClosedTicketMaxHistoryReads { get; init; } = DefaultClosedTicketMaxHistoryReads;

    /// <summary>The default <see cref="ClosedTicketMaxHistoryReads"/>.</summary>
    public const int DefaultClosedTicketMaxHistoryReads = 100;

    /// <summary>The most uncommitted paths an orphaned-ticket record keeps and a prompt names. (M.ORCH-T3234 made it a setting).</summary>
    [MeshShared]
    public int OrphanWatchMaxPaths { get; init; } = DefaultOrphanWatchMaxPaths;

    /// <summary>The default <see cref="OrphanWatchMaxPaths"/>.</summary>
    public const int DefaultOrphanWatchMaxPaths = 12;

    /// <summary>Runs in a row at one head that didn't complete before the main-line suite gives up on that commit. (M.ORCH-T3234 made it a setting).</summary>
    [MeshShared]
    public int MainTestsMaxIncomplete { get; init; } = DefaultMainTestsMaxIncomplete;

    /// <summary>The default <see cref="MainTestsMaxIncomplete"/>.</summary>
    public const int DefaultMainTestsMaxIncomplete = 3;

    /// <summary>How many failing tests a branch test report names; the rest are counted. (M.ORCH-T3234 made it a setting).</summary>
    [MeshShared]
    public int BranchTestMaxNamedFailures { get; init; } = DefaultBranchTestMaxNamedFailures;

    /// <summary>The default <see cref="BranchTestMaxNamedFailures"/>.</summary>
    public const int DefaultBranchTestMaxNamedFailures = 10;

    /// <summary>The fewest past tickets a same-repo-and-type or same-type pool needs before a cost estimate uses it. (M.ORCH-T3234 made it a setting).</summary>
    [MeshShared]
    public int TicketCostsMinBasis { get; init; } = DefaultTicketCostsMinBasis;

    /// <summary>The default <see cref="TicketCostsMinBasis"/>.</summary>
    public const int DefaultTicketCostsMinBasis = 3;

    /// <summary>Task costs needed before a work-unit budget is suggested. (M.ORCH-T3234 made it a setting).</summary>
    [MeshShared]
    public int WorkUnitsMinSuggestBasis { get; init; } = DefaultWorkUnitsMinSuggestBasis;

    /// <summary>The default <see cref="WorkUnitsMinSuggestBasis"/>.</summary>
    public const int DefaultWorkUnitsMinSuggestBasis = 10;

    /// <summary>How much later than its first forecast a milestone may project, as a share of the original span, before it is at risk. (M.ORCH-T3234 made it a setting).</summary>
    [MeshShared]
    public double MilestoneForecastSlipMargin { get; init; } = DefaultMilestoneForecastSlipMargin;

    /// <summary>The default <see cref="MilestoneForecastSlipMargin"/>.</summary>
    public const double DefaultMilestoneForecastSlipMargin = 0.2;

    /// <summary>The days of closings a milestone forecast measures throughput over. (M.ORCH-T3234 made it a setting).</summary>
    [MeshShared]
    public int MilestoneForecastWindowDays { get; init; } = DefaultMilestoneForecastWindowDays;

    /// <summary>The default <see cref="MilestoneForecastWindowDays"/>.</summary>
    public const int DefaultMilestoneForecastWindowDays = 14;

    /// <summary>Where a window should end; one on course to end below it gets the under-target warning before the reset. (M.ORCH-T3234 made it a setting).</summary>
    [MeshShared]
    public double UnderTargetPercent { get; init; } = DefaultUnderTargetPercent;

    /// <summary>The default <see cref="UnderTargetPercent"/>.</summary>
    public const double DefaultUnderTargetPercent = 90;

    /// <summary>The working time between an agent's tool calls the pace delay is added to. (M.ORCH-T3233 made it a setting).</summary>
    [MeshShared]
    public double PacerStepSeconds { get; init; } = DefaultPacerStepSeconds;

    /// <summary>The default <see cref="PacerStepSeconds"/>.</summary>
    public const double DefaultPacerStepSeconds = 20;

    /// <summary>The week's points the readings must have risen by before the week-per-5-hour ratio is trusted (M.ORCH-T3233 made it
    /// a setting; M.ORCH-T4799 brought it back for <see cref="Budget.WeeklyBind"/>).</summary>
    [MeshShared]
    public double WeeklyMinWeekRise { get; init; } = DefaultWeeklyMinWeekRise;

    /// <summary>The default <see cref="WeeklyMinWeekRise"/>.</summary>
    public const double DefaultWeeklyMinWeekRise = 1;

    /// <summary>Below this reported percent the report is too coarse to size a limit by. (M.ORCH-T3233 made it a setting).</summary>
    [MeshShared]
    public double ReportedMinPercent { get; init; } = DefaultReportedMinPercent;

    /// <summary>The default <see cref="ReportedMinPercent"/>.</summary>
    public const double DefaultReportedMinPercent = 5;

    /// <summary>The smallest percent change in Claude's reports to size a token limit by. (M.ORCH-T3233 made it a setting).</summary>
    [MeshShared]
    public double ReportedMinDeltaPercent { get; init; } = DefaultReportedMinDeltaPercent;

    /// <summary>The default <see cref="ReportedMinDeltaPercent"/>.</summary>
    public const double DefaultReportedMinDeltaPercent = 4;

    /// <summary>The percent of the window a gap in Claude's reports must have spent to make it blind. (M.ORCH-T3233 made it a setting).</summary>
    [MeshShared]
    public double PaceLedgerMinGapPercent { get; init; } = DefaultPaceLedgerMinGapPercent;

    /// <summary>The default <see cref="PaceLedgerMinGapPercent"/>.</summary>
    public const double DefaultPaceLedgerMinGapPercent = 2;

    /// <summary>The pacing target the pace ledger and the stop hold every call from. (M.ORCH-T3233 made it a setting).</summary>
    [MeshShared]
    public double PaceLedgerTargetPercent { get; init; } = DefaultPaceLedgerTargetPercent;

    /// <summary>The default <see cref="PaceLedgerTargetPercent"/>.</summary>
    public const double DefaultPaceLedgerTargetPercent = 99;

    /// <summary>A 5-hour window ending at or above this percent with no limit hit meets the goal in the pace ledger. (M.ORCH-T3233 made it a setting).</summary>
    [MeshShared]
    public double PaceLedgerOkPercent { get; init; } = DefaultPaceLedgerOkPercent;

    /// <summary>The default <see cref="PaceLedgerOkPercent"/>.</summary>
    public const double DefaultPaceLedgerOkPercent = 95;

    /// <summary>How many days a closed epic still counts toward the Roadmap percent beside the Dashboard menu's Roadmap item
    /// (M.ORCH-T3455), as Tickets Desktop's Roadmap reads it.</summary>
    [MeshShared]
    public int RoadmapClosedEpicDays { get; init; } = DefaultRoadmapClosedEpicDays;

    /// <summary>The default <see cref="RoadmapClosedEpicDays"/>.</summary>
    public const int DefaultRoadmapClosedEpicDays = 14;

    /// <summary>The share of a leaf being worked that counts as done in the Roadmap percent (M.ORCH-T3455).</summary>
    [MeshShared]
    public double RoadmapWorkingCredit { get; init; } = DefaultRoadmapWorkingCredit;

    /// <summary>The default <see cref="RoadmapWorkingCredit"/>.</summary>
    public const double DefaultRoadmapWorkingCredit = 0.5;

    /// <summary>Files whose change by a Sonnet ticket always gets one Opus review before it lands: the gates, pacing and git
    /// landing. Wildcards (<c>*</c>, <c>?</c>) match against the path as git prints it, folders included.</summary>
    [MeshShared]
    public List<string> RiskyFiles { get; init; } = [.. DefaultRiskyFiles];

    /// <summary>The <see cref="RiskyFiles"/> a fresh install starts with: the gates, pacing and git landing.</summary>
    public static IReadOnlyList<string> DefaultRiskyFiles { get; } =
    [
        // The gates: the hooks every CLI runs, and what writes them.
        "*AgentGate*.cs", "*pace-gate*", "*context-gate*", "*commit-msg*", "*/hooks/*",
        // Pacing.
        "*/Budget/Pacer.cs", "*/Budget/BudgetCalculator.cs", "*/Budget/PaceLedger*.cs", "*/Scheduling/SubagentShare.cs", "*RateLimitStatus*",
        // Git landing.
        "*/Scheduling/Dispatcher.cs", "*/Scheduling/Allocate.cs", "*land*.ps1", "*run.ps1",
    ];
}

/// <summary>A ticket the orchestrator has handed to a session. <see cref="Worktree"/> (the stored name is kept) means it was
/// dispatched for an agent: a CLI's claim or a tab the orchestrator opened. Since M.ORCH-T1122 every one works in the repo's own
/// checkout on main (<see cref="Directory"/> is the repo); only one made before that has a worktree of its own
/// (<see cref="InOwnWorktree"/>).</summary>
public sealed record Assignment(string TicketId, string Repo, string Directory, string Provider, DateTime StartedUtc, bool Worktree)
{
    /// <summary>The background agent <c>/allocate</c> started on it (its process id); null for a tab.</summary>
    public int? Pilot { get; init; }

    /// <summary>When <see cref="Pilot"/>'s process started, so a later process given the same id isn't taken for it.</summary>
    public DateTime? PilotStartedUtc { get; init; }

    /// <summary>The log file that background agent's output is written to; null for a tab.</summary>
    public string? Log { get; init; }

    /// <summary>The Claude CLI that claimed it (<c>orchestrator next --claim</c>), by process id as the pace gate resolves it
    /// (<c>MINDATTIC_CLI_PID</c>, else the claude.exe it runs under): its subagent is that CLI's to start (M.ORCH-T532). Null
    /// when unknown: a tab's or background agent's assignment, or a claim made before claims recorded it.</summary>
    public int? Cli { get; init; }

    /// <summary>The claiming CLI's session at the claim (its newest, as the context gate recorded it); null when unknown.</summary>
    public string? CliSession { get; init; }

    /// <summary>The model the claim's subagent was told to run on ("sonnet" or "opus", M.ORCH-T563); null for anything else.</summary>
    public string? Model { get; init; }

    /// <summary>When its diff had its one Opus review (<c>orchestrator review</c>); null before it has.</summary>
    public DateTime? ReviewedUtc { get; init; }

    /// <summary>The login it was dispatched on, by its account email (M.ORCH-T668): the claiming CLI's for a claim, the tab's
    /// for a Start. For a ticket assigned to a user it is always that user's login; null when not known (the global login
    /// with no email read yet, or an assignment made before this was recorded).</summary>
    public string? Account { get; init; }

    /// <summary>The agent working it (M.ORCH-T1743, <see cref="Term.AgentIds"/>): the stable id of the tab's CLI the dispatcher
    /// opened, which outlives its pid, a <c>/clear</c> and a restart, as <see cref="Cli"/> (a pid) doesn't. Null when unknown: a
    /// claim or background agent's assignment, or one made before agents had ids.</summary>
    public string? AgentId { get; init; }

    /// <summary>The role it's worked as (M.ORCH-T1746, <see cref="Scheduling.Roles"/>): the ticket's <c>role:</c> label, else
    /// <see cref="Scheduling.Roles.Default"/>. Null for an assignment made before roles were recorded, or not by a claim.</summary>
    public string? Role { get; init; }

    /// <summary>A claim for a CLI's subagent (or a tab the orchestrator opened): dispatched, no background agent on it.</summary>
    [JsonIgnore]
    public bool IsClaim => Worktree && Pilot is null && Log is null;

    /// <summary>Whether it works in a worktree of its own rather than the repo's checkout at <paramref name="repoPath"/>: only an
    /// assignment made before M.ORCH-T1122, which is still landed and tidied as it was; nothing makes a new one.</summary>
    public bool InOwnWorktree(string repoPath) => Worktree && !SamePath(Directory, repoPath);

    private static bool SamePath(string a, string b)
    {
        try
        {
            return string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
    }
}
