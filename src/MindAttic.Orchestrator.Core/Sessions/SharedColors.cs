using System.Text.Json;
using MindAttic.Orchestrator.Mesh;

namespace MindAttic.Orchestrator.Sessions;

/// <summary>
/// Task colours in the shared UI state (M.ORCH-T2945), so a Task List row is painted the same on every node: a login's colour
/// (Change Color on a person's tab) is <c>login/{email}/color</c>, a CLI's own pick is <c>tab/{gateway|id}/color</c>; each value
/// is the "#RRGGBB" as a JSON string, and a deleted row means "no pick" (the email's colour, or the login's).
/// </summary>
public static class SharedColors
{
    public static string LoginKey(string email) => MeshUiKeys.LoginColor(email.Trim().ToLowerInvariant());

    public static string TabKey(string sessionKey) => MeshUiKeys.TabField(sessionKey.Replace('/', '|'), "color");

    /// <summary>The email a <c>login/{email}/color</c> key names; null for any other key.</summary>
    public static string? LoginOf(string key) =>
        key.Split('/') is [var family, var email, "color"] && family + "/" == MeshUiKeys.Login ? email : null;

    /// <summary>Whether <paramref name="key"/> is a CLI tab's colour.</summary>
    public static bool IsTabKey(string key) =>
        key.StartsWith(MeshUiKeys.Tab, StringComparison.Ordinal) && key.EndsWith("/color", StringComparison.Ordinal);

    /// <summary>The value to write for <paramref name="hex"/>: null (a delete) for no colour.</summary>
    public static string? ValueOf(string? hex) => LoginLook.CleanColor(hex) is { } c ? JsonSerializer.Serialize(c) : null;

    /// <summary>What the shared <paramref name="row"/> says: not <c>Shared</c> when there's no row, else its colour (null for a
    /// deleted row or one that doesn't hold a colour).</summary>
    public static (bool Shared, string? Hex) From(MeshUiState.Row? row)
    {
        if (row is null) return (false, null);
        if (row.Deleted || row.Value is null) return (true, null);
        try { return (true, LoginLook.CleanColor(JsonSerializer.Deserialize<string>(row.Value))); }
        catch (JsonException) { return (true, null); }
    }
}
