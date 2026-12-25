using System.Text.Json;

namespace MindAttic.SideBar.Sessions;

/// <summary>
/// The models Codex itself offers (M.ORCH-T5615): read from the model cache the Codex CLI keeps in its home
/// (<c>models_cache.json</c> under <c>CODEX_HOME</c>, else <c>~/.codex</c>), so the pickers list what this sign-in can
/// run instead of a list kept here. Only the models Codex lists in its own picker, in its own order. No cache (Codex never
/// run on this machine), no list.
/// </summary>
public static class CodexModels
{
    /// <summary>The Codex home: <c>CODEX_HOME</c> when set, else <c>.codex</c> under the user's profile.</summary>
    public static string Home(Func<string, string?>? env = null)
    {
        var set = (env ?? Environment.GetEnvironmentVariable)("CODEX_HOME");
        return string.IsNullOrWhiteSpace(set)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex")
            : set;
    }

    /// <summary>The model ids Codex lists, in its own order; empty when its cache is missing or unreadable.</summary>
    public static IReadOnlyList<string> Listed(string? home = null)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(home ?? Home(), "models_cache.json")));
            if (!doc.RootElement.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array) return [];
            List<(string Slug, int Priority)> listed = [];
            foreach (var model in models.EnumerateArray())
            {
                if (model.ValueKind != JsonValueKind.Object) continue;
                if (!model.TryGetProperty("slug", out var slug) || slug.ValueKind != JsonValueKind.String) continue;
                if (model.TryGetProperty("visibility", out var visibility) && visibility.ValueKind == JsonValueKind.String &&
                    !string.Equals(visibility.GetString(), "list", StringComparison.OrdinalIgnoreCase)) continue;
                var priority = model.TryGetProperty("priority", out var p) && p.TryGetInt32(out var n) ? n : int.MaxValue;
                if (slug.GetString() is { Length: > 0 } id) listed.Add((id, priority));
            }
            return [.. listed.OrderBy(m => m.Priority).Select(m => m.Slug).Distinct(StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return [];
        }
    }
}
