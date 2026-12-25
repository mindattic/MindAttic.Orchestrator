using MindAttic.SideBar.Scheduling;
using MindAttic.SideBar.Settings;
using Serilog.Events;

namespace MindAttic.SideBar.Reminders;

/// <summary>A message to the owner kept back over their quiet hours: which way it goes, and what it says.</summary>
public sealed record HeldOwnerMessage(string Channel, string? To, string Title, string Message, DateTime AtUtc);

/// <summary>What the store keeps for <see cref="OwnerMessages"/>, so every process that sends goes by one record.</summary>
public sealed class OwnerMessageBook
{
    /// <summary>When each message last went out, by channel and key; only kept while a repeat window is set.</summary>
    public Dictionary<string, DateTime> Sent { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The messages waiting for quiet hours to end, oldest first.</summary>
    public List<HeldOwnerMessage> Held { get; set; } = [];
}

/// <summary>
/// The one sender of messages to the owner (M.ORCH-T4998): the push (<see cref="Alert"/>, to
/// <see cref="OrchestratorSettings.NotifyUrl"/>), the Psst text (<see cref="Text"/>, to
/// <see cref="OrchestratorSettings.PsstAlertTo"/>) and a reminder at the time it was set for (<see cref="SendTimed"/>). The daemon
/// and the CLI both send through it, and one rule decides what goes out:
/// <list type="bullet">
/// <item>An urgent message always goes, at once.</item>
/// <item>Any other is dropped when the same one went out within <see cref="OrchestratorSettings.OwnerDedupeMinutes"/>.</item>
/// <item>Any other in <see cref="OrchestratorSettings.OwnerQuietHours"/> is held, and the daemon's <see cref="Flush"/> sends what
/// was held as one message per channel once they end.</item>
/// </list>
/// Both settings are off by default. When the record can't be read or saved the message goes out: a repeat beats a lost alert.
/// </summary>
public sealed class OwnerMessages(JsonStore store, IProcessRunner runner, Action<LogEventLevel, string> say, Action<string, string, bool>? sink = null)
{
    /// <summary>The <c>state</c> row the <see cref="OwnerMessageBook"/> is kept in.</summary>
    public const string StateName = "owner-messages";

    private const string PushChannel = "push";
    private const string TextChannel = "text";
    private const string TextPrefix = "SideBar: ";

    private enum Verdict { Send, Held, Repeat }

    private readonly Notifier notifier = new();
    private readonly PsstClient psst = new(runner);
    private readonly PsstAlerts texts = new(new PsstClient(runner), say);
    private OrchestratorSettings? settings;
    private bool nothingHeld;
    private DateTime flushAgainUtc;

    /// <summary>The settings it goes by. The daemon sets them each tick; a one-off sender reads them from the store. Ones that
    /// can't be read aren't kept, so the next message looks again.</summary>
    public OrchestratorSettings Settings
    {
        get => settings ?? (store.TryLoadSettings(out var s) ? settings = s : new());
        set => settings = value;
    }

    /// <summary>The clock; a test's stands in for it.</summary>
    internal Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;

    /// <summary>Pushes an alert. <paramref name="key"/> names it for the repeat rule (its title and message when null); give one
    /// to a message that repeats on purpose. True when it was delivered, held for later or already said.</summary>
    public Task<bool> Alert(string title, string message, bool urgent = false, string? key = null)
    {
        if (sink is null && string.IsNullOrWhiteSpace(Settings.NotifyUrl)) return Task.FromResult(false);
        key ??= $"{title}|{message}";
        return Admit(PushChannel, key, null, title, message, urgent) == Verdict.Send ? Push(title, message, urgent, key) : Task.FromResult(true);
    }

    /// <summary>Texts the alert recipient of <paramref name="s"/> through Psst on its own thread; <paramref name="what"/> says what
    /// it's about, for the log. Null when nothing was sent: no recipient, held, a repeat, or one for the key still in flight.</summary>
    public Task? Text(OrchestratorSettings s, string key, string text, string what, bool urgent = false)
    {
        Settings = s;
        if (string.IsNullOrWhiteSpace(s.PsstAlertTo)) return null;
        if (Admit(TextChannel, key, s.PsstAlertTo, what, text, urgent) != Verdict.Send) return null;
        return texts.Send(key, s.PsstAlertTo, text, what) is { } sending ? Settle(sending, TextChannel, key, urgent) : null;
    }

    /// <summary>Whether Psst can send, and the owner's own number.</summary>
    public PsstStatus Probe() => psst.Probe();

    /// <summary>Texts a reminder to whoever it's for, and waits for it. Quiet hours and the repeat rule don't apply: somebody chose
    /// its time, and <see cref="ReminderSender"/> marks each one sent.</summary>
    public (bool Sent, string Detail, bool TimedOut) SendTimed(string to, string text) => psst.Send(to, text);

    /// <summary>Cancels a job Psst itself scheduled, for the reminders the daemon took over (<see cref="GatewayTokenTakeover"/>).</summary>
    internal (bool Gone, string Detail, bool TimedOut) CancelScheduled(string name) => psst.CancelScheduled(name);

    /// <summary>Pushes a test alert to <paramref name="url"/>, whatever the hour: the owner is asking for it now.</summary>
    public Task<bool> Test(string url) => notifier.SendAsync(url, "MindAttic SideBar", "Alerts will arrive here.");

