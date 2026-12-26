using System.Text.Json;
using System.Text.Json.Serialization;
using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Reminders;
using MindAttic.SideBar.Scheduling;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Status;

/// <summary>
/// What the dashboard used to learn only by rereading the store, pushed on the status bus instead (M.ORCH-T891): the member roster,
/// the orgs, the settings and the pending reminders, each its own kind. Each message carries the whole of its
/// kind as it stands right after the change (read back from the store, at full precision), so the latest one is the truth and a
/// subscriber that missed one loses nothing at the next. Published by whichever process changed it, the moment the change commits
/// (<see cref="StoreChanges"/>): the dashboard and the <c>orchestrator</c> CLI through the daemon's inbox, the daemon straight to
/// its hub. The daemon keeps the latest of each and hands them to every subscriber as it connects, after the state. Every payload
/// names its <see cref="StatePayload.Store"/> (the database it was read from) so a subscriber applies only its own store's.
/// Every other value saved goes out as a change notice, which says what changed but not what it is now (<see cref="TopicOf"/>,
/// M.ORCH-T5726). A notice names no store, so only the live store's are sent.
/// Best effort and never throws: with no daemon nothing is sent, and a dashboard that isn't connected polls the store as before.
/// </summary>
public static class StateBus
{
    private static readonly Serilog.ILogger log = OrchestratorLog.For("StateBus");

    /// <summary>The organization's members (<see cref="MembersPayload"/>).</summary>
    public const string Members = "members";

    /// <summary>The orgs and who's in each (<see cref="OrgsPayload"/>).</summary>
    public const string Orgs = "orgs";

    /// <summary>The orchestrator's settings (<see cref="SettingsPayload"/>).</summary>
    public const string Settings = "settings";

    /// <summary>The reminders not sent yet (<see cref="RemindersPayload"/>).</summary>
    public const string Reminders = "reminders";

    /// <summary>Every login's usage cutoffs (<see cref="CutoffsPayload"/>, <c>org limit</c>'s own state row).</summary>
    public const string Cutoffs = "usage-cutoffs";

    /// <summary>The logins allowed past their weekly target (<see cref="AllowancesPayload"/>, <c>org allow</c>/<c>org disallow</c>).</summary>
    public const string Allowances = "weekly-allowances";

    /// <summary>Every login's lock in force (<see cref="LoginLocksPayload"/>, <see cref="Budget.LoginLocks"/>, M.ORCH-T2123).</summary>
    public const string Locks = "login-locks";

    /// <summary>The version of each of these kinds' payloads.</summary>
    public const int Version = 1;

    /// <summary>Every state kind this bus carries.</summary>
    public static IReadOnlyList<string> Kinds { get; } = [Members, Orgs, Settings, Reminders, Cutoffs, Allowances, Locks];

    /// <summary>Whether <paramref name="kind"/> is one of <see cref="Kinds"/>.</summary>
    public static bool IsStateKind(string? kind) => kind is Members or Orgs or Settings or Reminders or Cutoffs or Allowances or Locks;

    /// <summary>The store <paramref name="db"/> is, as payloads name it: its full path.</summary>
    public static string StoreOf(OrchestratorDb db) => db.Path;

