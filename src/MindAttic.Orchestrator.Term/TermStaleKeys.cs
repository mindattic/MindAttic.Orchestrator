using System.Text.Json;
using System.Text.Json.Serialization;

namespace MindAttic.Orchestrator.Term;

/// <summary>One stale (unknown or revoked) peer key seen at the gateway (M.ORCH-T2850): which key (a short hash prefix, never the
/// key), which process presented it (its User-Agent), from where, how often, and when last.</summary>
public sealed record TermStaleKey
{
    [JsonPropertyName("key")] public string Key { get; init; } = "";
    [JsonPropertyName("agent")] public string Agent { get; init; } = "";
    [JsonPropertyName("from")] public string From { get; init; } = "";
    [JsonPropertyName("count")] public int Count { get; init; }
    [JsonPropertyName("lastUtc")] public DateTime LastUtc { get; init; }
}

/// <summary>
/// <c>stale-keys.json</c> in the gateway's data folder: the gateway writes who presented a stale peer key, the dashboard's bell
/// reads it (<c>OwnerInbox.StaleKeys</c>). Bounded to <see cref="Max"/> entries; an entry older than <see cref="Keep"/> is gone.
/// Best effort: a file that can't be read or written never fails a request.
/// </summary>
public static class TermStaleKeys
{
    public const string File = "stale-keys.json";
    public const int Max = 50;
    public static readonly TimeSpan Keep = TimeSpan.FromHours(24);
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public static string Path(string? directory = null) => System.IO.Path.Combine(directory ?? TermGateway.DefaultDirectory, File);

    /// <summary>The short, loggable name of a presented key: the first 8 characters of its hash.</summary>
    public static string ShortHash(string key) => TermMemberKeys.Hash(key)[..8];

    /// <summary>The process a client names in its User-Agent, one line and bounded; "unknown client" when it sent none.</summary>
    public static string Agent(string? userAgent)
    {
        var one = string.Join(' ', (userAgent ?? "").Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        return one.Length == 0 ? "unknown client" : one.Length > 120 ? one[..120] : one;
    }

    public static void Record(string? directory, string keyShort, string? userAgent, string from, DateTime nowUtc)
    {
        try
        {
            lock (Gate)
            {
                var agent = Agent(userAgent);
                var list = Read(directory, nowUtc).ToList();
                var i = list.FindIndex(e => e.Key == keyShort && e.Agent == agent);
                if (i >= 0) list[i] = list[i] with { Count = list[i].Count + 1, LastUtc = nowUtc, From = from };
                else list.Add(new TermStaleKey { Key = keyShort, Agent = agent, From = from, Count = 1, LastUtc = nowUtc });
                var kept = list.OrderByDescending(e => e.LastUtc).Take(Max).ToList();
                System.IO.Directory.CreateDirectory(directory ?? TermGateway.DefaultDirectory);
                System.IO.File.WriteAllText(Path(directory), JsonSerializer.Serialize(kept, Json));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    /// <summary>The stale keys seen within <see cref="Keep"/>, newest first; empty when there are none or the file is unreadable.</summary>
    public static IReadOnlyList<TermStaleKey> Read(string? directory, DateTime nowUtc)
    {
        try
        {
            if (!System.IO.File.Exists(Path(directory))) return [];
            var all = JsonSerializer.Deserialize<List<TermStaleKey>>(System.IO.File.ReadAllText(Path(directory)), Json) ?? [];
            return [.. all.Where(e => e is not null && nowUtc - e.LastUtc < Keep).OrderByDescending(e => e.LastUtc)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }
}
