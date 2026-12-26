using System.Text.Json.Serialization;

namespace MindAttic.SideBar.Status;

/// <summary>
/// The <see cref="AppBus.Changed"/> payload (v1, M.ORCH-T5725): a topic changed, so read it again. It says that something changed,
/// never what it is now. A process sends only <see cref="Topic"/> and <see cref="Key"/>; the daemon's hub fills in the rest.
/// Numbers of one <see cref="Machine"/>, <see cref="Epoch"/> and <see cref="Topic"/> go up by one, so a subscriber that sees a
/// number skipped, or another epoch, has missed changes and reads the whole topic rather than <see cref="Key"/> alone.
/// </summary>
public sealed record ChangeNotice
{
    /// <summary>What changed: one of <see cref="ChangeBus"/>'s topics, lower case.</summary>
    [JsonPropertyName("topic")] public string Topic { get; init; } = "";
    /// <summary>Which one of the topic changed (a ticket's id); null when it's the topic as a whole.</summary>
    [JsonPropertyName("key")] public string? Key { get; init; }
    /// <summary>The machine whose hub numbered it (<see cref="Environment.MachineName"/>).</summary>
    [JsonPropertyName("machine")] public string Machine { get; init; } = "";
    /// <summary>That hub's run: another value each time its daemon starts, when its numbers start again at 1. Compared for equality only.</summary>
    [JsonPropertyName("epoch")] public string Epoch { get; init; } = "";
    /// <summary>The topic's number in that run, from 1.</summary>
    [JsonPropertyName("seq")] public long Seq { get; init; }
}

/// <summary>
/// Change notices on the app bus (M.ORCH-T5725): whatever writes something others show says so (<see cref="Say"/>), and the daemon's
/// hub numbers the notice, sends it to every subscriber and keeps the latest per topic for one that connects later. The hub says a
/// topic itself when one of the kinds that already carries it goes out: <see cref="Ticket"/>, <see cref="Snapshot"/>,
/// <see cref="Usage"/>, <see cref="Clis"/>, <see cref="Logins"/> and each of <see cref="StateBus.Kinds"/>, whose topic is its own name.
/// Every other value saved to the store is said by <see cref="StateBus"/> as it commits: <see cref="Assignments"/>,
/// <see cref="Agents"/> and each state row (<see cref="StoreRow"/>).
/// </summary>
public static class ChangeBus
{
    /// <summary>A ticket changed; the key is its id.</summary>
    public const string Ticket = AppBus.Ticket;

    /// <summary>The daemon published a new snapshot, or its figures.</summary>
    public const string Snapshot = StatusMessage.Snapshot;

    /// <summary>A login's meter reading landed.</summary>
    public const string Usage = StatusMessage.Usage;

    /// <summary>The CLIs running on the machine changed.</summary>
    public const string Clis = AppBus.Clis;

    /// <summary>The logins on the machine changed.</summary>
    public const string Logins = AppBus.Logins;

    /// <summary>The tickets handed to sessions changed (<see cref="MindAttic.SideBar.Settings.JsonStore.AssignmentsName"/>).</summary>
    public const string Assignments = "assignments";

    /// <summary>The <c>agents</c> table changed (<see cref="Sessions.AgentBook"/>).</summary>
    public const string Agents = "agents";

    /// <summary>The topic of the store's state row <paramref name="name"/> (M.ORCH-T5726): <c>store:</c> and its name, lower case.</summary>
    public static string StoreRow(string name) => TopicOf("store:" + name);

    /// <summary>The version of the <see cref="AppBus.Changed"/> payload.</summary>
    public const int Version = 1;

    /// <summary>Says <paramref name="topic"/> changed, and which of it (<paramref name="key"/>) when it's one of many; whether it
    /// reached the daemon. Best effort, as every publish: with no daemon it's dropped at once. Never throws.</summary>
    public static bool Say(string topic, string? key = null) =>
        TopicOf(topic) is { Length: > 0 } t && AppBusClient.Publish(AppBus.Changed, new ChangeNotice { Topic = t, Key = KeyOf(key) }, Version);

    /// <summary><paramref name="topic"/> as notices carry it: trimmed and lower-cased; "" for none.</summary>
    internal static string TopicOf(string? topic) => topic?.Trim().ToLowerInvariant() ?? "";

    /// <summary><paramref name="key"/> trimmed; null for a blank one.</summary>
    internal static string? KeyOf(string? key) => string.IsNullOrWhiteSpace(key) ? null : key.Trim();
}
