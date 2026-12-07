using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MindAttic.Orchestrator.Term;

/// <summary>What setting a session's tab came to (M.ORCH-T2795).</summary>
public enum TermTabResult
{
    Saved,
    /// <summary>The name or colour isn't one a tab takes.</summary>
    Invalid,
    /// <summary>The session has no tab file to keep them in.</summary>
    NoTab,
    /// <summary>Its tab file couldn't be read or written.</summary>
    Failed,
}

/// <summary>
/// A hosted session's tab name and colour as its host keeps them (M.ORCH-T2795): the <c>CustomName</c> and <c>CustomColor</c> of
/// its tab file (<c>terms\&lt;id&gt;.pane</c>, Core's <c>TermPaneFile</c>, where the dashboard keeps a rename, M.ORCH-T1432, and a
/// colour, M.ORCH-T1594), read and written here without Core so the gateway can serve and set them. Every other field of the
/// file is kept as it is. Never throws on an I/O failure.
/// </summary>
public static partial class TermTab
{
    /// <summary>The longest name a tab takes.</summary>
    public const int MaxName = 80;

    /// <summary>Session <paramref name="id"/>'s tab file.</summary>
    public static string PathOf(string id, string? directory = null) =>
        Path.Combine(directory ?? TermSessions.DefaultDirectory, TermProtocol.Sanitize(id) + ".pane");

    /// <summary>Session <paramref name="id"/>'s tab name and colour (each null when it has none); both null when it has no tab file
    /// or it can't be read.</summary>
    public static (string? Name, string? Color) Read(string id, string? directory = null)
    {
        var node = Load(PathOf(id, directory));
        return node is null ? (null, null) : (Text(node, "CustomName"), Text(node, "CustomColor"));
    }

    /// <summary>The CLI provider session <paramref name="id"/>'s tab runs (its file's <c>Provider</c>: Claude, Codex, Gemini or
    /// Kimi, M.ORCH-T3551); null when it has no tab file or names none.</summary>
    public static string? Provider(string id, string? directory = null) =>
        Load(PathOf(id, directory)) is { } node ? Text(node, "Provider") : null;

    /// <summary>Whether <paramref name="name"/> is a name a tab takes: trimmed, 1 to <see cref="MaxName"/> characters, no control characters.</summary>
    public static bool IsName(string? name) =>
        name is { Length: > 0 and <= MaxName } && name == name.Trim() && !name.Any(char.IsControl);

    /// <summary>Whether <paramref name="color"/> is a colour a tab takes: <c>#RRGGBB</c>.</summary>
    public static bool IsColor(string? color) => color is not null && ColorShape().IsMatch(color);

    /// <summary>Sets session <paramref name="id"/>'s tab name and colour: null leaves one as it is, "" clears it (the tab goes back
    /// to its built name, or its login's colour). A name set here is a hand name, so the dashboard's auto-naming leaves it alone.</summary>
    public static TermTabResult Write(string id, string? name, string? color, string? directory = null)
    {
        name = name?.Trim();
        if (name is { Length: > 0 } && !IsName(name)) return TermTabResult.Invalid;
        if (color is { Length: > 0 } && !IsColor(color)) return TermTabResult.Invalid;
        var path = PathOf(id, directory);
        if (!File.Exists(path)) return TermTabResult.NoTab;
        var node = Load(path);
        if (node is null) return TermTabResult.Failed;
        if (name is not null)
        {
            Set(node, "CustomName", name.Length == 0 ? null : name);
            Set(node, "AutoNamed", null);
        }
        if (color is not null) Set(node, "CustomColor", color.Length == 0 ? null : color.ToUpperInvariant());
        try
        {
            var temp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            try
            {
                File.WriteAllText(temp, node.ToJsonString(), new UTF8Encoding(false));
                File.Move(temp, path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                try { File.Delete(temp); } catch (Exception delEx) when (delEx is IOException or UnauthorizedAccessException) { }
                throw;
            }
            return TermTabResult.Saved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return TermTabResult.Failed; }
    }

    private static JsonObject? Load(string path)
    {
        try { return File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return null; }
    }

    /// <summary>A property read the way the dashboard reads the file: its name in any case.</summary>
    private static string? Text(JsonObject node, string key)
    {
        foreach (var (k, v) in node)
            if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase) && v is JsonValue value && value.TryGetValue<string>(out var s) && s.Length > 0)
                return s;
        return null;
    }

    /// <summary>Sets (or, for null, removes) a property, replacing it in whatever case it was written.</summary>
    private static void Set(JsonObject node, string key, string? value)
    {
        foreach (var k in node.Select(p => p.Key).Where(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase)).ToList()) node.Remove(k);
        if (value is not null) node[key] = value;
    }

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex ColorShape();
}
