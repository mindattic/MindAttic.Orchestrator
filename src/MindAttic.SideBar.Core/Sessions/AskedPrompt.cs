using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MindAttic.SideBar.Sessions;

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
}
