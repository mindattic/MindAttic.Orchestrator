using System.Collections.Concurrent;
using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Ui.Dashboard.Sidebar;

/// <summary>
/// The mesh read in Core (M.ORCH-T4030), so UiHost lays out the sidebar's other machines and the login cards take the other nodes'
/// roster readings with no WPF: once started, a <see cref="BackgroundPoll"/> reading every
/// <see cref="OrchestratorSettings.MeshDashboardReadSeconds"/>, or the poll interval when that is longer, kept as <see cref="Last"/> and raised as <see cref="Passed"/>. Outside a mesh nothing is read.
/// </summary>
public sealed class MeshFeed(DashboardModel model, Func<DateTime, MeshDashboardRead?> read) : IDisposable
{
    private BackgroundPoll? poll;
    private volatile MeshDashboardRead? last;

    /// <summary>The last read that landed; null outside a mesh or before the first.</summary>
    public MeshDashboardRead? Last => last;

    /// <summary>Since when the shared database hasn't answered; null while it answers.</summary>
    public DateTime? DownSince { get; private set; }

    /// <summary>Each login's last remote start's or stop's answer on another machine, by <see cref="SidebarRules.SaidKey"/>.</summary>
    public ConcurrentDictionary<string, string> Said { get; } = new(StringComparer.Ordinal);

    /// <summary>Raised on the read's thread after each read that landed.</summary>
    public event Action<MeshDashboardRead>? Passed;

    /// <summary>Raised on the read's thread when the shared database stops answering (<see cref="DownSince"/> starts), so what was
    /// last read isn't shown as current.</summary>
    public event Action? WentDown;

    /// <summary>Reads now and then every read interval.</summary>
    public void Start() => poll ??= new(Tick, Interval, overNetwork: true);

    /// <summary>One read. Never throws; a read that fails keeps the last one and starts <see cref="DownSince"/>'s clock.</summary>
    public void Tick()
    {
        try
        {
            if (read(DateTime.UtcNow) is { } r)
            {
                last = r;
                DownSince = null;
                Passed?.Invoke(r);
            }
        }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException or MeshStoreException)
        {
            if (DownSince is not null) return;
            DownSince = DateTime.Now;
            WentDown?.Invoke();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "The mesh couldn't be read");
        }
    }

    private TimeSpan Interval() =>
        OrchestratorSettings.SecondsSpan(model.Store.TryLoadSettings(out var s) ? s.MeshDashboardReadSeconds : new OrchestratorSettings().MeshDashboardReadSeconds, 1);

    /// <summary>Stops the reads.</summary>
    public void Dispose() => poll?.Dispose();

    /// <summary>The mesh as <paramref name="model"/>'s machine is configured for it, catching the shared UI state up first; null with
    /// no mesh config, so a host outside a mesh reads no mesh database and makes no shared UI replica. While the WPF dashboard isn't
    /// running it publishes this machine's logins' usage from the login cards first (M.ORCH-T4051), as WPF's own mesh read does when it
    /// is, so the two never both publish.</summary>
    public static Func<DateTime, MeshDashboardRead?> Reader(DashboardModel model) => _ =>
    {
        if (MeshConfig.Load() is not { } config) return null;
        var settings = model.Store.TryLoadSettings(out var s) ? s : new OrchestratorSettings();
        model.MeshUi.Tick();
        IReadOnlyList<AccountRow>? local = null;
        try { local = AccountRoster.Load(model.Aggregator.Db); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Data.Common.DbException and not Microsoft.Data.SqlClient.SqlException) { }
        return MeshDashboardRead.Read(config, settings, local, MindAttic.SideBar.Sessions.DashboardPresence.IsUp() ? null : UsageOf(model.Logins.Logins));
    };

    /// <summary>Each login card with a login as the other nodes are told of it (M.ORCH-T2814): its name, its weekly and 5-hour figures
    /// and their resets while signed in, its title and status alone while signed out, as WPF's tabs publish themselves; and the plan its
    /// sign-in names (M.ORCH-T5329), so another node's Resources can say what kind of account it is.</summary>
    public static IReadOnlyList<MeshLogins.LocalUsage> UsageOf(IEnumerable<Logins.LoginCard> cards) =>
        [.. cards.Where(c => c.Email.Length > 0).Select(c =>
        {
            var status = MeshLogins.StatusOf(c.Locked, c.Off, c.SignedIn);
            return (c.SignedIn
                ? new MeshLogins.LocalUsage(c.Email, c.DisplayName, c.Weekly.Used, c.FiveHour.Used, c.Weekly.ResetAt, c.FiveHour.ResetAt, status)
                : new MeshLogins.LocalUsage(c.Email, c.DisplayName, null, null, null, null, status)) with { Plan = c.Billing };
        })];
}