    /// <summary>Sends what quiet hours held once they're over, one message per channel and recipient; the daemon's tick calls it.
    /// What couldn't be sent is held again, and tried after <see cref="ActivityTunables.ReminderAfterTimeout"/>.</summary>
    public void Flush()
    {
        var s = Settings;
        var now = UtcNow();
        if (s.OwnerQuietHours.Count > 0) nothingHeld = false;
        if (nothingHeld || now < flushAgainUtc || QuietHours.Active(s.OwnerQuietHours, now.ToLocalTime()) is not null) return;
        try
        {
            if (!store.TryLoad<OwnerMessageBook>(StateName, out var book)) return;
            if (book.Held.Count == 0) { nothingHeld = true; return; }
            // Taken under the store's lock, so two daemons never both send them.
            List<HeldOwnerMessage> held = [];
            store.Update<OwnerMessageBook>(StateName, b => { held = [.. b.Held]; b.Held.Clear(); });
            foreach (var group in held.GroupBy(h => (h.Channel, h.To))) _ = Release([.. group], s);
        }
        catch (Exception ex) { say(LogEventLevel.Warning, $"owner messages: couldn't send what quiet hours held (retrying next tick): {ex.Message}"); }
    }

    private async Task Release(List<HeldOwnerMessage> held, OrchestratorSettings s)
    {
        var push = held[0].Channel == PushChannel;
        if (push && sink is null && string.IsNullOrWhiteSpace(s.NotifyUrl)) return;
        var title = held.Count == 1 ? held[0].Title : $"{held.Count} messages from your quiet hours";
        var body = Digest(held, Math.Max(1, s.OwnerDigestLines), push);
        var sent = push
            ? await Push(title, body, false, null)
            : await (texts.Send("held", held[0].To!, TextPrefix + body, $"{held.Count} message(s) waited over quiet hours") ?? Task.FromResult(false));
        if (sent) return;
        flushAgainUtc = UtcNow() + ActivityTunables.ReminderAfterTimeout;
        nothingHeld = false;
        try { store.Update<OwnerMessageBook>(StateName, b => b.Held.InsertRange(0, held)); }
        catch (Exception ex) { say(LogEventLevel.Warning, $"owner messages: {held.Count} held message(s) couldn't be sent or kept: {ex.Message}"); }
    }

    /// <summary>The latest <paramref name="lines"/> of <paramref name="held"/>, each with its local time, and how many more there were.</summary>
    private static string Digest(List<HeldOwnerMessage> held, int lines, bool push)
    {
        var shown = held.TakeLast(lines).Select(h =>
        {
            var message = h.Message.StartsWith(TextPrefix, StringComparison.Ordinal) ? h.Message[TextPrefix.Length..] : h.Message;
            return $"{h.AtUtc.ToLocalTime():HH:mm} {(push && held.Count > 1 ? $"{h.Title}: " : "")}{message}";
        }).ToList();
        if (held.Count > shown.Count) shown.Add($"and {held.Count - shown.Count} earlier, in the daemon's log");
        return string.Join(push ? "\n" : " | ", shown);
    }

    /// <summary>The one rule: whether this message goes now, waits for quiet hours to end, or was just said.</summary>
    private Verdict Admit(string channel, string key, string? to, string title, string message, bool urgent)
    {
        var s = Settings;
        var now = UtcNow();
        var window = TimeSpan.FromMinutes(Math.Max(0, s.OwnerDedupeMinutes));
        if (urgent)
        {
            // What follows an urgent message is news again (it recovered, it's back), so no earlier one silences it.
            // On its own task: a slow database never holds an urgent message up.
            if (window > TimeSpan.Zero) _ = Task.Run(() => Change(b => Drop(b, k => k.StartsWith(channel + "|", StringComparison.OrdinalIgnoreCase))));
            return Verdict.Send;
        }
        var quiet = QuietHours.Active(s.OwnerQuietHours, now.ToLocalTime());
        if (window == TimeSpan.Zero && quiet is null) return Verdict.Send;

        var verdict = Verdict.Send;
        var kept = Change(b =>
        {
            verdict = Verdict.Send;
            Drop(b, k => now - b.Sent[k] >= window);
            if (window > TimeSpan.Zero && !b.Sent.TryAdd($"{channel}|{key}", now)) { verdict = Verdict.Repeat; return; }
            if (quiet is null) return;
            verdict = Verdict.Held;
            if (!b.Held.Any(h => h.Channel == channel && h.To == to && h.Title == title && h.Message == message))
                b.Held.Add(new(channel, to, title, message, now));
        });
        if (!kept) return Verdict.Send;
        if (verdict != Verdict.Send)
            say(LogEventLevel.Information, $"owner messages: {channel} {(verdict == Verdict.Held ? $"held until quiet hours ({quiet}) end" : $"not repeated within {window.TotalMinutes:0} min")}: {title}: {message}");
        return verdict;
    }

    private async Task<bool> Push(string title, string message, bool urgent, string? key)
    {
        if (sink is not null) { sink(title, message, urgent); return true; }
        var sending = notifier.SendAsync(Settings.NotifyUrl, title, message, urgent);
        return key is null ? await sending : await Settle(sending, PushChannel, key, urgent);
    }

    /// <summary>Waits a send out; one that failed was never said, so the repeat rule forgets it.</summary>
    private async Task<bool> Settle(Task<bool> sending, string channel, string key, bool urgent)
    {
        var sent = await sending;
        if (!sent && !urgent && Settings.OwnerDedupeMinutes > 0) Change(b => b.Sent.Remove($"{channel}|{key}"));
        return sent;
    }

    private static void Drop(OwnerMessageBook book, Func<string, bool> which)
    {
        foreach (var key in book.Sent.Keys.Where(which).ToList()) book.Sent.Remove(key);
    }

    private bool Change(Action<OwnerMessageBook> change)
    {
        try { store.Update(StateName, change); return true; }
        catch (Exception ex)
        {
            say(LogEventLevel.Warning, $"owner messages: couldn't keep the record of what was sent: {ex.Message}");
            return false;
        }
    }
}
