using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.Vault.Launch;
using MindAttic.Vault.Settings;
using MindAttic.Vault.Settings.Manifest;

namespace MindAttic.SideBar.Settings;

/// <summary>
/// The orchestrator's app-level settings in MindAttic Vault (LAMP, M.ORCH-T1308), edited only in MindAttic.Vault.Desktop at the
/// Orchestrator tab: <c>%LOCALAPPDATA%\MindAttic\Orchestrator\settings.json</c>, per machine (Local), as every one of them is
/// about this machine's daemon, its CLIs, its folders, its database and its gateway's address and port.
/// <para><see cref="JsonStore"/> overlays these on the database's settings row whenever the settings are read, and writes them
/// back here whenever the orchestrator itself changes one (the CLI's <c>orchestrator settings</c>, <c>/allocate</c>'s master
/// switch, the dashboard's sun/moon switch), so every consumer of <see cref="OrchestratorSettings"/> reads the Vault's value. The
/// row keeps being written as before, as the hooks read it (from SQL Server through pyodbc once configured, M.ORCH-T5096).</para>
/// <para>What stays in the database: the legacy queue maps (reservations, blocks, approvals, priorities, assignees), the API
/// credit ledger, the per-repo and per-ticket maps the CLI edits (<c>--repo-cap</c>, <c>--repo-sessions</c>, <c>--model</c>,
/// <c>orgs repo</c>) and the gateway's teammate list (whose tokens are sealed secrets). None is a secret here: the only key the
/// orchestrator uses is Claude's, from the shared named keys (<see cref="Billing.OrchestratorKeys"/>).</para>
/// </summary>
[SettingsApp(AppId, MindAttic.SideBar.Platform.SideBarNames.Engine, Local = true, Icon = "dashboard",
    Description = "Paces, schedules and hosts the workspace's Claude CLIs: budgets, pacing, allocate, logins, alerts and the team gateway.")]
[UsesCredential("claude", Purpose = "The API billing mode and the API key person: the Claude key CLIs bill when they run on API credits")]
public sealed class OrchestratorVaultSettings
{
    /// <summary>The Vault app id, still the Orchestrator's (M.ORCH-T4940: the Vault has no rename path, and a new id would orphan every
    /// stored setting): the folder under <c>%LOCALAPPDATA%\MindAttic\</c> and the <c>MindAttic:Settings:Orchestrator</c> section.</summary>
    public const string AppId = "Orchestrator";

    // ── Budget ─────────────────────────────────────────────────────────────

    /// <summary>Uncached tokens (input + cache writes + output).</summary>
    [Setting("Tokens per 5-hour block", Group = "Budget", Order = 1,
        Help = "Uncached tokens (input + cache writes + output). Empty uses Claude's own reported limit, else the limits learned from the times you hit the wall.")]
    [SettingRange(1, 1e15)]
    public long? BlockBudget { get; set; }

    /// <summary>Uncached tokens per week; null means no weekly line.</summary>
    [Setting("Tokens per week", Group = "Budget", Order = 2, Help = "Uncached tokens per week. Empty means no weekly line.")]
    [SettingRange(1, 1e15)]
    public long? WeeklyBudget { get; set; }

    /// <summary>When Claude's weekly limit restarts, e.g. "Monday 09:00".</summary>
    [Setting("Week resets (local time)", Group = "Budget", Order = 3,
        Help = "When Claude's weekly limit restarts, e.g. \"Monday 09:00\". Claude's own reported reset comes first; empty uses the reset your last weekly limit hit reported, or a rolling 7 days.")]
    public string? WeeklyReset { get; set; }

    /// <summary>Percent of a budget at which the dashboard warns.</summary>
    [Setting("Warn at (%)", Group = "Budget", Order = 4, Help = "Percent of a budget at which the dashboard warns. Without pacing, the scheduler also stops proposing here.")]
    [SettingRange(1, 100)]
    public int WarnPercent { get; set; } = 80;

    /// <summary>The share of each account's week kept back for your own questions: every CLI on an account stops at 100 minus this of its week (10 stops at 90%).</summary>
    [Setting("Weekly reserve (%)", Group = "Budget", Order = 5,
        Help = "The share of each account's week kept back for your own questions: every CLI on an account stops at 100 minus this of its week (10 stops at 90%).")]
    [SettingRange(0, OrchestratorSettings.MaxWeeklyReservePercent)]
    public int WeeklyReservePercent { get; set; } = OrchestratorSettings.DefaultWeeklyReservePercent;

    /// <summary>No new subagent starts for a login at or past this percent of its 5-hour window or its week (only the week for a login with no 5-hour window), pacing on or off.</summary>
    [Setting("No new subagents past (% used)", Group = "Budget", Order = 5,
        Help = "No new subagent starts for a login at or past this percent of its 5-hour window or its week (only the week for a login with no 5-hour window), pacing on or off. Subagents already running go on.")]
    [SettingRange(1, 100)]
    public int NoNewSubagentsPastPercent { get; set; } = OrchestratorSettings.DefaultNoNewSubagentsPastPercent;

    /// <summary>Minutes a login just picked for a new CLI is held from the next pick, until that CLI's hooks record it.</summary>
    [Setting("Login claim hold (minutes)", Group = "Budget", Order = 5,
        Help = "Minutes a login just picked for a new CLI is held from the next pick, so tabs started back to back don't land on the same account before the first CLI's hooks record it.")]
    [SettingRange(0, OrchestratorSettings.MaxLoginClaimMinutes)]
    public int LoginClaimMinutes { get; set; } = OrchestratorSettings.DefaultLoginClaimMinutes;

    /// <summary>Only with an Admin API key in the Vault keyring (provider "anthropic-admin"): the daemon reads Anthropic's cost report this often, and the API key's spend is Anthropic's own figures up to then instead of the list-price estimate.</summary>
    [Setting("API key: read Anthropic's bill every (minutes)", Group = "Budget", Order = 6,
        Help = "Only with an Admin API key in the Vault keyring (provider \"anthropic-admin\"): the daemon reads Anthropic's cost report this often, and the API key's spend is Anthropic's own figures up to then instead of the list-price estimate. 0 never reads it.")]
    [SettingRange(0, 1440)]
    public double ApiCostReadMinutes { get; set; } = OrchestratorSettings.DefaultApiCostReadMinutes;

    /// <summary>What each Standard Team seat adds to the month's API credit (M.ORCH-T5356).</summary>
    [Setting("Team API credit per Standard seat ($)", Group = "Budget", Order = 7,
        Help = "Each active Standard seat earns this much Team API credit a month (Anthropic: $20). The API key isn't a seat and never counts.")]
    [SettingRange(0, 10000)]
    public double TeamCreditStandardSeatUsd { get; set; } = OrchestratorSettings.DefaultTeamCreditStandardSeatUsd;

    /// <summary>What each Premium Team seat adds to the month's API credit (M.ORCH-T5356).</summary>
    [Setting("Team API credit per Premium seat ($)", Group = "Budget", Order = 8,
        Help = "Each active Premium seat earns this much Team API credit a month (Anthropic: $100).")]
    [SettingRange(0, 10000)]
    public double TeamCreditPremiumSeatUsd { get; set; } = OrchestratorSettings.DefaultTeamCreditPremiumSeatUsd;

    /// <summary>The most the month's pooled Team API credit comes to (M.ORCH-T5356).</summary>
    [Setting("Team API credit cap ($ a month)", Group = "Budget", Order = 9,
        Help = "The pooled Team API credit never comes to more than this a month (Anthropic: $500).")]
    [SettingRange(0, 100000)]
    public double TeamCreditCapUsd { get; set; } = OrchestratorSettings.DefaultTeamCreditCapUsd;

    /// <summary>The day of the month the Team API credit is deposited (M.ORCH-T5356).</summary>
    [Setting("Team API credit deposit day", Group = "Budget", Order = 10,
        Help = "The day of the month (1 to 28) the Team API credit lands in the linked Console org; its spend is counted from then.")]
    [SettingRange(1, 28)]
    public int TeamCreditDepositDay { get; set; } = OrchestratorSettings.DefaultTeamCreditDepositDay;

    /// <summary>The Team's claude.ai usage credits balance (M.ORCH-T5367).</summary>
    [Setting("Usage credits balance ($)", Group = "Budget", Order = 11,
        Help = "The usage credits claude.ai's Team Billing page shows: extra usage Team seats spend past their plan limit (not API credit). No API reads it, so copy it here; it's shown on the Organizations header.")]
    [SettingRange(0, 100000)]
    public double UsageCreditsUsd { get; set; } = OrchestratorSettings.DefaultUsageCreditsUsd;

    /// <summary>When the purchased usage credits expire (M.ORCH-T5367).</summary>
    [Setting("Usage credits expire on", Group = "Budget", Order = 12,
        Help = "The date the purchased usage credits expire, as yyyy-MM-dd (claude.ai's Billing page). Blank shows no expiry.")]
    public string UsageCreditsExpires { get; set; } = OrchestratorSettings.DefaultUsageCreditsExpires;

    // ── Pacing ─────────────────────────────────────────────────────────────

    /// <summary>Caps new sessions so spend lands on the pace target as the 5-hour window resets, instead of hitting the wall.</summary>
    [Setting("Pace to the reset", Group = "Pacing", Order = 1,
        Help = "Caps new sessions so spend lands on the pace target as the 5-hour window resets, instead of hitting the wall. Off marks only the CLIs open right then /pacing off; CLIs opened later are paced, and the stored setting stays on.")]
    public bool Pacing { get; set; } = true;

    /// <summary>How much of each 5-hour limit pacing aims to use by its reset.</summary>
    [Setting("Pace target (%)", Group = "Pacing", Order = 2, Help = "How much of each 5-hour limit pacing aims to use by its reset.")]
    [SettingRange(1, 100)]
    public int PaceTargetPercent { get; set; } = 98;

    /// <summary>A login's 5-hour or weekly use under which no pace guard is considered: no pace holds, no subagent allowance cap, no cool-off.</summary>
    [Setting("Pace guards start at (% used)", Group = "Pacing", Order = 2,
        Help = "A login's 5-hour or weekly use under which no pace guard is considered: no pace holds, no subagent allowance cap, no cool-off. Work runs full speed until either window reaches it; from there the login works single-threaded, starting no new subagents while the running ones finish.")]
    [SettingRange(0, 100)]
    public double PaceGuardStartPercent { get; set; } = OrchestratorSettings.DefaultPaceGuardStartPercent;

    /// <summary>Slash commands whose turns skip every pace gate (no hold, no subagent wait, no stop); their spend still counts.</summary>
    [Setting("Exempt from pacing", Group = "Pacing", Order = 3,
        Help = "Slash commands whose turns skip every pace gate (no hold, no subagent wait, no stop); their spend still counts. Empty exempts none.")]
    public List<string> ExemptCommands { get; set; } = [.. OrchestratorSettings.DefaultExemptCommands];

    /// <summary>Past this age, the local tokens spent since Claude's last 5-hour report are added back in.</summary>
    [Setting("Claude's report counts as fresh for (minutes)", Group = "Pacing", Order = 4,
        Help = "Past this age, the local tokens spent since Claude's last 5-hour report are added back in.")]
    [SettingRange(0, 1440)]
    public int ReportFreshMinutes { get; set; } = 2;

    /// <summary>For a provider other than Claude: its own reported 5-hour use at which dispatching to it holds.</summary>
    [Setting("Other providers hold at (%)", Group = "Pacing", Order = 5,
        Help = "For a provider other than Claude: its own reported 5-hour use at which dispatching to it holds. 0 means never.")]
    [SettingRange(0, 100)]
    public int ProviderCapPercent { get; set; } = 90;

    /// <summary>Pace profiles are locked to linear; kept for when they return: under 1 bends the curve up early, 1 is a straight line.</summary>
    [Setting("Front-loaded curve exponent", Group = "Pacing", Order = 7,
        Help = "Pace profiles are locked to linear; kept for when they return: under 1 bends the curve up early, 1 is a straight line.")]
    [SettingRange(0.1, 1)]
    public double PaceCurveK { get; set; } = 0.55;

    /// <summary>Agent throttling is locked off; kept for when it returns: the longest one tool call would be held.</summary>
    [Setting("Longest agent hold (seconds)", Group = "Pacing", Order = 8,
        Help = "Agent throttling is locked off; kept for when it returns: the longest one tool call would be held.")]
    [SettingRange(0, 3600)]
    public int MaxAgentDelaySeconds { get; set; } = 300;

    /// <summary>The projection at the reset past which running agents are held between tool calls (M.ORCH-T5422).</summary>
    [Setting("Drag ceiling (% at reset)", Group = "Pacing", Order = 9,
        Help = "While a login's 5-hour window is on course past this percent at its reset, running agents wait between tool calls just long enough to land it here, using as much of the window as they may; a window on course under it is never slowed (M.ORCH-T5422). The 5-hour stop still refuses every call once reached.")]
    [SettingRange(1, 100)]
    public double DragCeilingPercent { get; set; } = OrchestratorSettings.DefaultDragCeilingPercent;

    /// <summary>The points of the 5-hour window one more subagent is assumed to spend before the stop can reach it.</summary>
    [Setting("Subagent headroom (% of window)", Group = "Pacing", Order = 10,
        Help = "The points of the 5-hour window one more subagent is assumed to spend before the stop can reach it (M.ORCH-T959): no more subagents start than the room to the stop holds at this many points each.")]
    [SettingRange(0.1, 100)]
    public double HeadroomPerSubagentPercent { get; set; } = OrchestratorSettings.DefaultHeadroomPerSubagentPercent;

    /// <summary>The 5-hour use at which a login winds down: finish what's in hand, start no new ticket, subagent or session (M.ORCH-T5421).</summary>
    [Setting("Wind down at (% of 5-hour window)", Group = "Pacing", Order = 2,
        Help = "The 5-hour use at which a login winds down (M.ORCH-T5421): its CLIs finish what's in hand, commit and end their turns at a clean point, and start no new ticket, subagent or session until the reset. It never passes the login's own stop; a member-set 5-hour cutoff under \"Burst margin applies from stop\" winds down earlier still, \"Subagent headroom\" points under that cutoff, when that comes first.")]
    [SettingRange(0, 100)]
    public double WindDownPercent { get; set; } = OrchestratorSettings.DefaultWindDownPercent;

    /// <summary>The lowest 5-hour stop that gets the burst margin below: the old 96% default (M.ORCH-T1462).</summary>
    [Setting("Burst margin applies from stop (%)", Group = "Pacing", Order = 10,
        Help = "The lowest 5-hour stop that gets the burst margin below (M.ORCH-T1462): the old 96% default. A member-set cutoff under this keeps its own room unchanged.")]
    [SettingRange(0, 100)]
    public double BurstMarginFromPercent { get; set; } = OrchestratorSettings.DefaultBurstMarginFromPercent;

    /// <summary>Extra room past the stop, for a cutoff at or above the burst margin line, so a burst that starts with little room left doesn't overshoot (M.ORCH-T1462/M.ORCH-T1608).</summary>
    [Setting("Burst margin (points past the stop)", Group = "Pacing", Order = 10,
        Help = "Extra room past the stop, for a 5-hour cutoff at or above \"Burst margin applies from stop\", so a burst started with little room left can't overshoot the stop before it's noticed (M.ORCH-T1462/M.ORCH-T1608).")]
    [SettingRange(0, 100)]
    public double StopBurstMarginPercent { get; set; } = OrchestratorSettings.DefaultStopBurstMarginPercent;

    /// <summary>Hours of a login's live weekly burn kept as headroom under its weekly cutoff, where it starts nothing new (M.ORCH-T4542).</summary>
    [Setting("Weekly wind-down (hours of burn)", Group = "Pacing", Order = 10,
        Help = "How many hours of a login's own live weekly burn are kept as headroom under its weekly cutoff (M.ORCH-T4542). Inside it the login starts nothing new (no new subagent, ticket or session) while the work in flight finishes, so the week ends as close to its cutoff as it can without passing it.")]
    [SettingRange(0, 168)]
    public double WeeklyWindDownHours { get; set; } = OrchestratorSettings.DefaultWeeklyWindDownHours;

    /// <summary>The fewest week points kept as wind-down headroom, whatever the live burn says (M.ORCH-T4542).</summary>
    [Setting("Weekly wind-down floor (% of week)", Group = "Pacing", Order = 10,
        Help = "The fewest points of the week kept as wind-down headroom under a login's weekly cutoff, however slow its live burn reads (M.ORCH-T4542).")]
    [SettingRange(0, 100)]
    public double WeeklyWindDownMinPercent { get; set; } = OrchestratorSettings.DefaultWeeklyWindDownMinPercent;

    /// <summary>Last resort: when a login's live 5-hour trend stays past its pace line with new subagents already slowed, abort just enough of its ticket subagents to bend it back under.</summary>
    [Setting("Cool off by aborting subagents", Group = "Pacing", Order = 9,
        Help = "Last resort: when a login's live 5-hour trend stays past its pace line with new subagents already slowed, abort just enough of its ticket subagents to bend it back under.")]
    public bool AgentAbort { get; set; } = true;

    /// <summary>How long the new-start cool-off gets to bend the trend back under before the abort steps in.</summary>
    [Setting("Abort after (minutes past the line)", Group = "Pacing", Order = 10,
        Help = "How long the new-start cool-off gets to bend the trend back under before the abort steps in.")]
    [SettingRange(0, 60)]
    public int AgentAbortAfterMinutes { get; set; } = 3;

    // ── Scheduler ──────────────────────────────────────────────────────────

    /// <summary>The master switch for /allocate: off pauses it in every CLI where it was typed (their marks stay).</summary>
    [Setting("Allocate", Group = "Scheduler", Order = 1,
        Help = "The master switch for /allocate: off pauses it in every CLI where it was typed (their marks stay). /allocate on and off change it too.")]
    public bool Allocate { get; set; } = true;

    /// <summary>Sessions the scheduler fills up to (working + waiting).</summary>
    [Setting("Max concurrent sessions", Group = "Scheduler", Order = 2, Help = "Sessions the scheduler fills up to (working + waiting).")]
    [SettingRange(1, 1000)]
    public int MaxConcurrentSessions { get; set; } = 4;

    /// <summary>Sessions one repo may run at once (orchestrator settings --repo-sessions overrides it per repo).</summary>
    [Setting("Sessions per repo", Group = "Scheduler", Order = 3, Help = "Sessions one repo may run at once (orchestrator settings --repo-sessions overrides it per repo).")]
    [SettingRange(0, 1000)]
    public int MaxSessionsPerRepo { get; set; } = 2;

    /// <summary>The most Claude CLIs orchestrator start opens on one login of its own; 0 is no limit.</summary>
    [Setting("CLIs per login", Group = "Scheduler", Order = 4, Help = "The most Claude CLIs that org start, research, pair and orchestrator start open on one login of its own; 0 is no limit. A login's quota caps its throughput, not its CLI count, and each CLI holds about 1.2 GB of RAM. At the limit, a start that carries a prompt is sent to that login's CLI in the same repo, or its CLI at the workspace root, instead of opening another; --new opens one anyway. A tab you open by hand is never limited.")]
    [SettingRange(0, 100)]
    public int MaxClisPerLogin { get; set; }

    /// <summary>The most subagents running at once across every CLI; under it the pace decides, live.</summary>
    [Setting("Max subagents", Group = "Scheduler", Order = 4,
        Help = "The most subagents running at once across every CLI; under it the pace decides, live. 0 holds every new one.")]
    [SettingRange(0, 1000)]
    public int MaxSubagents { get; set; } = 16;

    /// <summary>The provider dispatched tickets run on: Claude (the default), Codex, Gemini or Kimi.</summary>
    [Setting("Provider for dispatched tickets", Group = "Scheduler", Order = 5)]
    [SettingChoices("Claude", "Codex", "Gemini", "Kimi")]
    public string DefaultProvider { get; set; } = "Claude";

    /// <summary>Where automatic dispatch goes while every Claude login is at its cutoff (M.ORCH-T5632).</summary>
    [Setting("Spillover provider", Group = "Scheduler", Order = 5,
        Help = "While every Claude login is at its cutoff, the daemon starts the next tickets on this provider, as long as its own limits are under \"Other providers hold at (%)\"; back to Claude once a login has room. Off: they wait for Claude.")]
    [SettingChoices(Scheduling.ProviderChoice.Off, Providers.Codex)]
    public string ProviderSpillover { get; set; } = Scheduling.ProviderChoice.Off;

    /// <summary>A CLI whose turn ends asking whether to go on while its repo still has open tickets is told to carry on.</summary>
    [Setting("Keep going", Group = "Scheduler", Order = 6,
        Help = "A CLI whose turn ends asking whether to go on while its repo still has open tickets is told to carry on. Off lets it stop and ask.")]
    public bool KeepGoing { get; set; } = true;

    /// <summary>Whether a new CLI starts with pacing on (M.ORCH-T5772).</summary>
    [Setting("New CLIs are paced", Group = "Scheduler", Order = 6,
        Help = "Whether a new CLI starts with pacing on. Off (the default): it starts as if /pacing off was typed, and /pacing on turns it on. The stops at its login's cutoffs hold either way.")]
    public bool NewClisPaced { get; set; }

    /// <summary>Whether an /allocate CLI whose repos ran dry is handed another repo's approved tickets.</summary>
    [Setting("Switch repos when dry", Group = "Scheduler", Order = 6,
        Help = "A CLI with /allocate on whose own repos have nothing approved left for it is handed another repo's approved tickets instead of going idle, one repo at a time and its own first. Off keeps it to its own repos.")]
    public bool AllocateSwitchRepos { get; set; } = true;

    /// <summary>Once the window a CLI stopped for has reset, it's told to carry on.</summary>
    [Setting("Resume after a reset", Group = "Scheduler", Order = 7,
        Help = "Once the window a CLI stopped for has reset, it's told to carry on. Off only alerts you that it's waiting.")]
    public bool ResumeAfterReset { get; set; } = true;

    /// <summary>Local-time windows when allocate pauses, like 22:00-07:00.</summary>
    [Setting("Quiet hours", Group = "Scheduler", Order = 8, Help = "Local-time windows when allocate pauses, like 22:00-07:00. Manual starts still work.")]
    public List<string> QuietHours { get; set; } = [];

    /// <summary>Repos /allocate never starts agents in, even when named or their CLI is open.</summary>
    [Setting("Repos allocate skips", Group = "Scheduler", Order = 9, Help = "Repos /allocate never starts agents in, even when named or their CLI is open.")]
    public List<string> AllocateSkip { get; set; } = [];

    /// <summary>Minutes since a repo's own CLI last ended a turn that it still counts as worked by hand.</summary>
    [Setting("Worked by hand for (minutes)", Group = "Scheduler", Order = 10,
        Help = "Minutes since a repo's own CLI last ended a turn that it still counts as worked by hand. 0 counts only a CLI that's mid-turn.")]
    [SettingRange(0, 1440)]
    public int AllocateHandMinutes { get; set; } = 15;

    /// <summary>Hours with no activity where a ticket was dispatched before it goes back in the queue.</summary>
    [Setting("Stale after (hours)", Group = "Scheduler", Order = 11,
        Help = "Hours with no activity where a ticket was dispatched before it goes back in the queue. 0 keeps it until the ticket closes.")]
    [SettingRange(0, 100000)]
    public int StaleAfterHours { get; set; } = 12;

    /// <summary>Hours a ticket a CLI claimed and released itself is held back from that CLI, unless the ticket changes first.</summary>
    [Setting("Released ticket hold (hours)", Group = "Scheduler", Order = 11,
        Help = "Hours a ticket a CLI claimed and released itself is not handed to that same CLI again, unless the ticket changes first. Other CLIs still get it. 0 hands it straight back.")]
    [SettingRange(0, 8760)]
    public int ReleasedHoldHours { get; set; } = OrchestratorSettings.DefaultReleasedHoldHours;

    /// <summary>Dispatch follows the build waterfall: a ticket in an earlier build wave goes ahead of one in a later wave.</summary>
    [Setting("Build waves first", Group = "Scheduler", Order = 117,
        Help = "Dispatch follows the build waterfall: below an explicit priority and the milestone tier, a ticket whose open prerequisites are fewer levels deep (its build wave) goes ahead of graph weight and recency. Off leaves graph weight and newest-first to order them.")]
    public bool WaveOrder { get; set; } = true;

    /// <summary>Seconds the keyboard holder of a shared CLI must be idle before another viewer's keys take it (M.ORCH-T2558).</summary>
    [Setting("Keyboard handoff (seconds)", Group = "Gateway", Order = 90,
        Help = "When several machines view one CLI, the last to type holds its keyboard. Another viewer's keys are dropped until the holder has been idle this many seconds; then they take it. Take keyboard takes it at once. Applies to CLIs started after the change.")]
    [SettingRange(0, 3600)]
    public int InputHandoffSeconds { get; set; } = Term.TermProtocol.DefaultInputHandoffSeconds;

    /// <summary>Minutes a mesh claim's lease lasts (M.ORCH-T2565); the claimant's daemon renews it every third of that.</summary>
    [Setting("Mesh claim lease (minutes)", Group = "Scheduler", Order = 11,
        Help = "Minutes a ticket claim in the shared mesh database lasts before it must be renewed. The claiming machine's daemon renews it every third of this.")]
    [SettingRange(1, 1440)]
    public int ClaimLeaseMinutes { get; set; } = 10;

    /// <summary>Minutes past a lapsed mesh lease before its ticket can be claimed again (M.ORCH-T2565).</summary>
    [Setting("Mesh orphan grace (minutes)", Group = "Scheduler", Order = 11,
        Help = "Minutes after a machine stops renewing a claim (asleep, offline) before another machine may take the ticket. Also counted from when the shared database comes back after an outage.")]
    [SettingRange(0, 10080)]
    public int ClaimOrphanGraceMinutes { get; set; } = 30;

    /// <summary>Seconds a claim waits for its subagent while admission holds before it's released to a peer (M.ORCH-T3140).</summary>
    [Setting("Held claim start grace (seconds)", Group = "Scheduler", Order = 11,
        Help = "While this machine's memory admission holds, a ticket it claimed whose subagent hasn't started within this many seconds is released (its local claim and its mesh lease) so a machine with headroom takes it. A claim whose subagent started is never released this way. 0 never releases.")]
    [SettingRange(0, 86400)]
    public int ClaimStartGraceSeconds { get; set; } = 300;

    /// <summary>Seconds the daemon's background mesh pass waits to reach the shared database (M.ORCH-T2581).</summary>
    [Setting("Mesh connect timeout (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds the daemon's background lease pass waits to reach the shared mesh database before calling it unreachable. The pass runs off the daemon's tick, so an unreachable database never stalls the tick.")]
    [SettingRange(1, 120)]
    public int MeshConnectTimeoutSeconds { get; set; } = 5;

    /// <summary>Minutes the shared mesh database stays unreachable before the daemon alerts and texts the owner (M.ORCH-T2625).</summary>
    [Setting("Mesh server down alert (minutes)", Group = "Scheduler", Order = 11,
        Help = "Minutes the shared mesh database must stay unreachable before the daemon raises an urgent alert and texts the Psst alert number, once per outage. Shorter outages only show the dashboard banner.")]
    [SettingRange(1, 1440)]
    public int MeshServerDownAlertMinutes { get; set; } = 10;

    /// <summary>Minutes a mesh claim's CLI may show no progress before its lease stops being renewed (M.ORCH-T2633).</summary>
    [Setting("Mesh lease progress window (minutes)", Group = "Scheduler", Order = 11,
        Help = "Minutes the CLI working a mesh-claimed ticket may show no progress (transcript output, hook or tool events, a commit naming the ticket) before its daemon stops renewing the lease and reports it stalled. A CLI that only thinks quietly for a while keeps its claim; 0 renews regardless.")]
    [SettingRange(0, 1440)]
    public int MeshLeaseProgressMinutes { get; set; } = 45;

    /// <summary>Hours after which a mesh claim's lease is no longer renewed, progress or not (M.ORCH-T2633).</summary>
    [Setting("Mesh max lease age (hours)", Group = "Scheduler", Order = 11,
        Help = "Hours after a ticket's work started that its mesh lease is no longer renewed, even while its CLI shows progress, so no claim is held forever. 0 sets no cap.")]
    [SettingRange(0, 168)]
    public int MeshMaxLeaseHours { get; set; } = 12;

    /// <summary>Seconds <c>orchestrator mesh serve</c> waits for the gateway to come up on its Tailscale address (M.ORCH-T2588).</summary>
    [Setting("Mesh serve wait (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds orchestrator mesh serve waits for the daemon to start the gateway on this machine's Tailscale address before it records the gateway's URL and certificate pin in the mesh.")]
    [SettingRange(5, 600)]
    public int MeshServeWaitSeconds { get; set; } = 60;

    /// <summary>Seconds <c>orchestrator node invite</c> waits for the invited PC's sshd to answer on port 22 (M.ORCH-T2732).</summary>
    [Setting("Mesh invite wait (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds orchestrator node invite waits, after sending the Allow files, for the owner to double-click them on the new PC and its sshd to answer on port 22 over Tailscale.")]
    [SettingRange(10, 3600)]
    public int MeshInviteWaitSeconds { get; set; } = 600;

    /// <summary>How many nodes <c>orchestrator mesh deploy</c> updates at once (M.ORCH-T2739).</summary>
    [Setting("Mesh deploy parallel (nodes)", Group = "Scheduler", Order = 11,
        Help = "How many other mesh nodes orchestrator mesh deploy updates at the same time; the rest wait for a free slot.")]
    [SettingRange(1, 32)]
    public int MeshDeployParallel { get; set; } = 4;

    /// <summary>Minutes <c>orchestrator mesh deploy</c> gives one node's update before it stops it and reports it failed (M.ORCH-T2739).</summary>
    [Setting("Mesh deploy timeout (minutes)", Group = "Scheduler", Order = 11,
        Help = "Minutes orchestrator mesh deploy gives one node's update (fetch, build and redeploy there) before it stops waiting and reports that node failed.")]
    [SettingRange(5, 240)]
    public int MeshDeployTimeoutMinutes { get; set; } = 30;

    /// <summary>Days a node certificate an issuer signs at enrolment lasts (M.ORCH-T3695); renewed at two thirds of it.</summary>
    [Setting("Mesh node certificate (days)", Group = "Scheduler", Order = 11,
        Help = "Days the certificate a mesh issuer signs for a newly joined machine lasts. The machine renews it on the same key once two thirds of it has passed; one off longer than this joins again with a code.")]
    [SettingRange(7, 365)]
    public int MeshNodeCertDays { get; set; } = 90;

    /// <summary>Minutes a join code from <c>orchestrator mesh invite</c> stays valid, which also bounds its approval prompt (M.ORCH-T3695).</summary>
    [Setting("Mesh join code (minutes)", Group = "Scheduler", Order = 11,
        Help = "Minutes the one-time code orchestrator mesh invite shows stays valid. A join it starts that no one approves in that time is refused.")]
    [SettingRange(2, 60)]
    public int MeshJoinCodeMinutes { get; set; } = 15;

    /// <summary>Wrong join-code tries after which every live join code is burned (M.ORCH-T3695).</summary>
    [Setting("Mesh join code tries", Group = "Scheduler", Order = 11,
        Help = "Wrong join codes this machine accepts before it burns every code it has live, so guessing one is hopeless; issue a new code afterwards.")]
    [SettingRange(1, 20)]
    public int MeshJoinCodeAttempts { get; set; } = 5;

    /// <summary>Minutes a client pairing code from <c>orchestrator mesh client pair</c> stays valid (M.ORCH-T3912).</summary>
    [Setting("Client pairing code (minutes)", Group = "Scheduler", Order = 11,
        Help = "Minutes the one-time code orchestrator mesh client pair shows stays valid for pairing a phone or browser. An unused code expires after it.")]
    [SettingRange(2, 60)]
    public int ClientPairCodeMinutes { get; set; } = 10;

    /// <summary>Wrong pairing-code tries after which every live client pairing code is burned (M.ORCH-T3912).</summary>
    [Setting("Client pairing code tries", Group = "Scheduler", Order = 11,
        Help = "Wrong pairing codes this machine accepts before it burns every pairing code it has live; make a new code afterwards.")]
    [SettingRange(1, 20)]
    public int ClientPairCodeAttempts { get; set; } = 5;

    /// <summary>Hours a node's old key stays valid after <c>orchestrator mesh rotate-key</c>, so open links drain (M.ORCH-T3696).</summary>
    [Setting("Mesh key rotation grace (hours)", Group = "Scheduler", Order = 11,
        Help = "Hours a machine's old mesh key is still accepted after it rotates to a new one, so links open on the old key can finish; after that the old key is refused like a revoked one.")]
    [SettingRange(1, 168)]
    public int MeshRotateGraceHours { get; set; } = 24;

    /// <summary>How many previous Orchestrator builds run.ps1 keeps under <c>&lt;install&gt;\Previous</c> (M.ORCH-T2757).</summary>
    [Setting("Keep previous builds", Group = "Scheduler", Order = 11,
        Help = "How many earlier Orchestrator builds (dashboard, daemon and CLI) a deploy keeps on disk under the install's Previous folder, newest first, so one can be put back by hand. Older ones are removed after a successful deploy.")]
    [SettingRange(0, 20)]
    public int KeepPreviousBuilds { get; set; } = 2;

    /// <summary>Characters in the random password <c>orchestrator mesh db grant</c> makes for a peer's login (M.ORCH-T2718).</summary>
    [Setting("Mesh database credential (characters)", Group = "Scheduler", Order = 11,
        Help = "Length of the random password orchestrator mesh db grant makes for a peer's SQL login on a database this machine hosts. It is never shown; the peer keeps it sealed.")]
    [SettingRange(32, 128)]
    public int MeshDbCredentialChars { get; set; } = 40;

    /// <summary>Minutes a join nonce on <c>mesh_members</c> stays good for a peer's <c>/mesh/join</c> (M.ORCH-T2589).</summary>
    [Setting("Mesh join nonce (minutes)", Group = "Scheduler", Order = 11,
        Help = "Minutes the join nonce a machine writes on its own mesh_members row stays good: a peer admits it only with that nonce, written no longer ago than this.")]
    [SettingRange(1, 1440)]
    public int MeshJoinNonceMinutes { get; set; } = 10;

    /// <summary>Minutes a mesh peer's previous key keeps working after the gateway admits it again (M.ORCH-T2849).</summary>
    [Setting("Mesh peer key grace (minutes)", Group = "Scheduler", Order = 11,
        Help = "Minutes a peer's previous key keeps working after its gateway admits it again, so clients still holding the old key re-read the new one instead of being locked out.")]
    [SettingRange(0, 1440)]
    public int MeshPeerKeyGraceMinutes { get; set; } = 15;

    /// <summary>Seconds of clock skew, or of a jump in it, that make <see cref="Mesh.MeshClock"/> alert (M.ORCH-T2638).</summary>
    [Setting("Mesh clock offset alert (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds this machine's clock may differ from the shared database's clock, or the difference may jump between two checks (a clock step), before the daemon warns. Mesh leases, nonces and staleness all run on the database clock; keep the server's mesh-clock-check limit the same.")]
    [SettingRange(1, 3600)]
    public int MeshClockOffsetAlertSeconds { get; set; } = 5;

    /// <summary>Milliseconds a database connection may take to open before <c>orchestrator mesh doctor</c> calls it slow (M.ORCH-T2709).</summary>
    [Setting("Mesh doctor slow connect (ms)", Group = "Scheduler", Order = 11,
        Help = "Milliseconds opening the mesh or Tickets database may take before orchestrator mesh doctor warns that it is slow (a relayed tailnet path or a busy server).")]
    [SettingRange(50, 60000)]
    public int MeshDoctorSlowConnectMilliseconds { get; set; } = 1500;

    /// <summary>Minutes between the daemon's own runs of the mesh doctor; 0 turns it off (M.ORCH-T2710).</summary>
    [Setting("Mesh doctor interval (minutes)", Group = "Scheduler", Order = 11,
        Help = "Minutes between the daemon's own runs of orchestrator mesh doctor on a mesh machine; each warning or failure it finds shows in the dashboard's warnings with its fix. 0 turns it off (mesh doctor on demand still works).")]
    [SettingRange(0, 1440)]
    public int MeshDoctorIntervalMinutes { get; set; } = 10;

    /// <summary>Seconds <c>orchestrator mesh join</c> waits for each peer's <c>/mesh/join</c> to answer (M.ORCH-T2590).</summary>
    [Setting("Mesh join timeout (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds a machine joining the mesh waits for each peer's gateway to admit it (the peer checks Tailscale and the shared database first).")]
    [SettingRange(5, 300)]
    public int MeshJoinTimeoutSeconds { get; set; } = 30;

    /// <summary>Seconds each check of <c>orchestrator release smoke</c> gets before it fails (M.ORCH-T2756).</summary>
    [Setting("Release smoke timeout (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds each check of orchestrator release smoke gets (dashboard window, daemon, gateway, a hosted CLI's reply, a ticket note read back) before it fails.")]
    [SettingRange(5, 600)]
    public int ReleaseSmokeTimeoutSeconds { get; set; } = 90;

    /// <summary>Seconds <c>orchestrator mesh handshake</c> keeps trying a node before it fails (M.ORCH-T2755).</summary>
    [Setting("Mesh handshake timeout (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds orchestrator mesh handshake keeps checking a node (daemon heartbeat, gateway, mesh doctor, its build's commit) before it fails naming the first check still failing. 0 checks once.")]
    [SettingRange(0, 1800)]
    public int MeshHandshakeTimeoutSeconds { get; set; } = 180;

    /// <summary>Seconds each step of <c>orchestrator mesh mirror-check</c> gets before it fails (M.ORCH-T2783).</summary>
    [Setting("Mirror check step timeout (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds each step of orchestrator mesh mirror-check gets (start the probe session, attach a viewer, see the typed nonce, a fresh attach's replay, the Typing frame, end the probe) before it fails naming that step.")]
    [SettingRange(1, 600)]
    public int MirrorCheckTimeoutSeconds { get; set; } = 30;

    /// <summary>The most milliseconds a mirror check's typed nonce may take to echo back to the viewer that typed it (M.ORCH-T2783).</summary>
    [Setting("Mirror check echo limit (ms)", Group = "Scheduler", Order = 11,
        Help = "The most milliseconds orchestrator mesh mirror-check lets the nonce typed through one gateway viewer take to echo back to it; slower fails the echo step.")]
    [SettingRange(1, 60000)]
    public int MirrorEchoMaxMs { get; set; } = 2000;

    /// <summary>Seconds a request for the dashboard's own capture waits for it (M.ORCH-T2792).</summary>
    [Setting("Mesh capture timeout (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds orchestrator mesh capture and mesh compare (and a mesh peer asking this machine's gateway for its dashboard) wait for the running dashboard to capture its own window before giving up.")]
    [SettingRange(1, 600)]
    public int MeshCaptureTimeoutSeconds { get; set; } = 30;

    /// <summary>Seconds a mesh store cutover may take (M.ORCH-T3299).</summary>
    [Setting("Mesh store cutover timeout (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds orchestrator mesh store-cutover waits for the peer to move its store to mindattic-01 (db cutover there), which is also how long the peer's gateway lets the cutover run there; the migrate can take minutes.")]
    [SettingRange(60, 7200)]
    public int MeshStoreCutoverTimeoutSeconds { get; set; } = 900;

    /// <summary>Times a mesh claim whose answer was lost is sent again under its request ID (M.ORCH-T2637).</summary>
    [Setting("Mesh claim retries", Group = "Scheduler", Order = 11,
        Help = "Times a ticket claim is sent again when the shared database's answer was lost after the request went out (a timeout). The retry carries the same request ID, so a claim that did land keeps its generation.")]
    [SettingRange(0, 10)]
    public int MeshClaimRetries { get; set; } = 2;

    [Setting("Mesh peer stale (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds after its last heartbeat a mesh machine counts as lost: every dashboard greys its tiles and labels them unreachable since then, and a newer protocol it spoke no longer counts as the mesh's.")]
    [SettingRange(60, 86400)]
    public int MeshPeerStaleSeconds { get; set; } = 600;

    [Setting("Mesh pair check (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds between the daemon's looks at the mesh's members for a new machine to pair with, as orchestrator mesh join does.")]
    [SettingRange(30, 86400)]
    public int MeshPairCheckSeconds { get; set; } = 300;

    [Setting("Mesh pair yield (seconds)", Group = "Scheduler", Order = 11,
        Help = "Of two unpaired machines only the one whose name sorts lower starts pairing; the other waits this long for it, then pairs itself.")]
    [SettingRange(60, 86400)]
    public int MeshPairYieldSeconds { get; set; } = 900;

    [Setting("Mesh re-pair (minutes)", Group = "Scheduler", Order = 11,
        Help = "When a peer refuses this machine's peer key (it was paired again, or its key replaced), the daemon pairs with it again on its own, at most once this often per peer.")]
    [SettingRange(1, 1440)]
    public int MeshRepairMinutes { get; set; } = 30;

    /// <summary>Seconds a machine's published burn counts toward the cluster pace (M.ORCH-T2571).</summary>
    [Setting("Mesh pace stale (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds a machine's published meter reading, burn and subagents count toward a login's cluster pace. A machine quiet for longer stops counting; this machine paces alone, more cautiously, while its own read of the shared database is older than this.")]
    [SettingRange(10, 3600)]
    public int MeshPaceStaleSeconds { get; set; } = 120;

    /// <summary>The fewest points below each cutoff a machine stops new work at while it can't read the cluster's burn (M.ORCH-T2571, M.ORCH-T2636).</summary>
    [Setting("Mesh offline pace margin, least (%)", Group = "Scheduler", Order = 11,
        Help = "While the shared mesh database can't be read, each login is paced locally with its allowance divided by the machines last seen running it, and new work stops short of its 5-hour and weekly cutoffs by a margin worked out from what the login's machines can spend before the next reading: their peak burn this window times the stale time plus the meter's reading interval. The margin is never less than this many points.")]
    [SettingRange(0, 50)]
    public int MeshOfflinePaceMarginPercent { get; set; } = 3;

    /// <summary>The most points below each cutoff the derived offline margin stops new work at (M.ORCH-T2636).</summary>
    [Setting("Mesh offline pace margin, most (%)", Group = "Scheduler", Order = 11,
        Help = "The derived offline pacing margin is never more than this many points below each cutoff. A login whose window limit isn't known yet, while it spends, stops this far short.")]
    [SettingRange(0, 50)]
    public int MeshOfflinePaceMarginMaxPercent { get; set; } = 15;

    /// <summary>Days of pulled shared database backups <c>tools\mesh-backup-pull.ps1</c> keeps (M.ORCH-T2594).</summary>
    [Setting("Mesh backups kept (days)", Group = "Scheduler", Order = 11,
        Help = "Days the nightly pull of the shared Tickets and Mesh database backups (tools\\mesh-backup-pull.ps1) keeps on this machine; older .bak files are deleted after each pull.")]
    [SettingRange(1, 365)]
    public int MeshBackupKeepDays { get; set; } = 14;

    /// <summary>Seconds each ssh call of <c>tools\mesh-backup-pull.ps1</c> may take before it is killed and the run fails (M.ORCH-T2882).</summary>
    [Setting("Mesh backup ssh timeout (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds each ssh call of the mesh backup pull (tools\\mesh-backup-pull.ps1) may take; a call still running after this is killed and the pull fails instead of hanging.")]
    [SettingRange(30, 86400)]
    public int MeshBackupSshTimeoutSeconds { get; set; } = 1800;

    /// <summary>Where <c>tools\mesh-backup-log.ps1</c> writes the shared databases' backups on a Windows host (M.ORCH-T2720).</summary>
    [Setting("Mesh host backup folder", Group = "Scheduler", Order = 11,
        Help = "When the shared Tickets and Mesh databases live on this Windows machine, the folder tools\\mesh-backup-log.ps1 writes their log backups and nightly full backups to. Put it on another physical disk than SQL Server's data files. Empty uses Backup\\MindAttic\\mesh-host under the Temp folder.")]
    public string MeshHostBackupFolder { get; set; } = "";

    [Setting("Mesh backup connect timeout (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds one attempt of the shared databases' backup (tools\\mesh-backup-log.ps1) to connect to the local SQL Server may take.")]
    [SettingRange(5, 600)]
    public int MeshBackupConnectTimeoutSeconds { get; set; } = 60;

    [Setting("Mesh backup connect attempts", Group = "Scheduler", Order = 11,
        Help = "Times the shared databases' backup tries to connect before it gives up, so a busy machine doesn't cost the night's full backup.")]
    [SettingRange(1, 20)]
    public int MeshBackupConnectAttempts { get; set; } = 4;

    [Setting("Mesh backup connect retry (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds the shared databases' backup waits between two attempts to connect.")]
    [SettingRange(1, 600)]
    public int MeshBackupConnectRetrySeconds { get; set; } = 30;

    [Setting("Mesh backup command timeout (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds one SQL command of the shared databases' backup, a backup or its check, may take before it is stopped.")]
    [SettingRange(60, 86400)]
    public int MeshBackupCommandTimeoutSeconds { get; set; } = 1800;

    [Setting("Mesh backup copy timeout (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds one backup run may spend sending files to one mesh member; the rest goes on the next run.")]
    [SettingRange(30, 86400)]
    public int MeshBackupPushTimeoutSeconds { get; set; } = 900;

    [Setting("Mesh backup check (minutes)", Group = "Scheduler", Order = 11,
        Help = "Minutes between the daemon's looks at the shared databases' backups, on the machine that holds them.")]
    [SettingRange(1, 1440)]
    public int MeshBackupCheckMinutes { get; set; } = 15;

    [Setting("Mesh full backup alert (hours)", Group = "Scheduler", Order = 11,
        Help = "You are told when the newest full backup of a shared database is older than this or missing.")]
    [SettingRange(1, 720)]
    public int MeshBackupFullAlertHours { get; set; } = 30;

    [Setting("Mesh log backup alert (minutes)", Group = "Scheduler", Order = 11,
        Help = "You are told when the newest log backup of a shared database is older than this or missing. Keep it above the log backup interval.")]
    [SettingRange(5, 10080)]
    public int MeshBackupLogAlertMinutes { get; set; } = 60;

    [Setting("Mesh backup copy alert (hours)", Group = "Scheduler", Order = 11,
        Help = "You are told when backup copies to a mesh member have kept failing this long.")]
    [SettingRange(1, 720)]
    public int MeshBackupCopyAlertHours { get; set; } = 6;

    [Setting("Mesh backup alert repeat (hours)", Group = "Scheduler", Order = 11,
        Help = "Hours before a backup problem that is still there is said again.")]
    [SettingRange(1, 720)]
    public int MeshBackupAlertRepeatHours { get; set; } = 24;

    /// <summary>The folder on mindattic-01 that <c>orchestrator db host-store</c> puts a node store's files in (M.ORCH-T3220).</summary>
    [Setting("Orchestrator remote data path", Group = "Scheduler", Order = 11,
        Help = "The folder on mindattic-01 where orchestrator db host-store puts a node's MindAttic.Orchestrator.<machine> data and log files. An absolute Linux path of letters, digits, / . _ and -.")]
    public string OrchestratorRemoteDataPath { get; set; } = OrchestratorSettings.DefaultOrchestratorRemoteDataPath;

    /// <summary>Seconds each attempt to reach this node's SQL Server store waits (M.ORCH-T3222).</summary>
    [Setting("Orchestrator SQL connect timeout (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds each attempt to reach this machine's orchestrator store on SQL Server (mindattic-01 over the WAN) waits before it fails. With the retries below, an unreachable server fails within this times one plus the retries, logged once per outage.")]
    [SettingRange(1, 300)]
    public int OrchestratorSqlConnectTimeoutSeconds { get; set; } = OrchestratorSettings.DefaultOrchestratorSqlConnectTimeoutSeconds;

    /// <summary>Times opening this node's SQL Server store is tried again after a transient error (M.ORCH-T3222).</summary>
    [Setting("Orchestrator SQL retries", Group = "Scheduler", Order = 11,
        Help = "Times opening this machine's orchestrator store on SQL Server is tried again after a transient error (a dropped or timed-out connection), a second apart. 0 tries once.")]
    [SettingRange(0, 10)]
    public int OrchestratorSqlRetries { get; set; } = 2;

    /// <summary>Mesh nodes' presence colours the owner pinned (M.ORCH-T2957).</summary>
    [Setting("Mesh node colours", Group = "Scheduler", Order = 11,
        Help = "Each mesh node's colour on every dashboard (its sidebar swatch, and where it is looking), as machine=#RRGGBB entries split by semicolons, e.g. SnowCrash=#4FC3F7; Omni=#FFB74D. A node not named takes a default worked out from its name, distinct from the other nodes'.")]
    public string MeshNodeColours { get; set; } = "";

    /// <summary>Seconds between the dashboard's reads of the shared mesh database for its machine x login grid (M.ORCH-T2593).</summary>
    [Setting("Mesh dashboard read (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds between the dashboard's reads of the shared mesh database: which logins are signed in on which machine, and whether the database answers at all. Each read runs off the UI thread. The SideBar poll setting applies instead when it is longer.")]
    [SettingRange(5, 3600)]
    public int MeshDashboardReadSeconds { get; set; } = 30;

    /// <summary>Seconds between the dashboard's reads of each roster member's stored email-account credential state for the users
    /// slice (M.ORCH-T4025); never the password.</summary>
    [Setting("Users credential read (seconds)", Group = "Dashboard", Order = 94,
        Help = "Seconds between the dashboard's reads of whether each roster member has an email-account credential saved, for Settings > Users in the Electron dashboard. Only whether one is saved is read into the dashboard, never the password.")]
    [SettingRange(5, 3600)]
    public int UsersCredentialReadSeconds { get; set; } = 60;

    /// <summary>Seconds between the daemon's publishes of this machine's live CLIs to the shared <c>mesh_agents</c> directory (M.ORCH-T2716).</summary>
    [Setting("Mesh agent directory publish (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds between the daemon's publishes of this machine's running CLIs (agent id, session, folder, login) to the shared mesh database's agent directory, which other machines use to address mail and work to them. Rows of CLIs that ended are removed on the same pass.")]
    [SettingRange(5, 3600)]
    public int MeshAgentPublishSeconds { get; set; } = 30;

    /// <summary>Seconds between the daemon's reads of each core app's <c>.publish.json</c> for <c>mesh_builds</c> (M.ORCH-T2737).</summary>
    [Setting("Mesh build report (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds between the daemon's reads of each core app's .publish.json in this machine's Release folder. When an app's commit, dirty flag or publish time changed, it is written to the shared mesh database's build table, which orchestrator mesh versions and the catch-up read.")]
    [SettingRange(5, 3600)]
    public int MeshBuildReportSeconds { get; set; } = 60;

    /// <summary>Seconds between the daemon's measurements of this machine's resources for <c>mesh_resources</c> (M.ORCH-T2771).</summary>
    [Setting("Mesh resource report (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds between the daemon's measurements of this machine's RAM, CPU load and physical volumes (a drive letter mapped onto a folder counts as part of the volume it lives on), written to the shared mesh database's resources table so every dashboard shows this machine's own figures.")]
    [SettingRange(5, 3600)]
    public int MeshResourcePublishSeconds { get; set; } = 30;

    /// <summary>Whether this node announces itself to, and listens for, mesh nodes on its local network (M.ORCH-T3699).</summary>
    [Setting("Find mesh nodes on the LAN", Group = "Scheduler", Order = 11,
        Help = "This machine announces itself on its local network with a signed multicast message and listens for the other mesh machines' announcements, so machines on the same network link directly without the rendezvous. An announcement is only a hint: every link is still checked by its mesh certificate. Off sends and listens to nothing.")]
    public bool MeshLanDiscovery { get; set; } = true;

    /// <summary>Seconds between this node's signed LAN announcements (M.ORCH-T3699).</summary>
    [Setting("LAN announcement (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds between this machine's signed announcements on its local network, when finding mesh nodes on the LAN is on.")]
    [SettingRange(1, 3600)]
    public int MeshLanAnnounceSeconds { get; set; } = 5;

    /// <summary>KB of credit each stream of a mesh link's WebSocket carrier grants its sender (M.ORCH-T3702).</summary>
    [Setting("Mesh channel window (KB)", Group = "Scheduler", Order = 11,
        Help = "How much one channel on a link to another mesh machine may send before the other side has read it, in KB. Each channel waits on its own reader, so a slow one never holds up the others.")]
    [SettingRange(16, 16384)]
    public int MeshChannelWindowKb { get; set; } = 256;

    /// <summary>Largest message, in KB, a mesh link channel carries (M.ORCH-T3702).</summary>
    [Setting("Mesh channel largest message (KB)", Group = "Scheduler", Order = 11,
        Help = "The largest single message a channel to another mesh machine carries, in KB; a bigger one closes the channel. File transfers send 1 MB chunks, so keep it above 1024.")]
    [SettingRange(64, 65536)]
    public int MeshChannelMessageKb { get; set; } = 2048;

    /// <summary>Seconds a mesh link channel's open and its answer may take (M.ORCH-T3702).</summary>
    [Setting("Mesh channel open (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds another mesh machine has to say what a new channel is for, and this machine to hear whether it was accepted, before the channel is dropped.")]
    [SettingRange(1, 120)]
    public int MeshChannelOpenSeconds { get; set; } = 10;

    /// <summary>Channels a mesh peer may hold open on one link at once (M.ORCH-T3702).</summary>
    [Setting("Mesh channels per link", Group = "Scheduler", Order = 11,
        Help = "How many channels (terminals, chats, file transfers and the like) another mesh machine may have open on its link to this one at once; more are refused until one ends.")]
    [SettingRange(4, 4096)]
    public int MeshChannelsPerLink { get; set; } = 256;

    /// <summary>This machine's mesh data path, <c>sql</c> or <c>hub</c> (M.ORCH-T5165, docs/contracts/HUB_STORE.md).</summary>
    [Setting("Mesh store access", Group = "Scheduler", Order = 11,
        Help = "How this machine reads and writes the shared mesh data: sql (the default) on the shared database itself; hub through the Gateway of the machine the mesh hub setting names, over the mesh link, with no database login here. The hub itself always uses sql. Takes effect when the Gateway restarts.")]
    [SettingChoices(Mesh.MeshHubOptions.Sql, Mesh.MeshHubOptions.Hub)]
    public string MeshStoreAccess { get; set; } = Mesh.MeshHubOptions.Sql;

    /// <summary>The hub's roster machine name (M.ORCH-T5165); empty names no hub.</summary>
    [Setting("Mesh hub machine", Group = "Scheduler", Order = 11,
        Help = "The mesh machine, by its roster name, whose Gateway serves the shared data to machines with mesh store access set to hub. Empty names none. Set it on the hub and on every machine that goes through it.")]
    public string MeshHubMachine { get; set; } = "";

    /// <summary>KB one hub store call's params may take (M.ORCH-T5165).</summary>
    [Setting("Mesh hub largest request (KB)", Group = "Scheduler", Order = 11,
        Help = "The most one call to the mesh hub may carry, in KB; a bigger one is refused before any database work. Never more than the mesh channel's largest message, whatever is set here.")]
    [SettingRange(16, 65536)]
    public int MeshHubMaxRequestKb { get; set; } = 256;

    /// <summary>Rows in one hub store batch (M.ORCH-T5165).</summary>
    [Setting("Mesh hub batch (rows)", Group = "Scheduler", Order = 11,
        Help = "The most rows one batch sent to the mesh hub may hold.")]
    [SettingRange(1, 5000)]
    public int MeshHubMaxBatchRows { get; set; } = 500;

    /// <summary>Hub store calls per caller node per minute (M.ORCH-T5165).</summary>
    [Setting("Mesh hub calls per minute", Group = "Scheduler", Order = 11,
        Help = "How many calls a minute the mesh hub takes from each other machine; over it a call is told to wait and try again.")]
    [SettingRange(10, 10000)]
    public int MeshHubCallsPerMinute { get; set; } = 600;

    /// <summary>Seconds one hub store answer may take (M.ORCH-T5165).</summary>
    [Setting("Mesh hub answer (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds a machine waits for the mesh hub to answer one call before it takes the hub as down, and the time the hub's database gets for it.")]
    [SettingRange(2, 120)]
    public int MeshHubCallTimeoutSeconds { get; set; } = 15;

    /// <summary>Minutes a hub store request id's answer is kept (M.ORCH-T5165).</summary>
    [Setting("Mesh hub request memory (minutes)", Group = "Scheduler", Order = 11,
        Help = "Minutes the mesh hub remembers a write it answered, so the same write sent again gets the same answer and is not done twice.")]
    [SettingRange(5, 1440)]
    public int MeshHubRequestKeepMinutes { get; set; } = 60;

    /// <summary>KB of each chunk a mesh file transfer sends, each SHA-256 checked (M.ORCH-T3703).</summary>
    [Setting("Mesh file chunk (KB)", Group = "Scheduler", Order = 11,
        Help = "The size of each piece a file or build is sent to another mesh machine in; each piece is checked on arrival, and a transfer cut off resumes from the last good one. Kept below the channel's largest message.")]
    [SettingRange(16, 1536)]
    public int MeshFileChunkKb { get; set; } = 1024;

    /// <summary>Largest file, in MB, this node takes over a mesh file transfer (M.ORCH-T3703).</summary>
    [Setting("Mesh file transfer largest file (MB)", Group = "Scheduler", Order = 11,
        Help = "The largest single file another mesh machine may send this one; a bigger one is refused before any of it is sent.")]
    [SettingRange(1, 65536)]
    public int MeshFileMaxMb { get; set; } = 4096;

    /// <summary>Seconds a mesh file transfer waits for its next chunk or answer before it stops; it resumes later (M.ORCH-T3703).</summary>
    [Setting("Mesh file transfer stall (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds a file or build transfer to or from another mesh machine waits on its next piece before it stops; sending it again resumes where it stopped.")]
    [SettingRange(5, 3600)]
    public int MeshFileStallSeconds { get; set; } = 60;

    /// <summary>Largest build, in MB, another mesh node may deploy to this one over the deploy channel (M.ORCH-T3703).</summary>
    [Setting("Mesh deploy largest build (MB)", Group = "Scheduler", Order = 11,
        Help = "The largest build (all its files together) an issuer machine may send this one over the mesh deploy channel; a bigger one is refused before any of it is sent.")]
    [SettingRange(16, 65536)]
    public int MeshDeployMaxMb { get; set; } = 4096;

    /// <summary>UDP port of this node's QUIC peer links (M.ORCH-T3700).</summary>
    [Setting("Mesh link QUIC port", Group = "Scheduler", Order = 11,
        Help = "The UDP port this machine's mesh links listen on and dial with QUIC. Where UDP is blocked the link goes through the Gateway's WebSocket instead.")]
    [SettingRange(1024, 65535)]
    public int MeshQuicPort { get; set; } = 7445;

    /// <summary>Seconds without traffic before a mesh peer link is dropped and redialled (M.ORCH-T3700).</summary>
    [Setting("Mesh link idle timeout (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds a link to another mesh machine may go without any traffic, keep-alives included, before it is dropped and dialled again.")]
    [SettingRange(5, 600)]
    public int MeshLinkIdleSeconds { get; set; } = 30;

    /// <summary>Seconds between keep-alives on an idle mesh peer link (M.ORCH-T3700).</summary>
    [Setting("Mesh link keep-alive (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds between keep-alives on a quiet link to another mesh machine, so it stays open through routers and is noticed quickly when it breaks.")]
    [SettingRange(1, 300)]
    public int MeshLinkKeepAliveSeconds { get; set; } = 10;

    /// <summary>Seconds a mesh peer link's mutual-TLS handshake may take (M.ORCH-T3700).</summary>
    [Setting("Mesh link handshake (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds a link to another mesh machine may take to connect and check both machines' mesh certificates before the attempt counts as failed.")]
    [SettingRange(2, 120)]
    public int MeshLinkHandshakeSeconds { get; set; } = 10;

    /// <summary>Milliseconds before the first redial of a dropped mesh peer link; doubles per failure (M.ORCH-T3700).</summary>
    [Setting("Mesh link first retry (ms)", Group = "Scheduler", Order = 11,
        Help = "Milliseconds before a dropped or failed link to another mesh machine is dialled again. Each failure in a row doubles the wait, with some randomness, up to the longest retry.")]
    [SettingRange(50, 60000)]
    public int MeshLinkRetryMinMs { get; set; } = 500;

    /// <summary>Longest wait, in seconds, between redials of a mesh peer link (M.ORCH-T3700).</summary>
    [Setting("Mesh link longest retry (seconds)", Group = "Scheduler", Order = 11,
        Help = "The longest wait, in seconds, between attempts to dial a mesh machine that keeps failing.")]
    [SettingRange(1, 3600)]
    public int MeshLinkRetryMaxSeconds { get; set; } = 30;

    /// <summary>Seconds before a mesh peer is dialled again after a dial to it failed (M.ORCH-T5025).</summary>
    [Setting("Mesh dead-peer first retry (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds before a mesh machine that couldn't be reached is dialled again. Each failure in a row doubles the wait, with some randomness, up to the longest dead-peer retry; it starts over when a link to the machine comes up or the roster changes.")]
    [SettingRange(1, 3600)]
    public int MeshLinkDialRetryMinSeconds { get; set; } = 8;

    /// <summary>Longest wait, in minutes, between dials of a mesh peer that keeps failing (M.ORCH-T5025).</summary>
    [Setting("Mesh dead-peer longest retry (minutes)", Group = "Scheduler", Order = 11,
        Help = "The longest wait, in minutes, between attempts to dial a mesh machine that keeps failing, such as one that is switched off.")]
    [SettingRange(1, 1440)]
    public int MeshLinkDialRetryMaxMinutes { get; set; } = 10;

    /// <summary>Whether a mesh link on a rotated key is closed once its grace ends (M.ORCH-T5469).</summary>
    [Setting("Close links on retired keys", Group = "Scheduler", Order = 11,
        Help = "When a machine's key was rotated and the old key's grace period runs out, this machine closes any link still up on the old key and stops dialling it, without waiting for a new roster. Off keeps such a link until the roster changes.")]
    public bool MeshCloseRetiredKeys { get; set; } = true;

    /// <summary>Seconds the direct and punched paths to a mesh peer get before the link falls back to the relay (M.ORCH-T3701).</summary>
    [Setting("Mesh hole-punch timeout (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds a new link to another mesh machine tries its local, public and hole-punched addresses before it goes through the rendezvous's relay instead.")]
    [SettingRange(1, 120)]
    public int MeshPunchTimeoutSeconds { get; set; } = 8;

    /// <summary>Seconds between tries of a direct path while a mesh peer link rides the relay (M.ORCH-T3701).</summary>
    [Setting("Mesh direct retry (seconds)", Group = "Scheduler", Order = 11,
        Help = "While a link to another mesh machine goes through the relay, seconds between tries of a direct path; the link moves off the relay when one comes up.")]
    [SettingRange(5, 3600)]
    public int MeshDirectRetrySeconds { get; set; } = 60;

    /// <summary>UDP port this node hole-punches from and registers its public address for (M.ORCH-T3701).</summary>
    [Setting("Mesh hole-punch port", Group = "Scheduler", Order = 11,
        Help = "The UDP port this machine punches through its router from, and whose public address it tells the rendezvous, so mesh machines behind other routers can reach it directly.")]
    [SettingRange(1024, 65535)]
    public int MeshPunchPort { get; set; } = 7448;

    /// <summary>Milliseconds between hole-punch probes to each of a peer's addresses (M.ORCH-T3701).</summary>
    [Setting("Mesh hole-punch probe (ms)", Group = "Scheduler", Order = 11,
        Help = "Milliseconds between the small packets sent to each of another mesh machine's addresses while punching through the routers between them.")]
    [SettingRange(20, 5000)]
    public int MeshPunchProbeMs { get; set; } = 200;

    /// <summary>The mesh rendezvous this node registers with and punches through (M.ORCH-T3793).</summary>
    [Setting("Mesh rendezvous", Group = "Scheduler", Order = 11,
        Help = "The rendezvous mesh machines meet through to reach each other across routers, as host or host:port (e.g. rdv.example.com or rdv.example.com:7446). Several, separated by commas and in order, are used one at a time: the first that answers, and the next when it stops answering. Empty uses none: machines on one network still find each other, and others are dialled on the overlay (Tailscale). Takes effect when the Gateway restarts.")]
    public string MeshRendezvous { get; set; } = "";

    /// <summary>The rendezvous's port when <see cref="MeshRendezvous"/> names none (M.ORCH-T3793).</summary>
    [Setting("Mesh rendezvous port", Group = "Scheduler", Order = 11,
        Help = "The port of the mesh rendezvous when its address doesn't name one: TCP for its HTTPS and UDP for the echo that tells this machine its public address.")]
    [SettingRange(1, 65535)]
    public int MeshRendezvousPort { get; set; } = 7446;

    /// <summary>Seconds between this node's registrations with the mesh rendezvous (M.ORCH-T3793).</summary>
    [Setting("Mesh rendezvous registration (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds between this machine's registrations with the mesh rendezvous, which refresh its addresses there and keep its router's mappings open. Also how long it waits on the rendezvous for another machine's request to punch through.")]
    [SettingRange(5, 300)]
    public int MeshRendezvousRegisterSeconds { get; set; } = 25;

    /// <summary>Seconds one of several rendezvous hosts has to take a registration (M.ORCH-T5477).</summary>
    [Setting("Mesh rendezvous answer (seconds)", Group = "Scheduler", Order = 11,
        Help = "With more than one mesh rendezvous listed, seconds one has to answer this machine's registration before the next in the list is tried.")]
    [SettingRange(1, 120)]
    public int MeshRendezvousAnswerSeconds { get; set; } = 10;

    /// <summary>Seconds between tries of the rendezvous hosts listed before the one in use (M.ORCH-T5477).</summary>
    [Setting("Mesh rendezvous return (seconds)", Group = "Scheduler", Order = 11,
        Help = "With more than one mesh rendezvous listed, seconds between tries of the ones listed before the one in use. This machine goes back to the first that answers, so machines that ended up on different ones meet again.")]
    [SettingRange(10, 86400)]
    public int MeshRendezvousReturnSeconds { get; set; } = 300;

    /// <summary>The RAM a mesh node must have free to be placed a ready leaf (M.ORCH-T3775).</summary>
    [Setting("Mesh placement free RAM floor (GB)", Group = "Scheduler", Order = 11,
        Help = "GB of RAM a mesh machine must have free for /allocate to place a ready ticket on it. A machine below it takes no new ticket until it has room again.")]
    [SettingRange(0, 1024)]
    public double MeshPlacementMinFreeRamGb { get; set; } = 4;

    /// <summary>The CPU load past which a mesh node is placed no ready leaf (M.ORCH-T3775).</summary>
    [Setting("Mesh placement CPU ceiling (%)", Group = "Scheduler", Order = 11,
        Help = "CPU load above which a mesh machine is placed no new ticket by /allocate; the others with room take it.")]
    [SettingRange(10, 100)]
    public double MeshPlacementMaxCpuPercent { get; set; } = 90;

    /// <summary>Minutes the Electron dashboard's UiHost keeps running with no client connected before it exits (M.ORCH-T3643).</summary>
    [Setting("UiHost idle exit (minutes)", Group = "Dashboard", Order = 92,
        Help = "Minutes the Electron dashboard's UiHost keeps running with no window connected before it exits. The next window starts it again.")]
    [SettingRange(1, 1440)]
    public int UiHostIdleExitMinutes { get; set; } = 10;

    /// <summary>Milliseconds UiHost gathers a burst of changes to one dashboard slice into one state patch (M.ORCH-T3646).</summary>
    [Setting("UiHost slice coalesce (ms)", Group = "Dashboard", Order = 93,
        Help = "Milliseconds UiHost waits after a dashboard slice changes before sending it, so a burst of changes goes to the window as one update. 0 sends each change at once.")]
    [SettingRange(0, 1000)]
    public int UiHostSliceCoalesceMs { get; set; } = 33;

    /// <summary>Milliseconds UiHost first waits before reaching ChatHost again after losing it (M.ORCH-T4678).</summary>
    [Setting("ChatHost reconnect first wait (ms)", Group = "Dashboard", Order = 93,
        Help = "Milliseconds UiHost waits before trying to reach ChatHost again after losing it. Each failed try doubles the wait, up to the longest wait below.")]
    [SettingRange(50, 60000)]
    public int ChatHostReconnectMinMs { get; set; } = 500;

    /// <summary>The longest UiHost waits between tries to reach ChatHost (M.ORCH-T4678).</summary>
    [Setting("ChatHost reconnect longest wait (ms)", Group = "Dashboard", Order = 93,
        Help = "The longest UiHost waits between tries to reach ChatHost while it is down.")]
    [SettingRange(100, 300000)]
    public int ChatHostReconnectMaxMs { get; set; } = 10000;

    /// <summary>Seconds between UiHost's chat.list calls to ChatHost (M.ORCH-T4678).</summary>
    [Setting("ChatHost chat list poll (seconds)", Group = "Dashboard", Order = 93,
        Help = "Seconds between UiHost asking ChatHost for its chats, so a chat opened elsewhere appears in the dashboard. The SideBar poll setting applies instead when it is longer.")]
    [SettingRange(1, 600)]
    public int ChatHostListPollSeconds { get; set; } = 5;

    /// <summary>Seconds an idle chat may stay a twin of another chat over the same Claude session before UiHost closes it (M.ORCH-T5146).</summary>
    [Setting("Stale chat clean-up (seconds)", Group = "Dashboard", Order = 93,
        Help = "Seconds an idle chat may stay open beside another chat that resumes the same Claude session (left behind when a CLI became a chat again) before UiHost closes it. It is archived, not deleted, and can be reopened. A running or waiting chat is never closed. Zero: never.")]
    [SettingRange(0, 86400)]
    public int StaleChatGraceSeconds { get; set; } = 120;

    /// <summary>Minutes an idle chat may go unused before UiHost closes it (M.ORCH-T5215).</summary>
    [Setting("Close an unused chat after (minutes)", Group = "Dashboard", Order = 93,
        Help = "Minutes an idle chat may stay open with nothing sent or done in it (such as one a save-state restore or the crash fallback reopened and nobody used) before UiHost closes it, which also takes it off the sidebar. It is archived, not deleted, and can be reopened. A running or waiting chat is never closed, and nothing is closed while ChatHost can't be reached. Zero: never.")]
    [SettingRange(0, OrchestratorSettings.MaxIdleChatCloseMinutes)]
    public int IdleChatCloseMinutes { get; set; } = OrchestratorSettings.DefaultIdleChatCloseMinutes;

    /// <summary>Milliseconds between ChatHost's flow.report calls to UiHost (M.ORCH-T4697).</summary>
    [Setting("ChatHost flow report (ms)", Group = "Dashboard", Order = 93,
        Help = "Milliseconds between ChatHost reporting its open chats, running turns, held messages, waiting questions and event counts to UiHost, which the Flow view shows.")]
    [SettingRange(250, 60000)]
    public int ChatHostFlowReportMs { get; set; } = 2000;

    /// <summary>Seconds between the daemon's cross-machine mail relay passes (M.ORCH-T2717).</summary>
    [Setting("Mesh mail relay (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds between the daemon's passes over the shared mesh database's mail table: messages other machines sent to CLIs here are put in the local mailbox (each CLI takes its mail at its next prompt), and read receipts go back for the ones already taken.")]
    [SettingRange(5, 3600)]
    public int MeshMailRelaySeconds { get; set; } = 15;

    /// <summary>Seconds between <c>orchestrator tell --wait</c>'s looks at its message (M.ORCH-T2717).</summary>
    [Setting("Mail wait poll (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds between orchestrator tell --wait's looks at whether the message it sent was delivered and read, here or on another mesh machine.")]
    [SettingRange(1, 60)]
    public int MeshMailWaitPollSeconds { get; set; } = 2;

    /// <summary>Seconds after which the sidebar's view of the other mesh machines is labelled stale (M.ORCH-T2655).</summary>
    [Setting("Mesh view stale (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds after the dashboard last read the shared mesh database and the other machines' gateways before each other machine's group in the sidebar is greyed and labelled stale with how old it is (the shared database or a gateway stopped answering, so what it shows is a copy). 0 never labels it.")]
    [SettingRange(0, 86400)]
    public int MeshMirrorStaleSeconds { get; set; } = 120;

    /// <summary>Milliseconds a peer link's round trip may run before the sidebar says it is slow (M.ORCH-T5206).</summary>
    [Setting("Slow link warning (ms)", Group = "Scheduler", Order = 11,
        Help = "When the median of a peer link's last few round trips stays over this many milliseconds, that machine's row in the sidebar says the link is slow (and that ProtonVPN is off, when it is), with one Windows notification. It clears when the link recovers.")]
    [SettingRange(50, 2000)]
    public int MeshSlowLinkWarnMs { get; set; } = 300;

    /// <summary>How many of a peer link's latest round trips the slow-link warning is judged on (M.ORCH-T5206).</summary>
    [Setting("Slow link samples", Group = "Scheduler", Order = 11,
        Help = "How many of a peer link's latest round trips the slow-link warning takes the median of, so one spike never warns. With a sample every few seconds, 5 samples means the link stayed slow for most of the last minute.")]
    [SettingRange(1, 30)]
    public int MeshSlowLinkSamples { get; set; } = 5;

    /// <summary>Seconds between the dashboard's reads of its gateway's link round trips (M.ORCH-T5206).</summary>
    [Setting("Slow link sample (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds between the dashboard's reads of the round trips its gateway measures on each peer link, for the slow-link warning. The SideBar poll setting applies instead when it is longer.")]
    [SettingRange(2, 300)]
    public int MeshSlowLinkSampleSeconds { get; set; } = 10;

    /// <summary>Seconds a poke to another mesh machine's gateway may take before it's given up (M.ORCH-T2693).</summary>
    [Setting("Mesh poke timeout (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds this machine waits on each other mesh machine's gateway when it tells it something changed here (joined or left, a CLI started or ended, sharing changed), so its dashboard reads the mesh at once. A miss is only logged: that dashboard still reads on its own timer.")]
    [SettingRange(1, 60)]
    public int MeshPokeTimeoutSeconds { get; set; } = 3;

    /// <summary>Milliseconds a burst of changes is gathered into one poke to the other mesh machines (M.ORCH-T2693).</summary>
    [Setting("Mesh poke gather (ms)", Group = "Scheduler", Order = 11,
        Help = "Milliseconds this machine waits after a change before poking the other mesh machines, so a dozen CLIs starting or ending at once send one poke. At least 500, so the gateway has reread a sharing change before a peer asks it.")]
    [SettingRange(500, 60000)]
    public int MeshPokeDebounceMs { get; set; } = 1000;

    /// <summary>Days the shared database remembers a UI write's op id after a later write replaced its row (M.ORCH-T3019).</summary>
    [Setting("Mesh UI op memory (days)", Group = "Scheduler", Order = 11,
        Help = "Days the shared database remembers each shared-UI write's id after a later write replaced it, so a retry that arrives late (a node offline that long) is recognised and changes nothing.")]
    [SettingRange(1, 365)]
    public int MeshUiOpsSeenDays { get; set; } = 7;

    /// <summary>Days the kept copy of the shared UI state holds on to a removed toast or notice (M.ORCH-T5569).</summary>
    [Setting("Mesh UI removed-toast memory (days)", Group = "Scheduler", Order = 11,
        Help = "Days each machine's kept copy of the shared UI state remembers a removed toast or notice. Older ones are left out, so the copy stays small and quick to write.")]
    [SettingRange(1, 365)]
    public int MeshUiTombstoneDays { get; set; } = 7;

    /// <summary>Milliseconds shared-UI writes are gathered into one hint poke to the other mesh machines (M.ORCH-T3021).</summary>
    [Setting("Mesh UI poke gather (ms)", Group = "Scheduler", Order = 11,
        Help = "Milliseconds this machine gathers shared-UI changes (a panel expanded, a lock taken) before telling the other mesh machines, so they show the change within a second. A missed hint only waits for the next timed read.")]
    [SettingRange(0, 1000)]
    public int MeshUiPokeCoalesceMs { get; set; } = 50;

    /// <summary>Milliseconds before the first retry of a shared-UI edit the shared database didn't take (M.ORCH-T3023).</summary>
    [Setting("Mesh UI retry first wait (ms)", Group = "Scheduler", Order = 11,
        Help = "Milliseconds a shared-UI edit (a panel expanded, a tab renamed) that couldn't reach the shared database waits before it's sent again. The edit shows here at once either way; each further failure doubles the wait, with a random part so machines don't retry together.")]
    [SettingRange(50, 60000)]
    public int MeshUiOutboxBackoffMs { get; set; } = 500;

    /// <summary>The longest wait between retries of a shared-UI edit (M.ORCH-T3023).</summary>
    [Setting("Mesh UI retry longest wait (ms)", Group = "Scheduler", Order = 11,
        Help = "The longest a shared-UI edit waits between tries while the shared database can't be reached; the doubling wait stops growing here.")]
    [SettingRange(1000, 600000)]
    public int MeshUiOutboxBackoffMaxMs { get; set; } = 30000;

    /// <summary>The most shared-UI rows one ui-sync message carries between mesh peers (M.ORCH-T3704).</summary>
    [Setting("Mesh UI peer batch (rows)", Group = "Scheduler", Order = 11,
        Help = "The most shared-UI rows (panels, tab names, order) sent in one message straight to another enrolled mesh machine. When two machines reconnect they swap what they hold in batches this size.")]
    [SettingRange(1, 5000)]
    public int MeshUiPeerBatchRows { get; set; } = 500;

    /// <summary>Milliseconds between the peer ui-sync's looks at the rows this machine's other processes kept (M.ORCH-T3704).</summary>
    [Setting("Mesh UI peer sync (ms)", Group = "Scheduler", Order = 11,
        Help = "Milliseconds between looks at the shared-UI rows this machine's dashboard, daemon and CLI took in, so they are sent straight to the other enrolled mesh machines.")]
    [SettingRange(100, 60000)]
    public int MeshUiPeerSyncMs { get; set; } = 1000;

    /// <summary><c>replica.sync</c>: how shared-UI rows travel between mesh machines (M.ORCH-T3803).</summary>
    [Setting("Mesh UI replica sync", Group = "Scheduler", Order = 11,
        Help = "How shared-UI rows (panels, tab names, order) travel between mesh machines: sql only through the shared database; peer also straight between enrolled machines, every edit going to them at once even before the database takes it; both (the default) through the database and straight between machines, edits going straight only while the database can't be reached.")]
    [SettingChoices(Mesh.Transport.ReplicaSyncChoice.Sql, Mesh.Transport.ReplicaSyncChoice.Peer, Mesh.Transport.ReplicaSyncChoice.Both)]
    public string MeshUiReplicaSync { get; set; } = Mesh.Transport.ReplicaSyncChoice.Default;

    /// <summary>Into how many key ranges the ui-sync splits a range that differs from the peer's (M.ORCH-T3915).</summary>
    [Setting("Mesh UI digest fanout", Group = "Scheduler", Order = 11,
        Help = "When two mesh machines compare their shared-UI rows, a range of keys whose fingerprint differs is split into this many smaller ranges, so only the part that differs is sent.")]
    [SettingRange(2, 256)]
    public int MeshUiDigestFanout { get; set; } = 16;

    /// <summary>The most entries a ui-sync key range holds on one side before its keys are listed instead of split (M.ORCH-T3915).</summary>
    [Setting("Mesh UI digest leaf (keys)", Group = "Scheduler", Order = 11,
        Help = "When a differing range of shared-UI keys holds at most this many on either machine, its keys and revisions are listed and the missing rows sent, instead of splitting it further.")]
    [SettingRange(1, 5000)]
    public int MeshUiDigestLeafKeys { get; set; } = 64;

    /// <summary>Seconds a hosted CLI stays idle before its next queued prompt is typed into it (M.ORCH-T3134).</summary>
    [Setting("Prompt queue settle (s)", Group = "Scheduler", Order = 11,
        Help = "Seconds a CLI must have sat idle at its prompt, and since the last queued prompt was typed into it, before the next queued prompt is delivered.")]
    [SettingRange(1, 120)]
    public int PromptQueueSettleSeconds { get; set; } = 3;

    /// <summary>What the Foreman does (M.ORCH-T5547).</summary>
    [Setting("Foreman", Group = "Scheduler", Order = 12,
        Help = "The Foreman keeps every open CLI busy. off: it does nothing. watch: it decides and shows what each idle CLI would be given, and types nothing. on: it gives idle CLIs their next work.")]
    [SettingChoices(Foreman.ForemanModes.Off, Foreman.ForemanModes.Watch, Foreman.ForemanModes.On)]
    public string ForemanMode { get; set; } = Foreman.ForemanModes.Default;

    /// <summary>How long an open CLI may sit idle before the Foreman counts it as over the limit.</summary>
    [Setting("Foreman: idle limit (s)", Group = "Scheduler", Order = 12,
        Help = "No open CLI should sit idle longer than this. It is what the Foreman measures; when it acts is the setting below.")]
    [SettingRange(10, 3600)]
    public int ForemanIdleLimitSeconds { get; set; } = OrchestratorSettings.DefaultForemanIdleLimitSeconds;

    /// <summary>How long a CLI has been idle when the Foreman acts on it.</summary>
    [Setting("Foreman: act after (s)", Group = "Scheduler", Order = 12,
        Help = "A CLI idle this long is given its next work. Keep it under the idle limit, so the Foreman's tick and the prompt queue's settle time still fit inside the limit.")]
    [SettingRange(1, 3600)]
    public int ForemanActAfterSeconds { get; set; } = OrchestratorSettings.DefaultForemanActAfterSeconds;

    /// <summary>How often the Foreman looks at every open CLI.</summary>
    [Setting("Foreman: look every (s)", Group = "Scheduler", Order = 12,
        Help = "How often the Foreman looks at every open CLI.")]
    [SettingRange(1, 300)]
    public int ForemanTickSeconds { get; set; } = OrchestratorSettings.DefaultForemanTickSeconds;

    /// <summary>The most CLIs the Foreman sets to work in one minute.</summary>
    [Setting("Foreman: starts a minute", Group = "Scheduler", Order = 12,
        Help = "The most CLIs the Foreman sets to work in one minute, so many idle CLIs don't all start at once.")]
    [SettingRange(1, 60)]
    public int ForemanStartsPerMinute { get; set; } = OrchestratorSettings.DefaultForemanStartsPerMinute;

    /// <summary>The least time between two of the Foreman's prompts to one CLI.</summary>
    [Setting("Foreman: cool-down (s)", Group = "Scheduler", Order = 12,
        Help = "The least time between two of the Foreman's prompts to the same CLI.")]
    [SettingRange(1, 86400)]
    public int ForemanCooldownSeconds { get; set; } = OrchestratorSettings.DefaultForemanCooldownSeconds;

    /// <summary>How long a CLI is left alone after a Foreman prompt that led to no claim; it doubles each time.</summary>
    [Setting("Foreman: back-off (s)", Group = "Scheduler", Order = 12,
        Help = "How long a CLI is left alone after a Foreman prompt that led to no claimed ticket. It doubles each time in a row, up to the most below.")]
    [SettingRange(1, 86400)]
    public int ForemanBackoffSeconds { get; set; } = OrchestratorSettings.DefaultForemanBackoffSeconds;

    /// <summary>The longest <see cref="ForemanBackoffSeconds"/> grows to.</summary>
    [Setting("Foreman: longest back-off (s)", Group = "Scheduler", Order = 12,
        Help = "The longest the back-off grows to.")]
    [SettingRange(1, 604800)]
    public int ForemanBackoffMaxSeconds { get; set; } = OrchestratorSettings.DefaultForemanBackoffMaxSeconds;

    /// <summary>How long after the owner's last key in a CLI the Foreman leaves it alone.</summary>
    [Setting("Foreman: quiet after typing (s)", Group = "Scheduler", Order = 12,
        Help = "How long after your last key in a CLI the Foreman leaves it alone.")]
    [SettingRange(0, 86400)]
    public int ForemanTypingQuietSeconds { get; set; } = OrchestratorSettings.DefaultForemanTypingQuietSeconds;

    /// <summary>A CLI whose own scheduled wake is due within this isn't idle.</summary>
    [Setting("Foreman: own wake within (s)", Group = "Scheduler", Order = 12,
        Help = "A CLI that has scheduled its own wake within this many seconds isn't counted as idle.")]
    [SettingRange(0, 86400)]
    public int ForemanWakeWaitSeconds { get; set; } = OrchestratorSettings.DefaultForemanWakeWaitSeconds;

    /// <summary>How often the Foreman reviews the stories of each repo with an open CLI.</summary>
    [Setting("Foreman: review every (h)", Group = "Scheduler", Order = 12,
        Help = "How often the Foreman reviews the stories of each repo with an open CLI. When it is on, a review closes the ones clearly finished or replaced and gives a priority to those without one; on watch it only lists them.")]
    [SettingRange(1, 720)]
    public int ForemanReviewHours { get; set; } = OrchestratorSettings.DefaultForemanReviewHours;

    /// <summary>The least time between two reviews of one repo, which a repo out of approved work is held to too.</summary>
    [Setting("Foreman: least time between reviews (min)", Group = "Scheduler", Order = 12,
        Help = "A repo that runs out of approved work is reviewed at once, but never sooner than this after its last review. A review that failed is tried again after this too.")]
    [SettingRange(1, 10080)]
    public int ForemanReviewMinMinutes { get; set; } = OrchestratorSettings.DefaultForemanReviewMinMinutes;

    /// <summary>How long one review may run before it is stopped.</summary>
    [Setting("Foreman: review timeout (s)", Group = "Scheduler", Order = 12,
        Help = "How long one review of one repo may run before it is stopped.")]
    [SettingRange(150, 3600)]
    public int ForemanReviewTimeoutSeconds { get; set; } = OrchestratorSettings.DefaultForemanReviewTimeoutSeconds;

    /// <summary>How often a review also asks a small model about a repo's doubtful tickets.</summary>
    [Setting("Foreman: judge every (h)", Group = "Scheduler", Order = 12,
        Help = "How often a review also asks a small model about a repo's doubtful tickets that changed since. What it finds obsolete or misranked is only proposed to you.")]
    [SettingRange(1, 8760)]
    public int ForemanJudgeHours { get; set; } = OrchestratorSettings.DefaultForemanJudgeHours;

    /// <summary>The most tickets one review closes.</summary>
    [Setting("Foreman: closes a review", Group = "Scheduler", Order = 12,
        Help = "The most tickets one review closes; the next review takes the rest.")]
    [SettingRange(0, 1000)]
    public int ForemanCloseMax { get; set; } = OrchestratorSettings.DefaultForemanCloseMax;

    /// <summary>The most tickets one review asks the model about.</summary>
    [Setting("Foreman: tickets judged a review", Group = "Scheduler", Order = 12,
        Help = "The most tickets one review asks the model about; the rest wait for the next judgement.")]
    [SettingRange(1, 500)]
    public int ForemanJudgeMax { get; set; } = OrchestratorSettings.DefaultForemanJudgeMax;

    /// <summary>How long no new commit may have named a ticket before its commits count as finished work.</summary>
    [Setting("Foreman: done after quiet (h)", Group = "Scheduler", Order = 12,
        Help = "A ticket with commits on main counts as finished once no newer commit has named it for this long.")]
    [SettingRange(0, 8760)]
    public int ForemanDoneQuietHours { get; set; } = OrchestratorSettings.DefaultForemanDoneQuietHours;

    /// <summary>How long nothing has happened to a ticket when it becomes worth a judgement.</summary>
    [Setting("Foreman: stale after (days)", Group = "Scheduler", Order = 12,
        Help = "A ticket nothing has happened to for this long is worth asking the model about. Age alone never closes one.")]
    [SettingRange(1, 3650)]
    public int ForemanStaleDays { get; set; } = OrchestratorSettings.DefaultForemanStaleDays;

    /// <summary>The model a review asks; empty is the provider's smallest.</summary>
    [Setting("Foreman: judge model", Group = "Scheduler", Order = 12,
        Help = "The model a review asks about the doubtful tickets. Empty uses the provider's smallest.")]
    public string ForemanJudgeModel { get; set; } = "";

    /// <summary>How long a CLI sits idle in repos with no approved work before the Foreman parks it; 0 never.</summary>
    [Setting("Foreman: park after idle (min)", Group = "Scheduler", Order = 12,
        Help = "When the Foreman is on, a CLI idle this long with no approved work in its repos is closed, window and all, to free about 1.2 GB. Its row stays in the sidebar: a click resumes the conversation, and so does newly approved work. 0 never closes one.")]
    [SettingRange(0, 10080)]
    public int ForemanParkAfterMinutes { get; set; }

    /// <summary>The largest image, in KB, a queued prompt may carry (M.ORCH-T3333).</summary>
    [Setting("Queued image max (KB)", Group = "Scheduler", Order = 11,
        Help = "The largest image, in KB, a queued prompt may carry. Each image syncs to every mesh machine with the queue, so a bigger one costs every node.")]
    [SettingRange(1, 51200)]
    public int PromptImageMaxKB { get; set; } = 5120;

    /// <summary>How long delivery waits for a pasted image's chip (M.ORCH-T3334).</summary>
    [Setting("Queued image chip wait (ms)", Group = "Scheduler", Order = 11,
        Help = "How long, in milliseconds, delivering a queued prompt waits after pasting an image's path for the CLI to show its [Image #N] chip before trying the next way.")]
    [SettingRange(250, 30000)]
    public int PromptImageChipTimeoutMs { get; set; } = 3000;

    /// <summary>Whether an image the path paste didn't attach goes through the clipboard and Alt+V (M.ORCH-T3334).</summary>
    [Setting("Queued image clipboard fallback", Group = "Scheduler", Order = 11,
        Help = "When a queued image's pasted path gets no [Image #N] chip, put the image on the clipboard and press Alt+V in the CLI. Off leaves the path in the prompt as text.")]
    public bool PromptImageReplay { get; set; } = true;

    /// <summary>Seconds a repo's first clone may take (M.ORCH-T3345).</summary>
    [Setting("Clone timeout (s)", Group = "Scheduler", Order = 12,
        Help = "Seconds opening a repo that isn't on this machine yet may spend cloning it before the clone is stopped and reported failed.")]
    [SettingRange(30, 7200)]
    public int CloneTimeoutSeconds { get; set; } = 600;

    /// <summary>Whether each hosted CLI opens in its own window on this machine (M.ORCH-T3331).</summary>
    [Setting("CLIs in their own windows", Group = "Dashboard", Order = 100,
        Help = "Each CLI this machine hosts shows in its own window, and clicking it in the dashboard brings that window up; off (the default) keeps every CLI as a tab inside the dashboard. The phone layout always uses tabs.")]
    public bool CliWindows { get; set; }

    /// <summary>Milliseconds a focused CLI's window flashes (M.ORCH-T5235).</summary>
    [Setting("Focus flash (ms)", Group = "Dashboard", Order = 100,
        Help = "When a click in the sidebar brings a CLI's window forward, a ring pulses around that window for this long so you can see where it is; it never takes a click or the keyboard. 0 turns the flash off.")]
    [SettingRange(0, 5000)]
    public int CliFlashMilliseconds { get; set; } = 900;

    /// <summary>The focus flash ring's thickness (M.ORCH-T5235).</summary>
    [Setting("Focus flash thickness (px)", Group = "Dashboard", Order = 100,
        Help = "How thick the ring that pulses around a just-focused CLI window is, in pixels.")]
    [SettingRange(2, 40)]
    public int CliFlashThickness { get; set; } = 6;

    /// <summary>Whether focusing a CLI's window moves the pointer onto it (M.ORCH-T5235).</summary>
    [Setting("Move pointer to focused CLI", Group = "Dashboard", Order = 100,
        Help = "When a click in the sidebar brings a CLI's window forward, the mouse pointer jumps onto that window, over its input line, where your typing goes.")]
    public bool CliFocusWarpPointer { get; set; } = true;

    /// <summary>Whether every shared CLI on another mesh machine opens as a tab here on its own (M.ORCH-T2694).</summary>
    [Setting("Mirror peers' CLIs as tabs", Group = "Scheduler", Order = 11,
        Help = "Every CLI another of your mesh machines shares opens as a tab of this dashboard on its own, live and typeable as \"Open as a tab here\" opens it, and closes when it ends there or that machine goes stale. A mirrored tab you close stays closed until that CLI restarts.")]
    public bool MeshMirrorPeerTabs { get; set; } = true;

    /// <summary>Whether a member's own machine installs announced updates without asking its keeper (M.ORCH-T5007).</summary>
    [Setting("Install updates without asking", Group = "Scheduler", Order = 11,
        Help = "Only for a member's own computer in the mesh. On: each new version the owner deploys installs here on its own. Off (the default): SideBar asks you first, and until you accept, this computer keeps the version it has. Set on this computer only; no other machine can turn it on.")]
    public bool MemberAutoUpdate { get; set; }

    /// <summary>Seconds after a mirrored tab whose stream ended is replaced before it may be replaced again (M.ORCH-T2694).</summary>
    [Setting("Mirrored tab retry (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds after a mirrored peer tab whose stream ended (while its CLI still runs there) is reopened before it may be reopened again, so a stream that keeps dropping doesn't flap the tab.")]
    [SettingRange(1, 3600)]
    public int MeshMirrorRetrySeconds { get; set; } = 30;

    /// <summary>Minutes without input after which this dashboard stops publishing which CLI it has selected (M.ORCH-T2959).</summary>
    [Setting("Presence idle (minutes)", Group = "Scheduler", Order = 11,
        Help = "Minutes without keyboard or mouse input after which the other mesh dashboards stop showing which CLI this one is looking at; it shows again on the next input.")]
    [SettingRange(1, 1440)]
    public int PresenceIdleMinutes { get; set; } = 10;

    /// <summary>Seconds a node's published selection stands without renewal (M.ORCH-T2959).</summary>
    [Setting("Presence expiry (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds another dashboard's mark stands without being renewed, so a dashboard that crashed or lost the mesh stops showing as looking at a CLI; each dashboard renews its own a few times within this.")]
    [SettingRange(15, 3600)]
    public int PresenceExpirySeconds { get; set; } = 60;

    /// <summary>UTF-8 bytes typed into a mirrored tab while its stream is down that are held and sent once it reattaches (M.ORCH-T2872).</summary>
    [Setting("Mirrored tab held keys (bytes)", Group = "Scheduler", Order = 11,
        Help = "Keys typed into a mirrored peer tab while its stream is down are held, up to this many bytes, and sent in order once it reattaches. Past it everything held is dropped (and so is what is typed until it reattaches), with a notice in the pane. 0 drops every key typed while the stream is down, as before.")]
    [SettingRange(0, 1048576)]
    public int MirrorPendingInputMaxBytes { get; set; } = 4096;

    /// <summary>Seconds one try at opening a peer tab's stream may take (M.ORCH-T4248).</summary>
    [Setting("Peer tab connect timeout (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds one try at opening another machine's CLI as a tab here may take, through that machine's gateway (the direct link first, then Tailscale, both within it): the first connect and each try again after its stream dropped.")]
    [SettingRange(1, 120)]
    public int PeerTermConnectTimeoutSeconds { get; set; } = 5;

    /// <summary>Seconds a peer tab whose stream dropped waits before trying again without a mesh read (M.ORCH-T4248).</summary>
    [Setting("Peer tab reattach (seconds)", Group = "Scheduler", Order = 11,
        Help = "Seconds a peer tab whose stream dropped waits before it tries to open it again, when no mesh read came sooner; a mesh read always brings a try. 0 tries only after each mesh read. A peer CLI's own window (orchestrator attach machine:session) waits this long too, at least a second.")]
    [SettingRange(0, 3600)]
    public int PeerTermReattachSeconds { get; set; } = 5;

    /// <summary>Most seconds a peer CLI's own window waits between tries once its link is lost; the waits double from PeerTermReattachSeconds up to this (M.ORCH-T5572).</summary>
    [Setting("Peer window longest reattach wait (seconds)", Group = "Scheduler", Order = 11,
        Help = "Another machine's CLI in its own window waits longer between each try once its link is lost, starting at the peer tab reattach seconds and doubling up to this.")]
    [SettingRange(1, 3600)]
    public int PeerAttachReattachMaxSeconds { get; set; } = 60;

    /// <summary>Minutes a peer CLI's own window waits for a lost link before it stops trying and says so (M.ORCH-T5572).</summary>
    [Setting("Peer window gives up after (minutes)", Group = "Scheduler", Order = 11,
        Help = "How long another machine's CLI in its own window waits for a lost link before it stops trying and says so. The CLI itself runs on. A machine removed from the mesh ends the wait at once.")]
    [SettingRange(1, 43200)]
    public int PeerAttachGiveUpMinutes { get; set; } = 1440;

    /// <summary>How often a peer attach whose stream ended asks whether its CLI is gone before it counts as a lost link (M.ORCH-T5572).</summary>
    [Setting("Peer window ended-CLI checks", Group = "Scheduler", Order = 11,
        Help = "When another machine's CLI's stream ends, how often its window asks that machine whether the CLI was stopped before it takes it for a lost link.")]
    [SettingRange(1, 60)]
    public int PeerAttachGoneTries { get; set; } = 5;

    /// <summary>Milliseconds between those checks (M.ORCH-T5572).</summary>
    [Setting("Peer window ended-CLI check wait (milliseconds)", Group = "Scheduler", Order = 11,
        Help = "Milliseconds between those checks.")]
    [SettingRange(50, 10000)]
    public int PeerAttachGoneWaitMilliseconds { get; set; } = 1000;

    /// <summary>How often a peek, answer or reply to a peer's CLI is sent when its link is busy (M.ORCH-T5480).</summary>
    [Setting("Peer CLI peek and reply tries", Group = "Scheduler", Order = 11,
        Help = "How often SideBar sends a hover preview, Yes, No or quick reply to another machine's CLI while the mesh link is busy with another call. A refused try never reached that machine, so nothing is typed twice.")]
    [SettingRange(1, 20)]
    public int PeerCliTries { get; set; } = 4;

    /// <summary>Milliseconds before the second of those tries (M.ORCH-T5480).</summary>
    [Setting("Peer CLI retry wait (milliseconds)", Group = "Scheduler", Order = 11,
        Help = "Milliseconds SideBar waits before it sends a preview, answer or reply to another machine's CLI again when the mesh link was busy; each further try waits that much longer.")]
    [SettingRange(10, 5000)]
    public int PeerCliRetryMilliseconds { get; set; } = 150;

    /// <summary>Context fill at which a session is wrapped up and cycled.</summary>
    [Setting("Cycle context at (%)", Group = "Scheduler", Order = 12, Help = "Context fill at which a session is wrapped up and cycled.")]
    [SettingRange(10, 95)]
    public int ContextCyclePercent { get; set; } = 80;

    /// <summary>How many times a ticket whose CLI or tab exited mid-task is started again before it's left for you.</summary>
    [Setting("Orphan redispatches", Group = "Scheduler", Order = 13,
        Help = "How many times a ticket whose CLI or tab exited mid-task is started again before it's left for you. 0 only shows it as orphaned.")]
    [SettingRange(0, 20)]
    public int OrphanRedispatches { get; set; } = 3;

    /// <summary>How long a dispatch's CLI or tab must be gone, with nothing working its ticket, before the ticket counts as orphaned.</summary>
    [Setting("Orphan quiet minutes", Group = "Scheduler", Order = 14,
        Help = "How long a dispatch's CLI or tab must be gone, with nothing working its ticket, before the ticket counts as orphaned.")]
    [SettingRange(1, 1440)]
    public int OrphanQuietMinutes { get; set; } = 10;

    /// <summary>Two agents editing the same file in a shared checkout.</summary>
    [Setting("Same-file edit claims", Group = "Scheduler", Order = 15,
        Help = "Two agents editing the same file in a shared checkout. Warn (the default) tells the second who else has it; Block also refuses a subagent's edit of a file another live agent claimed (a CLI's own main thread is only warned, so your edits never deadlock); Off records nothing.")]
    [SettingChoices("Off", "Warn", "Block")]
    public string EditClaims { get; set; } = OrchestratorSettings.DefaultEditClaims;

    /// <summary>Minutes a file's edit claim stands after its agent's last edit of it, so a crashed agent's claim lapses.</summary>
    [Setting("Edit claim lasts (minutes)", Group = "Scheduler", Order = 16,
        Help = "Minutes a file's edit claim stands after its agent's last edit of it, so a crashed agent's claim lapses. A commit naming the file, a finished subagent or a closed CLI releases it sooner.")]
    [SettingRange(1, 1440)]
    public double EditClaimMinutes { get; set; } = OrchestratorSettings.DefaultEditClaimMinutes;

    /// <summary>The size of one task (one unit of work) in uncached tokens (M.ORCH-T1905).</summary>
    [Setting("Task size (tokens)", Group = "Scheduler", Order = 17,
        Help = "The size of one task (one unit of work) in uncached tokens: a dispatched agent aims to finish its ticket within it, and work bigger than it is split into child tickets.")]
    [SettingRange(OrchestratorSettings.MinUnitTokenBudget, OrchestratorSettings.MaxUnitTokenBudget)]
    public int UnitTokenBudget { get; set; } = OrchestratorSettings.DefaultUnitTokenBudget;

    // ── Logins ─────────────────────────────────────────────────────────────

    /// <summary>A new Claude tab with no login chosen goes on a signed-in per-CLI login no CLI runs on yet, most headroom first, else the global login.</summary>
    [Setting("One CLI per account (Auto login)", Group = "Logins", Order = 1,
        Help = "A new Claude tab with no login chosen goes on a signed-in per-CLI login no CLI runs on yet, most headroom first, else the global login.")]
    public bool AutoLogin { get; set; } = true;

    /// <summary>A CLI whose login crosses its pace target or weekly stop line moves to a signed-in per-CLI login with more headroom at its next idle point.</summary>
    [Setting("Rebalance when an account runs low", Group = "Logins", Order = 2,
        Help = "A CLI whose login crosses its pace target or weekly stop line moves to a signed-in per-CLI login with more headroom at its next idle point.")]
    public bool RebalanceLogins { get; set; } = true;

    /// <summary>How long a CLI has been idle before /allocate or its mail wakes it.</summary>
    [Setting("Allocate wake settle (minutes)", Group = "Scheduler", Order = 17,
        Help = "How long a CLI has been idle before /allocate or its mail wakes it: keep-going has had its say, and a pause between your own prompts isn't interrupted.")]
    [SettingRange(1, 1440)]
    public int AllocateSettleMinutes { get; set; } = OrchestratorSettings.DefaultAllocateSettleMinutes;

    /// <summary>The least minutes between two wakes of the same /allocate CLI.</summary>
    [Setting("Allocate wake cool-down (minutes)", Group = "Scheduler", Order = 18,
        Help = "The least minutes between two wakes of the same /allocate CLI.")]
    [SettingRange(1, 1440)]
    public int AllocateCooldownMinutes { get; set; } = OrchestratorSettings.DefaultAllocateCooldownMinutes;

    /// <summary>How long a claimed ticket goes with no subagent on it before its CLI is told to start it.</summary>
    [Setting("Allocate claim idle (minutes)", Group = "Scheduler", Order = 19,
        Help = "How long a claimed ticket goes with no subagent on it before its CLI is told to start it.")]
    [SettingRange(1, 1440)]
    public int AllocateClaimIdleMinutes { get; set; } = OrchestratorSettings.DefaultAllocateClaimIdleMinutes;

    /// <summary>How long a CLI moved (or one its tab refused) is left where it is before it can be moved again.</summary>
    [Setting("Rebalance cool-down (minutes)", Group = "Logins", Order = 3,
        Help = "How long a CLI moved (or one its tab refused) is left where it is before it can be moved again.")]
    [SettingRange(1, 1440)]
    public int RebalanceCoolDownMinutes { get; set; } = OrchestratorSettings.DefaultRebalanceCoolDownMinutes;

    /// <summary>The fewest points of headroom a move must gain: a target barely better than the source isn't worth a restart.</summary>
    [Setting("Rebalance minimum gain (points)", Group = "Logins", Order = 4,
        Help = "The fewest points of headroom a move must gain: a target barely better than the source isn't worth a restart.")]
    [SettingRange(0, 100)]
    public double RebalanceMinGainPercent { get; set; } = OrchestratorSettings.DefaultRebalanceMinGainPercent;

    /// <summary>How long a failover asked for at once has to show the CLI billing the key before it's counted as dropped.</summary>
    [Setting("Failover confirm window, at once (minutes)", Group = "Logins", Order = 5,
        Help = "How long a failover asked for at once has to show the CLI billing the key before it's counted as dropped.")]
    [SettingRange(1, 1440)]
    public int FailoverConfirmMinutes { get; set; } = OrchestratorSettings.DefaultFailoverConfirmMinutes;

    /// <summary>The same for a failover asked for at the CLI's next idle point (a long turn can hold it that long).</summary>
    [Setting("Failover confirm window, at idle (minutes)", Group = "Logins", Order = 6,
        Help = "The same for a failover asked for at the CLI's next idle point (a long turn can hold it that long).")]
    [SettingRange(1, 1440)]
    public int FailoverIdleConfirmMinutes { get; set; } = OrchestratorSettings.DefaultFailoverIdleConfirmMinutes;

    /// <summary>How long a failed-over CLI can go unseen (ended, or restarting) before it's forgotten.</summary>
    [Setting("Failover forgets an unseen CLI after (minutes)", Group = "Logins", Order = 7,
        Help = "How long a failed-over CLI can go unseen (ended, or restarting) before it's forgotten.")]
    [SettingRange(1, 1440)]
    public int FailoverGoneMinutes { get; set; } = OrchestratorSettings.DefaultFailoverGoneMinutes;

    /// <summary>How long before a move back the tab couldn't take is asked again.</summary>
    [Setting("Move-back retry (minutes)", Group = "Logins", Order = 8,
        Help = "How long before a move back the tab couldn't take is asked again.")]
    [SettingRange(1, 1440)]
    public int FailoverBackRetryMinutes { get; set; } = OrchestratorSettings.DefaultFailoverBackRetryMinutes;

    // ── Reviews ────────────────────────────────────────────────────────────

    /// <summary>Lines changed past which a Sonnet ticket's diff gets one Opus review before it lands.</summary>
    [Setting("Review diffs over (lines)", Group = "Reviews", Order = 1,
        Help = "Lines changed past which a Sonnet ticket's diff gets one Opus review before it lands. 0 reviews every one; -1 none for size.")]
    [SettingRange(-1, 1000000)]
    public int ReviewDiffLines { get; set; } = 300;

    /// <summary>The most diff text the reviewer is sent; past it the rest is cut, and it's told so.</summary>
    [Setting("Review diff size cap (characters)", Group = "Reviews", Order = 1,
        Help = "The most diff text the Opus reviewer is sent; past it the rest is cut, and the reviewer is told so.")]
    [SettingRange(1000, 100000000)]
    public int ReviewDiffMaxChars { get; set; } = OrchestratorSettings.DefaultReviewDiffMaxChars;

    /// <summary>How long the Opus reviewer process may run before it's stopped.</summary>
    [Setting("Review time limit (minutes)", Group = "Reviews", Order = 1,
        Help = "How long the Opus reviewer process may run before it's stopped.")]
    [SettingRange(1, 1440)]
    public int ReviewTimeoutMinutes { get; set; } = OrchestratorSettings.DefaultReviewTimeoutMinutes;

    /// <summary>Whether the other vendor reviews a ticket's commits when it closes.</summary>
    [Setting("Cross-review closed tickets", Group = "Reviews", Order = 2,
        Help = "When a ticket closes, the vendor that didn't write its commits (Codex for Claude's, Claude for Codex's) reviews them, and each finding is filed under the ticket as a proposed fix. Spends the reviewing vendor's usage.")]
    public bool CrossReviewOnClose { get; set; }

    /// <summary>The fewest independent streams on one login for the pace cool-off to apply.</summary>
    [Setting("Cool-off needs at least (streams)", Group = "Pacing", Order = 10,
        Help = "The fewest independent streams on one login (CLIs spending at once, or one CLI's running subagents) for the pace cool-off to slow new subagent starts (M.ORCH-T785/M.ORCH-T1767).")]
    [SettingRange(1, 1000)]
    public int CoolOffMinClis { get; set; } = OrchestratorSettings.DefaultCoolOffMinClis;

    /// <summary>How much of the end of a CLI's screen is read for its usage meter.</summary>
    [Setting("Usage screen tail kept (characters)", Group = "Pacing", Order = 20,
        Help = "How many characters of the end of a CLI's screen are kept and searched for its usage meter.")]
    [SettingRange(1024, 10000000)]
    public int ScreenUsageTailChars { get; set; } = OrchestratorSettings.DefaultScreenUsageTailChars;

    /// <summary>The most one turn is assumed to cost when the stop lead is sized.</summary>
    [Setting("Most one turn is assumed to cost (tokens)", Group = "Pacing", Order = 20,
        Help = "The most fresh tokens one turn is assumed to cost when the pace's lead before the stop is sized: resumed turns have rewritten 180-410k of context each.")]
    [SettingRange(1000, 100000000)]
    public long BudgetTurnCap { get; set; } = OrchestratorSettings.DefaultBudgetTurnCap;

    /// <summary>How long a session's ticket cost is kept after its last use.</summary>
    [Setting("Ticket costs kept (days)", Group = "Tickets", Order = 20,
        Help = "How long a session's recorded ticket cost is kept after its last use; the ticket cost estimates are made from what is kept.")]
    [SettingRange(1, 3650)]
    public int TicketCostsKeepDays { get; set; } = OrchestratorSettings.DefaultTicketCostsKeepDays;

    /// <summary>The weekly allowance log entries kept.</summary>
    [Setting("Weekly allowance log entries kept", Group = "Logins", Order = 20,
        Help = "How many entries of the weekly allowance's own log are kept, oldest dropped first.")]
    [SettingRange(1, 1000000)]
    public int WeeklyAllowanceKeepLog { get; set; } = OrchestratorSettings.DefaultWeeklyAllowanceKeepLog;

    /// <summary>The login lock log entries kept.</summary>
    [Setting("Login lock log entries kept", Group = "Logins", Order = 20,
        Help = "How many entries of the login lock's own log are kept, oldest dropped first.")]
    [SettingRange(1, 1000000)]
    public int LoginLockKeepLog { get; set; } = OrchestratorSettings.DefaultLoginLockKeepLog;

    /// <summary>How many of the most recent complete limit hits of each kind the learned limit is the median of.</summary>
    [Setting("Learned limit: recent hits used", Group = "Pacing", Order = 20,
        Help = "The learned 5-hour and weekly limits are the median of this many of the most recent complete limit hits of each kind.")]
    [SettingRange(1, 1000)]
    public int LimitCalibrationRecentHits { get; set; } = OrchestratorSettings.DefaultLimitCalibrationRecentHits;

    /// <summary>How recently a looping session must have written to be reported.</summary>
    [Setting("Loop watchdog: recent write window (minutes)", Group = "Health", Order = 20,
        Help = "A session whose loop was found counts only if its transcript was written within this many minutes.")]
    [SettingRange(1, 100000)]
    public int WatchdogRecentMinutes { get; set; } = OrchestratorSettings.DefaultWatchdogRecentMinutes;

    /// <summary>How recently a transcript was written for it to be read on every poll.</summary>
    [Setting("Transcript reader: hot window (minutes)", Group = "Health", Order = 20,
        Help = "A transcript written this recently is read every poll instead of waiting for the next full check.")]
    [SettingRange(1, 100000)]
    public int TranscriptHotMinutes { get; set; } = OrchestratorSettings.DefaultTranscriptHotMinutes;

    /// <summary>How often every transcript is opened regardless of its age.</summary>
    [Setting("Transcript reader: full check every (minutes)", Group = "Health", Order = 20,
        Help = "How often every transcript is opened again, however quiet.")]
    [SettingRange(1, 100000)]
    public int TranscriptFullCheckMinutes { get; set; } = OrchestratorSettings.DefaultTranscriptFullCheckMinutes;

    /// <summary>How long one reading of every session-context state file is reused.</summary>
    [Setting("Session context: reuse a reading for (ms)", Group = "Health", Order = 20,
        Help = "Every session's state file is read once and reused this long, instead of by each caller each time.")]
    [SettingRange(1, 60000)]
    public int ContextLoadCacheMilliseconds { get; set; } = OrchestratorSettings.DefaultContextLoadCacheMilliseconds;

    /// <summary>How many times a second an arranged window is put back before it's let go.</summary>
    [Setting("Arrange: put a window back at most (times a second)", Group = "Health", Order = 20,
        Help = "An arranged window something else moves is put back in its cell; past this many times in one second it's let go, so two programs never fight over it.")]
    [SettingRange(1, 100)]
    public int ArrangeHoldMaxSnaps { get; set; } = OrchestratorSettings.DefaultArrangeHoldMaxSnaps;

    /// <summary>The narrowest an arranged window may be.</summary>
    [Setting("Arrange: narrowest window (px)", Group = "Health", Order = 20,
        Help = "Arrange never makes columns narrower than this, counting the width a pinned sidebar leaves. Windows Terminal won't go below about 466, so a smaller number lets windows overlap.")]
    [SettingRange(100, 10000)]
    public int ArrangeMinWidth { get; set; } = OrchestratorSettings.DefaultArrangeMinWidth;

    /// <summary>The shortest an arranged window may be.</summary>
    [Setting("Arrange: shortest window (px)", Group = "Health", Order = 20,
        Help = "Arrange never makes rows shorter than this.")]
    [SettingRange(50, 10000)]
    public int ArrangeMinHeight { get; set; } = OrchestratorSettings.DefaultArrangeMinHeight;

    /// <summary>The last tool calls looked at for a loop.</summary>
    [Setting("Loop detector: calls looked at", Group = "Health", Order = 20,
        Help = "How many of a session's most recent tool calls are looked at for a repeated identical call.")]
    [SettingRange(2, 10000)]
    public int LoopDetectorWindow { get; set; } = OrchestratorSettings.DefaultLoopDetectorWindow;

    /// <summary>Identical calls among the window that make a loop.</summary>
    [Setting("Loop detector: repeats that make a loop", Group = "Health", Order = 20,
        Help = "The same tool with the same input this many times among the calls looked at is a loop.")]
    [SettingRange(2, 10000)]
    public int LoopDetectorThreshold { get; set; } = OrchestratorSettings.DefaultLoopDetectorThreshold;

    /// <summary>How long past due a reminder is sent before it is called late.</summary>
    [Setting("Reminder counted late after (minutes)", Group = "Alerts", Order = 20,
        Help = "A reminder sent this long after it was due is announced as sent late.")]
    [SettingRange(1, 100000)]
    public int ReminderLateMinutes { get; set; } = OrchestratorSettings.DefaultReminderLateMinutes;

    /// <summary>How long the sender holds after a Psst timeout.</summary>
    [Setting("Reminder retry after a timeout (minutes)", Group = "Alerts", Order = 20,
        Help = "How long the reminder sender waits after Psst times out before it tries again.")]
    [SettingRange(1, 100000)]
    public int ReminderAfterTimeoutMinutes { get; set; } = OrchestratorSettings.DefaultReminderAfterTimeoutMinutes;

    /// <summary>How long sent reminders are kept.</summary>
    [Setting("Sent reminders kept (days)", Group = "Alerts", Order = 20,
        Help = "Reminders already sent are dropped from the book after this many days.")]
    [SettingRange(1, 3650)]
    public int ReminderKeepSentDays { get; set; } = OrchestratorSettings.DefaultReminderKeepSentDays;

    /// <summary>The window the API spend rate is measured over.</summary>
    [Setting("API spend rate window (hours)", Group = "Budget", Order = 20,
        Help = "The recent spend per hour is measured over this many hours.")]
    [SettingRange(1, 8760)]
    public int ApiSpendRateWindowHours { get; set; } = OrchestratorSettings.DefaultApiSpendRateWindowHours;

    /// <summary>How long hourly API spend is kept.</summary>
    [Setting("API spend history kept (days)", Group = "Budget", Order = 20,
        Help = "Hourly API spend rows older than this many days are dropped.")]
    [SettingRange(1, 3650)]
    public int ApiSpendKeepDays { get; set; } = OrchestratorSettings.DefaultApiSpendKeepDays;

    /// <summary>How long before a billing switch asks again.</summary>
    [Setting("Billing switch retry after (minutes)", Group = "Budget", Order = 20,
        Help = "How long before a billing switch asks a CLI again, or enforces again when its tab couldn't be asked.")]
    [SettingRange(1, 100000)]
    public int BillingSwitchRetryMinutes { get; set; } = OrchestratorSettings.DefaultBillingSwitchRetryMinutes;

    /// <summary>How often the status stream sends a heartbeat.</summary>
    [Setting("Status stream heartbeat every (seconds)", Group = "Dashboard", Order = 20,
        Help = "How often the status stream sends a heartbeat line.")]
    [SettingRange(1, 3600)]
    public int StatusHeartbeatSeconds { get; set; } = OrchestratorSettings.DefaultStatusHeartbeatSeconds;

    /// <summary>How long a silent status stream is waited on.</summary>
    [Setting("Status stream silent for (seconds)", Group = "Dashboard", Order = 20,
        Help = "A status stream that sends nothing for this long is dropped and connected again.")]
    [SettingRange(5, 3600)]
    public int StatusSilentSeconds { get; set; } = OrchestratorSettings.DefaultStatusSilentSeconds;

    /// <summary>The longest wait between tries to connect to the status stream again.</summary>
    [Setting("Status stream reconnect wait (seconds)", Group = "Dashboard", Order = 20,
        Help = "The longest wait between tries to connect to the daemon's status stream again. The first wait is 1 second, doubled after each failed try up to this.")]
    [SettingRange(1, 3600)]
    public int StatusReconnectMaxSeconds { get; set; } = OrchestratorSettings.DefaultStatusReconnectMaxSeconds;

    /// <summary>How old a hook's taken mail is before it is stale.</summary>
    [Setting("Hook mail taken stale after (minutes)", Group = "Scheduler", Order = 20,
        Help = "Mail a hook took this long ago is not marked read, it is offered again.")]
    [SettingRange(1, 100000)]
    public int MailStaleMinutes { get; set; } = OrchestratorSettings.DefaultMailStaleMinutes;

    /// <summary>How often the daemon looks at the mailbox.</summary>
    [Setting("Mail look every (seconds)", Group = "Scheduler", Order = 20,
        Help = "How often the daemon looks for mail to hand a CLI.")]
    [SettingRange(1, 3600)]
    public int MailEverySeconds { get; set; } = OrchestratorSettings.DefaultMailEverySeconds;

    /// <summary>The fewest repos holding a file for it to count as a convention.</summary>
    [Setting("Convention audit: fewest repos with a file", Group = "Health", Order = 20,
        Help = "A file name must be in at least this many repos before the audit calls it a convention.")]
    [SettingRange(2, 10000)]
    public int ConventionAuditMinRepos { get; set; } = OrchestratorSettings.DefaultConventionAuditMinRepos;

    /// <summary>The share of eligible repos that must have a file for it to be a convention.</summary>
    [Setting("Convention audit: share that must have it", Group = "Health", Order = 20,
        Help = "A repo is flagged as missing a convention when at least this share of eligible repos have it.")]
    [SettingRange(0.01, 1)]
    public double ConventionAuditMissingThreshold { get; set; } = OrchestratorSettings.DefaultConventionAuditMissingThreshold;

    /// <summary>The most ticket events one look at the activity feed reads; a burst past it is read on the next look.</summary>
    [Setting("Ticket feed events per look", Group = "Tickets", Order = 20,
        Help = "The most ticket events one look at the ticket activity feed reads; a burst past it is read on the next look.")]
    [SettingRange(1, 1000000)]
    public int TicketActivityFeedBatch { get; set; } = OrchestratorSettings.DefaultTicketActivityFeedBatch;

    /// <summary>The most ticket histories one closed-ticket read opens, newest first.</summary>
    [Setting("Closed-ticket history reads per call", Group = "Tickets", Order = 20,
        Help = "The most ticket histories one closed-ticket read opens, newest tickets first, so a big repo doesn't make one call read thousands.")]
    [SettingRange(1, 1000000)]
    public int ClosedTicketMaxHistoryReads { get; set; } = OrchestratorSettings.DefaultClosedTicketMaxHistoryReads;

    /// <summary>The most uncommitted paths an orphaned-ticket record keeps and a prompt names.</summary>
    [Setting("Orphaned ticket paths named", Group = "Tickets", Order = 20,
        Help = "The most uncommitted paths an orphaned-ticket record keeps and its prompt names.")]
    [SettingRange(1, 10000)]
    public int OrphanWatchMaxPaths { get; set; } = OrchestratorSettings.DefaultOrphanWatchMaxPaths;

    /// <summary>Runs in a row at one head that didn't complete before the main-line suite gives up on that commit.</summary>
    [Setting("Main tests: incomplete runs before giving up", Group = "Tickets", Order = 20,
        Help = "After this many main-line suite runs in a row at one head that didn't complete (timeout, file lock, tool missing), that commit is given up on and said once.")]
    [SettingRange(1, 1000)]
    public int MainTestsMaxIncomplete { get; set; } = OrchestratorSettings.DefaultMainTestsMaxIncomplete;

    /// <summary>How many failing tests a branch test report names; the rest are counted.</summary>
    [Setting("Branch test failures named", Group = "Tickets", Order = 20,
        Help = "How many failing tests a branch's local test report names; the rest are only counted.")]
    [SettingRange(1, 10000)]
    public int BranchTestMaxNamedFailures { get; set; } = OrchestratorSettings.DefaultBranchTestMaxNamedFailures;

    /// <summary>The fewest past tickets a same-repo-and-type or same-type pool needs before a cost estimate uses it.</summary>
    [Setting("Cost estimate pool needs (tickets)", Group = "Tickets", Order = 20,
        Help = "The fewest past tickets a same-repo-and-type or same-type pool needs before a new ticket's cost estimate uses it; otherwise the next wider pool is used.")]
    [SettingRange(1, 100000)]
    public int TicketCostsMinBasis { get; set; } = OrchestratorSettings.DefaultTicketCostsMinBasis;

    /// <summary>Task costs needed before a work-unit budget is suggested.</summary>
    [Setting("Work-unit suggestion needs (task costs)", Group = "Tickets", Order = 20,
        Help = "The fewest known task costs the work-unit report needs before it suggests a budget.")]
    [SettingRange(1, 100000)]
    public int WorkUnitsMinSuggestBasis { get; set; } = OrchestratorSettings.DefaultWorkUnitsMinSuggestBasis;

    /// <summary>How much later than its first forecast a milestone may project, as a share of the original span, before it is at risk.</summary>
    [Setting("Milestone slip margin (share of span)", Group = "Tickets", Order = 20,
        Help = "How much later than the milestone's own first forecast its projection may be, as a share of the original span, before it is flagged at risk.")]
    [SettingRange(0, 10)]
    public double MilestoneForecastSlipMargin { get; set; } = OrchestratorSettings.DefaultMilestoneForecastSlipMargin;

    /// <summary>The days of closings a milestone forecast measures throughput over.</summary>
    [Setting("Milestone forecast window (days)", Group = "Tickets", Order = 20,
        Help = "The days of closed tickets, today included, that a milestone's forecast measures its throughput over.")]
    [SettingRange(1, 365)]
    public int MilestoneForecastWindowDays { get; set; } = OrchestratorSettings.DefaultMilestoneForecastWindowDays;

    /// <summary>Where a window should end; one on course to end below it gets the under-target warning before the reset.</summary>
    [Setting("Under-target warning below (%)", Group = "Pacing", Order = 20,
        Help = "A 5-hour window on course to end below this percent, with no CLI holding a ticket it would work, gets the Needs-you under-target warning an hour and 30 minutes before its reset.")]
    [SettingRange(1, 100)]
    public double UnderTargetPercent { get; set; } = OrchestratorSettings.DefaultUnderTargetPercent;

    /// <summary>The working time between an agent's tool calls the pace delay is added to.</summary>
    [Setting("Pacer: seconds between tool calls", Group = "Pacing", Order = 20,
        Help = "The working time between an agent's tool calls that the per-call hold is added to when the pacer estimates what a held draw would burn unheld.")]
    [SettingRange(1, 3600)]
    public double PacerStepSeconds { get; set; } = OrchestratorSettings.DefaultPacerStepSeconds;

    /// <summary>The week's points the readings must have risen by before the week-per-5-hour ratio is trusted.</summary>
    [Setting("Weekly ratio: smallest week rise (points)", Group = "Pacing", Order = 20,
        Help = "The week's points the readings must have risen by, with the 5-hour rise, before the week-per-5-hour-point ratio is trusted.")]
    [SettingRange(0.1, 100)]
    public double WeeklyMinWeekRise { get; set; } = OrchestratorSettings.DefaultWeeklyMinWeekRise;

    /// <summary>Below this reported percent the report is too coarse to size a limit by.</summary>
    [Setting("Limit sizing: smallest percent", Group = "Pacing", Order = 20,
        Help = "Below this reported whole percent the report is too coarse to size a token limit by (at 2%, half a point is 25%).")]
    [SettingRange(1, 100)]
    public double ReportedMinPercent { get; set; } = OrchestratorSettings.DefaultReportedMinPercent;

    /// <summary>The smallest percent change in Claude's reports to size a token limit by.</summary>
    [Setting("Limit sizing: smallest rise (points)", Group = "Pacing", Order = 20,
        Help = "The smallest rise in Claude's reported percent to size a 5-hour token limit by: whole-percent reports are off by one at each end, so smaller rises are too coarse.")]
    [SettingRange(1, 100)]
    public double ReportedMinDeltaPercent { get; set; } = OrchestratorSettings.DefaultReportedMinDeltaPercent;

    /// <summary>The percent of the window a gap in Claude's reports must have spent to make it blind.</summary>
    [Setting("Ledger: blind gap spent (%)", Group = "Pacing", Order = 20,
        Help = "The percent of the 5-hour window a gap in Claude's meter reports must have spent (with the 15-minute minimum gap) for the ledger to grade it Blind.")]
    [SettingRange(0, 100)]
    public double PaceLedgerMinGapPercent { get; set; } = OrchestratorSettings.DefaultPaceLedgerMinGapPercent;

    /// <summary>The pacing target the pace ledger and the stop hold every call from.</summary>
    [Setting("Ledger: stop target (%)", Group = "Pacing", Order = 20,
        Help = "The percent of the 5-hour window the hooks' stop holds every call from; the pace ledger counts minutes at or above it and grades overshoot past it.")]
    [SettingRange(1, 100)]
    public double PaceLedgerTargetPercent { get; set; } = OrchestratorSettings.DefaultPaceLedgerTargetPercent;

    /// <summary>A 5-hour window ending at or above this percent with no limit hit meets the goal in the pace ledger.</summary>
    [Setting("Ledger: window met goal from (%)", Group = "Pacing", Order = 20,
        Help = "A 5-hour window ending at or above this percent with no limit hit is graded Ok in the pace ledger; below it, Under.")]
    [SettingRange(1, 100)]
    public double PaceLedgerOkPercent { get; set; } = OrchestratorSettings.DefaultPaceLedgerOkPercent;

    /// <summary>How many days a closed epic still counts toward the Roadmap percent.</summary>
    [Setting("Roadmap: closed epics kept (days)", Group = "Dashboard", Order = 101,
        Help = "A closed epic still counts toward the Roadmap percent beside the Dashboard menu's Roadmap item for this many days.")]
    [SettingRange(0, 365)]
    public int RoadmapClosedEpicDays { get; set; } = OrchestratorSettings.DefaultRoadmapClosedEpicDays;

    /// <summary>The share of a leaf being worked that counts as done in the Roadmap percent.</summary>
    [Setting("Roadmap: credit for work in progress", Group = "Dashboard", Order = 102,
        Help = "The share of a ticket being worked that counts as done in the Roadmap percent (0 counts none of it, 1 all of it).")]
    [SettingRange(0, 1)]
    public double RoadmapWorkingCredit { get; set; } = OrchestratorSettings.DefaultRoadmapWorkingCredit;

    /// <summary>Wildcards (* and ?) for files whose change by a Sonnet ticket always gets that review: the gates, pacing and git landing.</summary>
    [Setting("Risky files", Group = "Reviews", Order = 2,
        Help = "Wildcards (* and ?) for files whose change by a Sonnet ticket always gets that review: the gates, pacing and git landing.")]
    public List<string> RiskyFiles { get; set; } = [.. OrchestratorSettings.DefaultRiskyFiles];

    // ── Alerts ─────────────────────────────────────────────────────────────

    /// <summary>Who's texted through Psst when a login reaches its own cutoff: a Psst contact (ryan) or a US number.</summary>
    [Setting("Text cutoff alerts to", Group = "Alerts", Order = 1,
        Help = "Who's texted through Psst when a login reaches its own cutoff: a Psst contact (ryan) or a US number. Empty follows Global's alert recipient; none texts nobody.")]
    public string PsstAlertTo { get; set; } = "";

    /// <summary>Text the alert recipient through Psst when something new waits on the owner in the inbox, once per item.</summary>
    [Setting("Text new inbox items", Group = "Alerts", Order = 1,
        Help = "Text the alert recipient through Psst when something new waits on you in the owner inbox (orchestrator inbox): a ticket to approve, one parked as waiting-on-owner, a stale or orphaned ticket nobody picked up, a login to sign in again. Once per item, never repeated. Off, the inbox still lists them.")]
    public bool InboxAlerts { get; set; } = true;

    /// <summary>Text the alert recipient through Psst each time a reminder that nags comes due.</summary>
    [Setting("Text reminders that nag", Group = "Alerts", Order = 1,
        Help = "Text the alert recipient through Psst each time a reminder that nags (orchestrator remind add) comes due on its backoff, until it's dismissed or its ticket closes. Off, it's still a dashboard toast and a phone push.")]
    public bool NagAlerts { get; set; } = true;

    /// <summary>Local-time windows when messages to the owner that aren't urgent are held, like 22:00-07:00.</summary>
    [Setting("Quiet hours for messages to you", Group = "Alerts", Order = 1,
        Help = "Local-time windows, like 22:00-07:00, when pushes and texts to you that aren't urgent are held; they come as one message when the window ends. Urgent ones and reminders set for a time always come. Empty holds nothing. The Scheduler's Quiet hours only pause allocate.")]
    public List<string> OwnerQuietHours { get; set; } = [];

    /// <summary>Minutes in which the same message to the owner isn't sent again unless it's urgent; 0 sends every one.</summary>
    [Setting("Don't repeat a message within (minutes)", Group = "Alerts", Order = 1,
        Help = "Minutes in which the same push or text isn't sent to you again. Urgent ones always come. 0 sends every one.")]
    public int OwnerDedupeMinutes { get; set; }

    /// <summary>How many messages held over quiet hours are spelled out in the one sent when they end.</summary>
    [Setting("Held messages listed", Group = "Alerts", Order = 1,
        Help = "How many of the messages held over your quiet hours the one sent when they end spells out, the latest ones; the rest are counted.")]
    public int OwnerDigestLines { get; set; } = OrchestratorSettings.DefaultOwnerDigestLines;

    /// <summary>A URL that takes a plain-text POST, like an ntfy.sh topic, for phone pushes.</summary>
    [Setting("Push alerts to", Group = "Alerts", Order = 2, Help = "A URL that takes a plain-text POST, like an ntfy.sh topic, for phone pushes. Empty sends nothing.")]
    [UrlSetting]
    public string? NotifyUrl { get; set; }

    /// <summary>Free GB on any drive the work writes to (system, worktree, workspace, Temp, Release) under which the daemon alerts.</summary>
    [Setting("Disk warning (free GB)", Group = "Alerts", Order = 3, Help = "Free GB on any drive the work writes to (system, worktree, workspace, Temp, Release) under which the daemon alerts. 0 turns the watch off.")]
    [SettingRange(0, 100000)]
    public double DiskWarnGb { get; set; } = 20;

    /// <summary>Free GB under which the disk alert is urgent.</summary>
    [Setting("Disk critical (free GB)", Group = "Alerts", Order = 4, Help = "Free GB under which the disk alert is urgent.")]
    [SettingRange(0, 100000)]
    public double DiskCriticalGb { get; set; } = 5;

    /// <summary>Free GB on the temp drive under which agent-made temp (ended sessions, stale scratch builds) is deleted, oldest first.</summary>
    [Setting("Disk self-cleanup (free GB)", Group = "Alerts", Order = 5, Help = "Free GB on the temp drive under which agent-made temp (ended sessions, stale scratch builds) is deleted, oldest first. 0 turns it off.")]
    [SettingRange(0, 100000)]
    public double DiskCleanupGb { get; set; } = 30;

    /// <summary>The hard disk floor: free GB on any drive the work writes to (system, worktree, workspace, Temp, Release) under which no new work starts, once a self-cleanup has run and the drive is still under it.</summary>
    [Setting("Disk floor: hold new work (free GB)", Group = "Alerts", Order = 5, Help = "Free GB on any drive the work writes to (system, worktree, workspace, Temp, Release) under which no new work starts (no tickets handed out, no new CLI, no main-line tests or branch builds), once a self-cleanup has run and the drive is still under it. Running work is never stopped. 0 turns the hold off.")]
    [SettingRange(0, 100000)]
    public double DiskHoldGb { get; set; } = 5;

    /// <summary>GB a held drive must be clear of the disk floor before new work starts again.</summary>
    [Setting("Disk floor: resume margin (GB)", Group = "Alerts", Order = 5, Help = "GB a held drive must be clear of the disk floor before new work starts again, so a drive hovering on the floor doesn't flap.")]
    [SettingRange(0, 100000)]
    public double DiskHoldResumeMarginGb { get; set; } = 2;

    /// <summary>Hours a %TEMP%\claude session folder is kept whatever the free space: older, with nothing in it written for as long, it goes once its session isn't running; a running session keeps its folder and loses only scratchpad entries that old and that quiet.</summary>
    [Setting("Keep session temp (hours)", Group = "Alerts", Order = 10,
        Help = "Hours a %TEMP%\\claude session folder is kept whatever the free space: older, with nothing in it written for as long, it goes once its session isn't running; a running session keeps its folder and loses only scratchpad entries that old and that quiet. 0 turns it off.")]
    [SettingRange(0, 8760)]
    public double TempRetentionHours { get; set; } = OrchestratorSettings.DefaultTempRetentionHours;

    /// <summary>Hours a claimed ticket's own scratch dir (its agent's ORCH_SCRATCH) is leased for in the resource ledger; claiming it again renews it.</summary>
    [Setting("Ticket scratch dir lease (hours)", Group = "Alerts", Order = 11,
        Help = "Hours a claimed ticket's own scratch dir (its agent's ORCH_SCRATCH) is leased for in the resource ledger; claiming it again renews it. Past it, a sweeper may reclaim it even if the claim never ended. 0 means no expiry: kept until released.")]
    [SettingRange(0, 8760)]
    public double ScratchLeaseHours { get; set; } = OrchestratorSettings.DefaultScratchLeaseHours;

    /// <summary>The ledger sweep deletes nothing and only writes what it would delete, with bytes, to the disk-cleanup log.</summary>
    [Setting("Ledger sweep: dry run", Group = "Alerts", Order = 12,
        Help = "On, the ledger sweep (scratch dirs and temp files whose owner is gone or whose ticket is delivered, crash leftovers in %TEMP%, stale bin/obj in the daemon's worktrees) deletes nothing and only writes what it would delete, with bytes, to the disk-cleanup log. orchestrator disk-cleanup --ledger shows the plan; --ledger-run runs it for real whatever this says.")]
    public bool LedgerSweepDryRun { get; set; } = true;

    /// <summary>Minutes nothing may have been written in a ledger entry's folder before the sweep deletes it.</summary>
    [Setting("Ledger sweep: quiet before delete (minutes)", Group = "Alerts", Order = 13,
        Help = "Minutes nothing may have been created or written in a ledger entry's folder before the sweep deletes it, even once its owner is gone or its ticket is delivered. 0: no wait.")]
    [SettingRange(0, 525600)]
    public double LedgerSweepQuietMinutes { get; set; } = 30;

    /// <summary>Hours a crash leftover in %TEMP% no ledger row covers must be old and quiet before the sweep deletes it.</summary>
    [Setting("Ledger sweep: crash leftovers older than (hours)", Group = "Alerts", Order = 14,
        Help = "Hours a crash leftover in %TEMP% that no ledger row covers (orchestrator-review-*.txt, mindattic-token-check-*) must be old and quiet before the sweep deletes it. 0 turns that sweep off.")]
    [SettingRange(0, 8760)]
    public double LedgerSweepLeftoverHours { get; set; } = 24;

    /// <summary>Hours a daemon worktree's bin/obj must have gone unwritten before the sweep deletes them.</summary>
    [Setting("Ledger sweep: stale bin/obj older than (hours)", Group = "Alerts", Order = 15,
        Help = "Hours the bin and obj folders of a daemon worktree (main-tests, main-bisect, local-tests, merge-main, branch-*) must have gone unwritten, with no build or test running there, before the sweep deletes them. The worktree itself is never deleted. 0 turns it off.")]
    [SettingRange(0, 8760)]
    public double LedgerSweepBuildOutputHours { get; set; } = 72;

    /// <summary>Days a released ledger row whose folder is gone is kept as history before the sweep drops it.</summary>
    [Setting("Ledger sweep: keep released rows (days)", Group = "Alerts", Order = 16,
        Help = "Days a released resource-ledger row whose folder is gone is kept as history before the sweep drops it. 0 keeps them.")]
    [SettingRange(0, 3650)]
    public double LedgerSweepHistoryDays { get; set; } = 30;

    /// <summary>Seconds the background daemon waits before starting its loop again after it died; doubles with each consecutive failure up to the cap below.</summary>
    [Setting("Daemon restart wait (s)", Group = "Scheduler", Order = 90, Help = "Seconds the background daemon waits before starting its loop again after it died; doubles with each consecutive failure up to the cap below.")]
    [SettingRange(1, 3600)]
    public double DaemonRestartSeconds { get; set; } = 15;

    /// <summary>The longest the daemon waits between restarts of its loop.</summary>
    [Setting("Daemon restart wait cap (s)", Group = "Scheduler", Order = 91, Help = "The longest the daemon waits between restarts of its loop.")]
    [SettingRange(1, 86400)]
    public double DaemonRestartMaxSeconds { get; set; } = 300;

    /// <summary>How long whoever asks Scheduler's job for the daemon waits for it to be up before starting it directly.</summary>
    [Setting("Daemon start wait (s)", Group = "Scheduler", Order = 91, Help = "How long whoever asks Scheduler's Orchestrator.Daemon job for the daemon waits for it to be up before starting it directly.")]
    [SettingRange(5, 600)]
    public double DaemonAskWaitSeconds { get; set; } = 30;

    /// <summary>Seconds between UiHost's and the gateway's checks that a daemon runs; one missing at two checks in a row is asked for.</summary>
    [Setting("Daemon watch (s)", Group = "Scheduler", Order = 91, Help = "Seconds between UiHost's and the gateway's checks that a daemon runs. One missing at two checks in a row is asked for from Scheduler's job.")]
    [SettingRange(5, 3600)]
    public double DaemonWatchSeconds { get; set; } = 30;

    /// <summary>Seconds between the daemon's scans for tool processes (find, git, node, dotnet...) that dead agents left behind.</summary>
    [Setting("Reap leaked tool processes every (s)", Group = "Scheduler", Order = 93,
        Help = "Seconds between the daemon's scans for tool processes (find, git, node, dotnet...) that dead agents left behind. Each scan is a WMI query.")]
    [SettingRange(1, 86400)]
    public double ReapEverySeconds { get; set; } = 60;

    /// <summary>Handles past which a tool process under a live agent is killed as runaway.</summary>
    [Setting("Reap a tool process past (handles)", Group = "Scheduler", Order = 94,
        Help = "Handles past which a tool process under a live agent is killed as runaway.")]
    [SettingRange(1000, 10000000)]
    public int ReapMaxHandles { get; set; } = (int)Sessions.ProcessReaper.MaxHandleCount;

    /// <summary>Minutes past which a find, rg or grep under a live agent is killed as runaway.</summary>
    [Setting("Reap a search running past (minutes)", Group = "Scheduler", Order = 95,
        Help = "Minutes past which a find, rg or grep under a live agent is killed as runaway. Builds and tests are never killed for age.")]
    [SettingRange(1, 10080)]
    public double ReapSearchMaxMinutes { get; set; } = 30;

    /// <summary>Minutes between cleanups of unused side-by-side CliHost, Gateway and TermViewer versions.</summary>
    [Setting("Remove old CliHost versions every (minutes)", Group = "Scheduler", Order = 96,
        Help = "Minutes between cleanups of unused side-by-side CliHost, Gateway and TermViewer versions.")]
    [SettingRange(1, 10080)]
    public double TermHostCleanupMinutes { get; set; } = 30; // legacy runtime name, kept so live CLIs and v163 peers keep working

    /// <summary>Minutes until a cleanup of old side-by-side versions that failed is tried again.</summary>
    [Setting("Retry a failed version cleanup after (minutes)", Group = "Scheduler", Order = 97,
        Help = "Minutes until a cleanup of old side-by-side versions that failed is tried again.")]
    [SettingRange(1, 10080)]
    public double TermHostCleanupRetryMinutes { get; set; } = 5; // legacy runtime name, kept so live CLIs and v163 peers keep working

    /// <summary>Hours between prunes of the CLI cycler's old marks.</summary>
    [Setting("Prune old CLI marks every (hours)", Group = "Scheduler", Order = 98, Help = "Hours between prunes of the CLI cycler's old marks.")]
    [SettingRange(1, 8760)]
    public double CliMarksPruneHours { get; set; } = 24;

    /// <summary>Minutes between looks for ended sessions' %TEMP%\claude folders to delete.</summary>
    [Setting("Delete ended sessions' temp every (minutes)", Group = "Scheduler", Order = 99,
        Help = "Minutes between looks for ended sessions' %TEMP%\\claude folders to delete.")]
    [SettingRange(1, 10080)]
    public double SessionTempPruneMinutes { get; set; } = 10;

    /// <summary>Seconds the daemon's liveness jobs share one process scan (M.ORCH-T2976).</summary>
    [Setting("Share one process scan for (seconds)", Group = "Scheduler", Order = 99,
        Help = "Seconds the temp pruning, ledger sweep and disk cleanup reuse one whole-machine process scan before running another; a Claude CLI starting or exiting forces a new one. 0 scans for each job.")]
    [SettingRange(0, 600)]
    public double LivenessScanCacheSeconds { get; set; } = 45;

    /// <summary>Minutes a move of a CLI to another login may wait for the CLI to show up there before it has failed.</summary>
    [Setting("Fail a CLI move after (minutes)", Group = "Scheduler", Order = 99,
        Help = "Minutes a move of a CLI to another login may wait for the CLI to show up there before it has failed. A move restarts the CLI at its next idle point, which can wait out a long turn.")]
    [SettingRange(1, 10080)]
    public double MoveTimeoutMinutes { get; set; } = 30;

    /// <summary>Minutes a move whose CLI has ended may take to come back on the new login before it has failed.</summary>
    [Setting("Fail a move whose CLI ended after (minutes)", Group = "Scheduler", Order = 99,
        Help = "Minutes a move whose CLI has ended may take to come back on the new login before it has failed.")]
    [SettingRange(1, 10080)]
    public double MoveGoneAfterMinutes { get; set; } = 5;

    /// <summary>Seconds between the Team Wall's looks at this machine's and each gateway's sessions.</summary>
    [Setting("Team Wall refresh every (s)", Group = "Scheduler", Order = 99,
        Help = "Seconds between the Team Wall's looks at this machine's registry and each gateway's sessions.")]
    [SettingRange(1, 3600)]
    public double TeamWallRefreshSeconds { get; set; } = 10;

    /// <summary>Minutes past a window's reset before a stopped CLI is woken.</summary>
    [Setting("Wake a stopped CLI after reset + (minutes)", Group = "Scheduler", Order = 99,
        Help = "Minutes past a window's reset before a CLI that stopped for it is woken, so the meter probe and the status catch up first.")]
    [SettingRange(0, 1440)]
    public double LimitWakeGraceMinutes { get; set; } = 1;

    /// <summary>Hours past the reset after which a stop is forgotten.</summary>
    [Setting("Forget a stop older than (hours)", Group = "Scheduler", Order = 99,
        Help = "Hours past a window's reset (or the pace's hold) after which a stopped CLI is left alone rather than woken late.")]
    [SettingRange(0.1, 720)]
    public double LimitWakeForgetHours { get; set; } = 6;

    /// <summary>Minutes past the reset a resume recorded at the wall is due.</summary>
    [Setting("Resume recorded at the wall due after reset + (minutes)", Group = "Scheduler", Order = 99,
        Help = "Minutes past the reset a resume recorded at the wall for a CLI that froze over the limit is due.")]
    [SettingRange(0, 1440)]
    public double LimitResumeDelayMinutes { get; set; } = 1;

    /// <summary>How far a new reset estimate may move before a recorded resume is rewritten.</summary>
    [Setting("Keep a recorded resume within (minutes)", Group = "Scheduler", Order = 99,
        Help = "How far a new estimate of the reset may move from a resume already recorded for it before that resume is rewritten.")]
    [SettingRange(0, 1440)]
    public double LimitResetDriftMinutes { get; set; } = 15;

    /// <summary>Seconds past its window's reset a hosted CLI frozen mid-work at its login's stop is sent /do (M.ORCH-T5033).</summary>
    [Setting("Send /do after a stop's reset + (seconds)", Group = "Scheduler", Order = 99,
        Help = "Seconds past the reset (the 5-hour one, or the weekly one for an Ultra login or a weekly stop) that each hosted CLI frozen mid-work at its login's stop is sent /do, once its login is back under its cutoffs.")]
    [SettingRange(0, 86400)]
    public int ResumeAfterStopDelaySeconds { get; set; } = 60;

    /// <summary>Minutes past a ScheduleWakeup's due time it still counts as pending for the park check.</summary>
    [Setting("Park: wake grace (min)", Group = "Scheduler", Order = 100,
        Help = "Minutes past a ScheduleWakeup's due time it still counts as pending, so an idle CLI isn't parked just before its wake's turn starts.")]
    [SettingRange(0, 1440)]
    public double ParkWakeGraceMinutes { get; set; } = 2;

    /// <summary>Days a CronCreate counts as pending for the park check.</summary>
    [Setting("Park: cron life (days)", Group = "Scheduler", Order = 101,
        Help = "Days a CronCreate counts as pending for the park check; Claude Code expires a session's recurring jobs after seven.")]
    [SettingRange(0.01, 365)]
    public double ParkCronLifeDays { get; set; } = 7;

    /// <summary>Hours a ScheduleWakeup with an unreadable delay counts as pending for the park check.</summary>
    [Setting("Park: unknown wake life (h)", Group = "Scheduler", Order = 102,
        Help = "Hours a ScheduleWakeup whose delay can't be read counts as pending for the park check.")]
    [SettingRange(0.01, 8760)]
    public double ParkUnknownWakeLifeHours { get; set; } = 24;

    /// <summary>Seconds between copies of the settings, assignments and state into data/orchestrator.db, where the hooks read them.</summary>
    [Setting("Mirror SQL Server into orchestrator.db every (s)", Group = "Scheduler", Order = 100,
        Help = "Seconds between copies of the settings, assignments and state into data/orchestrator.db, where the hooks read them.")]
    [SettingRange(5, 86400)]
    public double MirrorSeconds { get; set; } = 60;

    /// <summary>Longest the daemon's start spends moving the rows left in the SQLite files into SQL Server (M.ORCH-T5097).</summary>
    [Setting("Retire the SQLite files within (s)", Group = "Scheduler", Order = 101,
        Help = "Longest the daemon's start spends moving the rows left in data/orchestrator.db and orchestrator.local.db into SQL Server before both are renamed aside; past it both stay as they are until the next start.")]
    [SettingRange(5, 3600)]
    public double SqliteRetireSeconds { get; set; } = 120;

    /// <summary>Minutes between tries of tickets db sync while the ticket database has changed.</summary>
    [Setting("Sync the ticket database every (minutes)", Group = "Scheduler", Order = 101,
        Help = "Minutes between tries of tickets db sync while the ticket database has changed.")]
    [SettingRange(1, 10080)]
    public double TicketsDbSyncMinutes { get; set; } = 10;

    /// <summary>Minutes between commits of data/orchestrator.db and its dump while it has changed.</summary>
    [Setting("Commit orchestrator.db every (minutes)", Group = "Scheduler", Order = 102,
        Help = "Minutes between commits of data/orchestrator.db and its dump while it has changed.")]
    [SettingRange(1, 10080)]
    public double OrchestratorDbSyncMinutes { get; set; } = 10;

    /// <summary>The least minutes between two tabs opened for the same org when none of its members runs /allocate.</summary>
    [Setting("Org reach: one tab per org every (minutes)", Group = "Scheduler", Order = 103,
        Help = "The least minutes between two tabs opened for the same org when none of its members runs /allocate.")]
    [SettingRange(1, 10080)]
    public double OrgReachSpacingMinutes { get; set; } = 5;

    /// <summary>On (the default): each task of a branch the owner assigned to a user starts in its own CLI tab on their login.</summary>
    [Setting("Start assigned branches' tasks", Group = "Scheduler", Order = 106,
        Help = "On (the default): when you assign a branch on Tickets Desktop's Roadmap to a user, each of its open tasks starts in its own CLI tab on that user's login, one per task, while they're signed in and their pace has room.")]
    public bool AssignedDispatchEnabled { get; set; } = true;

    /// <summary>The most assigned-branch task CLIs open at once on one user's login.</summary>
    [Setting("Assigned tasks: most CLIs per login", Group = "Scheduler", Order = 107,
        Help = "The most assigned-branch task CLIs open at once on one user's login.")]
    [SettingRange(1, 64)]
    public double AssignedDispatchMaxPerLogin { get; set; } = 10;

    /// <summary>Seconds between the daemon's looks for assigned-branch tasks to start.</summary>
    [Setting("Assigned tasks: look every (s)", Group = "Scheduler", Order = 108,
        Help = "Seconds between the daemon's looks for assigned-branch tasks to start.")]
    [SettingRange(5, 3600)]
    public double AssignedDispatchCheckSeconds { get; set; } = 60;

    /// <summary>Seconds between the feature test gate's looks for an assigned branch whose tasks are all done.</summary>
    [Setting("Feature test gate: look every (s)", Group = "Scheduler", Order = 109,
        Help = "Seconds between the feature test gate's looks for an assigned branch (labelled gate:tests) whose tasks are all done; one is found, its repo's full suite runs on main with no LLM, closing the branch when it passes and filing a fix task per failing test when it doesn't.")]
    [SettingRange(5, 3600)]
    public double FeatureGateCheckSeconds { get; set; } = 60;

    /// <summary>Minutes one feature-gate suite may run before it's ended and counted as not completed.</summary>
    [Setting("Feature test gate: suite timeout (minutes)", Group = "Scheduler", Order = 115,
        Help = "Minutes one feature-gate suite may run before it's ended and counted as not completed; it's tried again later.")]
    [SettingRange(1, 1440)]
    public double FeatureGateTimeoutMinutes { get; set; } = 90;

    /// <summary>Seconds the repo gates wait for one gate's step before the others go on without it.</summary>
    [Setting("Repo gates: wait for one gate (s)", Group = "Scheduler", Order = 116,
        Help = "Seconds the daemon's repo gates (main-line suites, feature and release gates, branch builds) wait for one gate to look for work before the others go on without it. A suite or build it starts isn't waited for.")]
    [SettingRange(5, 3600)]
    public double GateStepWaitSeconds { get; set; } = 300;

    /// <summary>Minutes a repo gate's step may run before it's taken for hung.</summary>
    [Setting("Repo gates: hung after (minutes)", Group = "Scheduler", Order = 117,
        Help = "Minutes one repo gate's step may run before it's taken for hung and the gates' lease is let go for a while, so another daemon can run them. Milestone checks build inside their step, so keep it above how long those take.")]
    [SettingRange(10, 1440)]
    public double GateHungMinutes { get; set; } = 180;

    /// <summary>Seconds tickets db sync, and the git calls that commit orchestrator.db, may run before they're killed, so a hung push can't stall the daemon.</summary>
    [Setting("Stop a ticket db sync after (s)", Group = "Scheduler", Order = 104,
        Help = "Seconds tickets db sync, and the git calls that commit orchestrator.db, may run before they're killed, so a hung push can't stall the daemon.")]
    [SettingRange(5, 3600)]
    public double SyncTimeoutSeconds { get; set; } = 120;

    /// <summary>The soonest a signal (a turn ending, a usage report rewritten) brings the daemon's next refresh forward after the last one.</summary>
    [Setting("Early refresh at most every (s)", Group = "Scheduler", Order = 105,
        Help = "The soonest a signal (a turn ending, a usage report rewritten) brings the daemon's next refresh forward after the last one.")]
    [SettingRange(1, 3600)]
    public double RefreshMinGapSeconds { get; set; } = 10;

    /// <summary>Off (the default): work lands on main as always.</summary>
    [Setting("Build work branches (remote host)", Group = "Scheduler", Order = 110,
        Help = "Off (the default): work lands on main as always. On, for the remote host: each origin/work/* branch is built in a worktree of its own, apart from the others, and one that builds is queued for your PC's local test run (orchestrator branches). Your PC never sees a branch.")]
    public bool RemoteBranchBuilds { get; set; }

    /// <summary>How many work branches the host builds at the same time, across every repo.</summary>
    [Setting("Work-branch builds at once", Group = "Scheduler", Order = 111,
        Help = "How many work branches the host builds at the same time, across every repo. Each is a dotnet build of its own.")]
    [SettingRange(1, 32)]
    public double BranchBuildsMaxRunning { get; set; } = OrchestratorSettings.DefaultBranchBuildsMaxRunning;

    /// <summary>Minutes one work-branch build may run before it's stopped and recorded as failed; the branch's next push builds it again.</summary>
    [Setting("Work-branch build timeout (minutes)", Group = "Scheduler", Order = 112,
        Help = "Minutes one work-branch build may run before it's stopped and recorded as failed; the branch's next push builds it again.")]
    [SettingRange(1, 1440)]
    public double BranchBuildsTimeoutMinutes { get; set; } = OrchestratorSettings.DefaultBranchBuildsTimeoutMinutes;

    /// <summary>Seconds between the daemon's looks at each repo's work branches for a head that moved since its last build.</summary>
    [Setting("Look for moved work branches every (s)", Group = "Scheduler", Order = 113,
        Help = "Seconds between the daemon's looks at each repo's work branches for a head that moved since its last build.")]
    [SettingRange(5, 86400)]
    public double BranchBuildsCheckSeconds { get; set; } = OrchestratorSettings.DefaultBranchBuildsCheckSeconds;

    /// <summary>Minutes between the client's Scheduler job's fetches of its host's ready-to-test work branches.</summary>
    [Setting("Fetch the host's ready-to-test branches every (min)", Group = "Scheduler", Order = 114,
        Help = "On the owner's PC (a client) with \"Build work branches (remote host)\" on: minutes between the Scheduler job's fetches of the host's queue of work branches built clean and waiting for a local test run. Fetching runs no test.")]
    [SettingRange(1, 1440)]
    public double BranchQueueFetchMinutes { get; set; } = OrchestratorSettings.DefaultBranchQueueFetchMinutes;

    /// <summary>On the host: minutes after the gateway last saw an invited member that they still count as connected.</summary>
    [Setting("Member counts as connected for (min)", Group = "Gateway", Order = 2,
        Help = "On the host (hub phase 1): how many minutes after the gateway last saw an invited org member (a sign-in, their Team Wall's look at the sessions, a tickets command) they still count as connected, for the dashboard's connected-members readout and orchestrator machine members.")]
    [SettingRange(0.5, 1440)]
    public double MemberConnectedMinutes { get; set; } = OrchestratorSettings.DefaultMemberConnectedMinutes;

    /// <summary>Off (the default): on the host, members only watch, as in hub phase 1.</summary>
    [Setting("Members work their own CLIs (host)", Group = "Gateway", Order = 3,
        Help = "Off (the default): the gateway works exactly as before; members connected to the host only watch. On, on the host (hub phase 2): a CLI's owner is the member whose Claude login it runs on; members start and stop CLIs on their own logins from their PC, and type into their own CLIs once per-member Windows users or 'trusted org' allow it; another member's interact grant on a member's CLI needs that member's consent. Interactive streams are sent uncompressed. Ignored on every machine but the host.")]
    public bool HubMemberSessions { get; set; }

    /// <summary>Off (the default): members type into CLIs on the host only when those run under their own Windows accounts.</summary>
    [Setting("Trusted org: members' CLIs may run as the host's user", Group = "Gateway", Order = 4,
        Help = "Off (the default). On, with 'Members work their own CLIs': you accept that members' CLIs on the host run as the host's one Windows user. That user can read every Claude login's credentials and every DPAPI secret on the host, so any member who can type into a CLI can reach all of them. Only turn it on for an org whose members you trust with each other's logins.")]
    public bool HubTrustedOrg { get; set; }

    /// <summary>Off (the default): every CLI on the host runs as its one Windows user.</summary>
    [Setting("Per-member Windows users (host)", Group = "Gateway", Order = 5,
        Help = "Off (the default). On, with 'Members work their own CLIs': each member's CLIs on the host run under their own Windows account (own profile, own DPAPI scope), set with orchestrator machine isolate <member> <account>. An admin makes the accounts once by hand (docs/REMOTE_HOST.md); the Orchestrator never creates, changes or deletes a Windows account.")]
    public bool HubMemberWindowsUsers { get; set; }

    /// <summary>Seconds a consent request waits for the session owner before the viewer is left watching.</summary>
    [Setting("Consent wait (s)", Group = "Gateway", Order = 6,
        Help = "With 'Members work their own CLIs': when another member's interact grant is first used on a member's CLI, that CLI's owner is asked (a toast on their dashboard, or orchestrator machine consents). With no answer in this many seconds the viewer is left watching, read-only.")]
    [SettingRange(5, 600)]
    public double HubConsentSeconds { get; set; } = OrchestratorSettings.DefaultHubConsentSeconds;

    /// <summary>Seconds the gateway waits for a member's CLI, started under their own Windows account, to come up.</summary>
    [Setting("Member CLI start wait (s)", Group = "Gateway", Order = 6,
        Help = "With 'Members work their own CLIs' and 'Per-member Windows users': how long the gateway waits for a CLI it started under a member's own Windows account to come up (its terminal host to register) before answering their start. A host that comes up later still runs and shows on their Team Wall.")]
    [SettingRange(2, 120)]
    public double HubMemberStartWaitSeconds { get; set; } = OrchestratorSettings.DefaultHubMemberStartWaitSeconds;

    /// <summary>Seconds between a member client's looks at the host for consent requests on their own CLIs.</summary>
    [Setting("Consent check every (s)", Group = "Gateway", Order = 7,
        Help = "On a member's PC connected to the host: how often the dashboard asks the host whether anyone is asking to type into one of your CLIs, to show it as a toast. Keep it well under the consent wait.")]
    [SettingRange(2, 300)]
    public double HubConsentPollSeconds { get; set; } = OrchestratorSettings.DefaultHubConsentPollSeconds;

    /// <summary>How many extra times a write retries taking SQL Server's write lock after it stayed busy past its timeout (each wait longer than the last) before the command fails.</summary>
    [Setting("Database busy retries", Group = "Scheduler", Order = 92, Help = "How many extra times a write retries taking SQL Server's write lock after it stayed busy past its timeout (each wait longer than the last) before the command fails. Raise it when many CLIs and subagents write at once.")]
    [SettingRange(0, 100)]
    public int DbBusyRetries { get; set; } = 6;

    /// <summary>When RAM runs low, no new subagents, CLIs or test runs start and running work finishes; lower still, the newest subagent is shed, then tool calls are refused until memory recovers.</summary>
    [Setting("Memory guard", Group = "Memory", Order = 1,
        Help = "When RAM runs low, no new subagents, CLIs or test runs start and running work finishes; lower still, the newest subagent is shed, then tool calls are refused until memory recovers. /pacing off doesn't turn it off.")]
    public bool MemoryGuard { get; set; } = true;

    /// <summary>How many heavy processes (a game player, an engine build or editor, a long soak) may run on the machine at once; a heavy shell command is refused while that many hold the lease.</summary>
    [Setting("Heavy processes at once", Group = "Memory", Order = 1,
        Help = "How many heavy processes (a game player, a Unity/Unreal/s&box build or editor, a long soak) may run on the machine at once. A shell command matching the heavy pattern list takes a machine-wide lease first and is refused, with who holds it, while that many are held; nothing is killed. 0 turns the lease off.")]
    [SettingRange(0, 64)]
    public int HeavyProcessLimit { get; set; } = OrchestratorSettings.DefaultHeavyProcessLimit;

    /// <summary>More heavy commands for the heavy-process lease, added to the built-in list.</summary>
    [Setting("Heavy commands (extra)", Group = "Memory", Order = 1,
        Help = "More commands that count as heavy processes, added to the built-in list (Unity/Unreal/s&box builds and editors, built game players, soak runners) and a repo's own .agent/heavy-patterns.json, never replacing them. JSON: {\"patterns\":[{\"name\":\"my soak\",\"regex\":\"mysoak\\\\.exe\",\"at\":\"command\"}]} or the bare list; at is command, program or anywhere. Empty adds nothing.")]
    public string HeavyProcessPatterns { get; set; } = "";

    /// <summary>Seconds a heavy lease just taken counts as held before a process running its command must be found.</summary>
    [Setting("Heavy lease grace (seconds)", Group = "Memory", Order = 1,
        Help = "Seconds a heavy-process lease just taken counts as held before a process running its command must be found: the time between the gate letting the command through and its process existing.")]
    [SettingRange(5, 3600)]
    public int HeavyProcessGraceSeconds { get; set; } = OrchestratorSettings.DefaultHeavyProcessGraceSeconds;

    /// <summary>Seconds a heavy lease past its grace still counts as held while the machine's processes can't be listed.</summary>
    [Setting("Heavy lease unverified hold (seconds)", Group = "Memory", Order = 1,
        Help = "Seconds a heavy-process lease past its grace still counts as held while the machine's processes can't be listed to check it; after that it's freed.")]
    [SettingRange(0, 86400)]
    public int HeavyProcessUnknownMaxSeconds { get; set; } = OrchestratorSettings.DefaultHeavyProcessUnknownMaxSeconds;

    /// <summary>Seconds a heavy lease's process may have started before the lease's own time.</summary>
    [Setting("Heavy lease clock slack (seconds)", Group = "Memory", Order = 1,
        Help = "Seconds a process may have started before its heavy-process lease was taken and still count as that lease's process (clocks read apart).")]
    [SettingRange(0, 300)]
    public int HeavyProcessSlackSeconds { get; set; } = OrchestratorSettings.DefaultHeavyProcessSlackSeconds;

    /// <summary>Physical RAM in use under which the guard does nothing: no holds and no subagent cap by free RAM.</summary>
    [Setting("Guard starts at (RAM used %)", Group = "Memory", Order = 1,
        Help = "Physical RAM in use under which the guard does nothing: no holds and no subagent cap by free RAM. Windows 11 keeps RAM full on purpose, so at this line the guard first collects garbage and trims working sets instead of holding work.")]
    [SettingRange(0, 100)]
    public double MemoryGuardStartPercent { get; set; } = 98;

    /// <summary>Percent of all RAM kept free for running work and the PC itself; under it nothing new starts, and running work finishes.</summary>
    [Setting("Keep free (% of RAM)", Group = "Memory", Order = 1,
        Help = "Percent of all RAM kept free for running work and the PC itself. While less is free, nothing new starts (subagents, CLIs, test runs) and running work finishes. Judged always, whatever 'Guard starts at' says. 0 turns it off.")]
    [SettingRange(0, 90)]
    public double MemoryReservePercent { get; set; } = 15;

    /// <summary>How many points more than the kept-free percent must be free before new work starts again.</summary>
    [Setting("Keep free resume margin (points)", Group = "Memory", Order = 1,
        Help = "How many points more than 'Keep free (% of RAM)' must be free before new work starts again.")]
    [SettingRange(0, 50)]
    public double MemoryReserveResumePercent { get; set; } = 2;

    /// <summary>Free RAM under which nothing new starts; running work finishes.</summary>
    [Setting("Hold new work under (free GB)", Group = "Memory", Order = 2, Help = "Free RAM under which nothing new starts; running work finishes.")]
    [SettingRange(0.5, 1024)]
    public double MemoryTightGb { get; set; } = 4;

    /// <summary>Free RAM under which the newest /allocate subagent is stopped each minute and its ticket requeued.</summary>
    [Setting("Shed a subagent under (free GB)", Group = "Memory", Order = 3, Help = "Free RAM under which the newest /allocate subagent is stopped each minute and its ticket requeued.")]
    [SettingRange(0.25, 1024)]
    public double MemoryCriticalGb { get; set; } = 2;

    /// <summary>Free RAM under which every agent's tool calls are refused so turns end, until memory recovers.</summary>
    [Setting("Refuse tool calls under (free GB)", Group = "Memory", Order = 4, Help = "Free RAM under which every agent's tool calls are refused so turns end, until memory recovers.")]
    [SettingRange(0.1, 1024)]
    public double MemoryEmergencyGb { get; set; } = 1;

    /// <summary>What one more subagent is assumed to take: it starts only while free RAM less this stays above the hold line.</summary>
    [Setting("RAM per subagent (GB)", Group = "Memory", Order = 5, Help = "What one more subagent is assumed to take: it starts only while free RAM less this stays above the hold line.")]
    [SettingRange(0.1, 64)]
    public double MemoryPerSubagentGb { get; set; } = 1;

    /// <summary>Commit charge (percent of RAM plus a fixed pagefile) at or past which new work holds even with free RAM over the GB line above.</summary>
    [Setting("Hold new work past (commit %)", Group = "Memory", Order = 6, Help = "Commit charge (percent of RAM plus a fixed pagefile) at or past which new work holds even with free RAM over the GB line above.")]
    [SettingRange(1, 100)]
    public double MemoryTightCommitPercent { get; set; } = 80;

    /// <summary>Commit charge percent at or past which the newest /allocate subagent is stopped each minute.</summary>
    [Setting("Shed a subagent past (commit %)", Group = "Memory", Order = 7, Help = "Commit charge percent at or past which the newest /allocate subagent is stopped each minute.")]
    [SettingRange(1, 100)]
    public double MemoryCriticalCommitPercent { get; set; } = 88;

    /// <summary>Commit charge percent at or past which every agent's tool calls are refused until memory recovers.</summary>
    [Setting("Refuse tool calls past (commit %)", Group = "Memory", Order = 8, Help = "Commit charge percent at or past which every agent's tool calls are refused until memory recovers.")]
    [SettingRange(1, 100)]
    public double MemoryEmergencyCommitPercent { get; set; } = 94;

    /// <summary>How far clear of a level's free-GB line a reading must be before the guard steps back down from it.</summary>
    [Setting("Resume margin (free GB)", Group = "Memory", Order = 9, Help = "How far clear of a level's free-GB line a reading must be before the guard steps back down from it.")]
    [SettingRange(0, 1024)]
    public double MemoryResumeMarginGb { get; set; } = 2;

    /// <summary>How far clear of a level's commit-percent line a reading must be before the guard steps back down from it.</summary>
    [Setting("Resume margin (commit points)", Group = "Memory", Order = 10, Help = "How far clear of a level's commit-percent line a reading must be before the guard steps back down from it.")]
    [SettingRange(0, 100)]
    public double MemoryResumeMarginCommit { get; set; } = 5;

    /// <summary>Seconds between the guard's reads of free RAM and commit charge; readings in between reuse the last.</summary>
    [Setting("Read RAM every (s)", Group = "Memory", Order = 11, Help = "Seconds between the guard's reads of free RAM and commit charge; readings in between reuse the last.")]
    [SettingRange(1, 3600)]
    public double MemorySampleSeconds { get; set; } = 5;

    /// <summary>Seconds a reading must stay clear of a level's line (by the resume margins) before the guard steps down a level.</summary>
    [Setting("Step down after clear for (s)", Group = "Memory", Order = 12,
        Help = "Seconds a reading must stay clear of a level's line (by the resume margins) before the guard steps down a level.")]
    [SettingRange(0, 3600)]
    public double MemorySettleSeconds { get; set; } = 60;

    /// <summary>Commit charge at or past which no new work starts, judged always (below the guard's start line and with a system-managed pagefile too).</summary>
    [Setting("Always hold new work past (commit %)", Group = "Memory", Order = 12,
        Help = "Commit charge (percent of the commit limit as it stands now) at or past which no new work starts, judged always: below the guard's start line and with a system-managed pagefile too. Near the edge only, so it never holds work back while there's room.")]
    [SettingRange(1, 100)]
    public double AdmissionCommitTightPercent { get; set; } = 95;

    /// <summary>Always-judged commit charge percent at or past which the newest /allocate subagent is stopped each minute.</summary>
    [Setting("Always shed a subagent past (commit %)", Group = "Memory", Order = 12,
        Help = "Commit charge percent, judged always, at or past which the newest /allocate subagent is stopped each minute.")]
    [SettingRange(1, 100)]
    public double AdmissionCommitCriticalPercent { get; set; } = 97;

    /// <summary>Always-judged commit charge percent at or past which every agent's tool calls are refused.</summary>
    [Setting("Always refuse tool calls past (commit %)", Group = "Memory", Order = 12,
        Help = "Commit charge percent, judged always, at or past which every agent's tool calls are refused until it recovers.")]
    [SettingRange(1, 100)]
    public double AdmissionCommitEmergencyPercent { get; set; } = 99;

    /// <summary>Kernel handles open on the whole machine at or past which no new work starts.</summary>
    [Setting("Hold new work past (handles)", Group = "Memory", Order = 12,
        Help = "Kernel handles open on the whole machine at or past which no new work starts; running work finishes. Judged always.")]
    [SettingRange(10_000, 100_000_000)]
    public int AdmissionHandleTightCount { get; set; } = 2_000_000;

    /// <summary>Machine-wide kernel handles at or past which the newest /allocate subagent is stopped each minute.</summary>
    [Setting("Shed a subagent past (handles)", Group = "Memory", Order = 12,
        Help = "Kernel handles open on the whole machine at or past which the newest /allocate subagent is stopped each minute.")]
    [SettingRange(10_000, 100_000_000)]
    public int AdmissionHandleCriticalCount { get; set; } = 2_500_000;

    /// <summary>Machine-wide kernel handles at or past which every agent's tool calls are refused.</summary>
    [Setting("Refuse tool calls past (handles)", Group = "Memory", Order = 12,
        Help = "Kernel handles open on the whole machine at or past which every agent's tool calls are refused until they come back down.")]
    [SettingRange(10_000, 100_000_000)]
    public int AdmissionHandleEmergencyCount { get; set; } = 3_000_000;

    /// <summary>How far under a level's handle line a reading must be before the guard steps back down from it.</summary>
    [Setting("Resume margin (handles)", Group = "Memory", Order = 12,
        Help = "How far under a level's handle line a reading must be before the guard steps back down from it.")]
    [SettingRange(0, 100_000_000)]
    public int AdmissionResumeMarginHandles { get; set; } = 100_000;

    /// <summary>Commit charge one more subagent is assumed to take.</summary>
    [Setting("Commit per subagent (GB)", Group = "Memory", Order = 12,
        Help = "Commit charge one more subagent is assumed to take: it starts only while the commit charge plus this stays under the commit hold line.")]
    [SettingRange(0.1, 64)]
    public double AdmissionPerSubagentCommitGb { get; set; } = 1.5;

    /// <summary>Kernel handles one more subagent is assumed to open.</summary>
    [Setting("Handles per subagent", Group = "Memory", Order = 12,
        Help = "Kernel handles one more subagent is assumed to open: it starts only while the machine's handles plus this stay under the handle hold line.")]
    [SettingRange(100, 10_000_000)]
    public int AdmissionPerSubagentHandles { get; set; } = 20_000;

    /// <summary>Whether the daemon learns what one running agent costs this machine.</summary>
    [Setting("Learn the cost per agent", Group = "Memory", Order = 12,
        Help = "The daemon measures what the Claude processes on this machine hold (RAM, commit, handles) divided by the agents running, smooths it, and admission counts with that, held between the min and max below. Off, the per-subagent settings above are used as they are.")]
    public bool AgentCostLearn { get; set; } = true;

    /// <summary>How far each new reading moves the learned per-agent cost.</summary>
    [Setting("Cost learning weight", Group = "Memory", Order = 12,
        Help = "How far each new reading moves the learned per-agent cost (0-1): small is steady, 1 takes each reading as it is.")]
    [SettingRange(0.01, 1)]
    public double AgentCostLearnWeight { get; set; } = 0.2;

    /// <summary>The least RAM the learned per-agent cost may be counted at.</summary>
    [Setting("Learned RAM per agent, min (GB)", Group = "Memory", Order = 12, Help = "The least RAM the learned per-agent cost is counted at.")]
    [SettingRange(0.05, 64)]
    public double MemoryPerSubagentMinGb { get; set; } = 0.25;

    /// <summary>The most RAM the learned per-agent cost may be counted at.</summary>
    [Setting("Learned RAM per agent, max (GB)", Group = "Memory", Order = 12, Help = "The most RAM the learned per-agent cost is counted at.")]
    [SettingRange(0.05, 64)]
    public double MemoryPerSubagentMaxGb { get; set; } = 4;

    /// <summary>The least commit charge the learned per-agent cost may be counted at.</summary>
    [Setting("Learned commit per agent, min (GB)", Group = "Memory", Order = 12, Help = "The least commit charge the learned per-agent cost is counted at.")]
    [SettingRange(0.05, 64)]
    public double AdmissionPerSubagentCommitMinGb { get; set; } = 0.5;

    /// <summary>The most commit charge the learned per-agent cost may be counted at.</summary>
    [Setting("Learned commit per agent, max (GB)", Group = "Memory", Order = 12, Help = "The most commit charge the learned per-agent cost is counted at.")]
    [SettingRange(0.05, 64)]
    public double AdmissionPerSubagentCommitMaxGb { get; set; } = 6;

    /// <summary>The fewest kernel handles the learned per-agent cost may be counted at.</summary>
    [Setting("Learned handles per agent, min", Group = "Memory", Order = 12, Help = "The fewest kernel handles the learned per-agent cost is counted at.")]
    [SettingRange(100, 10_000_000)]
    public int AdmissionPerSubagentHandlesMin { get; set; } = 2_000;

    /// <summary>The most kernel handles the learned per-agent cost may be counted at.</summary>
    [Setting("Learned handles per agent, max", Group = "Memory", Order = 12, Help = "The most kernel handles the learned per-agent cost is counted at.")]
    [SettingRange(100, 10_000_000)]
    public int AdmissionPerSubagentHandlesMax { get; set; } = 100_000;

    /// <summary>The max server memory the daemon keeps localhost's SQL Server at, applied with sp_configure when it changes.</summary>
    [Setting("SQL Server max memory (MB)", Group = "Memory", Order = 13,
        Help = "The max server memory the daemon keeps localhost's SQL Server at, applied with sp_configure when it changes. 0 (the default) leaves SQL Server's own setting alone; any other value under 4096 is raised to 4096, since 1024 crashed it (error 17300).")]
    [SettingRange(0, 1048576)]
    public double SqlServerMaxMemoryMb { get; set; } = OrchestratorSettings.DefaultSqlServerMaxMemoryMb;

    /// <summary>Seconds between two looks of the daemon's machine care, each starting the housekeeping that is due.</summary>
    [Setting("Machine care every (s)", Group = "Alerts", Order = 63,
        Help = "Seconds between two looks of the daemon's machine care: the RAM guard, the disk floor, cleanup and health checks, each on its own interval or at every look.")]
    [SettingRange(1, 86400)]
    public double MachineCareSeconds { get; set; } = 15;

    /// <summary>Seconds a published machine reading counts for before its readers measure for themselves.</summary>
    [Setting("Machine readings go stale after (s)", Group = "Alerts", Order = 63,
        Help = "Seconds a published RAM or drive reading counts for. A dashboard that finds an older one measures for itself.")]
    [SettingRange(1, 86400)]
    public double MachineCareStaleSeconds { get; set; } = 60;

    /// <summary>Minutes a machine care job may run before it is said to be stuck.</summary>
    [Setting("Machine care stuck after (min)", Group = "Alerts", Order = 63,
        Help = "Minutes one housekeeping job may run before the log says it is stuck. The other jobs run on meanwhile.")]
    [SettingRange(0.1, 1440)]
    public double MachineCareStuckMinutes { get; set; } = 10;

    /// <summary>Seconds between the daemon's samples of handles, commit charge and free RAM for the machine-health alert.</summary>
    [Setting("Sample machine health every (s)", Group = "Alerts", Order = 63,
        Help = "Seconds between the daemon's samples of handles, commit charge and free RAM for the machine-health alert.")]
    [SettingRange(1, 86400)]
    public double HealthSampleSeconds { get; set; } = 30;

    /// <summary>Milliseconds each Flow rate is taken over, and between the Flow sampler's samples (M.ORCH-T3907).</summary>
    [Setting("Flow rate window (ms)", Group = "Dashboard", Order = 95,
        Help = "Milliseconds each rate on the Flow tab (bytes and messages per second on every link) is taken over, and between its samples. Links count all the time; rates are worked out only while a Flow tab is open. SideBar's own samples wait for its poll setting when that is longer.")]
    [SettingRange(100, 60000)]
    public int FlowSampleMs { get; set; } = 1000;

    /// <summary>Minutes of Flow rates each edge keeps in its history ring (M.ORCH-T3907).</summary>
    [Setting("Flow history (minutes)", Group = "Dashboard", Order = 95,
        Help = "Minutes of rates each link on the Flow tab keeps for its history, one per rate window; the oldest falls off as a new one comes in.")]
    [SettingRange(1, 1440)]
    public int FlowHistoryMinutes { get; set; } = 15;

    /// <summary>Seconds an edge may hold queued data with nothing sent before flow.health reads it degraded (M.ORCH-T3964).</summary>
    [Setting("Flow stalled link degraded (seconds)", Group = "Dashboard", Order = 95,
        Help = "Seconds a link on the Flow tab may have data waiting to be sent with nothing going out before it shows degraded.")]
    [SettingRange(1, 3600)]
    public int FlowStallDegradedSeconds { get; set; } = 10;

    /// <summary>Seconds an edge may hold queued data with nothing sent before flow.health reads it unhealthy (M.ORCH-T3964).</summary>
    [Setting("Flow stalled link unhealthy (seconds)", Group = "Dashboard", Order = 95,
        Help = "Seconds a link on the Flow tab may have data waiting to be sent with nothing going out before it shows unhealthy.")]
    [SettingRange(1, 3600)]
    public int FlowStallUnhealthySeconds { get; set; } = 30;

    /// <summary>Minutes a chat turn may run with no chat event before flow.health reads it degraded (M.ORCH-T3964).</summary>
    [Setting("Flow silent chat turn degraded (minutes)", Group = "Dashboard", Order = 95,
        Help = "Minutes a chat turn may run with no event from Claude before ChatHost's link to Claude shows degraded on the Flow tab.")]
    [SettingRange(1, 1440)]
    public int FlowChatSilentDegradedMinutes { get; set; } = 5;

    /// <summary>Minutes a chat turn may run with no chat event before flow.health reads it unhealthy (M.ORCH-T3964).</summary>
    [Setting("Flow silent chat turn unhealthy (minutes)", Group = "Dashboard", Order = 95,
        Help = "Minutes a chat turn may run with no event from Claude before ChatHost's link to Claude shows unhealthy on the Flow tab.")]
    [SettingRange(1, 1440)]
    public int FlowChatSilentUnhealthyMinutes { get; set; } = 15;

    /// <summary>Percentage points under a login's cutoff at which flow.health reads it degraded (M.ORCH-T3964).</summary>
    [Setting("Flow login margin (percent)", Group = "Dashboard", Order = 95,
        Help = "Percentage points under a login's 5-hour or weekly cutoff at which the login shows degraded on the Flow tab; at the cutoff it shows unhealthy.")]
    [SettingRange(0, 50)]
    public int FlowLoginMarginPercent { get; set; } = 5;

    /// <summary>Seconds after a host starts during which flow.health reads it restarting, degraded (M.ORCH-T3964).</summary>
    [Setting("Flow host restarting (seconds)", Group = "Dashboard", Order = 95,
        Help = "Seconds after UiHost, ChatHost, the Gateway or the daemon started during which the Flow tab shows it restarting, degraded.")]
    [SettingRange(0, 3600)]
    public int FlowHostRestartSeconds { get; set; } = 60;

    /// <summary>Seconds a Flow node, edge or login must stay unhealthy before the person gets a notice about it (M.ORCH-T3982).</summary>
    [Setting("Flow notice after (seconds)", Group = "Dashboard", Order = 95,
        Help = "Seconds a box, link or login on the Flow tab must stay unhealthy before a notice says so; one that recovers sooner raises none. Each raises one notice, cleared once it recovers.")]
    [SettingRange(0, 3600)]
    public int FlowNoticeAfterSeconds { get; set; } = 30;

    /// <summary>Seconds UiHost waits after starting ChatHost before it starts one again, the first restart's wait (M.ORCH-T4723).</summary>
    [Setting("ChatHost restart wait (seconds)", Group = "Dashboard", Order = 95,
        Help = "When ChatHost stops, UiHost starts it again, but never sooner than this after its last start. The wait doubles each time ChatHost stops soon after starting.")]
    [SettingRange(5, 3600)]
    public int ChatHostRestartSeconds { get; set; } = 30;

    /// <summary>Longest wait in seconds between ChatHost restarts while each one exits soon after starting (M.ORCH-T4723).</summary>
    [Setting("ChatHost restart wait, longest (seconds)", Group = "Dashboard", Order = 95,
        Help = "The longest the restart wait grows to while ChatHost keeps stopping soon after starting. A ChatHost that runs longer than this resets the wait.")]
    [SettingRange(30, 86400)]
    public int ChatHostRestartMaxSeconds { get; set; } = 300;

    /// <summary>The most times a second the team wall reads one watched terminal tab's screen text (M.ORCH-T4072).</summary>
    [Setting("Team wall reads per second", Group = "Dashboard", Order = 97,
        Help = "The most times a second the team wall reads the screen of each terminal tab it is showing. Only the tabs on the wall are read, and a tile is sent again only when its text changed. The SideBar poll setting applies instead when it is longer.")]
    [SettingRange(1, 20)]
    public int WallReadsPerSecond { get; set; } = 4;

    /// <summary>Growth per day (MB) in a health figure such as a working set that counts as a leak.</summary>
    [Setting("Flag a leak at (MB per day)", Group = "Alerts", Order = 63,
        Help = "Growth per day, in MB, of a machine-health figure such as the daemon's working set that is flagged as a leak (a least-squares slope over at least a day of samples). 0 turns the test off.")]
    [SettingRange(0, 1048576)]
    public double LeakGrowthMbPerDay { get; set; } = 200;

    /// <summary>Growth per day in a handle count that counts as a leak.</summary>
    [Setting("Flag a handle leak at (handles per day)", Group = "Alerts", Order = 63,
        Help = "Growth per day of a handle count that is flagged as a leak (a least-squares slope over at least a day of samples). 0 turns the test off.")]
    [SettingRange(0, 100000000)]
    public double LeakGrowthHandlesPerDay { get; set; } = 5000;

    /// <summary>Hours between the daemon's checks for a system-managed pagefile, which can fill the disk.</summary>
    [Setting("Check the pagefile every (hours)", Group = "Alerts", Order = 64, Help = "Hours between the daemon's checks for a system-managed pagefile, which can fill the disk.")]
    [SettingRange(1, 8760)]
    public double PagefileCheckHours { get; set; } = 24;

    // ── Health (M.ORCH-T2035): the lines the health probes grade each reading against ──

    /// <summary>Free physical RAM under which the health screen grades RAM degraded.</summary>
    [Setting("RAM degraded under (free GB)", Group = "Health", Order = 1, Help = "Free physical RAM under which the health screen grades RAM degraded.")]
    [SettingRange(0, 1024)]
    public double HealthRamDegradedGb { get; set; } = 4;

    /// <summary>Free physical RAM under which the health screen grades RAM unhealthy (and can alert).</summary>
    [Setting("RAM unhealthy under (free GB)", Group = "Health", Order = 2, Help = "Free physical RAM under which the health screen grades RAM unhealthy (and can alert).")]
    [SettingRange(0, 1024)]
    public double HealthRamUnhealthyGb { get; set; } = 2;

    /// <summary>Commit charge (percent of the commit limit) at or past which the health screen grades commit/pagefile degraded.</summary>
    [Setting("Commit degraded past (%)", Group = "Health", Order = 3, Help = "Commit charge (percent of the commit limit) at or past which the health screen grades commit/pagefile degraded.")]
    [SettingRange(1, 100)]
    public double HealthCommitDegradedPercent { get; set; } = 80;

    /// <summary>Commit charge percent at or past which the health screen grades commit/pagefile unhealthy (and can alert).</summary>
    [Setting("Commit unhealthy past (%)", Group = "Health", Order = 4, Help = "Commit charge percent at or past which the health screen grades commit/pagefile unhealthy (and can alert).")]
    [SettingRange(1, 100)]
    public double HealthCommitUnhealthyPercent { get; set; } = 90;

    /// <summary>Free space on any one drive under which the health screen grades that disk degraded.</summary>
    [Setting("Disk degraded under (free GB)", Group = "Health", Order = 5, Help = "Free space on any one drive under which the health screen grades that disk degraded.")]
    [SettingRange(0, 1048576)]
    public double HealthDiskFreeDegradedGb { get; set; } = 20;

    /// <summary>Free space on any one drive under which the health screen grades that disk unhealthy (and can alert).</summary>
    [Setting("Disk unhealthy under (free GB)", Group = "Health", Order = 6, Help = "Free space on any one drive under which the health screen grades that disk unhealthy (and can alert).")]
    [SettingRange(0, 1048576)]
    public double HealthDiskFreeUnhealthyGb { get; set; } = 5;

    /// <summary>Round-trip milliseconds at or past which the health screen grades a link (dashboard, daemon, CliHost, ticket DB, Azure) degraded.</summary>
    [Setting("Link degraded past (ms)", Group = "Health", Order = 11, Help = "Round-trip milliseconds at or past which the health screen grades a link (dashboard, daemon, CliHost, ticket DB, Azure) degraded.")]
    [SettingRange(1, 600000)]
    public double HealthLinkLatencyDegradedMs { get; set; } = 1000;

    /// <summary>Round-trip milliseconds at or past which the health screen grades a link unhealthy (and can alert).</summary>
    [Setting("Link unhealthy past (ms)", Group = "Health", Order = 12, Help = "Round-trip milliseconds at or past which the health screen grades a link unhealthy (and can alert).")]
    [SettingRange(1, 600000)]
    public double HealthLinkLatencyUnhealthyMs { get; set; } = 5000;

    /// <summary>Let the daemon learn each health line from the probes' history: a line the machine's normal reading sits past moves just past it, never looser than its bound below. Off grades on the lines as set.</summary>
    [Setting("Learn the health lines", Group = "Health", Order = 13, Help = "Let the daemon learn each health line from the probes' history: a line the machine's normal reading sits past moves just past it, never looser than its bound below. Off grades on the lines as set.")]
    public bool HealthLearn { get; set; } = true;

    /// <summary>The fewest readings of a check the daemon learns its lines from (60 is half an hour at the 30 s sample).</summary>
    [Setting("Learn from at least (readings)", Group = "Health", Order = 14, Help = "The fewest readings of a check the daemon learns its lines from (60 is half an hour at the 30 s sample).")]
    [SettingRange(1, 100000)]
    public int HealthLearnMinSamples { get; set; } = 60;

    /// <summary>How far past the machine's normal reading (percent of it) a learned degraded line is put.</summary>
    [Setting("Learned line margin (%)", Group = "Health", Order = 15, Help = "How far past the machine's normal reading (percent of it) a learned degraded line is put.")]
    [SettingRange(0, 100)]
    public double HealthLearnMarginPercent { get; set; } = 5;

    /// <summary>The lowest free RAM a learned RAM line may go.</summary>
    [Setting("RAM lines learn no lower than (free GB)", Group = "Health", Order = 16, Help = "The lowest free RAM a learned RAM line may go.")]
    [SettingRange(0, 1048576)]
    public double HealthRamLearnFloorGb { get; set; } = 1;

    /// <summary>The highest commit percent a learned commit line may go.</summary>
    [Setting("Commit lines learn no higher than (%)", Group = "Health", Order = 17, Help = "The highest commit percent a learned commit line may go.")]
    [SettingRange(1, 100)]
    public double HealthCommitLearnCeilingPercent { get; set; } = 97;

    /// <summary>The lowest free space a learned disk line may go.</summary>
    [Setting("Disk lines learn no lower than (free GB)", Group = "Health", Order = 18, Help = "The lowest free space a learned disk line may go.")]
    [SettingRange(0, 1048576)]
    public double HealthDiskFreeLearnFloorGb { get; set; } = 2;

    /// <summary>The highest round-trip milliseconds a learned link line may go.</summary>
    [Setting("Link lines learn no higher than (ms)", Group = "Health", Order = 21, Help = "The highest round-trip milliseconds a learned link line may go.")]
    [SettingRange(1, 600000)]
    public double HealthLinkLatencyLearnCeilingMs { get; set; } = 15000;

    /// <summary>Seconds between the daemon's runs of the machine probe (0: never).</summary>
    [Setting("Run the machine probe every (seconds)", Group = "Health", Order = 22, Help = "Seconds between the daemon's runs of orchestrator probe machine (RAM, commit, handles, disks); 0 never runs it.")]
    [SettingRange(0, 86400)]
    public double HealthProbeMachineSeconds { get; set; } = 30;

    /// <summary>Seconds between the daemon's runs of the links probe (0: never).</summary>
    [Setting("Run the links probe every (seconds)", Group = "Health", Order = 23, Help = "Seconds between the daemon's runs of orchestrator probe links (status stream, ticket database, daemon tick); 0 never runs it.")]
    [SettingRange(0, 86400)]
    public double HealthProbeLinksSeconds { get; set; } = 30;

    /// <summary>Text the alert recipient when a health check turns unhealthy, and when it recovers.</summary>
    [Setting("Text health alerts", Group = "Health", Order = 25, Help = "Text the alert recipient through Psst when a health check turns unhealthy (after the set number in a row), and once when it recovers. Never on every run; degraded never alerts. Off, it's still a dashboard toast and a phone push.")]
    public bool HealthAlerts { get; set; } = true;

    /// <summary>Unhealthy results in a row before a check alerts.</summary>
    [Setting("Alert unhealthy after (results in a row)", Group = "Health", Order = 26, Help = "How many unhealthy results in a row a health check needs before it alerts, so one bad reading doesn't text you.")]
    [SettingRange(1, 100)]
    public int HealthFailureThreshold { get; set; } = 2;

    /// <summary>Non-unhealthy results in a row before an alerted check alerts its recovery.</summary>
    [Setting("Alert recovered after (results in a row)", Group = "Health", Order = 27, Help = "How many results in a row back out of unhealthy an alerted health check needs before it alerts its recovery; more keeps a check hovering at its line from flapping.")]
    [SettingRange(1, 100)]
    public int HealthSuccessThreshold { get; set; } = 1;

    /// <summary>Which reading of the history counts as the machine's normal one (the percentile, worst first).</summary>
    [Setting("Normal reading is the percentile", Group = "Health", Order = 28, Help = "Which reading of the probes' history counts as the machine's normal one when the daemon learns the lines: this percentile, worst first (the mirror percentile for free RAM and disk). 90 means an odd spike never moves a line.")]
    [SettingRange(50, 99.9)]
    public double HealthLearnPercentile { get; set; } = 90;

    /// <summary>How many learned-line moves are kept to read back.</summary>
    [Setting("Keep learned-line moves (count)", Group = "Health", Order = 29, Help = "How many moves of the learned health lines the daemon keeps to read back with their reasons.")]
    [SettingRange(1, 100000)]
    public int HealthLearnChangesKept { get; set; } = 200;

    /// <summary>Seconds before a daemon tick reads degraded.</summary>
    [Setting("Daemon tick degraded after (seconds)", Group = "Health", Order = 30, Help = "How long one daemon tick may run before the daemon:tick check reads degraded.")]
    [SettingRange(1, 86400)]
    public double HealthTickDegradedSeconds { get; set; } = 60;

    /// <summary>Seconds before a daemon tick reads unhealthy.</summary>
    [Setting("Daemon tick unhealthy after (seconds)", Group = "Health", Order = 31, Help = "How long one daemon tick may run before the daemon:tick check reads unhealthy (an alert).")]
    [SettingRange(1, 86400)]
    public double HealthTickUnhealthySeconds { get; set; } = 180;
    /// <summary>Minutes between prunes of old log entries and finished terminal hosts' log files.</summary>
    [Setting("Prune old logs every (minutes)", Group = "Alerts", Order = 65, Help = "Minutes between prunes of old log entries and finished terminal hosts' log files.")]
    [SettingRange(1, 10080)]
    public double LogPruneMinutes { get; set; } = 60;

    /// <summary>The least minutes between two disk self-cleanups while the temp drive stays under its free-GB line.</summary>
    [Setting("Disk self-cleanup at most every (minutes)", Group = "Alerts", Order = 66,
        Help = "The least minutes between two disk self-cleanups while the temp drive stays under its free-GB line.")]
    [SettingRange(1, 10080)]
    public double DiskCleanupEveryMinutes { get; set; } = 5;

    /// <summary>Minutes between GitHub intakes while GitHub intake is on.</summary>
    [Setting("GitHub intake every (minutes)", Group = "Alerts", Order = 67, Help = "Minutes between GitHub intakes while GitHub intake is on.")]
    [SettingRange(5, 10080)]
    public double GitHubIntakeMinutes { get; set; } = 60;

    /// <summary>Hours between the audits the daemon runs by itself.</summary>
    [Setting("Audit every (hours)", Group = "Alerts", Order = 5, Help = "Hours between the audits the daemon runs by itself. 0 means only on demand.")]
    [SettingRange(0, 100000)]
    public int AuditEveryHours { get; set; } = 24;

    /// <summary>Open tickets older than this with nobody on them are listed for grooming.</summary>
    [Setting("Groom tickets older than (days)", Group = "Alerts", Order = 6, Help = "Open tickets older than this with nobody on them are listed for grooming. 0 means never.")]
    [SettingRange(0, 100000)]
    public int GroomAfterDays { get; set; } = 30;

    /// <summary>Days the Orchestrator's MindAttic.Log database keeps its entries before the daemon deletes older ones.</summary>
    [Setting("Keep log entries (days)", Group = "Alerts", Order = 61, Help = "Days the Orchestrator's MindAttic.Log database keeps its entries before the daemon deletes older ones. 0 keeps them for good.")]
    [SettingRange(0, 100000)]
    public int LogKeepDays { get; set; } = 30;

    /// <summary>Rows each batch of the hourly log prune deletes.</summary>
    [Setting("Log prune batch (rows)", Group = "Alerts", Order = 61, Help = "Rows each batch of the log prune deletes, each its own transaction, so the log database's WAL file stays small and other writers get the lock between batches.")]
    [SettingRange(100, 1000000)]
    public int LogPruneBatchRows { get; set; } = 5000;

    /// <summary>Seconds one log prune may spend deleting.</summary>
    [Setting("Log prune time limit (seconds)", Group = "Alerts", Order = 61, Help = "Seconds one log prune may spend deleting old entries; what's left is deleted by the next prune.")]
    [SettingRange(1, 3600)]
    public double LogPruneMaxSeconds { get; set; } = 20;

    /// <summary>Milliseconds the log prune waits for another writer's lock.</summary>
    [Setting("Log database busy wait (ms)", Group = "Alerts", Order = 61, Help = "Milliseconds the log prune waits for another process's lock on the log database instead of failing with 'database is locked'.")]
    [SettingRange(0, 600000)]
    public int LogBusyTimeoutMs { get; set; } = 30000;

    /// <summary>MB of WAL the log database keeps after a checkpoint.</summary>
    [Setting("Log database WAL limit (MB)", Group = "Alerts", Order = 61, Help = "MB the log database's WAL file is cut back to after each checkpoint; every prune also checkpoints it with TRUNCATE.")]
    [SettingRange(0, 4096)]
    public int LogWalLimitMb { get; set; } = 64;

    /// <summary>Days of recent entries the move of the old log file into SQL Server copies.</summary>
    [Setting("Log move window (days)", Group = "Alerts", Order = 61, Help = "Days of recent entries copied from the old MindAttic.Log.db file into SQL Server when the log moves there; older entries stay only in the file, which is renamed aside, not deleted.")]
    [SettingRange(0, 36500)]
    public int LogMoveKeepDays { get; set; } = 14;

    /// <summary>Log entries a process holds in memory for the background writer.</summary>
    [Setting("Log queue (entries)", Group = "Alerts", Order = 61, Help = "Log entries each process holds in memory while a background thread writes them to the log store; past this, new entries are dropped instead of slowing the process. Read when a process starts.")]
    [SettingRange(100, 1000000)]
    public int LogQueueMaxEvents { get; set; } = 10000;

    /// <summary>Milliseconds a CLI command waits at exit for its last log entries to be written.</summary>
    [Setting("Log wait at exit (ms)", Group = "Alerts", Order = 61, Help = "Milliseconds an orchestrator command waits when it finishes for its last log entries to be written; past this they are dropped so the command ends. Read when a process starts.")]
    [SettingRange(0, 60000)]
    public int LogExitWaitMs { get; set; } = 2000;

    /// <summary>Entries of one repeating event written per flood interval.</summary>
    [Setting("Log flood burst (entries)", Group = "Alerts", Order = 61, Help = "Entries of the same event (level, source, message template and exception) written per flood interval before the rest are only counted and reported in one line. Fatal entries are always written. 0 writes every one. Read when a process starts.")]
    [SettingRange(0, 100000)]
    public int LogFloodBurst { get; set; } = 5;

    /// <summary>Seconds of a log flood interval.</summary>
    [Setting("Log flood interval (seconds)", Group = "Alerts", Order = 61, Help = "While an event keeps repeating past the burst, one line per this many seconds says how many were suppressed. 0 writes every one. Read when a process starts.")]
    [SettingRange(0, 86400)]
    public double LogFloodSeconds { get; set; } = 60;

    /// <summary>Distinct events tracked for flood collapsing.</summary>
    [Setting("Log flood tracked events", Group = "Alerts", Order = 61, Help = "Distinct events each process remembers to collapse floods; past this a new event is written without a limit until older ones expire. Read when a process starts.")]
    [SettingRange(10, 100000)]
    public int LogFloodKeys { get; set; } = 1000;

    /// <summary>Days a finished terminal host's own log file is kept before the daemon deletes it.</summary>
    [Setting("Keep terminal host logs (days)", Group = "Alerts", Order = 62, Help = "Days a finished terminal host's own log file is kept before the daemon deletes it. 0 keeps them for good.")]
    [SettingRange(0, 100000)]
    public int TermLogKeepDays { get; set; } = 7;

    /// <summary>KB disk-cleanup.log may grow to before it's rotated.</summary>
    [Setting("Rotate disk-cleanup.log at (KB)", Group = "Alerts", Order = 63, Help = "KB disk-cleanup.log may grow to before the hourly prune rotates it to disk-cleanup.1.log. 0 never rotates it.")]
    [SettingRange(0, 1048576)]
    public int DiskCleanupLogMaxKb { get; set; } = 1024;

    /// <summary>How many rotated copies of disk-cleanup.log are kept (.1 the newest); older ones are deleted.</summary>
    [Setting("Rotated disk-cleanup.logs kept", Group = "Alerts", Order = 63, Help = "Rotated copies of disk-cleanup.log kept (.1 is the newest); older ones are deleted.")]
    [SettingRange(1, 100)]
    public int DiskCleanupLogKeep { get; set; } = 3;

    /// <summary>Hours between the orchestrator database's maintenance runs.</summary>
    [Setting("Database maintenance every (hours)", Group = "Alerts", Order = 63, Help = "Hours between the orchestrator database's maintenance runs: its age-prune, then a SQLite VACUUM when enough of the file is free pages. 0 turns it off.")]
    [SettingRange(0, 8760)]
    public double DbMaintenanceHours { get; set; } = 24;

    /// <summary>Days the database keeps its event rows (term audit, pace gate events).</summary>
    [Setting("Keep database events (days)", Group = "Alerts", Order = 63, Help = "Days the orchestrator database keeps its event rows (terminal audit, pace gate events) before maintenance deletes older ones. 0 keeps them for good.")]
    [SettingRange(0, 100000)]
    public int DbEventKeepDays { get; set; } = 90;

    /// <summary>Days the database keeps its token history (usage by day, ticket costs).</summary>
    [Setting("Keep token history (days)", Group = "Alerts", Order = 63, Help = "Days the orchestrator database keeps its token history (usage by day, ticket costs by last use) before maintenance deletes older rows. 0 keeps it for good.")]
    [SettingRange(0, 100000)]
    public int DbHistoryKeepDays { get; set; }

    /// <summary>Percent of the SQLite file that must be free pages before maintenance VACUUMs it.</summary>
    [Setting("VACUUM when free pages reach (%)", Group = "Alerts", Order = 63, Help = "Percent of the orchestrator's SQLite file that must be free pages before maintenance VACUUMs it, so a file with little to reclaim isn't rewritten (and its committed copy churned) for nothing. 0 VACUUMs every run. SQL Server is never vacuumed.")]
    [SettingRange(0, 100)]
    public double DbVacuumMinFreePercent { get; set; } = 20;

    /// <summary>Days Claude Code keeps session transcripts (each login's cleanupPeriodDays).</summary>
    [Setting("Keep Claude transcripts (days)", Group = "Alerts", Order = 63, Help = "Days Claude Code keeps session transcripts, written into each login's cleanupPeriodDays (a crashed CLI is resumed from its transcript). 0 leaves each login's own value alone.")]
    [SettingRange(0, 36500)]
    public int TranscriptKeepDays { get; set; } = Setup.AgentGate.TranscriptKeepDays;

    /// <summary>Seconds the context gate's Stop hook lets its slow asks run in all (M.ORCH-T2829).</summary>
    [Setting("Stop hook budget (seconds)", Group = "Scheduler", Order = 12,
        Help = "Seconds the context gate's Stop hook lets its slow asks (the ticket database, the workspace scan, the next ticket) run in all, so it still saves and answers before Claude Code kills the hook at 60 seconds.")]
    [SettingRange(5, 50)]
    public int StopHookBudgetSeconds { get; set; } = Setup.AgentGate.StopHookBudgetSeconds;

    /// <summary>The longest, in seconds, the pace gate holds a prompt (M.ORCH-T2829).</summary>
    [Setting("Longest pace hold (seconds)", Group = "Scheduler", Order = 12,
        Help = "The longest the pace gate holds a prompt or tool call before letting it through; kept under the hook's 330-second timeout so a hold is never cut off as a failure.")]
    [SettingRange(10, 320)]
    public int MaxHoldSeconds { get; set; } = Setup.AgentGate.MaxHoldSeconds;

    /// <summary>How often, in seconds, Claude Code re-runs the status line (M.ORCH-T2829).</summary>
    [Setting("Status line refresh (seconds)", Group = "Scheduler", Order = 12,
        Help = "How often Claude Code re-runs the status line, written as its refreshInterval in each login's settings.json when it has none; an idle tab's usage stays fresh at this pace.")]
    [SettingRange(5, 3600)]
    public int StatusLineRefreshSeconds { get; set; } = Setup.AgentGate.StatusLineRefreshSeconds;

    /// <summary>Seconds a stop without a reset time stays latched (M.ORCH-T2829).</summary>
    [Setting("Stop latch fallback (seconds)", Group = "Scheduler", Order = 12,
        Help = "How long a stop from an orchestrator that didn't say when its window resets stays latched in the hooks.")]
    [SettingRange(30, 86400)]
    public int StopLatchFallbackSeconds { get; set; } = Setup.AgentGate.StopLatchFallbackSeconds;

    /// <summary>Seconds a stale status keeps the orchestrator's stop latched (M.ORCH-T3560).</summary>
    [Setting("Stale stop latch (seconds)", Group = "Scheduler", Order = 12,
        Help = "How long the orchestrator's status may stay stale before the hooks ignore its stop latch. Claude's own meter at a cutoff still stops the login with the daemon down.")]
    [SettingRange(300, 604800)]
    public int StaleStopLatchSeconds { get; set; } = Setup.AgentGate.StaleStopLatchSeconds;

    /// <summary>Seconds the pace gate goes on asking for a CLI's /crossrepo and /allocate marks (M.ORCH-T5576).</summary>
    [Setting("Read /crossrepo for up to (seconds)", Group = "Scheduler", Order = 12,
        Help = "How long the hooks go on asking for a CLI's /crossrepo and /allocate when the database doesn't answer, before a call into another repo is refused and has to be made again.")]
    [SettingRange(1, 20)]
    public int GrantReadSeconds { get; set; } = Setup.AgentGate.GrantReadSeconds;

    /// <summary>Seconds an unused subagent slot is kept (M.ORCH-T2829).</summary>
    [Setting("Subagent slot life (seconds)", Group = "Scheduler", Order = 12,
        Help = "How long a subagent slot the gate let through is kept waiting for its SubagentStart before it's taken as never used and freed.")]
    [SettingRange(10, 3600)]
    public int SlotLifeSeconds { get; set; } = Setup.AgentGate.SlotLifeSeconds;

    /// <summary>Seconds an unrefreshed want mark lasts (M.ORCH-T2829).</summary>
    [Setting("Subagent want life (seconds)", Group = "Scheduler", Order = 12,
        Help = "How long a held Agent call's want mark lasts without being refreshed (a waiting gate refreshes its own every 5 seconds) before it's taken as no longer waiting.")]
    [SettingRange(10, 600)]
    public int WantLifeSeconds { get; set; } = Setup.AgentGate.WantLifeSeconds;

    /// <summary>How often, in seconds, the fallback viewers check the dashboard and the sessions while it is down (M.ORCH-T2896).</summary>
    [Setting("Fallback viewer check (seconds)", Group = "Scheduler", Order = 12,
        Help = "How often the daemon checks the dashboard and the sessions while the dashboard is down, to open a fallback window on each live CLI.")]
    [SettingRange(1, 60)]
    public int FallbackViewerCheckSeconds { get; set; } = 1;

    /// <summary>While the dashboard is up, the most seconds between the fallback viewers' looks (M.ORCH-T2896).</summary>
    [Setting("Fallback viewer up backstop (seconds)", Group = "Scheduler", Order = 12,
        Help = "While the dashboard is up the fallback viewers wait on its process exiting, looking again at least this often in case that wait misses it.")]
    [SettingRange(1, 300)]
    public int FallbackViewerUpBackstopSeconds { get; set; } = 5;

    /// <summary>Seconds a started fallback viewer has to claim its slot before the session counts as unviewed again (M.ORCH-T2896).</summary>
    [Setting("Fallback viewer launch grace (seconds)", Group = "Scheduler", Order = 12,
        Help = "How long a started fallback viewer has to claim its session before the session counts as unviewed again.")]
    [SettingRange(5, 600)]
    public int FallbackViewerLaunchGraceSeconds { get; set; } = 20;

    /// <summary>Crashes in a row after which a session's fallback viewer is not reopened this time round (M.ORCH-T2896).</summary>
    [Setting("Fallback viewer crashes before giving up", Group = "Scheduler", Order = 12,
        Help = "After this many crashes in a row a session's fallback viewer isn't reopened until the dashboard has been back and gone down again.")]
    [SettingRange(1, 100)]
    public int FallbackViewerMaxCrashes { get; set; } = 6;

    /// <summary>The longest wait, in seconds, before reopening a crashed fallback viewer (M.ORCH-T2896).</summary>
    [Setting("Fallback viewer longest crash wait (seconds)", Group = "Scheduler", Order = 12,
        Help = "The longest wait before reopening a crashed fallback viewer; the wait doubles from 2 seconds with each crash in a row up to this.")]
    [SettingRange(2, 3600)]
    public int FallbackViewerMaxCrashDelaySeconds { get; set; } = 60;

    /// <summary>Seconds a fallback viewer must run before a crash starts its count over (M.ORCH-T2896).</summary>
    [Setting("Fallback viewer stable run (seconds)", Group = "Scheduler", Order = 12,
        Help = "A fallback viewer that ran this long before it crashed starts its crash count over.")]
    [SettingRange(10, 86400)]
    public int FallbackViewerStableRunSeconds { get; set; } = 120;

    /// <summary>Days the file of a CLI's answered questions is kept (M.ORCH-T5574).</summary>
    [Setting("Keep answered questions (days)", Group = "Scheduler", Order = 12,
        Help = "Days the record of which questions a sidebar answered in a CLI is kept, so none is answered twice.")]
    [SettingRange(1, 365)]
    public int AnsweredQuestionKeepDays { get; set; } = 1;

    /// <summary>Seconds each step of sending keys to a hosted CLI (connect, attach, final writes) may take (M.ORCH-T2897).</summary>
    [Setting("Send keys timeout (seconds)", Group = "Scheduler", Order = 12,
        Help = "How long sending keys to a hosted CLI may take for each step: connecting to its pipe, attaching, and the final writes.")]
    [SettingRange(1, 120)]
    public int TermSendKeysTimeoutSeconds { get; set; } = 5;

    /// <summary>Milliseconds sending keys waits once attached for a frame the host already had queued (M.ORCH-T2897).</summary>
    [Setting("Send keys trailing frame wait (ms)", Group = "Scheduler", Order = 12,
        Help = "Milliseconds sending keys waits, once attached, for a title or exit frame the host already had queued, so an already-exited CLI is caught without waiting on live output.")]
    [SettingRange(50, 10000)]
    public int TermSendKeysTrailingFrameMs { get; set; } = 300;

    /// <summary>Seconds a session found running must stay running before it is trusted as up (M.ORCH-T2897).</summary>
    [Setting("Session still up after (seconds)", Group = "Scheduler", Order = 12,
        Help = "How long a hosted session found running must stay running before it is trusted as up: a CLI whose agent fails to start can register and exit again within a second or two.")]
    [SettingRange(1, 120)]
    public int TermSessionStillUpSeconds { get; set; } = 5;

    /// <summary>How often, in seconds, the registry is polled while waiting for a session to first show as running (M.ORCH-T2897).</summary>
    [Setting("Session up poll (seconds)", Group = "Scheduler", Order = 12,
        Help = "How often the registry is polled while waiting for a hosted session to first show as running.")]
    [SettingRange(1, 60)]
    public int TermSessionPollSeconds { get; set; } = 1;

    /// <summary>Seconds starting a hosted CLI waits, by default, for its host to register (M.ORCH-T2897).</summary>
    [Setting("Host register wait (seconds)", Group = "Scheduler", Order = 12,
        Help = "How long starting a hosted CLI waits, by default, for its host to register.")]
    [SettingRange(1, 300)]
    public int TermLauncherRegisterWaitSeconds { get; set; } = 5;

    /// <summary>Seconds a look at a gateway's /sessions may take before it counts as offline (M.ORCH-T2898).</summary>
    [Setting("Gateway list timeout (seconds)", Group = "Scheduler", Order = 12,
        Help = "How long a look at a gateway's session list may take before that gateway counts as offline.")]
    [SettingRange(1, 120)]
    public int GatewayListSeconds { get; set; } = 6;

    /// <summary>Seconds opening a stream through a gateway may take (M.ORCH-T2898).</summary>
    [Setting("Gateway stream connect timeout (seconds)", Group = "Scheduler", Order = 12,
        Help = "How long opening a stream to a CLI through a gateway may take.")]
    [SettingRange(1, 300)]
    public int GatewayConnectSeconds { get; set; } = 10;

    /// <summary>Minutes a token minted with a gateway key lasts (the gateway's most is 60) (M.ORCH-T2898).</summary>
    [Setting("Gateway token life (minutes)", Group = "Scheduler", Order = 12,
        Help = "How long a token this machine mints from a gateway key lasts before it is renewed; the gateway grants at most 60.")]
    [SettingRange(1, 60)]
    public int GatewayMintMinutes { get; set; } = 60;

    /// <summary>Minutes a tickets command run on the host through its gateway may take, end to end (M.ORCH-T2898).</summary>
    [Setting("Gateway tickets command timeout (minutes)", Group = "Scheduler", Order = 12,
        Help = "How long a tickets command run on the host through its gateway may take, end to end.")]
    [SettingRange(1, 60)]
    public int GatewayTicketsMinutes { get; set; } = 4;

    /// <summary>Minutes the gateway supervisor waits before its first restart of an exited gateway (M.ORCH-T2898).</summary>
    [Setting("Gateway restart first wait (minutes)", Group = "Scheduler", Order = 12,
        Help = "After the team gateway exits, how long the supervisor waits before its first restart; the wait doubles with each failure.")]
    [SettingRange(1, 60)]
    public int GatewayFirstRetryMinutes { get; set; } = 1;

    /// <summary>The longest, in minutes, the gateway supervisor waits between restarts (M.ORCH-T2898).</summary>
    [Setting("Gateway restart longest wait (minutes)", Group = "Scheduler", Order = 12,
        Help = "The longest the gateway supervisor waits between restarts of a gateway that keeps exiting.")]
    [SettingRange(1, 1440)]
    public int GatewayMaxRetryMinutes { get; set; } = 30;

    /// <summary>Minutes a gateway must run to count as healthy, so its restart wait starts over (M.ORCH-T2898).</summary>
    [Setting("Gateway healthy after (minutes)", Group = "Scheduler", Order = 12,
        Help = "A team gateway that has run this long counts as healthy, so its restart wait starts over.")]
    [SettingRange(1, 1440)]
    public int GatewayHealthyMinutes { get; set; } = 10;

    /// <summary>Seconds before its mark a background job's shell may have started (M.ORCH-T2899).</summary>
    [Setting("Background job started before (seconds)", Group = "Scheduler", Order = 12,
        Help = "How long before its mark a background job's shell may have started and still be matched to it: the hook runs once the tool has started the shell, and a pegged machine can take a while.")]
    [SettingRange(10, 3600)]
    public int BackgroundJobStartedBeforeSeconds { get; set; } = 300;

    /// <summary>Seconds after its mark a background job's shell may have started (M.ORCH-T2899).</summary>
    [Setting("Background job started after (seconds)", Group = "Scheduler", Order = 12,
        Help = "How long after its mark a background job's shell may have started (clocks and rounding); a shell started later belongs to a later call.")]
    [SettingRange(1, 300)]
    public int BackgroundJobStartedAfterSeconds { get; set; } = 10;

    /// <summary>Hours after which a background job mark never counts and is deleted (M.ORCH-T2899).</summary>
    [Setting("Background job mark life (hours)", Group = "Scheduler", Order = 12,
        Help = "A background job mark older than this never counts and is deleted, even when its process can't be checked.")]
    [SettingRange(1, 720)]
    public int BackgroundJobMarkLifeHours { get; set; } = 48;

    /// <summary>Hours after which a subagent mark is a stop that never came (M.ORCH-T2899).</summary>
    [Setting("Subagent mark life (hours)", Group = "Scheduler", Order = 12,
        Help = "A running-subagent mark older than this is a stop that never came (its CLI was killed mid-run) and stops counting.")]
    [SettingRange(1, 168)]
    public int SubagentMarkLifeHours { get; set; } = Setup.AgentGate.SubagentMarkLifeHours;

    /// <summary>Minutes a subagent may write nothing before it counts as gone (M.ORCH-T2899).</summary>
    [Setting("Subagent idle life (minutes)", Group = "Scheduler", Order = 12,
        Help = "A running subagent that has written nothing for this long counts as gone though no SubagentStop came; kept above a held tool call plus the Bash tool's 10-minute limit.")]
    [SettingRange(11, 1440)]
    public int SubagentIdleLifeMinutes { get; set; } = 20;

    /// <summary>Minutes an interact grant lasts when no --for is given (M.ORCH-T2899).</summary>
    [Setting("Interact grant default (minutes)", Group = "Scheduler", Order = 12,
        Help = "How long an interact grant on a hosted CLI lasts when no --for is given.")]
    [SettingRange(1, 43200)]
    public int TermGrantDefaultInteractMinutes { get; set; } = 60;

    /// <summary>The longest, in days, a grant may be given for (M.ORCH-T2899).</summary>
    [Setting("Grant longest (days)", Group = "Scheduler", Order = 12,
        Help = "The longest a grant on a hosted CLI may be given for.")]
    [SettingRange(1, 365)]
    public int TermGrantMaxForDays { get; set; } = 30;

    /// <summary>Seconds each git command of a project commit may run before it's given up on (M.ORCH-T2899).</summary>
    [Setting("Project commit git timeout (seconds)", Group = "Scheduler", Order = 12,
        Help = "How long each git command of a project commit may run before it's given up on.")]
    [SettingRange(10, 3600)]
    public int ProjectCommitGitSeconds { get; set; } = 120;

    /// <summary>Seconds each git command of a machine handoff, connect or pull may run (M.ORCH-T2906).</summary>
    [Setting("Machine setup git timeout (seconds)", Group = "Scheduler", Order = 12,
        Help = "How long each git command of orchestrator machine handoff, connect or pull may run before it's given up on.")]
    [SettingRange(10, 3600)]
    public int MachineSetupGitSeconds { get; set; } = 120;

    /// <summary>Minutes a machine handoff's database backups may each run (M.ORCH-T2906).</summary>
    [Setting("Machine handoff db back timeout (minutes)", Group = "Scheduler", Order = 12,
        Help = "How long a machine handoff's orchestrator db back and tickets db server back may each run before it's given up on.")]
    [SettingRange(1, 240)]
    public int MachineSetupDbBackMinutes { get; set; } = 10;

    /// <summary>Minutes a machine handoff's tickets db sync may run (M.ORCH-T2906).</summary>
    [Setting("Machine handoff db sync timeout (minutes)", Group = "Scheduler", Order = 12,
        Help = "How long a machine handoff's tickets db sync may run before it's given up on.")]
    [SettingRange(1, 240)]
    public int MachineSetupDbSyncMinutes { get; set; } = 5;

    /// <summary>Seconds each netsh call for the gateway firewall rule may run (M.ORCH-T2906).</summary>
    [Setting("Firewall rule netsh timeout (seconds)", Group = "Scheduler", Order = 12,
        Help = "How long each netsh call that opens the host's gateway firewall rule may run before it's given up on.")]
    [SettingRange(5, 600)]
    public int MachineSetupNetshSeconds { get; set; } = 20;

    /// <summary>Seconds each winget ask of the daily SQL Server check may run (M.ORCH-T2906).</summary>
    [Setting("SQL Server check winget timeout (seconds)", Group = "Scheduler", Order = 12,
        Help = "How long each winget show or search of the daily SQL Server check may run before it's given up on.")]
    [SettingRange(10, 3600)]
    public int SqlFreshnessWingetSeconds { get; set; } = 180;

    /// <summary>Seconds each git command of the daily SQL Server check may run (M.ORCH-T2906).</summary>
    [Setting("SQL Server check git timeout (seconds)", Group = "Scheduler", Order = 12,
        Help = "How long each git command of the daily SQL Server check may run before it's given up on.")]
    [SettingRange(10, 3600)]
    public int SqlFreshnessGitSeconds { get; set; } = 120;

    /// <summary>Hourly, file GitHub issues labelled "orchestrator" and CI runs that failed on main as tickets.</summary>
    [Setting("GitHub intake", Group = "Alerts", Order = 7,
        Help = "Hourly, file GitHub issues labelled \"orchestrator\" and CI runs that failed on main as tickets.")]
    public bool GitHubIntake { get; set; }

    /// <summary>Once a day, ask winget for a newer SQL Server Developer or Express (LocalDB) bootstrapper; a newer one is written into setup-host.ps1, committed and pushed, and the alert recipient is texted.</summary>
    [Setting("Daily SQL Server check", Group = "Alerts", Order = 8,
        Help = "Once a day, ask winget for a newer SQL Server Developer or Express (LocalDB) bootstrapper; a newer one is written into setup-host.ps1, committed and pushed, and the alert recipient is texted. A newer major is only texted.")]
    public bool SqlFreshnessCheck { get; set; }

    /// <summary>Local time of day (HH:mm) the daily SQL Server check runs; a day the daemon was off then runs it at its next tick.</summary>
    [Setting("Daily SQL Server check at", Group = "Alerts", Order = 9,
        Help = "Local time of day (HH:mm) the daily SQL Server check runs; a day the daemon was off then runs it at its next tick.")]
    public string SqlFreshnessCheckAt { get; set; } = OrchestratorSettings.DefaultSqlFreshnessCheckAt;

    // ── Dashboard ──────────────────────────────────────────────────────────

    /// <summary>The dashboard's theme; its sun/moon switch changes this too.</summary>
    [Setting("Theme", Group = "Dashboard", Order = 1, Help = "The dashboard's theme; its sun/moon switch changes this too. Empty is dark.")]
    [SettingChoices("Dark", "Light")]
    public string? Theme { get; set; }

    /// <summary>The dashboard's font in every window, menu and tooltip, changed live: Segoe UI (the default) or Outfit.</summary>
    [Setting("Font", Group = "Dashboard", Order = 24,
        Help = "The dashboard's font in every window, menu and tooltip, changed live: Segoe UI (the default) or Outfit. The terminal panes keep their monospace font.")]
    [SettingChoices("Segoe UI", "Outfit")]
    public string Font { get; set; } = OrchestratorSettings.DefaultFont;

    /// <summary>On: "Σ: 15% | λ: 29%".</summary>
    [Setting("Symbols in tab labels (Σ/λ)", Group = "Dashboard", Order = 2,
        Help = "On: \"Σ: 15% | λ: 29%\". Off: \"wk: 15% | 5h: 29%\". Same figures either way.")]
    public bool SymbolTabLabels { get; set; } = true;

    /// <summary>On: every CLI started here also opens its own window; off (the default): it runs headless.</summary>
    [Setting("Show CLI windows", Group = "Dashboard", Order = 3,
        Help = "On: every CLI started on this machine also opens in its own window. Off (the default): CLIs run headless and show only in the Orchestrator. A login's own User Settings choice wins over this one.")]
    public bool ShowCliWindows { get; set; }

    /// <summary>On (the default): the login sidebar is a collapsible tree, each login expanding to its Usage entry and open
    /// CLI/Launcher panes. Off: the old flat person-tab strip plus a fixed CLI tab bar under the selected person.</summary>
    [Setting("Tree menu layout", Group = "Dashboard", Order = 29,
        Help = "On (default): the login sidebar is a collapsible tree -- each login a node that expands to its own Usage " +
            "entry and open CLI/Launcher panes, and the body takes the whole right side of the window. Off: the old flat " +
            "person-tab strip plus a fixed CLI tab bar under the selected person.")]
    public bool TreeMenuLayout { get; set; } = true;

    /// <summary>The sidebar panel group's order by panel key; empty is the declared order. UI state the dashboard saves as
    /// panels are dragged, so it's kept out of the manifest.</summary>
    [SettingIgnore]
    public List<string> SidebarPanelOrder { get; set; } = [];

    /// <summary>The sidebar panel keys the user collapsed; empty is all expanded. UI state the dashboard saves as panels are
    /// collapsed, so it's kept out of the manifest.</summary>
    [SettingIgnore]
    public List<string> SidebarCollapsedPanels { get; set; } = [];

    /// <summary>The gap below each login's whole tree node in the sidebar, so one person's section visibly ends before the
    /// next one's colour stripe begins.</summary>
    [Setting("Login tree section gutter (px)", Group = "Dashboard", Order = 30,
        Help = "The gap below each login's whole tree node (its header and, expanded, its open CLI/Launcher panes) in the " +
            "tree sidebar, so one person's section visibly ends before the next one's colour stripe begins.")]
    [SettingRange(0, 40)]
    public double LoginTreeGutterPx { get; set; } = OrchestratorSettings.DefaultLoginTreeGutterPx;

    /// <summary>How often the daemon asks the ticket database whether anything changed.</summary>
    [Setting("Ticket change check every (s)", Group = "Scheduler", Order = 116,
        Help = "How often the daemon asks the ticket database for its change version; the change feed is read only when it moved, and each change then reaches every app. A ticket change from this machine's own writers on the app bus has it asked at once, so this is only the safety net for writers that publish nothing.")]
    [SettingRange(1, 300)]
    public int TicketFeedPollSeconds { get; set; } = OrchestratorSettings.DefaultTicketFeedPollSeconds;

    /// <summary>A busy login's green play arrow blinks once for every this many tokens it spends, so the busiest blink fastest.</summary>
    [Setting("Blink once per (tokens)", Group = "Dashboard", Order = 3,
        Help = "A busy login's green play arrow blinks once for every this many tokens it spends, so the busiest blink fastest.")]
    [SettingRange(OrchestratorSettings.MinTabBlinkTokens, OrchestratorSettings.MaxTabBlinkTokens)]
    public int TabBlinkTokens { get; set; } = OrchestratorSettings.DefaultTabBlinkTokens;

    /// <summary>Off (the default): the Launcher's own menu tab shows as a tile on the Team Wall like any other CLI.</summary>
    [Setting("Exclude Launcher from Team Wall", Group = "Dashboard", Order = 4,
        Help = "Off (the default): the Launcher's own menu tab shows as a tile on the Team Wall like any other CLI.")]
    public bool ExcludeLauncherFromTeamWall { get; set; }

    /// <summary>Off (the default, M.ORCH-T2103): no General Prompt CLI is opened for a login on its own. On: every login signed in as itself keeps one open, reopened when it closes.</summary>
    [Setting("Keep a General Prompt open on every login", Group = "Dashboard", Order = 5,
        Help = "Off (the default): no General Prompt is opened automatically; the login's '+ Add' node opens one. On: every login signed in as itself keeps exactly one General Prompt CLI (a Claude CLI at the workspace root, ~1 GB RAM each) open on it, reopened when it closes or exits.")]
    public bool AutoOpenGeneralPrompts { get; set; }

    /// <summary>How long a CLI tab whose CLI has ended stays for its last lines before it's closed unasked.</summary>
    [Setting("Ended tab lifetime (minutes)", Group = "Dashboard", Order = 6,
        Help = "How long a CLI tab whose CLI has ended stays for its last lines before it's closed unasked. Each holds its terminal renderer (~50 MB) until then.")]
    [SettingRange(0, 10080)]
    public double EndedTabMinutes { get; set; } = OrchestratorSettings.DefaultEndedTabMinutes;

    /// <summary>How long a CLI tab may stay hidden before its terminal renderer is released; 0 never releases one.</summary>
    [Setting("Release a hidden tab's renderer after (minutes)", Group = "Dashboard", Order = 6,
        Help = "How long a CLI tab may stay hidden before its terminal renderer (~50 MB) is released. Its CLI keeps running and its connection stays; showing the tab again makes a new renderer and redraws the CLI's screen from its host. 0 never releases one.")]
    [SettingRange(0, 10080)]
    public double HiddenRendererMinutes { get; set; } = OrchestratorSettings.DefaultHiddenRendererMinutes;

    /// <summary>How long a CLI's turn must have been idle before it's parked (closed, its tab kept to resume it); 0 never parks one.</summary>
    [Setting("Park an idle CLI after (minutes)", Group = "Dashboard", Order = 6,
        Help = "How long a CLI's turn must have been idle before the dashboard parks it: its claude process (~1.2 GB) is closed and its tab stays as a stub that resumes the conversation when you show it. Only a CLI with /allocate off, no pending ScheduleWakeup, CronCreate or /loop, no pace hold, nothing running and not on a /goal is parked, never the tab on screen. 0 never parks one.")]
    [SettingRange(0, OrchestratorSettings.MaxParkIdleCliMinutes)]
    public int ParkIdleCliMinutes { get; set; } = OrchestratorSettings.DefaultParkIdleCliMinutes;

    /// <summary>How long a chat may sit idle before ChatHost archives it (closed, transcript kept, reopenable); 0 never archives one.</summary>
    [Setting("Archive an idle chat after (hours)", Group = "Dashboard", Order = 6,
        Help = "How long a chat may sit idle, counted from its last event, before it is archived: closed as closing it by hand would, its transcript kept, and reopening it brings it back. A chat with a turn running or a message held is never archived. 0 never archives one.")]
    [SettingRange(0, OrchestratorSettings.MaxArchiveIdleChatHours)]
    public int ArchiveIdleChatHours { get; set; } = OrchestratorSettings.DefaultArchiveIdleChatHours;

    /// <summary>How long the first load waits on the ticket database before the dashboard shows anyway (M.ORCH-T1936).</summary>
    [Setting("First load waits for tickets (seconds)", Group = "Dashboard", Order = 7,
        Help = "How long the dashboard's loader waits on the ticket database when it opens. Past it the dashboard shows and says tickets are loading until the read lands, rather than sitting on the loader while the database is slow.")]
    [SettingRange(OrchestratorSettings.MinFirstLoadWaitSeconds, OrchestratorSettings.MaxFirstLoadWaitSeconds)]
    public int FirstLoadWaitSeconds { get; set; } = OrchestratorSettings.DefaultFirstLoadWaitSeconds;

    /// <summary>Minutes between the passes that name a workspace CLI tab for what its CLI is doing; 0 never renames one.</summary>
    [Setting("Name a workspace CLI tab for its work every (minutes)", Group = "Dashboard", Order = 6,
        Help = "A CLI tab opened at the workspace root (General, MindAttic) is given a short name for what its CLI is doing: its ticket's name, else its latest activity. The first naming comes this many minutes after the tab opens, and it is reconsidered this often for as long as the CLI is working and you have not renamed the tab yourself. Tabs opened on a repo keep their name. 0 never renames a tab.")]
    [SettingRange(0, 1440)]
    public double AutoTabNameMinutes { get; set; } = OrchestratorSettings.DefaultAutoTabNameMinutes;

    /// <summary>The most characters an auto-given tab name has.</summary>
    [Setting("Longest auto-given tab name (characters)", Group = "Dashboard", Order = 6,
        Help = "The most characters a name the dashboard gives a workspace CLI tab may have. Every name is exactly three words; when they don't fit, the longest are shortened.")]
    [SettingRange(14, 60)]
    public double AutoTabNameMaxChars { get; set; } = OrchestratorSettings.DefaultAutoTabNameMaxChars;

    /// <summary>Milliseconds before the CLI row's hover tooltip (its usage chart) opens; 0 opens it instantly.</summary>
    [Setting("CLI tooltip popup delay (ms)", Group = "Dashboard", Order = 6,
        Help = "Milliseconds before the CLI row's hover tooltip (the one with its usage chart) opens once the pointer lands on it. 0, the default, opens it instantly with no wait.")]
    [SettingRange(0, 2000)]
    public double CliTooltipDelayMs { get; set; } = OrchestratorSettings.DefaultCliTooltipDelayMs;

    /// <summary>The folder, under the workspace root and each repo, whose markdown files the Plans button lists.</summary>
    [Setting("Plans folder", Group = "Dashboard", Order = 40,
        Help = "The folder, under the workspace root and under each repo, whose markdown files are the saved plans the menu bar's Plans button lists: half-formed ideas and features with no implementation ticket yet. Empty uses docs\\plans.")]
    public string PlansFolder { get; set; } = OrchestratorSettings.DefaultPlansFolder;

    /// <summary>The most characters of a plan's summary (and status) the Plans list shows.</summary>
    [Setting("Plan summary length (characters)", Group = "Dashboard", Order = 41,
        Help = "The most characters of a plan's summary (and of its status) the Plans list shows. A longer one is cut at a word and ended with an ellipsis.")]
    [SettingRange(OrchestratorSettings.MinPlanSummaryMaxChars, OrchestratorSettings.MaxPlanSummaryMaxChars)]
    public int PlanSummaryMaxChars { get; set; } = OrchestratorSettings.DefaultPlanSummaryMaxChars;

    /// <summary>KB read from the start of each plan file to find its title, status and summary.</summary>
    [Setting("Plan file head read (KB)", Group = "Dashboard", Order = 42,
        Help = "KB read from the start of each plan file to find its title, status and summary. The rest of a very large file is never read.")]
    [SettingRange(OrchestratorSettings.MinPlanHeadKb, OrchestratorSettings.MaxPlanHeadKb)]
    public int PlanHeadKb { get; set; } = OrchestratorSettings.DefaultPlanHeadKb;

    /// <summary>How long a CliHost whose folder is an orch-test-* temp folder (left by a test that never closed its tab) may run before the daemon ends it; one whose folder is gone is ended at once.</summary>
    [Setting("Leaked test CliHost lifetime (minutes)", Group = "Dashboard", Order = 90,
        Help = "How long a CliHost whose folder is an orch-test-* temp folder (left by a test that never closed its tab) may run before the daemon ends it; one whose folder is gone is ended at once. A host in any other folder is never touched.")]
    [SettingRange(1, 10080)]
    public double TestTermHostMaxMinutes { get; set; } = OrchestratorSettings.DefaultTestCliHostMaxMinutes; // legacy runtime name, kept so live CLIs and v163 peers keep working

    /// <summary>After an Enter in a CLI tab lights it and its person's tab busy at once, a status read taken this many seconds or more later that still says idle ends it (nothing started).</summary>
    [Setting("Presumed busy confirm after (seconds)", Group = "Dashboard", Order = 21,
        Help = "After an Enter in a CLI tab lights it and its person's tab busy at once, a status read taken this many seconds or more later that still says idle ends it (nothing started).")]
    [SettingRange(1, 600)]
    public double PresumeBusyConfirmSeconds { get; set; } = OrchestratorSettings.DefaultPresumeBusyConfirmSeconds;

    /// <summary>The longest an Enter in a CLI tab keeps it and its person's tab presumed busy when no status read comes at all.</summary>
    [Setting("Presumed busy grace period (seconds)", Group = "Dashboard", Order = 22,
        Help = "The longest an Enter in a CLI tab keeps it and its person's tab presumed busy when no status read comes at all.")]
    [SettingRange(1, 3600)]
    public double PresumeBusyMaxSeconds { get; set; } = OrchestratorSettings.DefaultPresumeBusyMaxSeconds;

    /// <summary>An idle CLI unseen this long has its Team Wall activity line aged to stale and dimmed.</summary>
    [Setting("Activity stale after (minutes)", Group = "Dashboard", Order = 25,
        Help = "An idle CLI unseen this long has its Team Wall activity line aged to stale and dimmed. 0 never ages one; a CLI waiting on you never ages.")]
    [SettingRange(0, 1440)]
    public double ActivityStaleMinutes { get; set; } = OrchestratorSettings.DefaultActivityStaleMinutes;

    /// <summary>The least time between two activity bus messages for one CLI session.</summary>
    [Setting("Activity feed gap per CLI (seconds)", Group = "Dashboard", Order = 26,
        Help = "The least time between two activity bus messages for one CLI session. A busy CLI's newer pictures inside the gap are held, and the latest goes out when it passes. 0 sends each at once.")]
    [SettingRange(0, 60)]
    public double ActivityCoalesceSeconds { get; set; } = OrchestratorSettings.DefaultActivityCoalesceSeconds;

    /// <summary>How often the daemon reads the activity records folder again, for a change its file watcher missed, and checks silent sessions for an end.</summary>
    [Setting("Activity feed rescan (seconds)", Group = "Dashboard", Order = 27,
        Help = "How often the daemon reads the activity records folder again, for a change its file watcher missed, and checks silent sessions for an end.")]
    [SettingRange(1, 3600)]
    public double ActivityRescanSeconds { get; set; } = OrchestratorSettings.DefaultActivityRescanSeconds;

    /// <summary>A CLI session that sends no activity this long, with its process gone, is said to have ended on the bus and no longer kept for apps that connect.</summary>
    [Setting("Activity ended after (minutes)", Group = "Dashboard", Order = 28,
        Help = "A CLI session that sends no activity this long, with its process gone, is said to have ended on the bus and no longer kept for apps that connect.")]
    [SettingRange(0, 1440)]
    public double ActivityEndedMinutes { get; set; } = OrchestratorSettings.DefaultActivityEndedMinutes;

    /// <summary>Whether the daemon starts test runs of its own (main-line suites, their bisect, the feature gate's).</summary>
    [Setting("Daemon test runs", Group = "Dashboard", Order = 92,
        Help = "Whether the daemon starts test runs of its own: each repo's full suite after a landing on its main line, the bisect of a red one, and the feature gate's suite. Off: none starts, a bisect under way stops before its next step, a suite already running finishes, and finished runs are still reported; a gated feature whose tasks are done stays open until this is on again. orchestrator branches test, started by a person, runs either way.")]
    public bool MainTestsEnabled { get; set; } = true;

    /// <summary>How many more times a main-line suite's build is tried when it fails copying a file another process held (MSB3027).</summary>
    [Setting("Main-line test build lock retries", Group = "Dashboard", Order = 92,
        Help = "How many more times a main-line suite's build is tried when it fails copying a file another process held (MSB3027). Before each try, leftover test processes running from that worktree are ended; nothing outside it is touched.")]
    [SettingRange(0, 10)]
    public double MainTestsLockRetries { get; set; } = OrchestratorSettings.DefaultMainTestsLockRetries;

    /// <summary>Seconds waited before each retry of a main-line suite's build that failed on a locked file.</summary>
    [Setting("Main-line test build lock retry wait (seconds)", Group = "Dashboard", Order = 93,
        Help = "Seconds waited before each retry of a main-line suite's build that failed on a locked file.")]
    [SettingRange(0, 600)]
    public double MainTestsLockRetrySeconds { get; set; } = OrchestratorSettings.DefaultMainTestsLockRetrySeconds;

    /// <summary>Minutes one suite may run before it's ended and counted as not completed (main-line suites and branches test).</summary>
    [Setting("Test suite timeout (minutes)", Group = "Dashboard", Order = 93,
        Help = "Minutes one suite may run before it's ended and counted as not completed. Applies to the main-line suites and to orchestrator branches test (its --timeout overrides it for one run).")]
    [SettingRange(1, 1440)]
    public double MainTestsTimeoutMinutes { get; set; } = OrchestratorSettings.DefaultMainTestsTimeoutMinutes;

    /// <summary>GB of private memory one daemon suite run's processes may hold together before the run is ended.</summary>
    [Setting("Test suite memory ceiling (GB)", Group = "Dashboard", Order = 93,
        Help = "GB of private memory the processes of one suite run the daemon starts (dotnet test, its build and its test hosts) may hold together. Past it the whole run is ended and counted as not completed, and the log says how much it held. Applies to the main-line suites, their bisect and the feature gate. 0 turns the ceiling off.")]
    [SettingRange(0, 1024)]
    public double MainTestsMemoryCeilingGb { get; set; } = OrchestratorSettings.DefaultMainTestsMemoryCeilingGb;

    /// <summary>Seconds between two readings of a suite run's memory.</summary>
    [Setting("Test suite memory check (seconds)", Group = "Dashboard", Order = 93,
        Help = "Seconds between two readings of the memory a running suite's processes hold, for the test suite memory ceiling.")]
    [SettingRange(1, 600)]
    public double MainTestsMemorySampleSeconds { get; set; } = OrchestratorSettings.DefaultMainTestsMemorySampleSeconds;

    /// <summary>The most suite runs a red main line's bisect makes to find the commit that broke it.</summary>
    [Setting("Bisect red main: max steps", Group = "Dashboard", Order = 93,
        Help = "When a main-line suite goes red, the commits since the last green run are bisected (in their own worktree) to the one that broke it, and the fix ticket names it and its ticket. This is the most suite runs that bisect makes, after two that check the failure reproduces at the red head and not at the last green commit (one that doesn't reproduce, like a full disk, blames no one). 0 turns the bisect off.")]
    [SettingRange(0, 64)]
    public double MainBisectMaxSteps { get; set; } = OrchestratorSettings.DefaultMainBisectMaxSteps;

    /// <summary>Minutes a red main line's bisect may take in all before it stops and blames no one.</summary>
    [Setting("Bisect red main: timeout (minutes)", Group = "Dashboard", Order = 93,
        Help = "Minutes a red main line's bisect may take in all before it stops and blames no one.")]
    [SettingRange(1, 2880)]
    public double MainBisectTimeoutMinutes { get; set; } = OrchestratorSettings.DefaultMainBisectTimeoutMinutes;

    /// <summary>Minutes orchestrator branches test waits for the memory guard to clear before each branch's run.</summary>
    [Setting("Branch tests memory wait (minutes)", Group = "Dashboard", Order = 93,
        Help = "Minutes orchestrator branches test waits, before each branch's run, for RAM to recover while the memory guard holds new work. Past it the branch is skipped and nothing is reported.")]
    [SettingRange(0, 1440)]
    public double BranchTestsMemoryWaitMinutes { get; set; } = OrchestratorSettings.DefaultBranchTestsMemoryWaitMinutes;

    /// <summary>Minutes orchestrator branches test waits for the disk floor to lift before each branch's run.</summary>
    [Setting("Branch tests disk wait (minutes)", Group = "Dashboard", Order = 93,
        Help = "Minutes orchestrator branches test waits, before each branch's run, for disk space to come back while the disk floor holds new work. Past it the branch is skipped and nothing is reported.")]
    [SettingRange(0, 1440)]
    public double BranchTestsDiskWaitMinutes { get; set; } = OrchestratorSettings.DefaultBranchTestsDiskWaitMinutes;

    /// <summary>How long an ended Launcher menu tab stays; 0 (the default) closes it at once.</summary>
    [Setting("Ended Launcher tab lifetime (minutes)", Group = "Dashboard", Order = 7,
        Help = "How long an ended Launcher menu tab stays; 0 (the default) closes it at once.")]
    [SettingRange(0, 10080)]
    public double EndedLauncherTabMinutes { get; set; }

    /// <summary>Seconds between two passes of anything SideBar polls (M.ORCH-T5539).</summary>
    [Setting("SideBar polls every (s)", Group = "Dashboard", Order = 8,
        Help = "Seconds between updates of everything SideBar polls: login cards, usage charts, resources, quicksaves, the ticket tree, the team wall and the rest. A poll with a setting of its own uses that one when it is longer. Flow rates take a change when SideBar's host restarts.")]
    [SettingRange(0.1, 3600)]
    public double SideBarPollSeconds { get; set; } = OrchestratorSettings.DefaultSideBarPollSeconds;

    /// <summary>The thread priority SideBar's polls run at (M.ORCH-T5539).</summary>
    [Setting("SideBar poll priority", Group = "Dashboard", Order = 8,
        Help = "How SideBar's polls compete for the processor. Lowest (the default) lets everything else go first: typing, terminals, commands and CLIs.")]
    [SettingChoices("Lowest", "BelowNormal", "Normal")]
    public string SideBarPollPriority { get; set; } = OrchestratorSettings.DefaultSideBarPollPriority;

    /// <summary>Milliseconds a SideBar feed gathers change notices for before it reads once (M.ORCH-T5727).</summary>
    [Setting("SideBar gathers changes for (ms)", Group = "Dashboard", Order = 8,
        Help = "When something changes, SideBar waits this long for more changes and then reads once for all of them. Lower shows a change sooner; higher makes fewer reads in a burst.")]
    [SettingRange(1, 10000)]
    public int SideBarPushGatherMs { get; set; } = OrchestratorSettings.DefaultSideBarPushGatherMs;

    /// <summary>Seconds between the login cards' passes, when that is longer than <see cref="SideBarPollSeconds"/>.</summary>
    [Setting("Refresh every (s)", Group = "Dashboard", Order = 8,
        Help = "Seconds between reads of the login cards and what is worked out with them (tabs, charts, resources). The SideBar poll setting applies instead when it is longer.")]
    [SettingRange(1, 3600)]
    public double DashboardPollSeconds { get; set; } = 5;

    /// <summary>Seconds between refreshes while the dashboard is minimized with no daemon status stream: nobody is looking.</summary>
    [Setting("Refresh while minimized every (s)", Group = "Dashboard", Order = 9,
        Help = "Seconds between refreshes while the dashboard is minimized with no daemon status stream: nobody is looking.")]
    [SettingRange(1, 86400)]
    public double DashboardHiddenPollSeconds { get; set; } = 60;

    /// <summary>Seconds between refreshes while minimized but holding the status lease (no daemon running): rl-status.json and allocate depend on it.</summary>
    [Setting("Refresh while minimized, no daemon, every (s)", Group = "Dashboard", Order = 10,
        Help = "Seconds between refreshes while minimized but holding the status lease (no daemon running): rl-status.json and allocate depend on it.")]
    [SettingRange(1, 3600)]
    public double DashboardHiddenHolderPollSeconds { get; set; } = 15;

    /// <summary>Seconds between rereads of the hosted-session registry, so a CLI whose announcement was lost still gets its tab.</summary>
    [Setting("Recheck hosted CLIs every (s)", Group = "Dashboard", Order = 11,
        Help = "Seconds between rereads of the hosted-session registry, so a CLI whose announcement was lost still gets its tab.")]
    [SettingRange(5, 86400)]
    public double TermResyncSeconds { get; set; } = 45;

    /// <summary>The least seconds between two Launchers opened for one person, so one that exits at once can't loop.</summary>
    [Setting("Launcher respawn spacing (s)", Group = "Dashboard", Order = 12,
        Help = "The least seconds between two Launchers opened for one person, so one that exits at once can't loop.")]
    [SettingRange(1, 3600)]
    public double LauncherRespawnSeconds { get; set; } = 30;

    /// <summary>Seconds an elevated (Administrator) CLI tab waits for its CliHost to register, UAC prompt included (M.ORCH-T1656).</summary>
    [Setting("Elevated tab start wait (s)", Group = "Dashboard", Order = 12,
        Help = "Seconds an elevated (Administrator) CLI tab waits for its CliHost to register after the UAC prompt opens; past it the tab reports that the host never started.")]
    [SettingRange(5, 3600)]
    public double ElevatedTermWaitSeconds { get; set; } = OrchestratorSettings.DefaultElevatedTermWaitSeconds;

    /// <summary>Seconds UiHost waits for the daemon to start a CLI it asked for (M.ORCH-T5045).</summary>
    [Setting("CLI start wait (s)", Group = "Dashboard", Order = 13,
        Help = "Seconds SideBar waits for the daemon to start a CLI it asked for (engine.cli.start), a clone or a UAC prompt included; past it SideBar reports that the CLI didn't start.")]
    [SettingRange(10, 3600)]
    public double EngineCliStartWaitSeconds { get; set; } = 600;

    /// <summary>Seconds UiHost waits for the daemon's list of running CLIs on each tabs pass (M.ORCH-T5049).</summary>
    [Setting("CLI list wait (s)", Group = "Dashboard", Order = 13,
        Help = "Seconds SideBar waits for the daemon's list of running CLIs (engine.cli.list) each time it lays out the tabs; past it SideBar reads the CliHosts' registry itself.")]
    [SettingRange(1, 120)]
    public double EngineCliListWaitSeconds { get; set; } = 5;

    /// <summary>Minutes a login's sign-in stays open for the person to finish it (M.ORCH-T5057).</summary>
    [Setting("Sign-in wait (min)", Group = "Dashboard", Order = 13,
        Help = "Minutes a login's sign-in stays open for the person to finish it in the browser; past it the daemon closes it and Users says it wasn't finished.")]
    [SettingRange(1, 120)]
    public double SignInWaitMinutes { get; set; } = 20;

    /// <summary>Seconds between UiHost's reads of an open sign-in's state (M.ORCH-T5057).</summary>
    [Setting("Read an open sign-in every (s)", Group = "Dashboard", Order = 13,
        Help = "Seconds between SideBar's checks of whether a login's open sign-in has finished.")]
    [SettingRange(1, 60)]
    public double SignInPollSeconds { get; set; } = 2;

    /// <summary>Seconds between the dashboard's rereads of each login's meter state: when it was last read and who must sign in again.</summary>
    [Setting("Reread login meters every (s)", Group = "Dashboard", Order = 13,
        Help = "Seconds between the dashboard's rereads of each login's meter state: when it was last read and who must sign in again.")]
    [SettingRange(1, 3600)]
    public double MeterStatesSeconds { get; set; } = 30;

    /// <summary>Seconds between the dashboard's re-raises of every login's busy/subagent-sum figures (M.ORCH-T1838).</summary>
    [Setting("Re-raise busy/subagent counts every (s)", Group = "Dashboard", Order = 14,
        Help = "Seconds between the dashboard's re-raises of every login's busy/subagent-sum figures (the number in its busy spinner, and each CLI row's own share of it): a tick of its own, independent of the poll/push refresh, so those figures stay current between them.")]
    [SettingRange(1, 3600)]
    public double BusyCountRefreshSeconds { get; set; } = 5;

    /// <summary>Milliseconds the dashboard's UI thread may keep input waiting before the stall is logged with the work it was in; 0 turns the probe off.</summary>
    [Setting("Log a UI stall over (ms)", Group = "Dashboard", Order = 24,
        Help = "Milliseconds the dashboard's UI thread may keep input (your typing into a CLI tab) waiting before the stall is written to the log, with the work the thread was doing. 0 turns the probe off.")]
    [SettingRange(0, 60000)]
    public double UiStallLogMs { get; set; } = 100;

    /// <summary>Milliseconds a tab's share of a refresh holds the UI thread before giving the turn up to input.</summary>
    [Setting("Give input a turn during a refresh every (ms)", Group = "Dashboard", Order = 97,
        Help = "Milliseconds a tab's share of a dashboard refresh may hold the UI thread before it gives the turn up to input (your typing into a CLI tab), then carries on. 16 is one frame; lower keeps typing smoother, higher finishes a refresh sooner.")]
    [SettingRange(1, 1000)]
    public double UiApplySliceMs { get; set; } = OrchestratorSettings.DefaultUiApplySliceMs;

    /// <summary>The most toasts shown at once and kept in the notifications list.</summary>
    [Setting("Toasts kept at most", Group = "Dashboard", Order = 98,
        Help = "The most toasts the dashboard shows at once, and the notifications list keeps; when a new one arrives past it the oldest goes. 4 by default.")]
    [SettingRange(1, 100)]
    public int MaxToasts { get; set; } = OrchestratorSettings.DefaultMaxToasts;

    /// <summary>The most status-bar notices the notifications icon counts and its window lists.</summary>
    [Setting("Notices kept at most", Group = "Dashboard", Order = 99,
        Help = "The most red and orange status-bar notices the notifications icon counts and its window lists, the red ones first; the rest are left out. 50 by default.")]
    [SettingRange(1, 1000)]
    public int MaxNotices { get; set; } = OrchestratorSettings.DefaultMaxNotices;

    /// <summary>The shortest gap in milliseconds from one tab blink to the next, so each still reads as a blink; it also caps how many blinks one refresh queues.</summary>
    [Setting("Blink spacing at least (ms)", Group = "Dashboard", Order = 14,
        Help = "The shortest gap in milliseconds from one tab blink to the next, so each still reads as a blink; it also caps how many blinks one refresh queues.")]
    [SettingRange(50, 5000)]
    public double TabBlinkMinSpacingMs { get; set; } = 320;

    /// <summary>Readings of the 5-hour chart closer together than this many seconds are thinned to one point.</summary>
    [Setting("5-hour chart point spacing (s)", Group = "Dashboard", Order = 15,
        Help = "Readings of the 5-hour chart closer together than this many seconds are thinned to one point.")]
    [SettingRange(1, 3600)]
    public double UtilizationMinSpacingSeconds { get; set; } = 60;

    /// <summary>Seconds a published status-snapshot part the latest snapshot no longer names is kept before it's deleted (M.ORCH-T2971).</summary>
    [Setting("Old snapshot parts kept (s)", Group = "Dashboard", Order = 15,
        Help = "The status snapshot every dashboard and CLI shows is published in parts, each rewritten only when it changes. A part the latest snapshot no longer uses is deleted after this many seconds, once any window still reading the snapshot before has finished with it.")]
    [SettingRange(30, 3600)]
    public int SnapshotPartKeepSeconds { get; set; } = 120;

    /// <summary>Minutes a read of the Open Project menu's roster (and GitHub's wip topic) is kept before opening the menu reads it again.</summary>
    [Setting("Reread the project roster after (minutes)", Group = "Dashboard", Order = 16,
        Help = "Minutes a read of the Open Project menu's roster (and GitHub's wip topic) is kept before opening the menu reads it again.")]
    [SettingRange(1, 10080)]
    public double ProjectsRefreshMinutes { get; set; } = 10;

    /// <summary>Seconds a read of each project's uncommitted file count is kept before opening the Open Project menu reads them again.</summary>
    [Setting("Recount project changes after (s)", Group = "Dashboard", Order = 17,
        Help = "Seconds a read of each project's uncommitted file count is kept before opening the Open Project menu reads them again.")]
    [SettingRange(1, 86400)]
    public double ProjectChangesRefreshSeconds { get; set; } = 30;

    /// <summary>Seconds between rereads of the recently closed tickets while ticket changes aren't pushed by the status stream.</summary>
    [Setting("Reread closed tickets every (s)", Group = "Dashboard", Order = 18,
        Help = "Seconds between rereads of the recently closed tickets while ticket changes aren't pushed by the status stream.")]
    [SettingRange(5, 86400)]
    public double ClosedTicketsReadSeconds { get; set; } = 60;

    /// <summary>Minutes between the same rereads while the status stream is up and ticket changes are pushed: a safety net only.</summary>
    [Setting("Reread closed tickets, stream up, every (minutes)", Group = "Dashboard", Order = 19,
        Help = "Minutes between the same rereads while the status stream is up and ticket changes are pushed: a safety net only.")]
    [SettingRange(1, 10080)]
    public double ClosedTicketsReadLiveMinutes { get; set; } = 15;

    /// <summary>On (the default): a CLI tab's X asks before it ends a CLI that's still running.</summary>
    [Setting("Confirm closing a running CLI", Group = "Dashboard", Order = 20,
        Help = "On (the default): a CLI tab's X asks before it ends a CLI that's still running. A tab whose CLI already ended closes unasked either way.")]
    public bool ConfirmCliClose { get; set; } = true;

    /// <summary>Whether the dashboard window exposes its controls to UI Automation clients; off by default.</summary>
    [Setting("Expose the dashboard to screen readers", Group = "Dashboard", Order = 25,
        Help = "Off (the default): the dashboard window hides its controls from UI Automation clients (screen readers, UI test tools, apps that read the screen). With one listening, Windows re-walks the whole window after every layout change, which froze typing for 4 to 40 seconds each time a CLI tab was shown. Turn it on only if you use a screen reader with the dashboard. Takes effect when the dashboard next starts.")]
    public bool UiAutomation { get; set; }

    /// <summary>On (the default): the dashboard captures its own window every 15 minutes and stitches each 5-hour window into a GIF.</summary>
    [Setting("Timelapse", Group = "Dashboard", Order = 31,
        Help = "On (the default): while the dashboard is open, minimized included, it captures its own window every 15 minutes and stitches each 5-hour window's frames into a GIF at its reset. Off captures nothing.")]
    public bool Timelapse { get; set; } = true;

    /// <summary>The timelapse GIF's frame rate: 2 or 4 frames per second.</summary>
    [Setting("Timelapse speed (fps)", Group = "Dashboard", Order = 32,
        Help = "The timelapse GIF's frame rate: 2 (the default) or 4 frames per second. Anything from 4 up plays at 4, anything under at 2.")]
    [SettingRange(2, 4)]
    public int TimelapseFps { get; set; } = OrchestratorSettings.DefaultTimelapseFps;

    /// <summary>The smallest font a mirrored CLI tab scales to so the session's whole grid fits its pane (M.ORCH-T2870).</summary>
    [Setting("Mirrored tab font, smallest (pt)", Group = "Dashboard", Order = 7,
        Help = "A CLI tab whose session's size another viewer owns (the same CLI open on another screen) scales its font so the session's whole grid fits the tab, instead of leaving a margin or cutting it off. This is the smallest font it goes down to.")]
    [SettingRange(3, 72)]
    public int MirrorFontMinPt { get; set; } = OrchestratorSettings.DefaultMirrorFontMinPt;

    /// <summary>The largest font a mirrored CLI tab scales to so the session's grid fills its pane (M.ORCH-T2870).</summary>
    [Setting("Mirrored tab font, largest (pt)", Group = "Dashboard", Order = 7,
        Help = "The largest font a CLI tab whose session's size another viewer owns scales up to so the session's grid fills the tab.")]
    [SettingRange(3, 72)]
    public int MirrorFontMaxPt { get; set; } = OrchestratorSettings.DefaultMirrorFontMaxPt;

    /// <summary>Minutes between two timelapse frames of the dashboard window.</summary>
    [Setting("Timelapse frame every (minutes)", Group = "Dashboard", Order = 33,
        Help = "Minutes between two timelapse frames of the dashboard window (15 by default, about 20 frames a 5-hour window). A gap while the dashboard is closed is skipped, not filled in.")]
    [SettingRange(1, 300)]
    public double TimelapseIntervalMinutes { get; set; } = OrchestratorSettings.DefaultTimelapseIntervalMinutes;

    /// <summary>Restarts the Desktop may make after a render-thread failure inside the window below.</summary>
    [Setting("Restart after a render failure at most (times)", Group = "Dashboard", Order = 94,
        Help = "How many times the Desktop restarts itself into session restore, inside the window below, when its render thread fails (it stops drawing for good once that happens). Past it the window stays up, not drawing. 0 never restarts.")]
    [SettingRange(0, 100)]
    public int RenderRestartMax { get; set; } = 3;

    /// <summary>The window the render-failure restarts are counted over.</summary>
    [Setting("Count render-failure restarts over (minutes)", Group = "Dashboard", Order = 95,
        Help = "Minutes the render-failure restart limit above counts restarts over.")]
    [SettingRange(1, 10080)]
    public double RenderRestartWindowMinutes { get; set; } = 60;

    /// <summary>Seconds a render-failure restart waits while the commit charge is critical.</summary>
    [Setting("Wait before a render-failure restart under critical commit (seconds)", Group = "Dashboard", Order = 96,
        Help = "Seconds a render-failure restart waits before starting the new Desktop while the commit charge is at or past the Memory group's shed-a-subagent line, so it isn't started into the same shortage.")]
    [SettingRange(0, 600)]
    public double RenderRestartCommitWaitSeconds { get; set; } = 20;

    /// <summary>Minutes between the daemon's sweeps for CliHosts left running in orch-test-* temp folders.</summary>
    [Setting("Sweep for leaked test CliHosts every (minutes)", Group = "Dashboard", Order = 91,
        Help = "Minutes between the daemon's sweeps for CliHosts left running in orch-test-* temp folders. Each sweep is a WMI query.")]
    [SettingRange(1, 10080)]
    public double TestTermHostSweepMinutes { get; set; } = 5; // legacy runtime name, kept so live CLIs and v163 peers keep working

    // ── Folders ────────────────────────────────────────────────────────────

    /// <summary>The folder holding every repo.</summary>
    [Setting("Workspace root", Group = "Folders", Order = 1,
        Help = "The folder holding every repo. Empty follows Global's workspace root, else MindAttic.Tickets's default.")]
    [PathPicker(PathKind.Folder)]
    public string? WorkspaceRoot { get; set; }

    /// <summary>Where the tools' own clean worktrees of origin/main live, outside the workspace root.</summary>
    [Setting("Tools' worktree root", Group = "Folders", Order = 2,
        Help = "Where the tools' own clean worktrees of origin/main live, outside the workspace root.")]
    [PathPicker(PathKind.Folder)]
    public string WorktreeRoot { get; set; } = Term.SetupConfig.Current.WorktreeRoot;

    /// <summary>Where every temp file goes; processes the orchestrator starts get TEMP/TMP under it.</summary>
    [Setting("Temp root", Group = "Folders", Order = 3,
        Help = "Where every temp file goes. The daemon, dashboard and each CLI host move TEMP and TMP here at start when they point elsewhere, so every CLI, git, dotnet and hook they start inherits it; the machine probe warns when the user, machine or SYSTEM TEMP isn't under it. A folder that doesn't exist leaves TEMP alone.")]
    [PathPicker(PathKind.Folder)]
    public string TempRoot { get; set; } = Term.TempRoot.Default;

    /// <summary>Retired (M.ORCH-T3433): nothing starts the Launcher now; the value is kept and ignored.</summary>
    [Setting("Launcher exe (retired)", Group = "Folders", Order = 4,
        Help = "Retired: the dashboard starts every CLI directly now and no longer uses the Launcher. The value is kept and ignored.")]
    [PathPicker(PathKind.File)]
    public string LauncherExe { get; set; } = OrchestratorSettings.DefaultLauncherExe;

    /// <summary>The claude.exe this machine runs (M.ORCH-T3320); empty searches for it.</summary>
    [Setting("Claude exe", Group = "Folders", Order = 5,
        Help = "The claude.exe this machine runs: the file, or the folder holding it. Empty finds it on PATH, then %USERPROFILE%\\.local\\bin (the native installer), then %APPDATA%\\npm; when none has it, the error names every path tried.")]
    [PathPicker(PathKind.File)]
    public string ClaudeExe { get; set; } = "";

    /// <summary>Entries email=date joined by ; (a date is yyyy-MM-dd, that day's end, or yyyy-MM-ddTHH:mm, local).</summary>
    [Setting("Member until dates", Group = "Dashboard", Order = 23,
        Help = "Entries email=date joined by ; (a date is yyyy-MM-dd, that day's end, or yyyy-MM-ddTHH:mm, local). After its date the dashboard drops that member's tab and stops auto-starting or respawning its CLI tabs; nothing of the member (login, credentials, data) is deleted. Clear the entry to bring the tab back.")]
    public string MemberUntil { get; set; } = Budget.MemberUntil.Default;

    // ── Gateway ────────────────────────────────────────────────────────────

    /// <summary>The team gateway the daemon keeps running when enabled.</summary>
    [Setting("Team gateway", Group = "Gateway", Order = 1,
        Help = "The team gateway the daemon keeps running when enabled. Teammates' gateways (orchestrator gateway remote add) stay with the orchestrator.")]
    public OrchestratorGatewayVaultSettings Gateway { get; set; } = new();

    // ── Mapping ────────────────────────────────────────────────────────────

    /// <summary>The Vault values in the database row's terms (today's storage).</summary>
    public static OrchestratorVaultSettings From(OrchestratorSettings s) => new()
    {
        BlockBudget = s.BlockBudget,
        WeeklyBudget = s.WeeklyBudget,
        WeeklyReset = s.WeeklyReset,
        WarnPercent = s.WarnPercent,
        WeeklyReservePercent = s.WeeklyReservePercent,
        NoNewSubagentsPastPercent = s.NoNewSubagentsPastPercent,
        LoginClaimMinutes = s.LoginClaimMinutes,
        Pacing = s.Pacing,
        PaceTargetPercent = s.PaceTargetPercent,
        PaceGuardStartPercent = s.PaceGuardStartPercent,
        ExemptCommands = [.. s.ExemptCommands ?? []],
        ReportFreshMinutes = s.ReportFreshMinutes,
        ProviderCapPercent = s.ProviderCapPercent,
        PaceCurveK = s.PaceCurveK,
        MaxAgentDelaySeconds = s.MaxAgentDelaySeconds,
        DragCeilingPercent = s.DragCeilingPercent,
        HeadroomPerSubagentPercent = s.HeadroomPerSubagentPercent,
        WindDownPercent = s.WindDownPercent,
        BurstMarginFromPercent = s.BurstMarginFromPercent,
        StopBurstMarginPercent = s.StopBurstMarginPercent,
        WeeklyWindDownHours = s.WeeklyWindDownHours,
        WeeklyWindDownMinPercent = s.WeeklyWindDownMinPercent,
        AgentAbort = s.AgentAbort,
        AgentAbortAfterMinutes = s.AgentAbortAfterMinutes,
        Allocate = s.Allocate,
        MaxConcurrentSessions = s.MaxConcurrentSessions,
        MaxSessionsPerRepo = s.MaxSessionsPerRepo,
        MaxClisPerLogin = s.MaxClisPerLogin,
        MaxSubagents = s.MaxSubagents,
        DefaultProvider = s.DefaultProvider,
        ProviderSpillover = s.ProviderSpillover,
        KeepGoing = s.KeepGoing,
        NewClisPaced = s.NewClisPaced,
        AllocateSwitchRepos = s.AllocateSwitchRepos,
        ResumeAfterReset = s.ResumeAfterReset,
        QuietHours = [.. s.QuietHours ?? []],
        AllocateSkip = [.. s.AllocateSkip ?? []],
        AllocateHandMinutes = s.AllocateHandMinutes,
        StaleAfterHours = s.StaleAfterHours,
        ReleasedHoldHours = s.ReleasedHoldHours,
        WaveOrder = s.WaveOrder,
        ClaimLeaseMinutes = s.ClaimLeaseMinutes,
        InputHandoffSeconds = s.InputHandoffSeconds,
        ClaimOrphanGraceMinutes = s.ClaimOrphanGraceMinutes,
        ClaimStartGraceSeconds = s.ClaimStartGraceSeconds,
        MeshConnectTimeoutSeconds = s.MeshConnectTimeoutSeconds,
        MeshServerDownAlertMinutes = s.MeshServerDownAlertMinutes,
        MeshLeaseProgressMinutes = s.MeshLeaseProgressMinutes,
        MeshMaxLeaseHours = s.MeshMaxLeaseHours,
        MeshServeWaitSeconds = s.MeshServeWaitSeconds,
        MeshInviteWaitSeconds = s.MeshInviteWaitSeconds,
        MeshDbCredentialChars = s.MeshDbCredentialChars,
        MeshJoinNonceMinutes = s.MeshJoinNonceMinutes,
        MeshPeerKeyGraceMinutes = s.MeshPeerKeyGraceMinutes,
        MeshClockOffsetAlertSeconds = s.MeshClockOffsetAlertSeconds,
        MeshDoctorSlowConnectMilliseconds = s.MeshDoctorSlowConnectMilliseconds,
        MeshDoctorIntervalMinutes = s.MeshDoctorIntervalMinutes,
        MeshJoinTimeoutSeconds = s.MeshJoinTimeoutSeconds,
        ReleaseSmokeTimeoutSeconds = s.ReleaseSmokeTimeoutSeconds,
        MeshHandshakeTimeoutSeconds = s.MeshHandshakeTimeoutSeconds,
        MirrorCheckTimeoutSeconds = s.MirrorCheckTimeoutSeconds,
        MirrorEchoMaxMs = s.MirrorEchoMaxMs,
        MeshCaptureTimeoutSeconds = s.MeshCaptureTimeoutSeconds,
        MeshStoreCutoverTimeoutSeconds = s.MeshStoreCutoverTimeoutSeconds,
        MeshDeployParallel = s.MeshDeployParallel,
        MeshDeployTimeoutMinutes = s.MeshDeployTimeoutMinutes,
        MeshNodeCertDays = s.MeshNodeCertDays,
        MeshJoinCodeMinutes = s.MeshJoinCodeMinutes,
        MeshJoinCodeAttempts = s.MeshJoinCodeAttempts,
        ClientPairCodeMinutes = s.ClientPairCodeMinutes,
        ClientPairCodeAttempts = s.ClientPairCodeAttempts,
        MeshRotateGraceHours = s.MeshRotateGraceHours,
        KeepPreviousBuilds = s.KeepPreviousBuilds,
        MeshClaimRetries = s.MeshClaimRetries,
        MeshPeerStaleSeconds = s.MeshPeerStaleSeconds,
        MeshPairCheckSeconds = s.MeshPairCheckSeconds,
        MeshPairYieldSeconds = s.MeshPairYieldSeconds,
        MeshRepairMinutes = s.MeshRepairMinutes,
        MeshPaceStaleSeconds = s.MeshPaceStaleSeconds,
        MeshOfflinePaceMarginPercent = s.MeshOfflinePaceMarginPercent,
        MeshOfflinePaceMarginMaxPercent = s.MeshOfflinePaceMarginMaxPercent,
        MeshBackupKeepDays = s.MeshBackupKeepDays,
        MeshBackupSshTimeoutSeconds = s.MeshBackupSshTimeoutSeconds,
        MeshHostBackupFolder = s.MeshHostBackupFolder,
        MeshBackupConnectTimeoutSeconds = s.MeshBackupConnectTimeoutSeconds,
        MeshBackupConnectAttempts = s.MeshBackupConnectAttempts,
        MeshBackupConnectRetrySeconds = s.MeshBackupConnectRetrySeconds,
        MeshBackupCommandTimeoutSeconds = s.MeshBackupCommandTimeoutSeconds,
        MeshBackupPushTimeoutSeconds = s.MeshBackupPushTimeoutSeconds,
        MeshBackupCheckMinutes = s.MeshBackupCheckMinutes,
        MeshBackupFullAlertHours = s.MeshBackupFullAlertHours,
        MeshBackupLogAlertMinutes = s.MeshBackupLogAlertMinutes,
        MeshBackupCopyAlertHours = s.MeshBackupCopyAlertHours,
        MeshBackupAlertRepeatHours = s.MeshBackupAlertRepeatHours,
        OrchestratorRemoteDataPath = s.OrchestratorRemoteDataPath,
        OrchestratorSqlConnectTimeoutSeconds = s.OrchestratorSqlConnectTimeoutSeconds,
        OrchestratorSqlRetries = s.OrchestratorSqlRetries,
        MeshNodeColours = s.MeshNodeColours,
        MeshDashboardReadSeconds = s.MeshDashboardReadSeconds,
        UsersCredentialReadSeconds = s.UsersCredentialReadSeconds,
        MeshAgentPublishSeconds = s.MeshAgentPublishSeconds,
        MeshBuildReportSeconds = s.MeshBuildReportSeconds,
        MeshResourcePublishSeconds = s.MeshResourcePublishSeconds,
        MeshLanDiscovery = s.MeshLanDiscovery,
        MeshLanAnnounceSeconds = s.MeshLanAnnounceSeconds,
        MeshChannelWindowKb = s.MeshChannelWindowKb,
        MeshChannelMessageKb = s.MeshChannelMessageKb,
        MeshChannelOpenSeconds = s.MeshChannelOpenSeconds,
        MeshChannelsPerLink = s.MeshChannelsPerLink,
        MeshStoreAccess = s.MeshStoreAccess,
        MeshHubMachine = s.MeshHubMachine,
        MeshHubMaxRequestKb = s.MeshHubMaxRequestKb,
        MeshHubMaxBatchRows = s.MeshHubMaxBatchRows,
        MeshHubCallsPerMinute = s.MeshHubCallsPerMinute,
        MeshHubCallTimeoutSeconds = s.MeshHubCallTimeoutSeconds,
        MeshHubRequestKeepMinutes = s.MeshHubRequestKeepMinutes,
        MeshFileChunkKb = s.MeshFileChunkKb,
        MeshFileMaxMb = s.MeshFileMaxMb,
        MeshFileStallSeconds = s.MeshFileStallSeconds,
        MeshDeployMaxMb = s.MeshDeployMaxMb,
        MeshQuicPort = s.MeshQuicPort,
        MeshLinkIdleSeconds = s.MeshLinkIdleSeconds,
        MeshLinkKeepAliveSeconds = s.MeshLinkKeepAliveSeconds,
        MeshLinkHandshakeSeconds = s.MeshLinkHandshakeSeconds,
        MeshLinkRetryMinMs = s.MeshLinkRetryMinMs,
        MeshLinkRetryMaxSeconds = s.MeshLinkRetryMaxSeconds,
        MeshLinkDialRetryMinSeconds = s.MeshLinkDialRetryMinSeconds,
        MeshLinkDialRetryMaxMinutes = s.MeshLinkDialRetryMaxMinutes,
        MeshCloseRetiredKeys = s.MeshCloseRetiredKeys,
        MeshPunchTimeoutSeconds = s.MeshPunchTimeoutSeconds,
        MeshDirectRetrySeconds = s.MeshDirectRetrySeconds,
        MeshPunchPort = s.MeshPunchPort,
        MeshPunchProbeMs = s.MeshPunchProbeMs,
        MeshRendezvous = s.MeshRendezvous,
        MeshRendezvousPort = s.MeshRendezvousPort,
        MeshRendezvousRegisterSeconds = s.MeshRendezvousRegisterSeconds,
        MeshRendezvousAnswerSeconds = s.MeshRendezvousAnswerSeconds,
        MeshRendezvousReturnSeconds = s.MeshRendezvousReturnSeconds,
        MeshPlacementMinFreeRamGb = s.MeshPlacementMinFreeRamGb,
        MeshPlacementMaxCpuPercent = s.MeshPlacementMaxCpuPercent,
        UiHostIdleExitMinutes = s.UiHostIdleExitMinutes,
        UiHostSliceCoalesceMs = s.UiHostSliceCoalesceMs,
        ChatHostReconnectMinMs = s.ChatHostReconnectMinMs,
        ChatHostReconnectMaxMs = s.ChatHostReconnectMaxMs,
        ChatHostListPollSeconds = s.ChatHostListPollSeconds,
        StaleChatGraceSeconds = s.StaleChatGraceSeconds,
        IdleChatCloseMinutes = s.IdleChatCloseMinutes,
        ChatHostFlowReportMs = s.ChatHostFlowReportMs,
        MeshMailRelaySeconds = s.MeshMailRelaySeconds,
        MeshMailWaitPollSeconds = s.MeshMailWaitPollSeconds,
        MeshMirrorStaleSeconds = s.MeshMirrorStaleSeconds,
        MeshSlowLinkWarnMs = s.MeshSlowLinkWarnMs,
        MeshSlowLinkSamples = s.MeshSlowLinkSamples,
        MeshSlowLinkSampleSeconds = s.MeshSlowLinkSampleSeconds,
        MeshPokeTimeoutSeconds = s.MeshPokeTimeoutSeconds,
        MeshPokeDebounceMs = s.MeshPokeDebounceMs,
        MeshUiOpsSeenDays = s.MeshUiOpsSeenDays,
        MeshUiTombstoneDays = s.MeshUiTombstoneDays,
        MeshUiPokeCoalesceMs = s.MeshUiPokeCoalesceMs,
        MeshUiOutboxBackoffMs = s.MeshUiOutboxBackoffMs,
        MeshUiOutboxBackoffMaxMs = s.MeshUiOutboxBackoffMaxMs,
        MeshUiPeerBatchRows = s.MeshUiPeerBatchRows,
        MeshUiPeerSyncMs = s.MeshUiPeerSyncMs,
        MeshUiReplicaSync = s.MeshUiReplicaSync,
        MeshUiDigestFanout = s.MeshUiDigestFanout,
        MeshUiDigestLeafKeys = s.MeshUiDigestLeafKeys,
        PromptQueueSettleSeconds = s.PromptQueueSettleSeconds,
        ForemanMode = s.ForemanMode,
        ForemanIdleLimitSeconds = s.ForemanIdleLimitSeconds,
        ForemanActAfterSeconds = s.ForemanActAfterSeconds,
        ForemanTickSeconds = s.ForemanTickSeconds,
        ForemanStartsPerMinute = s.ForemanStartsPerMinute,
        ForemanCooldownSeconds = s.ForemanCooldownSeconds,
        ForemanBackoffSeconds = s.ForemanBackoffSeconds,
        ForemanBackoffMaxSeconds = s.ForemanBackoffMaxSeconds,
        ForemanTypingQuietSeconds = s.ForemanTypingQuietSeconds,
        ForemanWakeWaitSeconds = s.ForemanWakeWaitSeconds,
        ForemanReviewHours = s.ForemanReviewHours,
        ForemanReviewMinMinutes = s.ForemanReviewMinMinutes,
        ForemanReviewTimeoutSeconds = s.ForemanReviewTimeoutSeconds,
        ForemanJudgeHours = s.ForemanJudgeHours,
        ForemanCloseMax = s.ForemanCloseMax,
        ForemanJudgeMax = s.ForemanJudgeMax,
        ForemanDoneQuietHours = s.ForemanDoneQuietHours,
        ForemanStaleDays = s.ForemanStaleDays,
        ForemanJudgeModel = s.ForemanJudgeModel,
        ForemanParkAfterMinutes = s.ForemanParkAfterMinutes,
        PromptImageMaxKB = s.PromptImageMaxKB,
        PromptImageChipTimeoutMs = s.PromptImageChipTimeoutMs,
        PromptImageReplay = s.PromptImageReplay,
        CloneTimeoutSeconds = s.CloneTimeoutSeconds,
        CliWindows = s.CliWindows,
        MeshMirrorPeerTabs = s.MeshMirrorPeerTabs,
        MemberAutoUpdate = s.MemberAutoUpdate,
        MeshMirrorRetrySeconds = s.MeshMirrorRetrySeconds,
        PresenceIdleMinutes = s.PresenceIdleMinutes,
        PresenceExpirySeconds = s.PresenceExpirySeconds,
        MirrorPendingInputMaxBytes = s.MirrorPendingInputMaxBytes,
        PeerTermConnectTimeoutSeconds = s.PeerTermConnectTimeoutSeconds,
        PeerTermReattachSeconds = s.PeerTermReattachSeconds,
        PeerAttachReattachMaxSeconds = s.PeerAttachReattachMaxSeconds,
        PeerAttachGiveUpMinutes = s.PeerAttachGiveUpMinutes,
        PeerAttachGoneTries = s.PeerAttachGoneTries,
        PeerAttachGoneWaitMilliseconds = s.PeerAttachGoneWaitMilliseconds,
        PeerCliTries = s.PeerCliTries,
        PeerCliRetryMilliseconds = s.PeerCliRetryMilliseconds,
        ContextCyclePercent = s.ContextCyclePercent,
        OrphanRedispatches = s.OrphanRedispatches,
        OrphanQuietMinutes = s.OrphanQuietMinutes,
        InboxAlerts = s.InboxAlerts,
        NagAlerts = s.NagAlerts,
        OwnerQuietHours = [.. s.OwnerQuietHours ?? []],
        OwnerDedupeMinutes = s.OwnerDedupeMinutes,
        OwnerDigestLines = s.OwnerDigestLines,
        EditClaims = s.EditClaims,
        EditClaimMinutes = s.EditClaimMinutes,
        AutoLogin = s.AutoLogin,
        RebalanceLogins = s.RebalanceLogins,
        AllocateSettleMinutes = s.AllocateSettleMinutes,
        AllocateCooldownMinutes = s.AllocateCooldownMinutes,
        AllocateClaimIdleMinutes = s.AllocateClaimIdleMinutes,
        RebalanceCoolDownMinutes = s.RebalanceCoolDownMinutes,
        RebalanceMinGainPercent = s.RebalanceMinGainPercent,
        FailoverConfirmMinutes = s.FailoverConfirmMinutes,
        FailoverIdleConfirmMinutes = s.FailoverIdleConfirmMinutes,
        FailoverGoneMinutes = s.FailoverGoneMinutes,
        FailoverBackRetryMinutes = s.FailoverBackRetryMinutes,
        ReviewDiffLines = s.ReviewDiffLines,
        ReviewDiffMaxChars = s.ReviewDiffMaxChars,
        ReviewTimeoutMinutes = s.ReviewTimeoutMinutes,
        CrossReviewOnClose = s.CrossReviewOnClose,
        CoolOffMinClis = s.CoolOffMinClis,
        ScreenUsageTailChars = s.ScreenUsageTailChars,
        BudgetTurnCap = s.BudgetTurnCap,
        TicketCostsKeepDays = s.TicketCostsKeepDays,
        WeeklyAllowanceKeepLog = s.WeeklyAllowanceKeepLog,
        LoginLockKeepLog = s.LoginLockKeepLog,
        LimitCalibrationRecentHits = s.LimitCalibrationRecentHits,
        WatchdogRecentMinutes = s.WatchdogRecentMinutes,
        TranscriptHotMinutes = s.TranscriptHotMinutes,
        TranscriptFullCheckMinutes = s.TranscriptFullCheckMinutes,
        ContextLoadCacheMilliseconds = s.ContextLoadCacheMilliseconds,
        ArrangeHoldMaxSnaps = s.ArrangeHoldMaxSnaps,
        ArrangeMinWidth = s.ArrangeMinWidth,
        ArrangeMinHeight = s.ArrangeMinHeight,
        LoopDetectorWindow = s.LoopDetectorWindow,
        LoopDetectorThreshold = s.LoopDetectorThreshold,
        ReminderLateMinutes = s.ReminderLateMinutes,
        ReminderAfterTimeoutMinutes = s.ReminderAfterTimeoutMinutes,
        ReminderKeepSentDays = s.ReminderKeepSentDays,
        ApiSpendRateWindowHours = s.ApiSpendRateWindowHours,
        ApiSpendKeepDays = s.ApiSpendKeepDays,
        BillingSwitchRetryMinutes = s.BillingSwitchRetryMinutes,
        StatusHeartbeatSeconds = s.StatusHeartbeatSeconds,
        StatusSilentSeconds = s.StatusSilentSeconds,
        StatusReconnectMaxSeconds = s.StatusReconnectMaxSeconds,
        MailStaleMinutes = s.MailStaleMinutes,
        MailEverySeconds = s.MailEverySeconds,
        ConventionAuditMinRepos = s.ConventionAuditMinRepos,
        ConventionAuditMissingThreshold = s.ConventionAuditMissingThreshold,
        TicketActivityFeedBatch = s.TicketActivityFeedBatch,
        ClosedTicketMaxHistoryReads = s.ClosedTicketMaxHistoryReads,
        OrphanWatchMaxPaths = s.OrphanWatchMaxPaths,
        MainTestsMaxIncomplete = s.MainTestsMaxIncomplete,
        BranchTestMaxNamedFailures = s.BranchTestMaxNamedFailures,
        TicketCostsMinBasis = s.TicketCostsMinBasis,
        WorkUnitsMinSuggestBasis = s.WorkUnitsMinSuggestBasis,
        MilestoneForecastSlipMargin = s.MilestoneForecastSlipMargin,
        MilestoneForecastWindowDays = s.MilestoneForecastWindowDays,
        UnderTargetPercent = s.UnderTargetPercent,
        PacerStepSeconds = s.PacerStepSeconds,
        WeeklyMinWeekRise = s.WeeklyMinWeekRise,
        ReportedMinPercent = s.ReportedMinPercent,
        ReportedMinDeltaPercent = s.ReportedMinDeltaPercent,
        PaceLedgerMinGapPercent = s.PaceLedgerMinGapPercent,
        PaceLedgerTargetPercent = s.PaceLedgerTargetPercent,
        PaceLedgerOkPercent = s.PaceLedgerOkPercent,
        RoadmapClosedEpicDays = s.RoadmapClosedEpicDays,
        RoadmapWorkingCredit = s.RoadmapWorkingCredit,
        RiskyFiles = [.. s.RiskyFiles ?? []],
        // The orchestrator's own overrides of Vault Global's values (M.ORCH-T1328), never the resolved ones.
        PsstAlertTo = AlertOverrideOf(s),
        NotifyUrl = s.NotifyUrl,
        DiskWarnGb = s.DiskWarnGb,
        DiskCriticalGb = s.DiskCriticalGb,
        DiskCleanupGb = s.DiskCleanupGb,
        DiskHoldGb = s.DiskHoldGb,
        DiskHoldResumeMarginGb = s.DiskHoldResumeMarginGb,
        TempRetentionHours = s.TempRetentionHours,
        ScratchLeaseHours = s.ScratchLeaseHours,
        LedgerSweepDryRun = s.LedgerSweepDryRun,
        LedgerSweepQuietMinutes = s.LedgerSweepQuietMinutes,
        LedgerSweepLeftoverHours = s.LedgerSweepLeftoverHours,
        LedgerSweepBuildOutputHours = s.LedgerSweepBuildOutputHours,
        LedgerSweepHistoryDays = s.LedgerSweepHistoryDays,
        DaemonRestartSeconds = s.DaemonRestartSeconds,
        DaemonRestartMaxSeconds = s.DaemonRestartMaxSeconds,
        DaemonAskWaitSeconds = s.DaemonAskWaitSeconds,
        DaemonWatchSeconds = s.DaemonWatchSeconds,
        DbBusyRetries = s.DbBusyRetries,
        ReapEverySeconds = s.ReapEverySeconds,
        ReapMaxHandles = s.ReapMaxHandles,
        ReapSearchMaxMinutes = s.ReapSearchMaxMinutes,
        TermHostCleanupMinutes = s.TermHostCleanupMinutes,
        TermHostCleanupRetryMinutes = s.TermHostCleanupRetryMinutes,
        CliMarksPruneHours = s.CliMarksPruneHours,
        SessionTempPruneMinutes = s.SessionTempPruneMinutes,
        LivenessScanCacheSeconds = s.LivenessScanCacheSeconds,
        MoveTimeoutMinutes = s.MoveTimeoutMinutes,
        MoveGoneAfterMinutes = s.MoveGoneAfterMinutes,
        TeamWallRefreshSeconds = s.TeamWallRefreshSeconds,
        LimitWakeGraceMinutes = s.LimitWakeGraceMinutes,
        LimitWakeForgetHours = s.LimitWakeForgetHours,
        LimitResumeDelayMinutes = s.LimitResumeDelayMinutes,
        LimitResetDriftMinutes = s.LimitResetDriftMinutes,
        ResumeAfterStopDelaySeconds = s.ResumeAfterStopDelaySeconds,
        ParkWakeGraceMinutes = s.ParkWakeGraceMinutes,
        ParkCronLifeDays = s.ParkCronLifeDays,
        ParkUnknownWakeLifeHours = s.ParkUnknownWakeLifeHours,
        MirrorSeconds = s.MirrorSeconds,
        SqliteRetireSeconds = s.SqliteRetireSeconds,
        TicketsDbSyncMinutes = s.TicketsDbSyncMinutes,
        OrchestratorDbSyncMinutes = s.OrchestratorDbSyncMinutes,
        MemorySampleSeconds = s.MemorySampleSeconds,
        MemorySettleSeconds = s.MemorySettleSeconds,
        MachineCareSeconds = s.MachineCareSeconds,
        MachineCareStaleSeconds = s.MachineCareStaleSeconds,
        MachineCareStuckMinutes = s.MachineCareStuckMinutes,
        HealthSampleSeconds = s.HealthSampleSeconds,
        FlowSampleMs = s.FlowSampleMs,
        FlowHistoryMinutes = s.FlowHistoryMinutes,
        FlowStallDegradedSeconds = s.FlowStallDegradedSeconds,
        FlowStallUnhealthySeconds = s.FlowStallUnhealthySeconds,
        FlowChatSilentDegradedMinutes = s.FlowChatSilentDegradedMinutes,
        FlowChatSilentUnhealthyMinutes = s.FlowChatSilentUnhealthyMinutes,
        FlowLoginMarginPercent = s.FlowLoginMarginPercent,
        FlowHostRestartSeconds = s.FlowHostRestartSeconds,
        FlowNoticeAfterSeconds = s.FlowNoticeAfterSeconds,
        ChatHostRestartSeconds = s.ChatHostRestartSeconds,
        ChatHostRestartMaxSeconds = s.ChatHostRestartMaxSeconds,
        WallReadsPerSecond = s.WallReadsPerSecond,
        LeakGrowthMbPerDay = s.LeakGrowthMbPerDay,
        LeakGrowthHandlesPerDay = s.LeakGrowthHandlesPerDay,
        PagefileCheckHours = s.PagefileCheckHours,
        HealthRamDegradedGb = s.HealthRamDegradedGb,
        HealthRamUnhealthyGb = s.HealthRamUnhealthyGb,
        HealthCommitDegradedPercent = s.HealthCommitDegradedPercent,
        HealthCommitUnhealthyPercent = s.HealthCommitUnhealthyPercent,
        HealthDiskFreeDegradedGb = s.HealthDiskFreeDegradedGb,
        HealthDiskFreeUnhealthyGb = s.HealthDiskFreeUnhealthyGb,
        HealthLinkLatencyDegradedMs = s.HealthLinkLatencyDegradedMs,
        HealthLinkLatencyUnhealthyMs = s.HealthLinkLatencyUnhealthyMs,
        HealthLearn = s.HealthLearn,
        HealthLearnMinSamples = s.HealthLearnMinSamples,
        HealthLearnMarginPercent = s.HealthLearnMarginPercent,
        HealthRamLearnFloorGb = s.HealthRamLearnFloorGb,
        HealthCommitLearnCeilingPercent = s.HealthCommitLearnCeilingPercent,
        HealthDiskFreeLearnFloorGb = s.HealthDiskFreeLearnFloorGb,
        HealthLinkLatencyLearnCeilingMs = s.HealthLinkLatencyLearnCeilingMs,
        HealthProbeMachineSeconds = s.HealthProbeMachineSeconds,
        HealthProbeLinksSeconds = s.HealthProbeLinksSeconds,
        HealthAlerts = s.HealthAlerts,
        HealthFailureThreshold = s.HealthFailureThreshold,
        HealthSuccessThreshold = s.HealthSuccessThreshold,
        HealthLearnPercentile = s.HealthLearnPercentile,
        HealthLearnChangesKept = s.HealthLearnChangesKept,
        HealthTickDegradedSeconds = s.HealthTickDegradedSeconds,
        HealthTickUnhealthySeconds = s.HealthTickUnhealthySeconds,
        LogPruneMinutes = s.LogPruneMinutes,
        DiskCleanupEveryMinutes = s.DiskCleanupEveryMinutes,
        GitHubIntakeMinutes = s.GitHubIntakeMinutes,
        SideBarPollSeconds = s.SideBarPollSeconds,
        SideBarPollPriority = s.SideBarPollPriority,
        SideBarPushGatherMs = s.SideBarPushGatherMs,
        DashboardPollSeconds = s.DashboardPollSeconds,
        DashboardHiddenPollSeconds = s.DashboardHiddenPollSeconds,
        DashboardHiddenHolderPollSeconds = s.DashboardHiddenHolderPollSeconds,
        TermResyncSeconds = s.TermResyncSeconds,
        LauncherRespawnSeconds = s.LauncherRespawnSeconds,
        ElevatedTermWaitSeconds = s.ElevatedTermWaitSeconds,
        EngineCliStartWaitSeconds = s.EngineCliStartWaitSeconds,
        EngineCliListWaitSeconds = s.EngineCliListWaitSeconds,
        SignInWaitMinutes = s.SignInWaitMinutes,
        SignInPollSeconds = s.SignInPollSeconds,
        MeterStatesSeconds = s.MeterStatesSeconds,
        BusyCountRefreshSeconds = s.BusyCountRefreshSeconds,
        UiStallLogMs = s.UiStallLogMs,
        UiApplySliceMs = s.UiApplySliceMs,
        MaxToasts = s.MaxToasts,
        MaxNotices = s.MaxNotices,
        TestTermHostSweepMinutes = s.TestTermHostSweepMinutes,
        OrgReachSpacingMinutes = s.OrgReachSpacingMinutes,
        AssignedDispatchEnabled = s.AssignedDispatchEnabled,
        AssignedDispatchMaxPerLogin = s.AssignedDispatchMaxPerLogin,
        AssignedDispatchCheckSeconds = s.AssignedDispatchCheckSeconds,
        FeatureGateCheckSeconds = s.FeatureGateCheckSeconds,
        FeatureGateTimeoutMinutes = s.FeatureGateTimeoutMinutes,
        GateStepWaitSeconds = s.GateStepWaitSeconds,
        GateHungMinutes = s.GateHungMinutes,
        ApiCostReadMinutes = s.ApiCostReadMinutes,
        TeamCreditStandardSeatUsd = s.TeamCreditStandardSeatUsd,
        TeamCreditPremiumSeatUsd = s.TeamCreditPremiumSeatUsd,
        TeamCreditCapUsd = s.TeamCreditCapUsd,
        TeamCreditDepositDay = s.TeamCreditDepositDay,
        UsageCreditsUsd = s.UsageCreditsUsd,
        UsageCreditsExpires = s.UsageCreditsExpires ?? "",
        UtilizationMinSpacingSeconds = s.UtilizationMinSpacingSeconds,
        SnapshotPartKeepSeconds = s.SnapshotPartKeepSeconds,
        SyncTimeoutSeconds = s.SyncTimeoutSeconds,
        RefreshMinGapSeconds = s.RefreshMinGapSeconds,
        RemoteBranchBuilds = s.RemoteBranchBuilds,
        BranchBuildsMaxRunning = s.BranchBuildsMaxRunning,
        BranchBuildsTimeoutMinutes = s.BranchBuildsTimeoutMinutes,
        BranchBuildsCheckSeconds = s.BranchBuildsCheckSeconds,
        BranchQueueFetchMinutes = s.BranchQueueFetchMinutes,
        MemberConnectedMinutes = s.MemberConnectedMinutes,
        HubMemberSessions = s.HubMemberSessions,
        HubTrustedOrg = s.HubTrustedOrg,
        HubMemberWindowsUsers = s.HubMemberWindowsUsers,
        HubConsentSeconds = s.HubConsentSeconds,
        HubMemberStartWaitSeconds = s.HubMemberStartWaitSeconds,
        HubConsentPollSeconds = s.HubConsentPollSeconds,
        TabBlinkMinSpacingMs = s.TabBlinkMinSpacingMs,
        ProjectsRefreshMinutes = s.ProjectsRefreshMinutes,
        ProjectChangesRefreshSeconds = s.ProjectChangesRefreshSeconds,
        ClosedTicketsReadSeconds = s.ClosedTicketsReadSeconds,
        ClosedTicketsReadLiveMinutes = s.ClosedTicketsReadLiveMinutes,
        MemoryGuard = s.MemoryGuard,
        HeavyProcessLimit = s.HeavyProcessLimit,
        HeavyProcessPatterns = s.HeavyProcessPatterns,
        HeavyProcessGraceSeconds = s.HeavyProcessGraceSeconds,
        HeavyProcessUnknownMaxSeconds = s.HeavyProcessUnknownMaxSeconds,
        HeavyProcessSlackSeconds = s.HeavyProcessSlackSeconds,
        MemoryGuardStartPercent = s.MemoryGuardStartPercent,
        MemoryReservePercent = s.MemoryReservePercent,
        MemoryReserveResumePercent = s.MemoryReserveResumePercent,
        MemoryTightGb = s.MemoryTightGb,
        MemoryCriticalGb = s.MemoryCriticalGb,
        MemoryEmergencyGb = s.MemoryEmergencyGb,
        MemoryPerSubagentGb = s.MemoryPerSubagentGb,
        MemoryTightCommitPercent = s.MemoryTightCommitPercent,
        MemoryCriticalCommitPercent = s.MemoryCriticalCommitPercent,
        MemoryEmergencyCommitPercent = s.MemoryEmergencyCommitPercent,
        MemoryResumeMarginGb = s.MemoryResumeMarginGb,
        MemoryResumeMarginCommit = s.MemoryResumeMarginCommit,
        AdmissionCommitTightPercent = s.AdmissionCommitTightPercent,
        AdmissionCommitCriticalPercent = s.AdmissionCommitCriticalPercent,
        AdmissionCommitEmergencyPercent = s.AdmissionCommitEmergencyPercent,
        AdmissionHandleTightCount = s.AdmissionHandleTightCount,
        AdmissionHandleCriticalCount = s.AdmissionHandleCriticalCount,
        AdmissionHandleEmergencyCount = s.AdmissionHandleEmergencyCount,
        AdmissionResumeMarginHandles = s.AdmissionResumeMarginHandles,
        AdmissionPerSubagentCommitGb = s.AdmissionPerSubagentCommitGb,
        AdmissionPerSubagentHandles = s.AdmissionPerSubagentHandles,
        AgentCostLearn = s.AgentCostLearn,
        AgentCostLearnWeight = s.AgentCostLearnWeight,
        MemoryPerSubagentMinGb = s.MemoryPerSubagentMinGb,
        MemoryPerSubagentMaxGb = s.MemoryPerSubagentMaxGb,
        AdmissionPerSubagentCommitMinGb = s.AdmissionPerSubagentCommitMinGb,
        AdmissionPerSubagentCommitMaxGb = s.AdmissionPerSubagentCommitMaxGb,
        AdmissionPerSubagentHandlesMin = s.AdmissionPerSubagentHandlesMin,
        AdmissionPerSubagentHandlesMax = s.AdmissionPerSubagentHandlesMax,
        SqlServerMaxMemoryMb = s.SqlServerMaxMemoryMb,
        AuditEveryHours = s.AuditEveryHours,
        GroomAfterDays = s.GroomAfterDays,
        LogKeepDays = s.LogKeepDays,
        LogPruneBatchRows = s.LogPruneBatchRows,
        LogPruneMaxSeconds = s.LogPruneMaxSeconds,
        LogBusyTimeoutMs = s.LogBusyTimeoutMs,
        LogWalLimitMb = s.LogWalLimitMb,
        LogMoveKeepDays = s.LogMoveKeepDays,
        LogQueueMaxEvents = s.LogQueueMaxEvents,
        LogExitWaitMs = s.LogExitWaitMs,
        LogFloodBurst = s.LogFloodBurst,
        LogFloodSeconds = s.LogFloodSeconds,
        LogFloodKeys = s.LogFloodKeys,
        TermLogKeepDays = s.TermLogKeepDays,
        DiskCleanupLogMaxKb = s.DiskCleanupLogMaxKb,
        DiskCleanupLogKeep = s.DiskCleanupLogKeep,
        DbMaintenanceHours = s.DbMaintenanceHours,
        DbEventKeepDays = s.DbEventKeepDays,
        DbHistoryKeepDays = s.DbHistoryKeepDays,
        DbVacuumMinFreePercent = s.DbVacuumMinFreePercent,
        TranscriptKeepDays = s.TranscriptKeepDays,
        StopHookBudgetSeconds = s.StopHookBudgetSeconds,
        MaxHoldSeconds = s.MaxHoldSeconds,
        StatusLineRefreshSeconds = s.StatusLineRefreshSeconds,
        StopLatchFallbackSeconds = s.StopLatchFallbackSeconds,
        StaleStopLatchSeconds = s.StaleStopLatchSeconds,
        GrantReadSeconds = s.GrantReadSeconds,
        SlotLifeSeconds = s.SlotLifeSeconds,
        WantLifeSeconds = s.WantLifeSeconds,
        FallbackViewerCheckSeconds = s.FallbackViewerCheckSeconds,
        FallbackViewerUpBackstopSeconds = s.FallbackViewerUpBackstopSeconds,
        FallbackViewerLaunchGraceSeconds = s.FallbackViewerLaunchGraceSeconds,
        FallbackViewerMaxCrashes = s.FallbackViewerMaxCrashes,
        FallbackViewerMaxCrashDelaySeconds = s.FallbackViewerMaxCrashDelaySeconds,
        FallbackViewerStableRunSeconds = s.FallbackViewerStableRunSeconds,
        AnsweredQuestionKeepDays = s.AnsweredQuestionKeepDays,
        TermSendKeysTimeoutSeconds = s.TermSendKeysTimeoutSeconds,
        TermSendKeysTrailingFrameMs = s.TermSendKeysTrailingFrameMs,
        TermSessionStillUpSeconds = s.TermSessionStillUpSeconds,
        TermSessionPollSeconds = s.TermSessionPollSeconds,
        TermLauncherRegisterWaitSeconds = s.TermLauncherRegisterWaitSeconds,
        GatewayListSeconds = s.GatewayListSeconds,
        GatewayConnectSeconds = s.GatewayConnectSeconds,
        GatewayMintMinutes = s.GatewayMintMinutes,
        GatewayTicketsMinutes = s.GatewayTicketsMinutes,
        GatewayFirstRetryMinutes = s.GatewayFirstRetryMinutes,
        GatewayMaxRetryMinutes = s.GatewayMaxRetryMinutes,
        GatewayHealthyMinutes = s.GatewayHealthyMinutes,
        BackgroundJobStartedBeforeSeconds = s.BackgroundJobStartedBeforeSeconds,
        BackgroundJobStartedAfterSeconds = s.BackgroundJobStartedAfterSeconds,
        BackgroundJobMarkLifeHours = s.BackgroundJobMarkLifeHours,
        SubagentMarkLifeHours = s.SubagentMarkLifeHours,
        SubagentIdleLifeMinutes = s.SubagentIdleLifeMinutes,
        TermGrantDefaultInteractMinutes = s.TermGrantDefaultInteractMinutes,
        TermGrantMaxForDays = s.TermGrantMaxForDays,
        ProjectCommitGitSeconds = s.ProjectCommitGitSeconds,
        MachineSetupGitSeconds = s.MachineSetupGitSeconds,
        MachineSetupDbBackMinutes = s.MachineSetupDbBackMinutes,
        MachineSetupDbSyncMinutes = s.MachineSetupDbSyncMinutes,
        MachineSetupNetshSeconds = s.MachineSetupNetshSeconds,
        SqlFreshnessWingetSeconds = s.SqlFreshnessWingetSeconds,
        SqlFreshnessGitSeconds = s.SqlFreshnessGitSeconds,
        GitHubIntake = s.GitHubIntake,
        SqlFreshnessCheck = s.SqlFreshnessCheck,
        SqlFreshnessCheckAt = s.SqlFreshnessCheckAt,
        Theme = s.Theme,
        Font = s.Font,
        SymbolTabLabels = s.SymbolTabLabels,
        ShowCliWindows = s.ShowCliWindows,
        TreeMenuLayout = s.TreeMenuLayout,
        SidebarPanelOrder = [.. s.SidebarPanelOrder ?? []],
        SidebarCollapsedPanels = [.. s.SidebarCollapsedPanels ?? []],
        TabBlinkTokens = s.TabBlinkTokens,
        UnitTokenBudget = s.UnitTokenBudget,
        FirstLoadWaitSeconds = s.FirstLoadWaitSeconds,
        ExcludeLauncherFromTeamWall = s.ExcludeLauncherFromTeamWall,
        AutoOpenGeneralPrompts = s.AutoOpenGeneralPrompts,
        ConfirmCliClose = s.ConfirmCliClose,
        UiAutomation = s.UiAutomation,
        Timelapse = s.Timelapse,
        TimelapseFps = s.TimelapseFps,
        MirrorFontMinPt = s.MirrorFontMinPt,
        MirrorFontMaxPt = s.MirrorFontMaxPt,
        TimelapseIntervalMinutes = s.TimelapseIntervalMinutes,
        RenderRestartMax = s.RenderRestartMax,
        RenderRestartWindowMinutes = s.RenderRestartWindowMinutes,
        RenderRestartCommitWaitSeconds = s.RenderRestartCommitWaitSeconds,
        EndedTabMinutes = s.EndedTabMinutes,
        HiddenRendererMinutes = s.HiddenRendererMinutes,
        ParkIdleCliMinutes = s.ParkIdleCliMinutes,
        ArchiveIdleChatHours = s.ArchiveIdleChatHours,
        AutoTabNameMinutes = s.AutoTabNameMinutes,
        AutoTabNameMaxChars = s.AutoTabNameMaxChars,
        CliTooltipDelayMs = s.CliTooltipDelayMs,
        LoginTreeGutterPx = s.LoginTreeGutterPx,
        TicketFeedPollSeconds = s.TicketFeedPollSeconds,
        PlansFolder = s.PlansFolder,
        PlanSummaryMaxChars = s.PlanSummaryMaxChars,
        PlanHeadKb = s.PlanHeadKb,
        TestTermHostMaxMinutes = s.TestTermHostMaxMinutes,
        PresumeBusyConfirmSeconds = s.PresumeBusyConfirmSeconds,
        PresumeBusyMaxSeconds = s.PresumeBusyMaxSeconds,
        ActivityStaleMinutes = s.ActivityStaleMinutes,
        ActivityCoalesceSeconds = s.ActivityCoalesceSeconds,
        ActivityRescanSeconds = s.ActivityRescanSeconds,
        ActivityEndedMinutes = s.ActivityEndedMinutes,
        MainTestsEnabled = s.MainTestsEnabled,
        MainTestsLockRetries = s.MainTestsLockRetries,
        MainTestsLockRetrySeconds = s.MainTestsLockRetrySeconds,
        MainTestsTimeoutMinutes = s.MainTestsTimeoutMinutes,
        MainTestsMemoryCeilingGb = s.MainTestsMemoryCeilingGb,
        MainTestsMemorySampleSeconds = s.MainTestsMemorySampleSeconds,
        MainBisectMaxSteps = s.MainBisectMaxSteps,
        MainBisectTimeoutMinutes = s.MainBisectTimeoutMinutes,
        BranchTestsMemoryWaitMinutes = s.BranchTestsMemoryWaitMinutes,
        BranchTestsDiskWaitMinutes = s.BranchTestsDiskWaitMinutes,
        EndedLauncherTabMinutes = s.EndedLauncherTabMinutes,
        WorkspaceRoot = WorkspaceOverrideOf(s),
        WorktreeRoot = s.WorktreeRoot,
        TempRoot = s.TempRoot,
        LauncherExe = s.LauncherExe,
        ClaudeExe = s.ClaudeExe,
        MemberUntil = s.MemberUntil,
        Gateway = OrchestratorGatewayVaultSettings.From(s.Gateway ?? new GatewaySettings()),
    };

    /// <summary><paramref name="s"/> with these values in place of its own; everything the Vault doesn't own (the legacy maps, the
    /// per-repo maps, the API credit, the gateway's teammates) is kept as it is. The alert recipient and the workspace root are
    /// resolved against <paramref name="global"/> (M.ORCH-T1328): blank follows Vault Global, set overrides it; a null
    /// <paramref name="global"/> is a Global with nothing set.</summary>
    public OrchestratorSettings ApplyTo(OrchestratorSettings s, MindAtticGlobalSettings? global = null) =>
        WithWorkspaceRoot(WithPsstAlertTo(ApplyOwn(s), PsstAlertTo, global), WorkspaceRoot, global);

    private OrchestratorSettings ApplyOwn(OrchestratorSettings s) => s with
    {
        BlockBudget = BlockBudget,
        WeeklyBudget = WeeklyBudget,
        WeeklyReset = string.IsNullOrWhiteSpace(WeeklyReset) ? null : WeeklyReset,
        WarnPercent = WarnPercent,
        WeeklyReservePercent = WeeklyReservePercent,
        NoNewSubagentsPastPercent = NoNewSubagentsPastPercent,
        LoginClaimMinutes = LoginClaimMinutes,
        Pacing = Pacing,
        PaceTargetPercent = PaceTargetPercent,
        PaceGuardStartPercent = PaceGuardStartPercent,
        ExemptCommands = [.. ExemptCommands ?? []],
        ReportFreshMinutes = ReportFreshMinutes,
        ProviderCapPercent = ProviderCapPercent,
        PaceCurveK = PaceCurveK,
        MaxAgentDelaySeconds = MaxAgentDelaySeconds,
        DragCeilingPercent = DragCeilingPercent,
        HeadroomPerSubagentPercent = HeadroomPerSubagentPercent,
        WindDownPercent = WindDownPercent,
        BurstMarginFromPercent = BurstMarginFromPercent,
        StopBurstMarginPercent = StopBurstMarginPercent,
        WeeklyWindDownHours = WeeklyWindDownHours,
        WeeklyWindDownMinPercent = WeeklyWindDownMinPercent,
        AgentAbort = AgentAbort,
        AgentAbortAfterMinutes = AgentAbortAfterMinutes,
        Allocate = Allocate,
        MaxConcurrentSessions = MaxConcurrentSessions,
        MaxSessionsPerRepo = MaxSessionsPerRepo,
        MaxClisPerLogin = MaxClisPerLogin,
        MaxSubagents = MaxSubagents,
        DefaultProvider = string.IsNullOrWhiteSpace(DefaultProvider) ? s.DefaultProvider : DefaultProvider,
        ProviderSpillover = Scheduling.ProviderChoice.Normalize(ProviderSpillover) ?? Scheduling.ProviderChoice.Off,
        KeepGoing = KeepGoing,
        NewClisPaced = NewClisPaced,
        AllocateSwitchRepos = AllocateSwitchRepos,
        ResumeAfterReset = ResumeAfterReset,
        QuietHours = [.. QuietHours ?? []],
        AllocateSkip = [.. AllocateSkip ?? []],
        AllocateHandMinutes = AllocateHandMinutes,
        StaleAfterHours = StaleAfterHours,
        ReleasedHoldHours = Math.Clamp(ReleasedHoldHours, 0, 8760),
        WaveOrder = WaveOrder,
        ClaimLeaseMinutes = ClaimLeaseMinutes,
        InputHandoffSeconds = InputHandoffSeconds,
        ClaimOrphanGraceMinutes = ClaimOrphanGraceMinutes,
        ClaimStartGraceSeconds = ClaimStartGraceSeconds,
        MeshConnectTimeoutSeconds = MeshConnectTimeoutSeconds,
        MeshServerDownAlertMinutes = MeshServerDownAlertMinutes,
        MeshLeaseProgressMinutes = MeshLeaseProgressMinutes,
        MeshMaxLeaseHours = MeshMaxLeaseHours,
        MeshServeWaitSeconds = MeshServeWaitSeconds,
        MeshInviteWaitSeconds = MeshInviteWaitSeconds,
        MeshDbCredentialChars = MeshDbCredentialChars,
        MeshJoinNonceMinutes = MeshJoinNonceMinutes,
        MeshPeerKeyGraceMinutes = MeshPeerKeyGraceMinutes,
        MeshClockOffsetAlertSeconds = MeshClockOffsetAlertSeconds,
        MeshDoctorSlowConnectMilliseconds = MeshDoctorSlowConnectMilliseconds,
        MeshDoctorIntervalMinutes = MeshDoctorIntervalMinutes,
        MeshJoinTimeoutSeconds = MeshJoinTimeoutSeconds,
        ReleaseSmokeTimeoutSeconds = ReleaseSmokeTimeoutSeconds,
        MeshHandshakeTimeoutSeconds = MeshHandshakeTimeoutSeconds,
        MirrorCheckTimeoutSeconds = MirrorCheckTimeoutSeconds,
        MirrorEchoMaxMs = MirrorEchoMaxMs,
        MeshCaptureTimeoutSeconds = MeshCaptureTimeoutSeconds,
        MeshStoreCutoverTimeoutSeconds = MeshStoreCutoverTimeoutSeconds,
        MeshClaimRetries = MeshClaimRetries,
        MeshDeployParallel = MeshDeployParallel,
        MeshDeployTimeoutMinutes = MeshDeployTimeoutMinutes,
        MeshNodeCertDays = MeshNodeCertDays,
        MeshJoinCodeMinutes = MeshJoinCodeMinutes,
        MeshJoinCodeAttempts = MeshJoinCodeAttempts,
        ClientPairCodeMinutes = ClientPairCodeMinutes,
        ClientPairCodeAttempts = ClientPairCodeAttempts,
        MeshRotateGraceHours = MeshRotateGraceHours,
        KeepPreviousBuilds = KeepPreviousBuilds,
        MeshPeerStaleSeconds = MeshPeerStaleSeconds,
        MeshPairCheckSeconds = MeshPairCheckSeconds,
        MeshPairYieldSeconds = MeshPairYieldSeconds,
        MeshRepairMinutes = MeshRepairMinutes,
        MeshPaceStaleSeconds = MeshPaceStaleSeconds,
        MeshOfflinePaceMarginPercent = MeshOfflinePaceMarginPercent,
        MeshOfflinePaceMarginMaxPercent = MeshOfflinePaceMarginMaxPercent,
        MeshBackupKeepDays = MeshBackupKeepDays,
        MeshBackupSshTimeoutSeconds = MeshBackupSshTimeoutSeconds,
        MeshHostBackupFolder = MeshHostBackupFolder ?? "",
        MeshBackupConnectTimeoutSeconds = MeshBackupConnectTimeoutSeconds,
        MeshBackupConnectAttempts = MeshBackupConnectAttempts,
        MeshBackupConnectRetrySeconds = MeshBackupConnectRetrySeconds,
        MeshBackupCommandTimeoutSeconds = MeshBackupCommandTimeoutSeconds,
        MeshBackupPushTimeoutSeconds = MeshBackupPushTimeoutSeconds,
        MeshBackupCheckMinutes = MeshBackupCheckMinutes,
        MeshBackupFullAlertHours = MeshBackupFullAlertHours,
        MeshBackupLogAlertMinutes = MeshBackupLogAlertMinutes,
        MeshBackupCopyAlertHours = MeshBackupCopyAlertHours,
        MeshBackupAlertRepeatHours = MeshBackupAlertRepeatHours,
        OrchestratorRemoteDataPath = string.IsNullOrWhiteSpace(OrchestratorRemoteDataPath) ? OrchestratorSettings.DefaultOrchestratorRemoteDataPath : OrchestratorRemoteDataPath,
        OrchestratorSqlConnectTimeoutSeconds = OrchestratorSqlConnectTimeoutSeconds,
        OrchestratorSqlRetries = OrchestratorSqlRetries,
        MeshNodeColours = MeshNodeColours ?? "",
        MeshDashboardReadSeconds = MeshDashboardReadSeconds,
        UsersCredentialReadSeconds = Math.Clamp(UsersCredentialReadSeconds, 5, 3600),
        MeshAgentPublishSeconds = MeshAgentPublishSeconds,
        MeshBuildReportSeconds = MeshBuildReportSeconds,
        MeshResourcePublishSeconds = MeshResourcePublishSeconds,
        MeshLanDiscovery = MeshLanDiscovery,
        MeshLanAnnounceSeconds = MeshLanAnnounceSeconds,
        MeshChannelWindowKb = MeshChannelWindowKb,
        MeshChannelMessageKb = MeshChannelMessageKb,
        MeshChannelOpenSeconds = MeshChannelOpenSeconds,
        MeshChannelsPerLink = MeshChannelsPerLink,
        MeshStoreAccess = Mesh.MeshHubOptions.NormalizeAccess(MeshStoreAccess) ?? Mesh.MeshHubOptions.Sql,
        MeshHubMachine = MeshHubMachine?.Trim() ?? "",
        MeshHubMaxRequestKb = MeshHubMaxRequestKb,
        MeshHubMaxBatchRows = MeshHubMaxBatchRows,
        MeshHubCallsPerMinute = MeshHubCallsPerMinute,
        MeshHubCallTimeoutSeconds = MeshHubCallTimeoutSeconds,
        MeshHubRequestKeepMinutes = MeshHubRequestKeepMinutes,
        MeshFileChunkKb = MeshFileChunkKb,
        MeshFileMaxMb = MeshFileMaxMb,
        MeshFileStallSeconds = MeshFileStallSeconds,
        MeshDeployMaxMb = MeshDeployMaxMb,
        MeshQuicPort = MeshQuicPort,
        MeshLinkIdleSeconds = MeshLinkIdleSeconds,
        MeshLinkKeepAliveSeconds = MeshLinkKeepAliveSeconds,
        MeshLinkHandshakeSeconds = MeshLinkHandshakeSeconds,
        MeshLinkRetryMinMs = MeshLinkRetryMinMs,
        MeshLinkRetryMaxSeconds = MeshLinkRetryMaxSeconds,
        MeshLinkDialRetryMinSeconds = MeshLinkDialRetryMinSeconds,
        MeshLinkDialRetryMaxMinutes = MeshLinkDialRetryMaxMinutes,
        MeshCloseRetiredKeys = MeshCloseRetiredKeys,
        MeshPunchTimeoutSeconds = MeshPunchTimeoutSeconds,
        MeshDirectRetrySeconds = MeshDirectRetrySeconds,
        MeshPunchPort = MeshPunchPort,
        MeshPunchProbeMs = MeshPunchProbeMs,
        MeshRendezvous = MeshRendezvous ?? "",
        MeshRendezvousPort = MeshRendezvousPort,
        MeshRendezvousRegisterSeconds = MeshRendezvousRegisterSeconds,
        MeshRendezvousAnswerSeconds = MeshRendezvousAnswerSeconds,
        MeshRendezvousReturnSeconds = MeshRendezvousReturnSeconds,
        MeshPlacementMinFreeRamGb = Math.Clamp(MeshPlacementMinFreeRamGb, 0, 1024),
        MeshPlacementMaxCpuPercent = Math.Clamp(MeshPlacementMaxCpuPercent, 10, 100),
        UiHostIdleExitMinutes = UiHostIdleExitMinutes,
        UiHostSliceCoalesceMs = Math.Clamp(UiHostSliceCoalesceMs, 0, 1000),
        ChatHostReconnectMinMs = Math.Clamp(ChatHostReconnectMinMs, 50, 60000),
        ChatHostReconnectMaxMs = Math.Clamp(ChatHostReconnectMaxMs, 100, 300000),
        ChatHostListPollSeconds = Math.Clamp(ChatHostListPollSeconds, 1, 600),
        StaleChatGraceSeconds = Math.Clamp(StaleChatGraceSeconds, 0, 86400),
        IdleChatCloseMinutes = Math.Clamp(IdleChatCloseMinutes, 0, OrchestratorSettings.MaxIdleChatCloseMinutes),
        ChatHostFlowReportMs = Math.Clamp(ChatHostFlowReportMs, 250, 60000),
        MeshMailRelaySeconds = MeshMailRelaySeconds,
        MeshMailWaitPollSeconds = MeshMailWaitPollSeconds,
        MeshMirrorStaleSeconds = MeshMirrorStaleSeconds,
        MeshSlowLinkWarnMs = MeshSlowLinkWarnMs,
        MeshSlowLinkSamples = MeshSlowLinkSamples,
        MeshSlowLinkSampleSeconds = MeshSlowLinkSampleSeconds,
        MeshPokeTimeoutSeconds = MeshPokeTimeoutSeconds,
        MeshPokeDebounceMs = MeshPokeDebounceMs,
        MeshUiOpsSeenDays = MeshUiOpsSeenDays,
        MeshUiTombstoneDays = MeshUiTombstoneDays,
        MeshUiPokeCoalesceMs = MeshUiPokeCoalesceMs,
        MeshUiOutboxBackoffMs = MeshUiOutboxBackoffMs,
        MeshUiOutboxBackoffMaxMs = MeshUiOutboxBackoffMaxMs,
        MeshUiPeerBatchRows = Math.Clamp(MeshUiPeerBatchRows, 1, 5000),
        MeshUiPeerSyncMs = Math.Clamp(MeshUiPeerSyncMs, 100, 60000),
        MeshUiReplicaSync = Mesh.Transport.ReplicaSyncChoice.Normalize(MeshUiReplicaSync) ?? Mesh.Transport.ReplicaSyncChoice.Default,
        MeshUiDigestFanout = Math.Clamp(MeshUiDigestFanout, 2, 256),
        MeshUiDigestLeafKeys = Math.Clamp(MeshUiDigestLeafKeys, 1, 5000),
        PromptQueueSettleSeconds = Math.Clamp(PromptQueueSettleSeconds, 1, 120),
        ForemanMode = Foreman.ForemanModes.Normalize(ForemanMode) ?? Foreman.ForemanModes.Default,
        ForemanIdleLimitSeconds = Math.Clamp(ForemanIdleLimitSeconds, 10, 3600),
        ForemanActAfterSeconds = Math.Clamp(ForemanActAfterSeconds, 1, 3600),
        ForemanTickSeconds = Math.Clamp(ForemanTickSeconds, 1, 300),
        ForemanStartsPerMinute = Math.Clamp(ForemanStartsPerMinute, 1, 60),
        ForemanCooldownSeconds = Math.Clamp(ForemanCooldownSeconds, 1, 86400),
        ForemanBackoffSeconds = Math.Clamp(ForemanBackoffSeconds, 1, 86400),
        ForemanBackoffMaxSeconds = Math.Clamp(ForemanBackoffMaxSeconds, 1, 604800),
        ForemanTypingQuietSeconds = Math.Clamp(ForemanTypingQuietSeconds, 0, 86400),
        ForemanWakeWaitSeconds = Math.Clamp(ForemanWakeWaitSeconds, 0, 86400),
        ForemanReviewHours = Math.Clamp(ForemanReviewHours, 1, 720),
        ForemanReviewMinMinutes = Math.Clamp(ForemanReviewMinMinutes, 1, 10080),
        ForemanReviewTimeoutSeconds = Math.Clamp(ForemanReviewTimeoutSeconds, 150, 3600),
        ForemanJudgeHours = Math.Clamp(ForemanJudgeHours, 1, 8760),
        ForemanCloseMax = Math.Clamp(ForemanCloseMax, 0, 1000),
        ForemanJudgeMax = Math.Clamp(ForemanJudgeMax, 1, 500),
        ForemanDoneQuietHours = Math.Clamp(ForemanDoneQuietHours, 0, 8760),
        ForemanStaleDays = Math.Clamp(ForemanStaleDays, 1, 3650),
        ForemanJudgeModel = (ForemanJudgeModel ?? "").Trim(),
        ForemanParkAfterMinutes = Math.Clamp(ForemanParkAfterMinutes, 0, 10080),
        PromptImageMaxKB = Math.Clamp(PromptImageMaxKB, 1, 51200),
        PromptImageChipTimeoutMs = Math.Clamp(PromptImageChipTimeoutMs, 250, 30000),
        PromptImageReplay = PromptImageReplay,
        CloneTimeoutSeconds = Math.Clamp(CloneTimeoutSeconds, 30, 7200),
        CliWindows = CliWindows,
        CliFlashMilliseconds = Math.Clamp(CliFlashMilliseconds, 0, 5000),
        CliFlashThickness = Math.Clamp(CliFlashThickness, 2, 40),
        CliFocusWarpPointer = CliFocusWarpPointer,
        MeshMirrorPeerTabs = MeshMirrorPeerTabs,
        MemberAutoUpdate = MemberAutoUpdate,
        MeshMirrorRetrySeconds = MeshMirrorRetrySeconds,
        PresenceIdleMinutes = PresenceIdleMinutes,
        PresenceExpirySeconds = PresenceExpirySeconds,
        MirrorPendingInputMaxBytes = MirrorPendingInputMaxBytes,
        PeerTermConnectTimeoutSeconds = PeerTermConnectTimeoutSeconds,
        PeerTermReattachSeconds = PeerTermReattachSeconds,
        PeerAttachReattachMaxSeconds = PeerAttachReattachMaxSeconds,
        PeerAttachGiveUpMinutes = PeerAttachGiveUpMinutes,
        PeerAttachGoneTries = PeerAttachGoneTries,
        PeerAttachGoneWaitMilliseconds = PeerAttachGoneWaitMilliseconds,
        PeerCliTries = PeerCliTries,
        PeerCliRetryMilliseconds = PeerCliRetryMilliseconds,
        ContextCyclePercent = ContextCyclePercent,
        OrphanRedispatches = OrphanRedispatches,
        OrphanQuietMinutes = OrphanQuietMinutes,
        InboxAlerts = InboxAlerts,
        NagAlerts = NagAlerts,
        OwnerQuietHours = [.. OwnerQuietHours ?? []],
        OwnerDedupeMinutes = Math.Max(0, OwnerDedupeMinutes),
        OwnerDigestLines = Math.Max(1, OwnerDigestLines),
        EditClaims = string.IsNullOrWhiteSpace(EditClaims) ? s.EditClaims : EditClaims,
        EditClaimMinutes = EditClaimMinutes,
        AutoLogin = AutoLogin,
        RebalanceLogins = RebalanceLogins,
        AllocateSettleMinutes = AllocateSettleMinutes,
        AllocateCooldownMinutes = AllocateCooldownMinutes,
        AllocateClaimIdleMinutes = AllocateClaimIdleMinutes,
        RebalanceCoolDownMinutes = RebalanceCoolDownMinutes,
        RebalanceMinGainPercent = RebalanceMinGainPercent,
        FailoverConfirmMinutes = FailoverConfirmMinutes,
        FailoverIdleConfirmMinutes = FailoverIdleConfirmMinutes,
        FailoverGoneMinutes = FailoverGoneMinutes,
        FailoverBackRetryMinutes = FailoverBackRetryMinutes,
        ReviewDiffLines = ReviewDiffLines,
        ReviewDiffMaxChars = ReviewDiffMaxChars,
        ReviewTimeoutMinutes = ReviewTimeoutMinutes,
        CrossReviewOnClose = CrossReviewOnClose,
        CoolOffMinClis = CoolOffMinClis,
        ScreenUsageTailChars = ScreenUsageTailChars,
        BudgetTurnCap = BudgetTurnCap,
        TicketCostsKeepDays = TicketCostsKeepDays,
        WeeklyAllowanceKeepLog = WeeklyAllowanceKeepLog,
        LoginLockKeepLog = LoginLockKeepLog,
        LimitCalibrationRecentHits = LimitCalibrationRecentHits,
        WatchdogRecentMinutes = WatchdogRecentMinutes,
        TranscriptHotMinutes = TranscriptHotMinutes,
        TranscriptFullCheckMinutes = TranscriptFullCheckMinutes,
        ContextLoadCacheMilliseconds = ContextLoadCacheMilliseconds,
        ArrangeHoldMaxSnaps = ArrangeHoldMaxSnaps,
        ArrangeMinWidth = ArrangeMinWidth,
        ArrangeMinHeight = ArrangeMinHeight,
        LoopDetectorWindow = LoopDetectorWindow,
        LoopDetectorThreshold = LoopDetectorThreshold,
        ReminderLateMinutes = ReminderLateMinutes,
        ReminderAfterTimeoutMinutes = ReminderAfterTimeoutMinutes,
        ReminderKeepSentDays = ReminderKeepSentDays,
        ApiSpendRateWindowHours = ApiSpendRateWindowHours,
        ApiSpendKeepDays = ApiSpendKeepDays,
        BillingSwitchRetryMinutes = BillingSwitchRetryMinutes,
        StatusHeartbeatSeconds = StatusHeartbeatSeconds,
        StatusSilentSeconds = StatusSilentSeconds,
        StatusReconnectMaxSeconds = StatusReconnectMaxSeconds,
        MailStaleMinutes = MailStaleMinutes,
        MailEverySeconds = MailEverySeconds,
        ConventionAuditMinRepos = ConventionAuditMinRepos,
        ConventionAuditMissingThreshold = ConventionAuditMissingThreshold,
        TicketActivityFeedBatch = TicketActivityFeedBatch,
        ClosedTicketMaxHistoryReads = ClosedTicketMaxHistoryReads,
        OrphanWatchMaxPaths = OrphanWatchMaxPaths,
        MainTestsMaxIncomplete = MainTestsMaxIncomplete,
        BranchTestMaxNamedFailures = BranchTestMaxNamedFailures,
        TicketCostsMinBasis = TicketCostsMinBasis,
        WorkUnitsMinSuggestBasis = WorkUnitsMinSuggestBasis,
        MilestoneForecastSlipMargin = MilestoneForecastSlipMargin,
        MilestoneForecastWindowDays = MilestoneForecastWindowDays,
        UnderTargetPercent = UnderTargetPercent,
        PacerStepSeconds = PacerStepSeconds,
        WeeklyMinWeekRise = WeeklyMinWeekRise,
        ReportedMinPercent = ReportedMinPercent,
        ReportedMinDeltaPercent = ReportedMinDeltaPercent,
        PaceLedgerMinGapPercent = PaceLedgerMinGapPercent,
        PaceLedgerTargetPercent = PaceLedgerTargetPercent,
        PaceLedgerOkPercent = PaceLedgerOkPercent,
        RoadmapClosedEpicDays = RoadmapClosedEpicDays,
        RoadmapWorkingCredit = RoadmapWorkingCredit,
        RiskyFiles = [.. RiskyFiles ?? []],
        NotifyUrl = string.IsNullOrWhiteSpace(NotifyUrl) ? null : NotifyUrl,
        DiskWarnGb = DiskWarnGb,
        DiskCriticalGb = DiskCriticalGb,
        DiskCleanupGb = DiskCleanupGb,
        DiskHoldGb = DiskHoldGb,
        DiskHoldResumeMarginGb = DiskHoldResumeMarginGb,
        TempRetentionHours = TempRetentionHours,
        ScratchLeaseHours = ScratchLeaseHours,
        LedgerSweepDryRun = LedgerSweepDryRun,
        LedgerSweepQuietMinutes = LedgerSweepQuietMinutes,
        LedgerSweepLeftoverHours = LedgerSweepLeftoverHours,
        LedgerSweepBuildOutputHours = LedgerSweepBuildOutputHours,
        LedgerSweepHistoryDays = LedgerSweepHistoryDays,
        DaemonRestartSeconds = DaemonRestartSeconds,
        DaemonRestartMaxSeconds = DaemonRestartMaxSeconds,
        DaemonAskWaitSeconds = DaemonAskWaitSeconds,
        DaemonWatchSeconds = DaemonWatchSeconds,
        DbBusyRetries = DbBusyRetries,
        ReapEverySeconds = ReapEverySeconds,
        ReapMaxHandles = ReapMaxHandles,
        ReapSearchMaxMinutes = ReapSearchMaxMinutes,
        TermHostCleanupMinutes = TermHostCleanupMinutes,
        TermHostCleanupRetryMinutes = TermHostCleanupRetryMinutes,
        CliMarksPruneHours = CliMarksPruneHours,
        SessionTempPruneMinutes = SessionTempPruneMinutes,
        LivenessScanCacheSeconds = LivenessScanCacheSeconds,
        MoveTimeoutMinutes = MoveTimeoutMinutes,
        MoveGoneAfterMinutes = MoveGoneAfterMinutes,
        TeamWallRefreshSeconds = TeamWallRefreshSeconds,
        LimitWakeGraceMinutes = LimitWakeGraceMinutes,
        LimitWakeForgetHours = LimitWakeForgetHours,
        LimitResumeDelayMinutes = LimitResumeDelayMinutes,
        LimitResetDriftMinutes = LimitResetDriftMinutes,
        ResumeAfterStopDelaySeconds = ResumeAfterStopDelaySeconds,
        ParkWakeGraceMinutes = ParkWakeGraceMinutes,
        ParkCronLifeDays = ParkCronLifeDays,
        ParkUnknownWakeLifeHours = ParkUnknownWakeLifeHours,
        MirrorSeconds = MirrorSeconds,
        SqliteRetireSeconds = SqliteRetireSeconds,
        TicketsDbSyncMinutes = TicketsDbSyncMinutes,
        OrchestratorDbSyncMinutes = OrchestratorDbSyncMinutes,
        MemorySampleSeconds = MemorySampleSeconds,
        MemorySettleSeconds = MemorySettleSeconds,
        MachineCareSeconds = MachineCareSeconds,
        MachineCareStaleSeconds = MachineCareStaleSeconds,
        MachineCareStuckMinutes = MachineCareStuckMinutes,
        HealthSampleSeconds = HealthSampleSeconds,
        FlowSampleMs = Math.Clamp(FlowSampleMs, 100, 60000),
        FlowHistoryMinutes = Math.Clamp(FlowHistoryMinutes, 1, 1440),
        FlowStallDegradedSeconds = Math.Clamp(FlowStallDegradedSeconds, 1, 3600),
        FlowStallUnhealthySeconds = Math.Clamp(FlowStallUnhealthySeconds, 1, 3600),
        FlowChatSilentDegradedMinutes = Math.Clamp(FlowChatSilentDegradedMinutes, 1, 1440),
        FlowChatSilentUnhealthyMinutes = Math.Clamp(FlowChatSilentUnhealthyMinutes, 1, 1440),
        FlowLoginMarginPercent = Math.Clamp(FlowLoginMarginPercent, 0, 50),
        FlowHostRestartSeconds = Math.Clamp(FlowHostRestartSeconds, 0, 3600),
        FlowNoticeAfterSeconds = Math.Clamp(FlowNoticeAfterSeconds, 0, 3600),
        ChatHostRestartSeconds = Math.Clamp(ChatHostRestartSeconds, 5, 3600),
        ChatHostRestartMaxSeconds = Math.Clamp(ChatHostRestartMaxSeconds, 30, 86400),
        WallReadsPerSecond = Math.Clamp(WallReadsPerSecond, 1, 20),
        LeakGrowthMbPerDay = LeakGrowthMbPerDay,
        LeakGrowthHandlesPerDay = LeakGrowthHandlesPerDay,
        PagefileCheckHours = PagefileCheckHours,
        HealthRamDegradedGb = HealthRamDegradedGb,
        HealthRamUnhealthyGb = HealthRamUnhealthyGb,
        HealthCommitDegradedPercent = HealthCommitDegradedPercent,
        HealthCommitUnhealthyPercent = HealthCommitUnhealthyPercent,
        HealthDiskFreeDegradedGb = HealthDiskFreeDegradedGb,
        HealthDiskFreeUnhealthyGb = HealthDiskFreeUnhealthyGb,
        HealthLinkLatencyDegradedMs = HealthLinkLatencyDegradedMs,
        HealthLinkLatencyUnhealthyMs = HealthLinkLatencyUnhealthyMs,
        HealthLearn = HealthLearn,
        HealthLearnMinSamples = HealthLearnMinSamples,
        HealthLearnMarginPercent = HealthLearnMarginPercent,
        HealthRamLearnFloorGb = HealthRamLearnFloorGb,
        HealthCommitLearnCeilingPercent = HealthCommitLearnCeilingPercent,
        HealthDiskFreeLearnFloorGb = HealthDiskFreeLearnFloorGb,
        HealthLinkLatencyLearnCeilingMs = HealthLinkLatencyLearnCeilingMs,
        HealthProbeMachineSeconds = HealthProbeMachineSeconds,
        HealthProbeLinksSeconds = HealthProbeLinksSeconds,
        HealthAlerts = HealthAlerts,
        HealthFailureThreshold = HealthFailureThreshold,
        HealthSuccessThreshold = HealthSuccessThreshold,
        HealthLearnPercentile = HealthLearnPercentile,
        HealthLearnChangesKept = HealthLearnChangesKept,
        HealthTickDegradedSeconds = HealthTickDegradedSeconds,
        HealthTickUnhealthySeconds = HealthTickUnhealthySeconds,
        LogPruneMinutes = LogPruneMinutes,
        DiskCleanupEveryMinutes = DiskCleanupEveryMinutes,
        GitHubIntakeMinutes = GitHubIntakeMinutes,
        SideBarPollSeconds = SideBarPollSeconds,
        SideBarPollPriority = SideBarPollPriority,
        SideBarPushGatherMs = SideBarPushGatherMs,
        DashboardPollSeconds = DashboardPollSeconds,
        DashboardHiddenPollSeconds = DashboardHiddenPollSeconds,
        DashboardHiddenHolderPollSeconds = DashboardHiddenHolderPollSeconds,
        TermResyncSeconds = TermResyncSeconds,
        LauncherRespawnSeconds = LauncherRespawnSeconds,
        ElevatedTermWaitSeconds = ElevatedTermWaitSeconds,
        EngineCliStartWaitSeconds = EngineCliStartWaitSeconds,
        EngineCliListWaitSeconds = EngineCliListWaitSeconds,
        SignInWaitMinutes = SignInWaitMinutes,
        SignInPollSeconds = SignInPollSeconds,
        MeterStatesSeconds = MeterStatesSeconds,
        BusyCountRefreshSeconds = BusyCountRefreshSeconds,
        UiStallLogMs = UiStallLogMs,
        UiApplySliceMs = Math.Clamp(UiApplySliceMs, 1, 1000),
        MaxToasts = Math.Clamp(MaxToasts, 1, 100),
        MaxNotices = Math.Clamp(MaxNotices, 1, 1000),
        TestTermHostSweepMinutes = TestTermHostSweepMinutes,
        OrgReachSpacingMinutes = OrgReachSpacingMinutes,
        AssignedDispatchEnabled = AssignedDispatchEnabled,
        AssignedDispatchMaxPerLogin = AssignedDispatchMaxPerLogin,
        AssignedDispatchCheckSeconds = AssignedDispatchCheckSeconds,
        FeatureGateCheckSeconds = FeatureGateCheckSeconds,
        FeatureGateTimeoutMinutes = FeatureGateTimeoutMinutes,
        GateStepWaitSeconds = GateStepWaitSeconds,
        GateHungMinutes = GateHungMinutes,
        ApiCostReadMinutes = ApiCostReadMinutes,
        TeamCreditStandardSeatUsd = TeamCreditStandardSeatUsd,
        TeamCreditPremiumSeatUsd = TeamCreditPremiumSeatUsd,
        TeamCreditCapUsd = TeamCreditCapUsd,
        TeamCreditDepositDay = TeamCreditDepositDay,
        UsageCreditsUsd = UsageCreditsUsd,
        UsageCreditsExpires = UsageCreditsExpires,
        UtilizationMinSpacingSeconds = UtilizationMinSpacingSeconds,
        SnapshotPartKeepSeconds = SnapshotPartKeepSeconds,
        SyncTimeoutSeconds = SyncTimeoutSeconds,
        RefreshMinGapSeconds = RefreshMinGapSeconds,
        RemoteBranchBuilds = RemoteBranchBuilds,
        BranchBuildsMaxRunning = BranchBuildsMaxRunning,
        BranchBuildsTimeoutMinutes = BranchBuildsTimeoutMinutes,
        BranchBuildsCheckSeconds = BranchBuildsCheckSeconds,
        BranchQueueFetchMinutes = BranchQueueFetchMinutes,
        MemberConnectedMinutes = MemberConnectedMinutes,
        HubMemberSessions = HubMemberSessions,
        HubTrustedOrg = HubTrustedOrg,
        HubMemberWindowsUsers = HubMemberWindowsUsers,
        HubConsentSeconds = HubConsentSeconds,
        HubMemberStartWaitSeconds = HubMemberStartWaitSeconds,
        HubConsentPollSeconds = HubConsentPollSeconds,
        TabBlinkMinSpacingMs = TabBlinkMinSpacingMs,
        ProjectsRefreshMinutes = ProjectsRefreshMinutes,
        ProjectChangesRefreshSeconds = ProjectChangesRefreshSeconds,
        ClosedTicketsReadSeconds = ClosedTicketsReadSeconds,
        ClosedTicketsReadLiveMinutes = ClosedTicketsReadLiveMinutes,
        MemoryGuard = MemoryGuard,
        HeavyProcessLimit = HeavyProcessLimit,
        HeavyProcessPatterns = HeavyProcessPatterns ?? "",
        HeavyProcessGraceSeconds = HeavyProcessGraceSeconds,
        HeavyProcessUnknownMaxSeconds = HeavyProcessUnknownMaxSeconds,
        HeavyProcessSlackSeconds = HeavyProcessSlackSeconds,
        MemoryGuardStartPercent = MemoryGuardStartPercent,
        MemoryReservePercent = MemoryReservePercent,
        MemoryReserveResumePercent = MemoryReserveResumePercent,
        MemoryTightGb = MemoryTightGb,
        MemoryCriticalGb = MemoryCriticalGb,
        MemoryEmergencyGb = MemoryEmergencyGb,
        MemoryPerSubagentGb = MemoryPerSubagentGb,
        MemoryTightCommitPercent = MemoryTightCommitPercent,
        MemoryCriticalCommitPercent = MemoryCriticalCommitPercent,
        MemoryEmergencyCommitPercent = MemoryEmergencyCommitPercent,
        MemoryResumeMarginGb = MemoryResumeMarginGb,
        MemoryResumeMarginCommit = MemoryResumeMarginCommit,
        AdmissionCommitTightPercent = AdmissionCommitTightPercent,
        AdmissionCommitCriticalPercent = AdmissionCommitCriticalPercent,
        AdmissionCommitEmergencyPercent = AdmissionCommitEmergencyPercent,
        AdmissionHandleTightCount = AdmissionHandleTightCount,
        AdmissionHandleCriticalCount = AdmissionHandleCriticalCount,
        AdmissionHandleEmergencyCount = AdmissionHandleEmergencyCount,
        AdmissionResumeMarginHandles = AdmissionResumeMarginHandles,
        AdmissionPerSubagentCommitGb = AdmissionPerSubagentCommitGb,
        AdmissionPerSubagentHandles = AdmissionPerSubagentHandles,
        AgentCostLearn = AgentCostLearn,
        AgentCostLearnWeight = AgentCostLearnWeight,
        MemoryPerSubagentMinGb = MemoryPerSubagentMinGb,
        MemoryPerSubagentMaxGb = MemoryPerSubagentMaxGb,
        AdmissionPerSubagentCommitMinGb = AdmissionPerSubagentCommitMinGb,
        AdmissionPerSubagentCommitMaxGb = AdmissionPerSubagentCommitMaxGb,
        AdmissionPerSubagentHandlesMin = AdmissionPerSubagentHandlesMin,
        AdmissionPerSubagentHandlesMax = AdmissionPerSubagentHandlesMax,
        SqlServerMaxMemoryMb = SqlServerMaxMemoryMb,
        AuditEveryHours = AuditEveryHours,
        GroomAfterDays = GroomAfterDays,
        LogKeepDays = LogKeepDays,
        LogPruneBatchRows = LogPruneBatchRows,
        LogPruneMaxSeconds = LogPruneMaxSeconds,
        LogBusyTimeoutMs = LogBusyTimeoutMs,
        LogWalLimitMb = LogWalLimitMb,
        LogMoveKeepDays = LogMoveKeepDays,
        LogQueueMaxEvents = LogQueueMaxEvents,
        LogExitWaitMs = LogExitWaitMs,
        LogFloodBurst = LogFloodBurst,
        LogFloodSeconds = LogFloodSeconds,
        LogFloodKeys = LogFloodKeys,
        TermLogKeepDays = TermLogKeepDays,
        DiskCleanupLogMaxKb = DiskCleanupLogMaxKb,
        DiskCleanupLogKeep = DiskCleanupLogKeep,
        DbMaintenanceHours = DbMaintenanceHours,
        DbEventKeepDays = DbEventKeepDays,
        DbHistoryKeepDays = DbHistoryKeepDays,
        DbVacuumMinFreePercent = DbVacuumMinFreePercent,
        TranscriptKeepDays = TranscriptKeepDays,
        StopHookBudgetSeconds = StopHookBudgetSeconds,
        MaxHoldSeconds = MaxHoldSeconds,
        StatusLineRefreshSeconds = StatusLineRefreshSeconds,
        StopLatchFallbackSeconds = StopLatchFallbackSeconds,
        StaleStopLatchSeconds = StaleStopLatchSeconds,
        GrantReadSeconds = GrantReadSeconds,
        SlotLifeSeconds = SlotLifeSeconds,
        WantLifeSeconds = WantLifeSeconds,
        FallbackViewerCheckSeconds = FallbackViewerCheckSeconds,
        FallbackViewerUpBackstopSeconds = FallbackViewerUpBackstopSeconds,
        FallbackViewerLaunchGraceSeconds = FallbackViewerLaunchGraceSeconds,
        FallbackViewerMaxCrashes = FallbackViewerMaxCrashes,
        FallbackViewerMaxCrashDelaySeconds = FallbackViewerMaxCrashDelaySeconds,
        FallbackViewerStableRunSeconds = FallbackViewerStableRunSeconds,
        AnsweredQuestionKeepDays = AnsweredQuestionKeepDays,
        TermSendKeysTimeoutSeconds = TermSendKeysTimeoutSeconds,
        TermSendKeysTrailingFrameMs = TermSendKeysTrailingFrameMs,
        TermSessionStillUpSeconds = TermSessionStillUpSeconds,
        TermSessionPollSeconds = TermSessionPollSeconds,
        TermLauncherRegisterWaitSeconds = TermLauncherRegisterWaitSeconds,
        GatewayListSeconds = GatewayListSeconds,
        GatewayConnectSeconds = GatewayConnectSeconds,
        GatewayMintMinutes = GatewayMintMinutes,
        GatewayTicketsMinutes = GatewayTicketsMinutes,
        GatewayFirstRetryMinutes = GatewayFirstRetryMinutes,
        GatewayMaxRetryMinutes = GatewayMaxRetryMinutes,
        GatewayHealthyMinutes = GatewayHealthyMinutes,
        BackgroundJobStartedBeforeSeconds = BackgroundJobStartedBeforeSeconds,
        BackgroundJobStartedAfterSeconds = BackgroundJobStartedAfterSeconds,
        BackgroundJobMarkLifeHours = BackgroundJobMarkLifeHours,
        SubagentMarkLifeHours = SubagentMarkLifeHours,
        SubagentIdleLifeMinutes = SubagentIdleLifeMinutes,
        TermGrantDefaultInteractMinutes = TermGrantDefaultInteractMinutes,
        TermGrantMaxForDays = TermGrantMaxForDays,
        ProjectCommitGitSeconds = ProjectCommitGitSeconds,
        MachineSetupGitSeconds = MachineSetupGitSeconds,
        MachineSetupDbBackMinutes = MachineSetupDbBackMinutes,
        MachineSetupDbSyncMinutes = MachineSetupDbSyncMinutes,
        MachineSetupNetshSeconds = MachineSetupNetshSeconds,
        SqlFreshnessWingetSeconds = SqlFreshnessWingetSeconds,
        SqlFreshnessGitSeconds = SqlFreshnessGitSeconds,
        GitHubIntake = GitHubIntake,
        SqlFreshnessCheck = SqlFreshnessCheck,
        SqlFreshnessCheckAt = string.IsNullOrWhiteSpace(SqlFreshnessCheckAt) ? OrchestratorSettings.DefaultSqlFreshnessCheckAt : SqlFreshnessCheckAt.Trim(),
        Theme = string.IsNullOrWhiteSpace(Theme) ? null : Theme,
        Font = string.IsNullOrWhiteSpace(Font) ? OrchestratorSettings.DefaultFont : Font,
        SymbolTabLabels = SymbolTabLabels,
        ShowCliWindows = ShowCliWindows,
        TreeMenuLayout = TreeMenuLayout,
        SidebarPanelOrder = [.. SidebarPanelOrder ?? []],
        SidebarCollapsedPanels = [.. SidebarCollapsedPanels ?? []],
        TabBlinkTokens = TabBlinkTokens,
        UnitTokenBudget = UnitTokenBudget,
        FirstLoadWaitSeconds = FirstLoadWaitSeconds,
        ExcludeLauncherFromTeamWall = ExcludeLauncherFromTeamWall,
        AutoOpenGeneralPrompts = AutoOpenGeneralPrompts,
        ConfirmCliClose = ConfirmCliClose,
        UiAutomation = UiAutomation,
        Timelapse = Timelapse,
        TimelapseFps = TimelapseFps,
        MirrorFontMinPt = Math.Clamp(MirrorFontMinPt, 3, 72),
        MirrorFontMaxPt = Math.Clamp(MirrorFontMaxPt, 3, 72),
        TimelapseIntervalMinutes = TimelapseIntervalMinutes,
        RenderRestartMax = RenderRestartMax,
        RenderRestartWindowMinutes = RenderRestartWindowMinutes,
        RenderRestartCommitWaitSeconds = RenderRestartCommitWaitSeconds,
        EndedTabMinutes = EndedTabMinutes,
        HiddenRendererMinutes = HiddenRendererMinutes,
        ParkIdleCliMinutes = ParkIdleCliMinutes,
        ArchiveIdleChatHours = ArchiveIdleChatHours,
        AutoTabNameMinutes = AutoTabNameMinutes,
        AutoTabNameMaxChars = AutoTabNameMaxChars,
        CliTooltipDelayMs = CliTooltipDelayMs,
        LoginTreeGutterPx = LoginTreeGutterPx,
        TicketFeedPollSeconds = TicketFeedPollSeconds,
        PlansFolder = string.IsNullOrWhiteSpace(PlansFolder) ? s.PlansFolder : PlansFolder,
        PlanSummaryMaxChars = PlanSummaryMaxChars,
        PlanHeadKb = PlanHeadKb,
        TestTermHostMaxMinutes = TestTermHostMaxMinutes,
        PresumeBusyConfirmSeconds = PresumeBusyConfirmSeconds,
        PresumeBusyMaxSeconds = PresumeBusyMaxSeconds,
        ActivityStaleMinutes = ActivityStaleMinutes,
        ActivityCoalesceSeconds = ActivityCoalesceSeconds,
        ActivityRescanSeconds = ActivityRescanSeconds,
        ActivityEndedMinutes = ActivityEndedMinutes,
        MainTestsEnabled = MainTestsEnabled,
        MainTestsLockRetries = MainTestsLockRetries,
        MainTestsLockRetrySeconds = MainTestsLockRetrySeconds,
        MainTestsTimeoutMinutes = MainTestsTimeoutMinutes,
        MainTestsMemoryCeilingGb = MainTestsMemoryCeilingGb,
        MainTestsMemorySampleSeconds = MainTestsMemorySampleSeconds,
        MainBisectMaxSteps = MainBisectMaxSteps,
        MainBisectTimeoutMinutes = MainBisectTimeoutMinutes,
        BranchTestsMemoryWaitMinutes = BranchTestsMemoryWaitMinutes,
        BranchTestsDiskWaitMinutes = BranchTestsDiskWaitMinutes,
        EndedLauncherTabMinutes = EndedLauncherTabMinutes,
        WorktreeRoot = string.IsNullOrWhiteSpace(WorktreeRoot) ? s.WorktreeRoot : WorktreeRoot,
        TempRoot = string.IsNullOrWhiteSpace(TempRoot) ? s.TempRoot : TempRoot,
        LauncherExe = string.IsNullOrWhiteSpace(LauncherExe) ? OrchestratorSettings.DefaultLauncherExe : LauncherExe.Trim(),
        ClaudeExe = (ClaudeExe ?? "").Trim(),
        MemberUntil = MemberUntil ?? "",
        Gateway = (Gateway ?? new()).ApplyTo(s.Gateway ?? new GatewaySettings()),
    };

    // ── Global default, app override (M.VALT-T77, M.ORCH-T1328) ───────────

    /// <summary>The alert-recipient override that texts nobody (blank follows Vault Global instead).</summary>
    public const string NoAlerts = "none";

    /// <summary><paramref name="s"/> with its alert recipient overridden by <paramref name="vaultValue"/> as Vault.Desktop would set
    /// it: blank follows <paramref name="global"/>'s alert recipient (else <see cref="OrchestratorSettings.DefaultPsstAlertTo"/>),
    /// <see cref="NoAlerts"/> (or "off") texts nobody, anything else is the recipient. <see cref="OrchestratorSettings.PsstAlertTo"/>
    /// gets the resolved recipient (what the daemon and the hooks' row use) and the override is kept beside it.</summary>
    public static OrchestratorSettings WithPsstAlertTo(OrchestratorSettings s, string? vaultValue, MindAtticGlobalSettings? global)
    {
        var value = vaultValue ?? "";
        var resolved = IsNoAlerts(value) ? ""
            : MindAtticGlobalSettings.Resolve(value, global, g => g.AlertRecipient) ?? OrchestratorSettings.DefaultPsstAlertTo;
        // Kept only when the resolved value alone wouldn't say it (e.g. blank while Global names someone else), so a value set
        // straight on PsstAlertTo, and every row from before, still reads as its own override.
        return s with { PsstAlertTo = resolved, PsstAlertToOverride = AlertOverrideFromResolved(resolved) == value ? null : value };
    }

    /// <summary><paramref name="s"/> with its workspace root overridden by <paramref name="vaultValue"/>: blank follows
    /// <paramref name="global"/>'s workspace root (else null, MindAttic.Tickets's default). <see cref="OrchestratorSettings.WorkspaceRoot"/>
    /// gets the resolved folder and the override is kept beside it.</summary>
    public static OrchestratorSettings WithWorkspaceRoot(OrchestratorSettings s, string? vaultValue, MindAtticGlobalSettings? global)
    {
        var value = string.IsNullOrWhiteSpace(vaultValue) ? null : vaultValue;
        var resolved = MindAtticGlobalSettings.Resolve(value, global, g => g.WorkspaceRoot);
        return s with { WorkspaceRoot = resolved, WorkspaceRootOverride = WorkspaceOverrideFromResolved(resolved) == value ? null : value ?? "" };
    }

    /// <summary>The orchestrator's own alert-recipient override in <paramref name="s"/>: blank follows Vault Global.</summary>
    public static string AlertOverrideOf(OrchestratorSettings s) => s.PsstAlertToOverride ?? AlertOverrideFromResolved(s.PsstAlertTo);

    /// <summary>The orchestrator's own workspace-root override in <paramref name="s"/>: null follows Vault Global.</summary>
    public static string? WorkspaceOverrideOf(OrchestratorSettings s) =>
        s.WorkspaceRootOverride is { } o ? (string.IsNullOrWhiteSpace(o) ? null : o) : WorkspaceOverrideFromResolved(s.WorkspaceRoot);

    /// <summary>Where a resolved value came from, for the CLI: the orchestrator's own override, Vault Global, or the default.</summary>
    public static string SourceOf(string? appOverride, string? globalValue) =>
        !string.IsNullOrWhiteSpace(appOverride) ? "the Orchestrator's own override in Vault"
        : !string.IsNullOrWhiteSpace(globalValue) ? "Vault Global" : "the default";

    private static bool IsNoAlerts(string value) =>
        value.Trim().Equals(NoAlerts, StringComparison.OrdinalIgnoreCase) || value.Trim().Equals("off", StringComparison.OrdinalIgnoreCase);

    // A resolved value read as an override (a row from before, a value set straight on the setting): nobody is "none", the
    // default recipient is "follow Global" (whose own fallback is that default), anything else overrides.
    private static string AlertOverrideFromResolved(string? to) =>
        to is null ? ""
        : string.IsNullOrWhiteSpace(to) ? NoAlerts
        : to.Trim().Equals(OrchestratorSettings.DefaultPsstAlertTo, StringComparison.OrdinalIgnoreCase) ? ""
        : to;

    private static string? WorkspaceOverrideFromResolved(string? root) => string.IsNullOrWhiteSpace(root) ? null : root;

    /// <summary>JSON exactly as the Vault store writes it (indented, camelCase): what's compared and merged.</summary>
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>These settings as JSON shaped by <see cref="JsonOptions"/>.</summary>
    public JsonObject ToJson() => (JsonObject)JsonSerializer.SerializeToNode(this, JsonOptions)!;

    /// <summary>The settings <paramref name="node"/> holds; the defaults when it holds null.</summary>
    public static OrchestratorVaultSettings FromJson(JsonNode node) => node.Deserialize<OrchestratorVaultSettings>(JsonOptions) ?? new();

    /// <summary>True when both hold the same values.</summary>
    public bool SameAs(OrchestratorVaultSettings other) => JsonNode.DeepEquals(ToJson(), other.ToJson());

    /// <summary>
    /// A three-way merge, field by field: <paramref name="vault"/>'s value, except where the database row changed a field since
    /// the last time the two were synced (<paramref name="row"/> differs from <paramref name="synced"/>) and the Vault didn't
    /// (<paramref name="vault"/> still equals it). That is how a write the orchestrator made without going through the Vault (a
    /// copy from before LAMP still running while the new one starts, a hand edit of the row) still lands, while an edit made in
    /// Vault.Desktop always wins over the stale row. Nested objects merge per field; lists and values are one field each.
    /// </summary>
    public static JsonObject Merge(JsonObject? synced, JsonObject row, JsonObject vault)
    {
        if (synced is null) return (JsonObject)vault.DeepClone();
        var merged = new JsonObject();
        foreach (var (name, vaultValue) in vault)
        {
            var rowValue = row[name];
            var syncedValue = synced[name];
            if (vaultValue is JsonObject v && rowValue is JsonObject r)
            {
                merged[name] = Merge(syncedValue as JsonObject ?? (JsonObject)v.DeepClone(), r, v);
                continue;
            }
            var rowChanged = !JsonNode.DeepEquals(rowValue, syncedValue) && row.ContainsKey(name);
            var vaultChanged = !JsonNode.DeepEquals(vaultValue, syncedValue);
            merged[name] = (rowChanged && !vaultChanged ? rowValue : vaultValue)?.DeepClone();
        }
        return merged;
    }

    /// <summary>What the dashboard's cog calls: MindAttic.Vault.Desktop at the Orchestrator tab, optionally scrolled to one setting
    /// (its full name, e.g. <c>MindAttic:Settings:Orchestrator:maxConcurrentSessions</c>). False when Vault.Desktop isn't installed
    /// and isn't running.</summary>
    public static bool OpenInVault(string? setting = null) => VaultSettings.Open(AppId, setting);
}

/// <summary>The team gateway's settings (M.ORCH-T933) in the Vault: everything but its teammates' list, which holds sealed tokens.</summary>
public sealed class OrchestratorGatewayVaultSettings
{
    /// <summary>Whether the daemon starts the team gateway and keeps it running; off by default.</summary>
    [Setting("Enabled", Group = "Gateway", Order = 1, Help = "Off by default. On, the daemon starts the gateway and keeps it running.")]
    public bool Enabled { get; set; }

    /// <summary>127.0.0.1 exposes nothing; a Tailscale or VPN address (or 0.0.0.0) lets teammates in.</summary>
    [Setting("Listen on", Group = "Gateway", Order = 2,
        Help = "127.0.0.1 exposes nothing; a Tailscale or VPN address (or 0.0.0.0) lets teammates in.")]
    public string Bind { get; set; } = "127.0.0.1";

    /// <summary>Which overlays this node runs on (M.ORCH-T3388); per node, like the rest of these.</summary>
    [Setting("Mesh overlay", Group = "Gateway", Order = 2,
        Help = "Which private network this machine meets the mesh on: tailscale (the default), mindattic-mesh, or both while the two run side by side. orchestrator mesh serve binds the gateway on each one's address.")]
    [SettingChoices(Term.MeshOverlayChoice.Tailscale, Term.MeshOverlayChoice.MindAtticMesh, Term.MeshOverlayChoice.Both)]
    public string MeshOverlay { get; set; } = Term.MeshOverlayChoice.Default;

    /// <summary>How this node reaches its peers, <c>mesh.transport</c> (M.ORCH-T3706); per node, like the rest of these.</summary>
    [Setting("Mesh transport", Group = "Gateway", Order = 2,
        Help = "How this machine reaches the other machines of the mesh: tailscale (the default), mindattic (the MindAttic mesh transport), or both, which tries the MindAttic transport first and falls back to Tailscale.")]
    [SettingChoices(Term.MeshTransportChoice.Tailscale, Term.MeshTransportChoice.MindAttic, Term.MeshTransportChoice.Both)]
    public string MeshTransport { get; set; } = Term.MeshTransportChoice.Default;

    /// <summary>Whether this node forbids Tailscale (M.ORCH-T4439); per node, like the rest of these.</summary>
    [Setting("Forbid Tailscale", Group = "Gateway", Order = 2,
        Help = "Off by default. On, this machine is to use no Tailscale address or name (100.64.0.0/10, fd7a:115c:a1e0::/48, *.ts.net) for the mesh; the gateway is told so when it starts.")]
    public bool MeshForbidTailscale { get; set; }

    /// <summary>The db tunnel's loopback port here (M.ORCH-T4512); per node, like the rest of these.</summary>
    [Setting("DB tunnel port", Group = "Gateway", Order = 2,
        Help = "The port on 127.0.0.1 this machine's SQL clients connect to; the gateway tunnels each connection over the mesh to the DB tunnel host. 0 is off. Nothing listens beyond loopback.")]
    [SettingRange(0, 65535)]
    public int MeshDbTunnelPort { get; set; }

    /// <summary>The machine that serves the db tunnel (M.ORCH-T4512).</summary>
    [Setting("DB tunnel host", Group = "Gateway", Order = 2,
        Help = "The mesh machine whose SQL Server listens on loopback and serves the DB tunnel to roster members. Blank is off.")]
    public string? MeshDbTunnelHost { get; set; }

    /// <summary>That machine's loopback SQL port (M.ORCH-T4512).</summary>
    [Setting("DB tunnel target port", Group = "Gateway", Order = 2,
        Help = "On the DB tunnel host, the port on 127.0.0.1 SQL Server listens on; the only port the tunnel reaches. 0 is off.")]
    [SettingRange(0, 65535)]
    public int MeshDbTunnelTarget { get; set; }

    /// <summary>The TCP port the gateway listens on.</summary>
    [Setting("Port", Group = "Gateway", Order = 3)]
    [SettingRange(1, 65535)]
    public int Port { get; set; } = Term.TermGateway.DefaultPort;

    /// <summary>A PFX certificate to serve; its password comes from MINDATTIC_GATEWAY_CERT_PASSWORD, never from here.</summary>
    [Setting("Certificate file (PFX)", Group = "Gateway", Order = 4,
        Help = "A PFX certificate to serve; its password comes from MINDATTIC_GATEWAY_CERT_PASSWORD, never from here.")]
    [PathPicker(PathKind.File, Filter = "PFX certificates|*.pfx;*.p12")]
    public string? CertPath { get; set; }

    /// <summary>Or a certificate in CurrentUser\My or LocalMachine\My.</summary>
    [Setting("Certificate thumbprint", Group = "Gateway", Order = 5,
        Help = "Or a certificate in CurrentUser\\My or LocalMachine\\My. With neither, a self-signed dev certificate that clients pin.")]
    public string? CertThumbprint { get; set; }

    /// <summary>Extra DNS names or IPs the dev certificate covers (a Tailscale MagicDNS name or 100.x address).</summary>
    [Setting("Dev certificate names", Group = "Gateway", Order = 6, Help = "Extra DNS names or IPs the dev certificate covers (a Tailscale MagicDNS name or 100.x address).")]
    public List<string> DevCertNames { get; set; } = [];

    /// <summary>The machine owner's identity, its tokens' subject.</summary>
    [Setting("Owner", Group = "Gateway", Order = 7, Help = "The machine owner's identity, its tokens' subject. Empty is the Windows user name.")]
    public string? Owner { get; set; }

    /// <summary>How long a gateway sign-in lasts, 1 to 60 minutes.</summary>
    [Setting("Sign-in lifetime (minutes)", Group = "Gateway", Order = 8, Help = "How long a gateway sign-in lasts, 1 to 60 minutes.")]
    [SettingRange(1, 60)]
    public int TokenMinutes { get; set; } = 15;

    /// <summary>The longest opening prompt a remote start carries (M.ORCH-T2715).</summary>
    [Setting("Remote start prompt limit (characters)", Group = "Gateway", Order = 9,
        Help = "The longest opening prompt orchestrator mesh start sends to another machine, and this machine's gateway takes from one; longer ones are refused.")]
    [SettingRange(1, Term.TermGateway.MaxStartPromptChars)]
    public int MaxStartPromptChars { get; set; } = Term.TermGateway.DefaultMaxStartPromptChars;

    /// <summary>How long a mirror probe's echo shell may live before the gateway reaps it (M.ORCH-T2834).</summary>
    [Setting("Mirror probe lifetime (minutes)", Group = "Gateway", Order = 10,
        Help = "How long a mirror check's probe shell may live on this machine's gateway before it is reaped, 1 to 120 minutes.")]
    [SettingRange(1, GatewaySettings.MaxMirrorProbeMaxMinutes)]
    public int MirrorProbeMaxMinutes { get; set; } = GatewaySettings.DefaultMirrorProbeMaxMinutes;

    /// <summary>How often the gateway's UI stream pings each peer (M.ORCH-T3030).</summary>
    [Setting("UI stream ping (seconds)", Group = "Gateway", Order = 11,
        Help = "How often this machine's gateway pings each peer dashboard streaming the shared UI state from it, 1 to 300 seconds.")]
    [SettingRange(1, GatewaySettings.MaxUiStreamPingSeconds)]
    public int UiStreamPingSeconds { get; set; } = GatewaySettings.DefaultUiStreamPingSeconds;

    /// <summary>How long a UI stream's ping may go unanswered before the gateway drops it (M.ORCH-T3030).</summary>
    [Setting("UI stream timeout (seconds)", Group = "Gateway", Order = 12,
        Help = "How long a peer may leave a UI stream ping unanswered before this machine's gateway drops the stream as dead, 1 to 600 seconds; the peer then falls back to pokes and the timed catch-up.")]
    [SettingRange(1, GatewaySettings.MaxUiStreamTimeoutSeconds)]
    public int UiStreamTimeoutSeconds { get; set; } = GatewaySettings.DefaultUiStreamTimeoutSeconds;

    /// <summary>How often the gateway reads the shared UI state's newer rows for its UI stream (M.ORCH-T3044).</summary>
    [Setting("UI stream poll (ms)", Group = "Gateway", Order = 13,
        Help = "How often this machine's gateway reads the shared UI state's newer rows to stream to peer dashboards, 100 to 60000 milliseconds; a peer's poke reads at once, so this only bounds how late a lost poke's row arrives.")]
    [SettingRange(GatewaySettings.MinUiFollowPollMs, GatewaySettings.MaxUiFollowPollMs)]
    public int UiFollowPollMs { get; set; } = GatewaySettings.DefaultUiFollowPollMs;

    /// <summary>The Vault copy of <paramref name="g"/>'s fields.</summary>
    public static OrchestratorGatewayVaultSettings From(GatewaySettings g) => new()
    {
        Enabled = g.Enabled,
        Bind = g.Bind,
        MeshOverlay = Term.MeshOverlayChoice.Normalize(g.MeshOverlay) ?? Term.MeshOverlayChoice.Default,
        MeshTransport = Term.MeshTransportChoice.Normalize(g.MeshTransport) ?? Term.MeshTransportChoice.Default,
        MeshForbidTailscale = g.MeshForbidTailscale,
        MeshDbTunnelPort = g.MeshDbTunnelPort,
        MeshDbTunnelHost = g.MeshDbTunnelHost,
        MeshDbTunnelTarget = g.MeshDbTunnelTarget,
        Port = g.Port,
        CertPath = g.CertPath,
        CertThumbprint = g.CertThumbprint,
        DevCertNames = [.. g.DevCertNames ?? []],
        Owner = g.Owner,
        TokenMinutes = g.TokenMinutes,
        MaxStartPromptChars = g.MaxStartPromptChars,
        MirrorProbeMaxMinutes = g.MirrorProbeMaxMinutes,
        UiStreamPingSeconds = g.UiStreamPingSeconds,
        UiStreamTimeoutSeconds = g.UiStreamTimeoutSeconds,
        UiFollowPollMs = g.UiFollowPollMs,
    };

    /// <summary><paramref name="g"/> with these values laid over it: a blank bind keeps its own, a blank certificate path, thumbprint or owner clears it.</summary>
    public GatewaySettings ApplyTo(GatewaySettings g) => g with
    {
        Enabled = Enabled,
        Bind = string.IsNullOrWhiteSpace(Bind) ? g.Bind : Bind,
        MeshOverlay = Term.MeshOverlayChoice.Normalize(MeshOverlay) ?? g.MeshOverlay,
        MeshTransport = Term.MeshTransportChoice.Normalize(MeshTransport) ?? g.MeshTransport,
        MeshForbidTailscale = MeshForbidTailscale,
        MeshDbTunnelPort = MeshDbTunnelPort,
        MeshDbTunnelHost = string.IsNullOrWhiteSpace(MeshDbTunnelHost) ? null : MeshDbTunnelHost.Trim(),
        MeshDbTunnelTarget = MeshDbTunnelTarget,
        Port = Port,
        CertPath = string.IsNullOrWhiteSpace(CertPath) ? null : CertPath,
        CertThumbprint = string.IsNullOrWhiteSpace(CertThumbprint) ? null : CertThumbprint,
        DevCertNames = [.. DevCertNames ?? []],
        Owner = string.IsNullOrWhiteSpace(Owner) ? null : Owner,
        TokenMinutes = TokenMinutes,
        MaxStartPromptChars = MaxStartPromptChars,
        MirrorProbeMaxMinutes = MirrorProbeMaxMinutes,
        UiStreamPingSeconds = UiStreamPingSeconds,
        UiStreamTimeoutSeconds = UiStreamTimeoutSeconds,
        UiFollowPollMs = UiFollowPollMs,
    };
}
