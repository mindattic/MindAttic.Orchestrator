using System.Text;
using System.Text.RegularExpressions;

namespace MindAttic.Orchestrator.Client.Routing;

/// <summary>The top-level areas (the Code, Tickets and Flow tabs), each the first segment of its routes.</summary>
public enum OrchestratorArea
{
    /// <summary>The logins, their CLIs and the panels: <c>code/</c>.</summary>
    Code,
    /// <summary>The tickets: <c>tickets</c>.</summary>
    Tickets,
    /// <summary>The flow: <c>flow</c>.</summary>
    Flow,
}

/// <summary>
/// The Orchestrator's routes (M.ORCH-T4360), the grammar Electron's <c>src/shared/deeplink.ts</c> reads and writes, so a
/// route means the same page in every frontend. The Code area's login/{email}, cli/{tabId} and panel/{name} sit under
/// code/ (M.ORCH-T3869); the Tickets area is tickets or tickets/{id} and the Flow area flow.
/// <c>orchestrator://code/cli/abc</c>, <c>#/code/cli/abc</c>, <c>/code/cli/abc</c> and <c>code/cli/abc</c> are the same
/// route, and so is a link from before the areas, <c>orchestrator://cli/abc</c>.
/// </summary>
public abstract partial record OrchestratorRoute
{
    /// <summary>The scheme of a deep link.</summary>
    public const string DeepLinkScheme = "orchestrator";

    private OrchestratorRoute() { }

    /// <summary>A login's page.</summary>
    public sealed record Login(string Email) : OrchestratorRoute;

    /// <summary>A CLI's tab; a peer's tab id holds a slash, which <see cref="Path"/> percent-encodes.</summary>
    public sealed record Cli(string TabId) : OrchestratorRoute;

    /// <summary>A panel by its route name (<see cref="OrchestratorPanels"/>).</summary>
    public sealed record Panel(string Name) : OrchestratorRoute;

    /// <summary>The Tickets area, at the ticket <paramref name="Id"/> when it has one.</summary>
    public sealed record Tickets(string? Id = null) : OrchestratorRoute;

    /// <summary>The Flow area.</summary>
    public sealed record Flow : OrchestratorRoute;

    /// <summary>The Code area's Variants page, Electron's <c>/code/variants</c>: what only the Orchestrator draws.</summary>
    public sealed record Variants : OrchestratorRoute;

    /// <summary>The area the route opens.</summary>
    public OrchestratorArea Area => AreaOf(this);

    /// <summary>The area <paramref name="route"/> opens.</summary>
    public static OrchestratorArea AreaOf(OrchestratorRoute route) => route switch
    {
        Tickets => OrchestratorArea.Tickets,
        Flow => OrchestratorArea.Flow,
        _ => OrchestratorArea.Code,
    };

