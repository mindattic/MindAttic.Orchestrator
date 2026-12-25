using System.Diagnostics;
using System.Text.RegularExpressions;

namespace MindAttic.SideBar.Tickets;

/// <summary>
/// Opens a ticket in Tickets Desktop, where it's viewed, approved, prioritized, assigned, blocked and closed (M.ORCH-T500,
/// M.ORCH-T762: the Orchestrator does none of that itself): every ticket id and title the dashboard shows links there. Starts <c>MindAttic.Tickets.Desktop.exe --root &lt;workspace&gt; --ticket &lt;ID&gt;</c>;
/// Tickets Desktop keeps one window per user, so a second start brings the open one forward with the ticket.
/// </summary>
public static partial class TicketsDesktop
{
    /// <summary>A ticket id as the tickets CLI files them (M.ORCH-T500, AUT-T1): anything else never reaches a command line.</summary>
    [GeneratedRegex(@"^[A-Z][A-Z0-9]*(\.[A-Z0-9]+)*-T\d+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TicketId();

    /// <summary>Whether <paramref name="id"/> is shaped like a ticket id (any case, at most 64 characters), so it's safe to put on Tickets Desktop's command line.</summary>
    public static bool IsTicketId(string? id) => id is { Length: > 0 and <= 64 } && TicketId().IsMatch(id);

    /// <summary>A ticket id inside running text ("M.ORCH-T5 waits for M.TIX-T2"): upper case, as tickets are filed, whole words.</summary>
    [GeneratedRegex(@"(?<![A-Za-z0-9.\-])[A-Z][A-Z0-9]*(?:\.[A-Z0-9]+)*-T\d+(?![A-Za-z0-9])", RegexOptions.CultureInvariant)]
    private static partial Regex TicketIdInText();

    /// <summary>One piece of a line split by <see cref="Split"/>: plain text, or a ticket id (<see cref="TicketId"/> set) that the
    /// dashboard shows as a link into Tickets Desktop.</summary>
    public sealed record Segment(string Text, string? TicketId);

    /// <summary><paramref name="text"/> cut into plain pieces and ticket ids, in order, so every ticket id a message, alert or
    /// status line names can open the ticket in Tickets Desktop (M.ORCH-T762). Empty text gives no pieces.</summary>
    public static IReadOnlyList<Segment> Split(string? text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        var parts = new List<Segment>();
        var at = 0;
        foreach (Match m in TicketIdInText().Matches(text))
        {
            if (m.Index > at) parts.Add(new(text[at..m.Index], null));
            parts.Add(new(m.Value, m.Value));
            at = m.Index + m.Length;
        }
        if (at < text.Length) parts.Add(new(text[at..], null));
        return parts;
    }

    /// <summary>The ticket <paramref name="text"/> is about when it names exactly one (an alert about one ticket opens it); else null.</summary>
    public static string? OnlyTicketIn(string? text) =>
        Split(text).Select(s => s.TicketId).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList() is [var one] ? one : null;

    /// <summary>What Tickets Desktop is started with to open <paramref name="ticketId"/> in <paramref name="workspaceRoot"/>.</summary>
    internal static IReadOnlyList<string> Arguments(string ticketId, string workspaceRoot) =>
        ["--root", workspaceRoot, "--ticket", ticketId.ToUpperInvariant()];

    /// <summary>What Tickets Desktop is started with to open its Roadmap (M.ORCH-T2525, M.TIX-T542) at a repo or ticket
    /// <paramref name="target"/>, or where it was left when null.</summary>
    internal static IReadOnlyList<string> RoadmapArguments(string? target, string workspaceRoot) =>
        target is null ? ["--root", workspaceRoot, "--roadmap"] : ["--root", workspaceRoot, "--roadmap", target];

    /// <summary>Opens <paramref name="ticketId"/> in Tickets Desktop; returns why it couldn't, or null once it's started.</summary>
    public static string? Open(string? ticketId, OrchestratorOptions options) =>
        IsTicketId(ticketId) ? Start(Arguments(ticketId!, options.WorkspaceRoot), options) : $"Not a ticket id: {ticketId}";

    /// <summary>Opens the Roadmap, which lives in Tickets Desktop, at the repo or ticket <paramref name="target"/> (null: where it
    /// was left); returns why it couldn't, or null once it's started. A running Tickets Desktop is handed the target.</summary>
    public static string? OpenRoadmap(string? target, OrchestratorOptions options) =>
        !IsRoadmapTarget(target) ? $"Not a repo or ticket id: {target}" : Start(RoadmapArguments(target, options.WorkspaceRoot), options);

    /// <summary>Whether <paramref name="target"/> may go on Tickets Desktop's command line as the Roadmap's: a repo or ticket id, or
    /// null for where it was left.</summary>
    public static bool IsRoadmapTarget(string? target) =>
        target is null || (target.Length is > 0 and <= 64 && target[0] != '-' && target.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_'));

    /// <summary>What the window process starts to open <paramref name="ticketId"/> (M.ORCH-T4031).</summary>
    public static Ui.Dashboard.HostLaunch OpenLaunch(string ticketId, OrchestratorOptions options) =>
        new(options.TicketsDesktopExe, Arguments(ticketId, options.WorkspaceRoot));

    /// <summary>What the window process starts to open the Roadmap at <paramref name="target"/>, or where it was left when null
    /// (M.ORCH-T4031).</summary>
    public static Ui.Dashboard.HostLaunch RoadmapLaunch(string? target, OrchestratorOptions options) =>
        new(options.TicketsDesktopExe, RoadmapArguments(target, options.WorkspaceRoot));

    /// <summary>What the window process starts to open Tickets Desktop, which brings a running one forward (M.ORCH-T4031).</summary>
    public static Ui.Dashboard.HostLaunch AppLaunch(OrchestratorOptions options) =>
        new(options.TicketsDesktopExe, ["--root", options.WorkspaceRoot]);

    private static string? Start(IReadOnlyList<string> arguments, OrchestratorOptions options)
    {
        if (!File.Exists(options.TicketsDesktopExe))
            return $"Tickets Desktop not found at {options.TicketsDesktopExe} (run MindAttic.Tickets/run.ps1).";

        var psi = new ProcessStartInfo(options.TicketsDesktopExe) { UseShellExecute = false };
        foreach (var a in arguments) psi.ArgumentList.Add(a);
        try
        {
            // Outside the caller's job (M.ORCH-T1691): a ticket opened by a command run in a hosted CLI stays open when that CLI ends.
            Term.Breakaway.Start(psi);
            return null;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return $"Couldn't start Tickets Desktop: {ex.Message}";
        }
    }
}
