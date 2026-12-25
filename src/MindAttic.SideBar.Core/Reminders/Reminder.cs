using MindAttic.SideBar.Settings;
using System.Globalization;

namespace MindAttic.SideBar.Reminders;

/// <summary>
/// One reminder (M.ORCH-T477): <see cref="Text"/> texted through Psst at <see cref="DueUtc"/> to <see cref="To"/> (a Psst
/// contact or a US number; null is the owner, Psst's own configured number). <see cref="SentUtc"/> is set once it's sent;
/// a failed send is counted and tried again at the daemon's next tick.
/// </summary>
public sealed record Reminder
{
    /// <summary>Its short id: six hex characters, unique in the book.</summary>
    public string Id { get; init; } = "";
    /// <summary>What it says, trimmed; sent as <see cref="Message"/>.</summary>
    public string Text { get; init; } = "";
    /// <summary>When it's to be texted (UTC).</summary>
    public DateTime DueUtc { get; init; }
    /// <summary>Who it's texted to: a Psst contact or a US number; null is the owner.</summary>
    public string? To { get; init; }
    /// <summary>When it was made (UTC).</summary>
    public DateTime CreatedUtc { get; init; }
    /// <summary>When it was texted (UTC); null until then.</summary>
    public DateTime? SentUtc { get; init; }
    /// <summary>How many sends have failed so far.</summary>
    public int Failures { get; init; }
    /// <summary>Why the latest send failed; cleared once it's sent.</summary>
    public string? LastError { get; init; }
    /// <summary>What it's for, when code made it and may replace it (<see cref="ReminderBook.Replace"/>); null for one a person made.</summary>
    public string? Key { get; init; }

    /// <summary>Whether it's still to be sent.</summary>
    public bool Pending => SentUtc is null;

    /// <summary>Who it goes to, as said back: the contact or number, or "you" for the owner.</summary>
    public string ToLabel => To ?? "you";

    /// <summary>The text Psst sends: prefixed, so a reminder reads as one on the phone and never starts like a psst flag.</summary>
    public string Message => $"Reminder: {Text}";
}

/// <summary>A reminder code makes for the owner: the key it's replaced by, what it says and when it's due.</summary>
public sealed record KeyedReminder(string Key, string Text, DateTime DueUtc);

/// <summary>
/// The reminders the daemon owns, in one file (<c>reminders.json</c> in the orchestrator's store) rather than a Task
/// Scheduler task each, as <c>psst sms --schedule</c> makes: so they're listed and cancelled in one place, and a reminder
/// whose time passed while the machine slept or the daemon was off is sent at the daemon's next tick.
/// </summary>
public static class ReminderBook
{
    /// <summary>The store name the reminders are kept under.</summary>
    public const string Name = "reminders";

    /// <summary>How long a sent reminder stays in the file before the daemon drops it.</summary>
    public static TimeSpan KeepSent => Settings.ActivityTunables.ReminderKeepSent;

    /// <summary>Where <paramref name="store"/> keeps the reminders, for messages.</summary>
    public static string PathOf(JsonStore store) => store.Describe(Name);

    /// <summary>Saves a new reminder (under the store's lock, so one added while the daemon marks another sent isn't lost).</summary>
    public static Reminder Add(JsonStore store, string text, DateTime dueUtc, string? to, DateTime nowUtc)
    {
        Reminder added = null!;
        store.Update<List<Reminder>>(Name, list => list.Add(added = new Reminder
        {
            Id = NewId(list),
            Text = text.Trim(),
            DueUtc = dueUtc,
            To = string.IsNullOrWhiteSpace(to) ? null : to.Trim(),
            CreatedUtc = nowUtc,
        }));
        return added;
    }

    /// <summary>Drops every pending reminder whose key starts with <paramref name="keyPrefix"/> and saves <paramref name="reminders"/>
    /// to the owner instead, in one write, so there's never a moment with neither or both.</summary>
    public static void Replace(JsonStore store, string keyPrefix, IReadOnlyList<KeyedReminder> reminders, DateTime nowUtc) =>
        store.Update<List<Reminder>>(Name, list =>
        {
            list.RemoveAll(r => r.Pending && r.Key?.StartsWith(keyPrefix, StringComparison.OrdinalIgnoreCase) == true);
            foreach (var k in reminders) list.Add(Keyed(list, k, nowUtc));
        });

    /// <summary>Whether the book holds a reminder with <paramref name="reminder"/>'s key, pending or sent; when it doesn't and
    /// <paramref name="mayAdd"/>, it's added first.</summary>
    internal static bool Ensure(JsonStore store, KeyedReminder reminder, bool mayAdd, DateTime nowUtc)
    {
        var held = false;
        store.UpdateIfChanged<List<Reminder>>(Name, list =>
        {
            held = list.Any(r => string.Equals(r.Key, reminder.Key, StringComparison.OrdinalIgnoreCase));
            if (held || !mayAdd) return;
            list.Add(Keyed(list, reminder, nowUtc));
            held = true;
        });
        return held;
    }

    private static Reminder Keyed(List<Reminder> list, KeyedReminder k, DateTime nowUtc) =>
        new() { Id = NewId(list), Key = k.Key, Text = k.Text, DueUtc = k.DueUtc, CreatedUtc = nowUtc };

    private static string NewId(List<Reminder> list)
    {
        string id;
        do id = Guid.NewGuid().ToString("N")[..6];
        while (list.Any(r => r.Id.Equals(id, StringComparison.OrdinalIgnoreCase)));
        return id;
    }

    /// <summary>Removes the pending reminder <paramref name="id"/> (any case); false when there's none.</summary>
    public static bool Cancel(JsonStore store, string id)
    {
        var found = false;
        store.Update<List<Reminder>>(Name, list =>
            found = list.RemoveAll(r => r.Pending && r.Id.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase)) > 0);
        return found;
    }

    /// <summary>The reminders not sent yet, soonest first; none when the file is missing or can't be read.</summary>
    public static IReadOnlyList<Reminder> Pending(JsonStore store) =>
        [.. store.Load<List<Reminder>>(Name).Where(r => r.Pending).OrderBy(r => r.DueUtc)];

    /// <summary>"9:00 AM" today, "Tue 9:00 AM" this week, "Tue Nov 3 9:00 AM" past that, and "overdue since ..." once it's past.</summary>
    public static string When(Reminder r, DateTime nowUtc) =>
        r.DueUtc <= nowUtc ? $"overdue since {Formatting.ResetTime(r.DueUtc, nowUtc)}"
        : r.DueUtc - nowUtc > TimeSpan.FromDays(6) ? r.DueUtc.ToLocalTime().ToString("ddd MMM d h:mm tt", CultureInfo.InvariantCulture)
        : Formatting.ResetTime(r.DueUtc, nowUtc);

    /// <summary>One line for the dashboard and the list: when, to whom, what, and why it hasn't gone if a send failed.</summary>
    public static string Describe(Reminder r, DateTime nowUtc) =>
        $"{When(r, nowUtc)} → {r.ToLabel}: {r.Text}" +
        (r.Failures > 0 ? $" (not sent: {r.LastError ?? "failed"}; tried {r.Failures}×)" : "");
}
