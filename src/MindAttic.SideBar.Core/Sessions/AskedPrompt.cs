using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MindAttic.SideBar.Sessions;

/// <summary>A session's turn as its state file says it now (<see cref="ContextCycler.ReadTurn"/>). While it is asking:
/// <paramref name="AskedUtc"/> is the mark the question was given (to the second), and <paramref name="Questions"/> are an
/// AskUserQuestion's, as the context gate kept them (M.ORCH-T5573); both null when not known.</summary>
public sealed record SessionTurn(bool Busy, bool Asking, string? AskingText, string? AskingId, DateTime? AskedUtc = null,
    IReadOnlyList<string>? Questions = null);

/// <summary>A question a CLI waits on you with (M.ORCH-T5571): what it asks, when known, and an id only this asking of it has, so the
/// same words asked again are another question.</summary>
public sealed record AskedPrompt(string? Text, string Id)
{
    /// <summary>The question <paramref name="session"/>'s <c>.state.json</c> root holds: its id is made from the session, the
    /// context gate's <c>asking</c> mark (when it asked) and the text.</summary>
    internal static AskedPrompt Of(string session, JsonElement state)
    {
        var text = ContextCycler.AskingTextOf(state);
        var mark = state.TryGetProperty("asking", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : "";
        return new(text, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{session}\n{mark}\n{text}")))[..16].ToLowerInvariant());
    }

    /// <summary>When a state's <c>asking</c> mark was written; null when it has none that reads as a time.</summary>
    internal static DateTime? MarkOf(JsonElement state) =>
        state.TryGetProperty("asking", out var a) && a.ValueKind == JsonValueKind.String &&
        DateTime.TryParse(a.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at) ? at : null;

    /// <summary>A state's <c>asking_questions</c>; null when it keeps none.</summary>
    internal static IReadOnlyList<string>? QuestionsOf(JsonElement state) =>
        state.TryGetProperty("asking_questions", out var q) && q.ValueKind == JsonValueKind.Array &&
        q.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList() is { Count: > 0 } all ? all : null;
}