    /// <summary>A ticket id as the tickets CLI files them (Core's TicketsDesktop.IsTicketId).</summary>
    public static bool IsTicketId(string? id) => id is { Length: > 0 and <= 64 } && TicketId().IsMatch(id);

    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9]*(?:\.[A-Za-z0-9]+)*-[Tt][0-9]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex TicketId();

    /// <summary>The route <paramref name="text"/> names, or null when it names none of them.</summary>
    public static OrchestratorRoute? Parse(string? text)
    {
        if (text is null) return null;
        var rest = text.Trim();
        const string scheme = DeepLinkScheme + ":";
        if (rest.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) rest = rest[scheme.Length..];
        else if (rest.StartsWith('#')) rest = rest[1..];
        var cut = rest.IndexOfAny(['?', '#']);
        if (cut >= 0) rest = rest[..cut];
        var segments = rest.Trim('/').Split('/');
        var area = segments[0].ToLowerInvariant();
        if (area == "flow") return segments.Length == 1 ? new Flow() : null;
        if (area == "tickets")
        {
            if (segments.Length == 1) return new Tickets();
            var id = segments.Length == 2 ? Decode(segments[1]) : null;
            return IsTicketId(id) ? new Tickets(id!.ToUpperInvariant()) : null;
        }
        if (area == "code") segments = segments[1..];
        if (segments is ["variants"]) return new Variants();
        if (segments.Length != 2) return null;
        var value = Decode(segments[1]);
        if (string.IsNullOrEmpty(value)) return null;
        return segments[0].ToLowerInvariant() switch
        {
            "login" => new Login(value),
            "cli" => new Cli(value),
            "panel" => new Panel(value),
            _ => null,
        };
    }

    /// <summary>The route's path, e.g. "/code/cli/abc" or "/tickets/M.ORCH-T1"; <see cref="Parse"/> reads it back.</summary>
    public string Path() => this switch
    {
        Flow => "/flow",
        Variants => "/code/variants",
        Tickets { Id: null or "" } => "/tickets",
        Tickets tickets => $"/tickets/{Encode(tickets.Id!)}",
        Login login => $"/code/login/{Encode(login.Email)}",
        Cli cli => $"/code/cli/{Encode(cli.TabId)}",
        Panel panel => $"/code/panel/{Encode(panel.Name)}",
        _ => throw new InvalidOperationException($"No path for {GetType().Name}."),
    };

    /// <summary>The route as an orchestrator:// deep link, e.g. "orchestrator://code/cli/abc".</summary>
    public string DeepLink() => $"{DeepLinkScheme}:/{Path()}";

    /// <summary>The segment as JavaScript's encodeURIComponent writes it, which leaves <c>! * ' ( )</c> as they are.</summary>
    private static string Encode(string value) =>
        Uri.EscapeDataString(value).Replace("%21", "!").Replace("%2A", "*").Replace("%27", "'").Replace("%28", "(").Replace("%29", ")");

    /// <summary>The segment as JavaScript's decodeURIComponent reads it: null for a % without two hex digits or bytes that aren't UTF-8.</summary>
    private static string? Decode(string segment)
    {
        if (!segment.Contains('%')) return segment;
        var text = new StringBuilder(segment.Length);
        var bytes = new List<byte>();
        for (var i = 0; i < segment.Length; i++)
        {
            if (segment[i] == '%')
            {
                if (i + 2 >= segment.Length) return null;
                if (!char.IsAsciiHexDigit(segment[i + 1]) || !char.IsAsciiHexDigit(segment[i + 2])) return null;
                bytes.Add(Convert.ToByte(segment.Substring(i + 1, 2), 16));
                i += 2;
                continue;
            }
            if (!Flush(bytes, text)) return null;
            text.Append(segment[i]);
        }
        return Flush(bytes, text) ? text.ToString() : null;
    }

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static bool Flush(List<byte> bytes, StringBuilder text)
    {
        if (bytes.Count == 0) return true;
        try
        {
            text.Append(StrictUtf8.GetString(bytes.ToArray()));
        }
        catch (ArgumentException)
        {
            return false;
        }
        bytes.Clear();
        return true;
    }
}

/// <summary>The dashboard's panels by route name (panel/{name}), as Electron's <c>renderer/app/routes.ts</c> names them.</summary>
public static class OrchestratorPanels
{
    /// <summary>Each panel's route name and title, in the order the menus list them.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> All { get; } =
    [
        new("inbox", "Inbox"),
        new("notifications", "Notifications"),
        new("plans", "Plans"),
        new("phases", "Phases"),
        new("prompts", "Prompt queue"),
        new("assigned", "Assigned work"),
        new("agents", "Agents"),
        new("repos", "Repos"),
        new("activity", "Live activity"),
        new("hostStats", "Host stats"),
        new("users", "User Management"),
        new("people", "Users"),
        new("orgs", "Organizations and billing"),
        new("dashboard", "Dashboard"),
        new("pacing", "Pacing and allocation"),
        new("guard", "Memory guard"),
        new("unattended", "Unattended"),
        new("wall", "Team Wall"),
    ];

    private static readonly Dictionary<string, string> Titles = new(All, StringComparer.Ordinal);

    private static readonly HashSet<string> Modal = new(StringComparer.Ordinal) { "inbox", "notifications", "plans", "users", "people", "orgs" };

    /// <summary>The panel's title, or null for a name no panel has.</summary>
    public static string? Title(string? name) => name is not null && Titles.TryGetValue(name, out var title) ? title : null;

    /// <summary>Whether the panel opens as a modal over the page that was shown.</summary>
    public static bool IsModal(string? name) => name is not null && Modal.Contains(name);
}
