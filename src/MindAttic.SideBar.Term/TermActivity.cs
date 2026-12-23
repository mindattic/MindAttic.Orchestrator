using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MindAttic.SideBar.Term;

/// <summary>One hosted CLI's badge as this machine's dashboard shows it (M.ORCH-T2816): <see cref="TermActivity.Busy"/>,
/// <see cref="TermActivity.Idle"/>, <see cref="TermActivity.Asking"/> or <see cref="TermActivity.Paced"/>, and its running subagents; with the agent state behind it
/// (M.ORCH-T2831): the agent its CLI runs as, its claude.exe pid, its model, the ticket it works and its context fill, each null
/// when unknown (and in a file written before they were published).</summary>
public sealed record TermActivityEntry(
    [property: JsonPropertyName("activity")] string Activity,
    [property: JsonPropertyName("subagents")] int Subagents)
{
    [JsonPropertyName("agent"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Agent { get; init; }
    [JsonPropertyName("cliPid"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? CliPid { get; init; }
    /// <summary>The Claude session its CLI is in now (M.ORCH-T4292), which a restore resumes it on; null when not known.</summary>
    [JsonPropertyName("sessionId"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? SessionId { get; init; }
    [JsonPropertyName("model"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Model { get; init; }
    [JsonPropertyName("ticket"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Ticket { get; init; }
    [JsonPropertyName("contextPercent"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? ContextPercent { get; init; }
    /// <summary>With <see cref="TermActivity.Paced"/>, when its login's paced window resets (UTC, M.ORCH-T3515); null when not known.</summary>
    [JsonPropertyName("pacedUntil"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public DateTime? PacedUntilUtc { get; init; }
    /// <summary>With <see cref="TermActivity.Asking"/>, what it asks (M.ORCH-T3496, <c>AgentBoardRow.AskingText</c>): one line, already
    /// masked of token shapes but untrusted; null when not known.</summary>
    [JsonPropertyName("askingText"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? AskingText { get; init; }
    /// <summary>Which question that is (M.ORCH-T5571): what an answer to it names; null when not known.</summary>
    [JsonPropertyName("askingId"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? AskingId { get; init; }
    /// <summary>The goal its CLI works toward (/goal, M.ORCH-T5309); null when it has none or it isn't known.</summary>
    [JsonPropertyName("goal"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Goal { get; init; }

    /// <summary>With <see cref="TermActivity.Busy"/>: only an /allocate claim nothing works makes it busy (M.ORCH-T5551); no turn, subagent
    /// or background job of its runs.</summary>
    [JsonPropertyName("claimOnly"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool ClaimOnly { get; init; }

    /// <summary>What a change to this badge is judged by: every field, so a new model or ticket is published too.</summary>
    public string ChangeKey => $"{Activity}/{Subagents}/{Agent}/{CliPid}/{SessionId}/{Model}/{Ticket}/{ContextPercent:0}/{PacedUntilUtc:O}/{AskingText}/{AskingId}/{Goal}/{ClaimOnly}";
}

/// <summary>
/// The badges this machine's dashboard shows for its own hosted CLIs (M.ORCH-T2816), by CliHost session id, in one file
/// (<see cref="DefaultPath"/>) the dashboard rewrites as they change and at each refresh, so the gateway's <c>GET /sessions</c>
/// lists each CLI's activity from the same source the local badges read, and a mirrored tab on another machine shows the same
/// badge. A file older than <see cref="FreshFor"/> (no dashboard running) reads as nothing: unknown, never idle.
/// </summary>
public static class TermActivity
{
    /// <summary>Working: its turn, a subagent, a background job or a claim.</summary>
    public const string Busy = "busy";
    /// <summary>At its prompt.</summary>
    public const string Idle = "idle";
    /// <summary>Blocked on the person.</summary>
    public const string Asking = "asking";
    /// <summary>Working, but the pace gate is holding its tool calls back until its login's reset (M.ORCH-T3515): busy to anything
    /// that only asks whether it is idle.</summary>
    public const string Paced = "paced";

    /// <summary>A badge's activity as a peer older than <see cref="Paced"/> reads it: paced is sent as busy, with
    /// <c>paced: true</c> beside it.</summary>
    public static string? OnWire(string? activity) => activity == Paced ? Busy : activity;

    /// <summary><see cref="Paced"/> in words, its reset in this machine's local time: "Held by pace until 3:40 PM".</summary>
    public static string HeldByPaceWord(DateTime? untilUtc) =>
        untilUtc is { } until ? $"Held by pace until {DateTime.SpecifyKind(until, DateTimeKind.Utc).ToLocalTime():h:mm tt}" : "Held by pace";

    /// <summary><c>%LOCALAPPDATA%\MindAttic\MindAttic.Orchestrator\term-activity.json</c>, beside the session registry (never in it:
    /// every <c>*.json</c> there is read as a session).</summary>
    public static string DefaultPath { get; } = Path.Combine(Path.GetDirectoryName(TermSessions.DefaultDirectory)!, "term-activity.json");

    /// <summary>How long a written file is believed: well past the dashboard's refresh, which rewrites it.</summary>
    public static readonly TimeSpan FreshFor = TimeSpan.FromSeconds(90);

    /// <summary>Writes <paramref name="bySession"/> atomically; false when it couldn't be written.</summary>
    public static bool Write(IReadOnlyDictionary<string, TermActivityEntry> bySession, string? path = null)
    {
        path ??= DefaultPath;
        var temp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temp, JsonSerializer.Serialize(bySession), new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temp); } catch (Exception gone) when (gone is IOException or UnauthorizedAccessException) { }
            return false;
        }
    }

    /// <summary>The badges last written, by session id (case-insensitive); empty when the file is missing, unreadable or older
    /// than <see cref="FreshFor"/> at <paramref name="nowUtc"/>. An entry whose activity isn't one of the four is left out.</summary>
    public static IReadOnlyDictionary<string, TermActivityEntry> Read(DateTime nowUtc, string? path = null)
    {
        path ??= DefaultPath;
        var found = new Dictionary<string, TermActivityEntry>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(path) || nowUtc - File.GetLastWriteTimeUtc(path) > FreshFor) return found;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var read = JsonSerializer.Deserialize<Dictionary<string, TermActivityEntry>>(stream);
            if (read is null) return found;
            foreach (var (id, entry) in read)
                if (entry?.Activity is Busy or Idle or Asking or Paced) found[id] = entry with { Subagents = Math.Max(0, entry.Subagents) };
            return found;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return found; }
    }
}
