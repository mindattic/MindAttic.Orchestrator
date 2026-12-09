using System.Text.Json;

namespace MindAttic.Orchestrator.WebShell.Native;

/// <summary>Reads the page's <c>args</c> object; a member that is missing or of another type reads as null.</summary>
internal static class Args
{
    public static JsonElement? Member(JsonElement? args, string name) =>
        args is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty(name, out var member) ? member : null;

    public static string? Text(JsonElement? args, string name) =>
        Member(args, name) is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;

    public static int? Int(JsonElement? args, string name) =>
        Member(args, name) is { ValueKind: JsonValueKind.Number } number && number.TryGetInt32(out var value) ? value : null;

    public static bool? Bool(JsonElement? args, string name) =>
        Member(args, name) is { ValueKind: JsonValueKind.True or JsonValueKind.False } flag ? flag.GetBoolean() : null;
}
