using System.Text.Json;
using System.Text.Json.Serialization;

namespace MindAttic.Orchestrator.Term;

/// <summary>A repo-pushed event a mesh peer sent this gateway (M.ORCH-T3355), on its way to the daemon's inbox: the event's own
/// JSON as the contract writes it (docs/contracts/REPO_PUSHED.md), untouched, and the peer that sent it.</summary>
public sealed record MeshRepoPushedMessage
{
    /// <summary>The event, as the contract's JSON object; the daemon reads it with <c>RepoPushedEvent.Parse</c>.</summary>
    [JsonPropertyName("event")] public string Event { get; init; } = "";

    /// <summary>The mesh machine that sent it (its peer name at this gateway).</summary>
    [JsonPropertyName("from")] public string? From { get; init; }
}

/// <summary>
/// The fan-out of repo-pushed events between mesh nodes (M.ORCH-T3355, epic M.ORCH-T3308). A node's daemon posts each push it
/// detects to every paired peer's gateway at <see cref="Route"/> with its peer token; that gateway puts it on its daemon's inbox as
/// <see cref="Kind"/>, where it is deduped by event id. Each daemon also keeps the last event per repo and branch it knows of in
/// <see cref="HeadsFileName"/> in the gateway's folder, which the gateway serves at <see cref="HeadsRoute"/>, so a node back from
/// offline compares its checkouts with its peers' last events. The gateway only checks an event's shape; the daemon validates it.
/// </summary>
public static class MeshRepoPushWire
{
    /// <summary><c>POST</c>: one event, the contract's JSON object, with a peer's token.</summary>
    public const string Route = "/mesh/repo-pushed";

    /// <summary><c>GET</c>: the last event per repo and branch this node knows of, a JSON array of the contract's objects, with a
    /// peer's token.</summary>
    public const string HeadsRoute = "/mesh/repo-heads";

    /// <summary>The inbox kind the gateway hands an event to its daemon as.</summary>
    public const string Kind = "mesh-repo-pushed";

    /// <summary>The payload version of <see cref="MeshRepoPushedMessage"/> on the bus.</summary>
    public const int Version = 1;

    /// <summary>The file in the gateway's folder holding the daemon's last events, a JSON array.</summary>
    public const string HeadsFileName = "repo-heads.json";

    /// <summary>The largest event body taken; the contract's object is well under 1 KB.</summary>
    public const int MaxEventBytes = 8 * 1024;

    /// <summary>Whether <paramref name="body"/> is shaped like a version-1 event (an object whose <c>version</c> is 1 and whose
    /// <c>eventId</c> is a GUID), small enough to carry. Only a shape check: the daemon parses it fully.</summary>
    public static bool LooksLikeEvent(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object) return false;
        if (!body.TryGetProperty("version", out var v) || !v.TryGetInt32(out var version) || version != 1) return false;
        if (!body.TryGetProperty("eventId", out var id) || id.ValueKind != JsonValueKind.String || !Guid.TryParse(id.GetString(), out _)) return false;
        return body.GetRawText().Length <= MaxEventBytes;
    }

    /// <summary>The heads file in <paramref name="directory"/>, or in <see cref="TermGateway.DefaultDirectory"/> when null.</summary>
    public static string HeadsPath(string? directory = null) => Path.Combine(directory ?? TermGateway.DefaultDirectory, HeadsFileName);

    /// <summary>The heads file's JSON array as it stands; <c>[]</c> when there is none or it can't be read.</summary>
    public static string ReadHeads(string? directory = null)
    {
        try
        {
            var path = HeadsPath(directory);
            if (!File.Exists(path)) return "[]";
            var text = File.ReadAllText(path);
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.ValueKind == JsonValueKind.Array ? text : "[]";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return "[]"; }
    }

    /// <summary>Puts <paramref name="message"/> on the daemon's inbox (briefly, a miss tried again off this thread); whether the
    /// first try got there. Retries are keyed by <paramref name="eventId"/>, so one event's retry never stops another's.</summary>
    public static bool TrySend(MeshRepoPushedMessage message, string eventId, string? pipeName = null) =>
        TermBus.TrySendLineRetrying(TermBus.Envelope(Kind, Version, message, DateTime.UtcNow, Environment.ProcessId), Kind + ":" + eventId, pipeName);
}