    /// <summary>Whether two payloads' stores are the same database (paths compared whole, ignoring case); false for a missing one.</summary>
    public static bool SameStore(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException) { return false; }
    }

    /// <summary>The store's <c>store</c> field from any of these kinds' envelopes; null when it has none.</summary>
    public static string? StoreOf(StatusEnvelope envelope)
    {
        try
        {
            return envelope.Payload.ValueKind == JsonValueKind.Object
                && envelope.Payload.TryGetProperty("store", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { return null; }
    }

    /// <summary>The payload's <c>atUtc</c> (when it was read from the store) from any of these kinds' envelopes; null when it has none.</summary>
    public static DateTime? AtOf(StatusEnvelope envelope)
    {
        try
        {
            return envelope.Payload.ValueKind == JsonValueKind.Object && envelope.Payload.TryGetProperty("atUtc", out var at)
                && at.ValueKind == JsonValueKind.String && at.TryGetDateTime(out var when) && when != default ? when.ToUniversalTime() : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { return null; }
    }

    private static readonly object gate = new();
    private static readonly Dictionary<string, StoreChange> waiting = new(StringComparer.OrdinalIgnoreCase);
    private static bool draining, inBackground;

    /// <summary>
    /// Turns publishing on for this process: every change its store writes is pushed from now on. <paramref name="background"/>
    /// sends off the writer's thread (the dashboard: a write on its UI thread never waits on the pipe); otherwise as the write
    /// returns (a CLI command, which exits straight after; the daemon, whose hub is in its own process).
    /// </summary>
    public static void Enable(bool background)
    {
        inBackground = background;
        StoreChanges.Changed = OnChanged;
    }

    /// <summary>Turns publishing off (tests).</summary>
    internal static void Disable() => StoreChanges.Changed = null;

    /// <summary>The kind a change is, or null when it's none of these.</summary>
    internal static string? KindOf(StoreChange change) => change.Store is null
        ? change.Name switch { StoreChanges.Members => Members, StoreChanges.Orgs => Orgs, _ => null }
        : change.Name switch
        {
            JsonStore.SettingsName => Settings, ReminderBook.Name => Reminders,
            Budget.UsageCutoffs.StateName => Cutoffs, Budget.WeeklyAllowances.StateName => Allowances,
            Budget.LoginLocks.StateName => Locks,
            _ => null,
        };

    /// <summary>The <see cref="ChangeBus"/> topic a change is said under: a state row's own (<see cref="ChangeBus.StoreRow"/>), one
    /// of <see cref="Kinds"/> included, the assignments' or the agents'; null for the settings, members and orgs, whose topic the hub
    /// says as their kind goes out.</summary>
    internal static string? TopicOf(StoreChange change) => change switch
    {
        { Store: null, Row: false } => change.Name == StoreChanges.Agents ? ChangeBus.Agents : null,
        { Name: JsonStore.SettingsName, Store: not null } => null,
        { Name: JsonStore.AssignmentsName, Store: not null } => ChangeBus.Assignments,
        _ => ChangeBus.StoreRow(change.Name),
    };

    /// <summary>Whether a store's change notices are sent: the live one's, which the daemon and every app here read; tests swap it.</summary>
    internal static Func<OrchestratorDb, bool> Says { get; set; } = IsLiveStore;

    internal static bool IsLiveStore(OrchestratorDb db) => SameStore(StoreOf(db), OrchestratorDb.LivePath);

    private static void Send(StoreChange change)
    {
        if (KindOf(change) is { } kind) Publish(kind, change.Db, change.Store);
        if (TopicOf(change) is { } topic && Says(change.Db)) ChangeBus.Say(topic);
    }

    private static void OnChanged(StoreChange change)
    {
        if (!inBackground)
        {
            Send(change);
            return;
        }
        // One sender at a time, in order, each change sent once however many writes came meanwhile: a kind's read is the newest.
        lock (gate)
        {
            waiting[$"{change.Name}|{change.Store is not null}|{change.Row}|{change.Db.Path}"] = change;
            if (draining) return;
            draining = true;
        }
        _ = Task.Run(Drain);
    }

    private static void Drain()
    {
        while (true)
        {
            List<StoreChange> batch;
            lock (gate)
            {
                if (waiting.Count == 0) { draining = false; return; }
                batch = [.. waiting.Values];
                waiting.Clear();
            }
            foreach (var change in batch)
            {
                try { Send(change); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { log.Debug(ex, "Saying a change to {Name:l} failed", change.Name); }
            }
        }
    }

    /// <summary>Publishes each of these kinds as <paramref name="store"/> holds them now: the daemon at its start, so a dashboard
    /// connecting gets them all, changed while it was down or not. Never throws.</summary>
    public static void PublishAll(JsonStore store)
    {
        foreach (var kind in Kinds) Publish(kind, store.Db, store);
    }

    /// <summary>Reads <paramref name="kind"/> from the store and publishes it; whether it reached the daemon. One that can't be
    /// read now is skipped (never sent as empty). Never throws.</summary>
    public static bool Publish(string kind, OrchestratorDb db, JsonStore? store)
    {
        try
        {
            object? payload = Read(kind, db, store);
            return payload is not null && AppBusClient.Publish(kind, payload, Version);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log.Debug(ex, "Couldn't publish {Kind:l}", kind);
            return false;
        }
    }

    /// <summary><paramref name="kind"/>'s payload as the store holds it now; null when it can't be read.</summary>
    internal static object? Read(string kind, OrchestratorDb db, JsonStore? store)
    {
        var at = DateTime.UtcNow;
        var name = StoreOf(db);
        try
        {
            switch (kind)
            {
                case Members:
                    return new MembersPayload { Store = name, AtUtc = at, Members = MemberRoster.Load(db) };
                case Orgs:
                    var orgs = db.LoadOrgs();
                    return new OrgsPayload { Store = name, AtUtc = at, Orgs = orgs.Orgs, Members = orgs.Members };
                case Settings:
                    return store is not null && store.TryLoadSettings(out var settings)
                        ? new SettingsPayload { Store = name, AtUtc = at, Settings = settings } : null;
                case Reminders:
                    return store is not null && store.TryLoad<List<Reminder>>(ReminderBook.Name, out var all)
                        ? new RemindersPayload { Store = name, AtUtc = at, Pending = [.. all.Where(r => r.Pending).OrderBy(r => r.DueUtc)] } : null;
                case Cutoffs:
                    return store is null ? null : new CutoffsPayload { Store = name, AtUtc = at, Cutoffs = Budget.UsageCutoffs.Load(store) };
                case Allowances:
                    return store is null ? null : new AllowancesPayload { Store = name, AtUtc = at, Allowances = Budget.WeeklyAllowances.Load(store).Allowances };
                case Locks:
                    return store is null ? null : new LoginLocksPayload { Store = name, AtUtc = at, Locks = Budget.LoginLocks.Load(store) };
                default:
                    return null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Data.Common.DbException or InvalidDataException or JsonException or InvalidOperationException)
        {
            log.Debug(ex, "Couldn't read {Kind:l} to publish it", kind);
            return null;
        }
    }
}

/// <summary>What every <see cref="StateBus"/> payload carries: the store it was read from, and when.</summary>
public abstract record StatePayload
{
    /// <summary>The database it was read from (<see cref="StateBus.StoreOf(OrchestratorDb)"/>): a subscriber applies only its own's.</summary>
    [JsonPropertyName("store")] public string Store { get; init; } = "";

    /// <summary>When it was read back, right after the change.</summary>
    [JsonPropertyName("atUtc")] public DateTime AtUtc { get; init; }
}

/// <summary>The <see cref="StateBus.Members"/> payload: every member, by email.</summary>
public sealed record MembersPayload : StatePayload
{
    /// <summary>Every member.</summary>
    [JsonPropertyName("members")] public IReadOnlyList<Member> Members { get; init; } = [];
}

/// <summary>The <see cref="StateBus.Orgs"/> payload: every org (the default one first) and every login placed in one.</summary>
public sealed record OrgsPayload : StatePayload
{
    /// <summary>Every org, the default one first.</summary>
    [JsonPropertyName("orgs")] public IReadOnlyList<Organization> Orgs { get; init; } = [];
    /// <summary>Every login and the org it is placed in.</summary>
    [JsonPropertyName("members")] public IReadOnlyList<OrgMember> Members { get; init; } = [];

    /// <summary>The orgs as the store reads them.</summary>
    public OrgDirectory ToDirectory() => new(Orgs, Members);
}

/// <summary>The <see cref="StateBus.Settings"/> payload: the whole of the settings.</summary>
public sealed record SettingsPayload : StatePayload
{
    /// <summary>The settings as stored.</summary>
    [JsonPropertyName("settings")] public OrchestratorSettings Settings { get; init; } = new();
}

/// <summary>The <see cref="StateBus.Reminders"/> payload: every reminder not sent yet, soonest first.</summary>
public sealed record RemindersPayload : StatePayload
{
    /// <summary>The reminders not sent yet, soonest first.</summary>
    [JsonPropertyName("pending")] public IReadOnlyList<Reminder> Pending { get; init; } = [];
}

/// <summary>The <see cref="StateBus.Cutoffs"/> payload: every login's own weekly/5-hour cutoffs (<c>org limit</c>).</summary>
public sealed record CutoffsPayload : StatePayload
{
    /// <summary>Each login's own weekly and 5-hour cutoffs.</summary>
    [JsonPropertyName("cutoffs")] public IReadOnlyList<UsageCutoff> Cutoffs { get; init; } = [];
}

/// <summary>The <see cref="StateBus.Allowances"/> payload: every login allowed past its weekly target (<c>org allow</c>).</summary>
public sealed record AllowancesPayload : StatePayload
{
    /// <summary>Each login allowed past its weekly target.</summary>
    [JsonPropertyName("allowances")] public IReadOnlyList<WeeklyAllowance> Allowances { get; init; } = [];
}

/// <summary>The <see cref="StateBus.Locks"/> payload: every login's lock in force (M.ORCH-T2123).</summary>
public sealed record LoginLocksPayload : StatePayload
{
    /// <summary>Each login locked now.</summary>
    [JsonPropertyName("locks")] public IReadOnlyList<LoginLock> Locks { get; init; } = [];
}
