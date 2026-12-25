using System.Globalization;
using MindAttic.Tickets.Data;

namespace MindAttic.SideBar.Tickets;

/// <summary>What the ticket review proposes about an open ticket (M.ORCH-T5560, <c>tickets ticket review --judge</c>), until the
/// owner accepts or declines it.</summary>
/// <param name="TicketId">The ticket it would close, or the feature it would rank.</param>
/// <param name="Text">What is proposed and why, "obsolete, replaced by X: reason" or "rank N: reason"; what the label alone says
/// when the history doesn't have it.</param>
/// <param name="SinceUtc">When it was proposed; null when the history doesn't say.</param>
public sealed record ReviewProposal(string TicketId, string Text, DateTime? SinceUtc)
{
    /// <summary>The label of a ticket the review would close as obsolete.</summary>
    public const string ObsoleteLabel = "proposed-obsolete";

    /// <summary>The label of a feature the review would give another rank.</summary>
    public const string RankLabel = "proposed-rank";

    // The review's answers are kept in the history under this field, a proposal as "proposed ...".
    private const string Field = "review", Proposed = "proposed ";

    /// <summary>The proposals on the tickets of <paramref name="open"/> that <paramref name="labels"/> mark, by id: one history
    /// read for each, and none without a proposal.</summary>
    internal static IReadOnlyList<ReviewProposal> Read(TicketsDb db, IReadOnlySet<string> open, IReadOnlyDictionary<string, IReadOnlyList<string>> labels) =>
        [.. labels.Where(l => open.Contains(l.Key)).OrderBy(l => l.Key, StringComparer.OrdinalIgnoreCase)
            .Select(l => (Id: l.Key, Label: l.Value.FirstOrDefault(v => v is ObsoleteLabel or RankLabel)))
            .Where(l => l.Label is not null)
            .Select(l => Of(l.Id, l.Label!, db.History(l.Id)))];

    /// <summary>The last proposal in <paramref name="history"/> (oldest first) of a ticket carrying <paramref name="label"/>.</summary>
    internal static ReviewProposal Of(string id, string label, IReadOnlyList<TicketEvent> history)
    {
        var said = history.LastOrDefault(e => e.Field == Field && e.New?.StartsWith(Proposed, StringComparison.Ordinal) == true);
        if (said is null) return new(id, label == RankLabel ? "another rank" : "obsolete", null);
        return new(id, said.New![Proposed.Length..],
            DateTime.TryParse(said.At, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at) ? at : null);
    }
}
