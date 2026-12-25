using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using MindAttic.SideBar.Settings;
using Serilog.Events;

namespace MindAttic.SideBar.Reminders;

/// <summary>
/// Renewal reminders for a gateway member token (M.ORCH-T1057): a 365-day token (M.ORCH-T1056) would otherwise lapse without
/// warning a year on. When one is minted, a reminder is kept in the <see cref="ReminderBook"/> for 9:00 local time on each of
/// <see cref="DaysBefore"/> days before it expires, and the daemon sends them like any other (M.ORCH-T5694). Minting a member's
/// token again replaces their pending ones. They name the member and the date; the token itself is never stored or said.
/// </summary>
public static class GatewayTokenReminders
{
    /// <summary>How many days before a token expires each reminder is due.</summary>
    public static readonly int[] DaysBefore = [30, 14, 7, 5, 3, 2, 1];

    /// <summary>What every one of <paramref name="member"/>'s reminder keys starts with.</summary>
    internal static string KeyPrefix(string member) => $"gateway-token:{member.ToLowerInvariant()}:";

    /// <summary>The key of <paramref name="member"/>'s reminder <paramref name="days"/> days before expiry.</summary>
    internal static string Key(string member, int days) => $"{KeyPrefix(member)}{days}d";

    /// <summary>What a reminder says. The date only, not how many days are left: one can be sent late (the PC was off).</summary>
    internal static string Text(string member, DateTime expiresLocal) =>
        $"Renew the Orchestrator gateway token for {member}: it expires {expiresLocal.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}. " +
        $"Run: orchestrator gateway token {member}";

    /// <summary>The reminders for <paramref name="member"/>'s token expiring at <paramref name="expiresUtc"/>, those still in the
    /// future at <paramref name="nowUtc"/>.</summary>
    public static IReadOnlyList<KeyedReminder> Plan(string member, DateTime expiresUtc, DateTime nowUtc)
    {
        var expiresLocal = expiresUtc.ToLocalTime();
        return [.. DaysBefore
            .Select(days => new KeyedReminder(Key(member, days), Text(member, expiresLocal), expiresLocal.Date.AddDays(-days).AddHours(9).ToUniversalTime()))
            .Where(r => r.DueUtc > nowUtc)];
    }

    /// <summary>Keeps <paramref name="member"/>'s reminders in place of any still pending for them, in one write; how many.</summary>
    public static int Schedule(JsonStore store, string member, DateTime expiresUtc, DateTime nowUtc)
    {
        var plan = Plan(member, expiresUtc, nowUtc);
        ReminderBook.Replace(store, KeyPrefix(member), plan, nowUtc);
        return plan.Count;
    }
}

/// <summary>
/// Takes over the renewal reminders that were scheduled with <c>psst remind</c> before M.ORCH-T5694, so each still comes, once.
/// A job is touched only when its name, its recipient, its whole message and its date are all exactly what that code wrote; any
/// other Psst reminder is left alone. For each one, in this order:
/// <list type="number">
/// <item>The book gets the reminder, unless it already holds that member's for that lead time (the token was minted again, or an
/// earlier pass got this far).</item>
/// <item>Psst's job is cancelled. If it can't be, that's said, the book's stays, and it's tried again later: a repeat beats a
/// lost reminder.</item>
/// </list>
/// One about to fire (or already past, which Windows runs when the PC is next on) and not in the book is left to Psst, so the two
/// never both send it. With no such job left, a pass is one look in Psst's folder and starts no process.
/// </summary>
internal sealed partial class GatewayTokenTakeover(JsonStore store, OwnerMessages owner, Action<LogEventLevel, string> say, string scheduledDirectory)
{
    /// <summary>A job due sooner than this is left to Psst: its cancel could still be running when it fires.</summary>
    internal static readonly TimeSpan LeaveToPsst = 2 * PsstClient.CancelTimeout;

    private readonly HashSet<string> settled = new(StringComparer.OrdinalIgnoreCase); // cancelled, though Psst's file about it stayed
    private readonly HashSet<string> warned = new(StringComparer.OrdinalIgnoreCase);
    private DateTime againUtc;

    /// <summary>One job Psst holds: its name, whose token it's about, and when it fires.</summary>
    internal sealed record Job(string Name, string Member, int Days, DateTime ExpiresLocal, DateTime FiresUtc);

    /// <summary>The clock, read again before each job: a cancel can take a while.</summary>
    internal Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;

    public void Tick()
    {
        if (UtcNow() < againUtc) return;
        foreach (var job in Jobs())
        {
            var key = GatewayTokenReminders.Key(job.Member, job.Days);
            var now = UtcNow();
            var mayAdd = job.FiresUtc > now + LeaveToPsst;
            if (!ReminderBook.Ensure(store, new(key, GatewayTokenReminders.Text(job.Member, job.ExpiresLocal), job.FiresUtc), mayAdd, now)) continue;

            var (gone, detail, timedOut) = owner.CancelScheduled(job.Name);
            if (gone)
            {
                settled.Add(job.Name);
                warned.Remove(job.Name);
                say(LogEventLevel.Information, $"reminders: {job.Name} is the daemon's now; Psst's own is cancelled");
                continue;
            }
            againUtc = UtcNow() + ReminderSender.AfterTimeout;
            if (warned.Add(job.Name))
                say(LogEventLevel.Warning, $"reminders: couldn't cancel Psst's own {job.Name} ({detail}); the daemon's stays, so it may come twice. Trying again every {ReminderSender.AfterTimeout.TotalMinutes:0} minutes");
            if (timedOut) return;
        }
    }

    private List<Job> Jobs()
    {
        if (!Directory.Exists(scheduledDirectory)) return [];
        return [.. Directory.EnumerateFiles(scheduledDirectory, "gateway-token-*.json")
            .Where(f => !settled.Contains(Path.GetFileNameWithoutExtension(f)))
            .Select(Read).OfType<Job>().OrderBy(j => j.FiresUtc)];
    }

    /// <summary>The job Psst's file describes, or null when it isn't certainly one of ours.</summary>
    internal static Job? Read(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            string Field(string name) => doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            var name = Field("id");
            if (name != Path.GetFileNameWithoutExtension(path) || Field("recipient") != "default recipient") return null;
            var m = Message().Match(Field("message"));
            if (!m.Success || !int.TryParse(m.Groups["days"].Value, out var days) || !GatewayTokenReminders.DaysBefore.Contains(days)) return null;
            var member = m.Groups["member"].Value;
            if (name != $"gateway-token-{Slug(member)}-{days}d") return null;
            if (!DateTime.TryParseExact(m.Groups["expires"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var expires)
                || !DateTimeOffset.TryParse(Field("fireTime"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var fires)
                || fires.DateTime != expires.AddDays(-days).AddHours(9)) return null;
            return new(name, member, days, expires, fires.UtcDateTime);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return null; }
    }

    /// <summary>A member as the old job names spelled them.</summary>
    private static string Slug(string s) => new([.. s.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-')]);

    [GeneratedRegex(@"\ARenew the Orchestrator gateway token for (?<member>\S+): it expires (?<expires>\d{4}-\d\d-\d\d) \(in (?<days>\d{1,2}) days?\)\. Run: orchestrator gateway token \k<member>\z", RegexOptions.CultureInvariant)]
    private static partial Regex Message();
}
