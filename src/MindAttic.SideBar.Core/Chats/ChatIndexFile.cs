using System.Text.Json;

namespace MindAttic.SideBar.Chats;

/// <summary>One open chat as ChatHost's <c>chats.json</c> lists it (M.ORCH-T4861).</summary>
public sealed record OpenChatEntry(string ChatId, string Cwd, string Title, string? AgentId)
{
    /// <summary>The CLI it runs (M.ORCH-T5630); null for Claude.</summary>
    public string? Provider { get; init; }

    /// <summary>Its CLI's own session (Codex's thread); null before its first turn.</summary>
    public string? SdkSessionId { get; init; }

    /// <summary>Whether it runs Codex.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsCodex => string.Equals(Provider, Providers.Codex, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// ChatHost's chat index, <c>chats/chats.json</c> under its data folder (<see cref="ChatHostLaunches.DiscoveryFolder"/>), read from
/// disk by a process with no link to ChatHost (the daemon), so a ticket running as a chat counts as running there too (M.ORCH-T4861).
/// A chat stays open across a ChatHost restart, while its claude.exe is down until its next message, so this, not its pid, says it's
/// alive. Nothing when the file is missing or can't be read.
/// </summary>
public static class ChatIndexFile
{
    /// <summary>Where ChatHost keeps its index.</summary>
    public static string PathOf(string? dataFolder = null) => Path.Combine(dataFolder ?? ChatHostLaunches.DiscoveryFolder, "chats", "chats.json");

    /// <summary>Every chat the index lists as open (no <c>closedAt</c>).</summary>
    public static IReadOnlyList<OpenChatEntry> Open(string? dataFolder = null)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(PathOf(dataFolder)));
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];
            List<OpenChatEntry> open = [];
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) continue;
                if (e.TryGetProperty("closedAt", out var closed) && closed.ValueKind == JsonValueKind.String) continue;
                if (Str(e, "chatId") is not { Length: > 0 } id || Str(e, "cwd") is not { Length: > 0 } cwd) continue;
                open.Add(new(id, cwd, Str(e, "title") ?? "", Str(e, "agentId"))
                {
                    Provider = Str(e, "provider"), SdkSessionId = Str(e, "sdkSessionId") is { Length: > 0 } session ? session : null,
                });
            }
            return open;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
