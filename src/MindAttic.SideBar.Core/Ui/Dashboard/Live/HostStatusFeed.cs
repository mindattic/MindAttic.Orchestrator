using MindAttic.SideBar.Activity;
using MindAttic.SideBar.Ui.Dashboard.Logins;

namespace MindAttic.SideBar.Ui.Dashboard.Live;

/// <summary>What one pass of <see cref="HostStatusFeed"/> reads of this machine (M.ORCH-T4046): its drives and RAM, the memory guard's
/// level and the disk floor's hold, whether allocate is paused, on the host the members connected to it, and whether the daemon is
/// running (M.ORCH-T4088; null when the pass didn't look).</summary>
public sealed record HostStatusRead(IReadOnlyList<DriveStat> Drives, (double UsedPercent, double FreeGb)? Ram, MemoryState? Memory,
    bool AllocatePaused, DiskHold? DiskHold, IReadOnlyList<string> ConnectedMembers, bool? DaemonRunning = null);

/// <summary>
/// The hostStats and billing slices worked out in Core (M.ORCH-T4046), so UiHost publishes them with no WPF: after each pass of
/// <see cref="DashboardModel.LoginsFeed"/>, this machine's readings and every mesh node's (<see cref="DashboardModel.MeshFeed"/>'s
/// last read) into <see cref="DashboardModel.HostStats"/>, and the pass's snapshot's billing into <see cref="DashboardModel.Billing"/>,
/// as WPF's refresh applies them. UiHost runs one over its model.
/// </summary>
public sealed class HostStatusFeed(DashboardModel model, Func<LoginCardsRead, DateTime, HostStatusRead?> readHost) : IDisposable
{
    private int started;

    /// <summary>Works both out after every login cards pass from now on.</summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref started, 1) == 1) return;
        model.LoginsFeed.Passed += Pass;
    }

    /// <summary>One pass over <paramref name="cards"/>. Never throws; readings that couldn't be taken keep the last ones.</summary>
    public void Pass(LoginCardsRead cards, DateTime nowUtc)
    {
        try
        {
            model.Billing.Apply(cards.Snapshot.Billing, nowUtc);
            if (readHost(cards, nowUtc) is not { } host) return;
            model.HostStats.Apply(host.Drives, host.Ram, host.Memory, host.AllocatePaused, host.DiskHold, host.ConnectedMembers, host.DaemonRunning);
            model.HostStats.SetNodes(model.MeshFeed.Last?.Resources);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "The host readout and billing couldn't be worked out");
        }
    }

    /// <summary>Stops following the login cards' passes.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref started, 2) != 1) return;
        model.LoginsFeed.Passed -= Pass;
    }

    /// <summary>This machine's readings: its drives and RAM as the daemon's machine care last published them in <paramref name="db"/>
    /// (<see cref="MachineCareReadings"/>, M.ORCH-T4996), each measured here when that one is stale or missing; the daemon's memory level
    /// and disk hold as the snapshot's pace carries them, else as published, else this process's own; and whether the daemon holds its
    /// mutex (<see cref="Setup.Installer.DaemonRunning"/>).</summary>
    public static Func<LoginCardsRead, DateTime, HostStatusRead?> Reader(Settings.OrchestratorDb db) =>
        (cards, _) =>
        {
            var now = DateTime.UtcNow;
            var kept = MachineCareReadings.Load(db);
            var volumes = kept?.Fresh(kept.Volumes, now)?.Value;
            var ram = kept?.Fresh(kept.Ram, now)?.Value;
            return new(volumes is null ? HostStatsModel.ReadDrives() : [.. volumes.Select(HostStatsModel.DriveOf)],
                ram is null ? HostStatsModel.ReadRam() : (ram.UsedPercent, ram.FreeGb),
                cards.Snapshot.Pace?.Memory ?? kept?.Fresh(kept.Memory, now)?.Value ?? MemoryGuard.Shared.Last,
                !cards.Settings.Allocate, cards.Snapshot.Pace?.Disk ?? kept?.Fresh(kept.DiskHold, now)?.Value ?? DiskGuard.Shared.Last,
                HostStatsModel.ReadConnectedMembers(cards.Settings), Setup.Installer.DaemonRunning());
        };
}
