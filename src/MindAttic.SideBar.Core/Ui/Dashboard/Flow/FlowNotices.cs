using System.Security.Cryptography;
using System.Text;
using MindAttic.SideBar.Flow;
using MindAttic.SideBar.Health;
using MindAttic.SideBar.Ui.Contract;
using MindAttic.SideBar.Ui.Dashboard.Notices;
using ToastRow = MindAttic.SideBar.Ui.Dashboard.Notices.ToastRow;

namespace MindAttic.SideBar.Ui.Dashboard.Flow;

/// <summary>
/// Notices from flow.health (M.ORCH-T3982): each node, edge or login that stays unhealthy for <paramref name="after"/> raises one
/// shared toast through the notices model (<paramref name="publish"/>, as <see cref="NoticesModel.Publish"/>), never again while it
/// stays unhealthy, and the toast is cleared (<paramref name="clear"/>, as <see cref="NoticesModel.MarkRead"/>) once it no longer is.
/// One that recovers sooner raises none. Degraded raises nothing. The toast's id comes from the cause, so two nodes grading the same
/// edge share one toast.
/// </summary>
public sealed class FlowNotices(Func<TimeSpan> after, Func<string, ToastRow, bool> publish, Func<IEnumerable<string>, bool> clear) : IDisposable
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, DateTime> badSince = new(StringComparer.Ordinal);
    private readonly HashSet<string> raised = new(StringComparer.Ordinal);
    private IDisposable? timer;
    private Action? unfollow;

    /// <summary>Checks <paramref name="health"/>'s grading on each change and once per <paramref name="every"/>, so a cause that
    /// stays unhealthy past the wait raises its notice with no further change, until disposed.</summary>
    public void Follow(FlowHealthModel health, TimeSpan every, TimeProvider? clock = null)
    {
        var time = clock ?? TimeProvider.System;
        void OnChanged() => Check(health.Current, time.GetUtcNow().UtcDateTime);
        health.Changed += OnChanged;
        var period = every > TimeSpan.Zero ? every : TimeSpan.FromSeconds(1);
        lock (gate)
        {
            unfollow += () => health.Changed -= OnChanged;
            timer?.Dispose();
            timer = clock is null ? new BackgroundPoll(OnChanged, () => period, now: false) : clock.CreateTimer(_ => OnChanged(), null, period, period);
        }
    }

    /// <summary>One pass over <paramref name="slice"/> at <paramref name="nowUtc"/>: raises the notice of each cause unhealthy for
    /// the wait and not yet raised, and clears each raised one no longer unhealthy. Never throws.</summary>
    public void Check(FlowHealthSlice slice, DateTime nowUtc)
    {
        try
        {
            var bad = Unhealthy(slice);
            var wait = after();
            lock (gate)
            {
                foreach (var cause in badSince.Keys.Where(c => !bad.ContainsKey(c)).ToList()) badSince.Remove(cause);
                var cleared = raised.Where(c => !bad.ContainsKey(c)).ToList();
                if (cleared.Count > 0)
                {
                    clear([.. cleared.Select(IdOf)]);
                    raised.ExceptWith(cleared);
                }
                foreach (var (cause, (title, reason)) in bad)
                {
                    if (!badSince.TryGetValue(cause, out var since)) badSince[cause] = since = nowUtc;
                    if (raised.Contains(cause) || nowUtc - since < wait) continue;
                    publish(IdOf(cause), new ToastRow(title, reason.Length > 0 ? reason : "unhealthy", "over", nowUtc));
                    raised.Add(cause);
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "The Flow health notices couldn't be worked out");
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            timer?.Dispose();
            timer = null;
            unfollow?.Invoke();
            unfollow = null;
        }
    }

    /// <summary>Each unhealthy node, edge and login in <paramref name="slice"/> by its cause, with its toast's title and reason.</summary>
    public static Dictionary<string, (string Title, string Reason)> Unhealthy(FlowHealthSlice slice)
    {
        var bad = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        void Add(string kind, string label, IReadOnlyDictionary<string, FlowHealthEntry> entries)
        {
            foreach (var (id, entry) in entries)
                if (entry.Grade == FlowHealth.ToWire(HealthGrade.Unhealthy)) bad[$"{kind}|{id}"] = ($"Flow: {label} {id} unhealthy", entry.Reason);
        }
        Add("node", "box", slice.Nodes);
        Add("edge", "link", slice.Edges);
        Add("login", "login", slice.Logins);
        return bad;
    }

    /// <summary>The shared toast id of <paramref name="cause"/>: the same on every node.</summary>
    public static string IdOf(string cause) => "flow-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cause)))[..16].ToLowerInvariant();
}
