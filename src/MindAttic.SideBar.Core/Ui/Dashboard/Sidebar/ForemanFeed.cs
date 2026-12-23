using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Foreman;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Setup;
using MindAttic.SideBar.Ui.Contract;

namespace MindAttic.SideBar.Ui.Dashboard.Sidebar;

/// <summary>
/// What the Foreman of this machine last decided (M.ORCH-T5555), as UiHost publishes it at foreman: the <see cref="ForemanLoop.StateName"/>
/// row its daemon writes, with the mode as the settings hold it now, read as a <see cref="BackgroundPoll"/> while something listens and
/// again once SideBar saves the mode. It decides nothing about a CLI itself, and lists none while the row isn't the running daemon's.
/// </summary>
public sealed class ForemanFeed(JsonStore store) : IUiSliceSource
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DashboardModel, ForemanFeed> Owned = [];

    /// <summary><paramref name="model"/>'s one feed; made on first use.</summary>
    public static ForemanFeed For(DashboardModel model) => Owned.GetValue(model, m => new(m.Store));

    private readonly Lock gate = new(), reading = new();
    private ForemanSlice current = new(ForemanModes.Default, null, false, 0, 0, 0, 0, []);
    private Action? changed;
    private BackgroundPoll? poll;

    /// <summary>Whether this machine's daemon runs (seam).</summary>
    internal Func<bool> DaemonRunning { get; init; } = Installer.DaemonRunning;

    /// <summary>The slice as last read.</summary>
    public ForemanSlice Current => Volatile.Read(ref current);

    string IUiSliceSource.StatePath => OrchestratorStatePaths.Foreman;

    object IUiSliceSource.Slice() => Current;

    /// <summary>Raised after the slice changed; the first listener starts the reads and the last one gone stops them.</summary>
    public event Action? Changed
    {
        add
        {
            lock (gate)
            {
                changed += value;
                poll ??= new(() => Tick());
            }
        }
        remove
        {
            lock (gate)
            {
                changed -= value;
                if (changed is not null) return;
                poll?.Dispose();
                poll = null;
            }
        }
    }

    /// <summary>Reads the settings and the row, raising <see cref="Changed"/> when the slice differs. Never throws; a read that failed
    /// keeps the last slice.</summary>
    public ForemanSlice Tick()
    {
        try
        {
            lock (reading)
            {
                ForemanStatus row = new();
                if (!store.TryLoadSettings(out var settings) || (store.Has(ForemanLoop.StateName) && !store.TryLoad(ForemanLoop.StateName, out row))) return Current;
                var next = Of(row, settings, DaemonRunning(), DateTime.UtcNow);
                if (Same(Interlocked.Exchange(ref current, next), next)) return next;
            }
            changed?.Invoke();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "What the Foreman decided couldn't be read");
        }
        return Current;
    }

    /// <summary>The slice <paramref name="row"/> comes to. A row of a pass made with the mode off, or too old to be the running
    /// daemon's, is no look at the CLIs open now.</summary>
    internal static ForemanSlice Of(ForemanStatus row, OrchestratorSettings settings, bool daemonRunning, DateTime nowUtc)
    {
        var mode = ForemanModes.Normalize(settings.ForemanMode) ?? ForemanModes.Default;
        var looked = daemonRunning && mode != ForemanModes.Off && row.Mode != ForemanModes.Off
            && nowUtc - row.AtUtc <= RateLimitStatusWriter.GateStale + OrchestratorSettings.SecondsSpan(settings.ForemanTickSeconds, 1);
        var limit = OrchestratorSettings.SecondsSpan(settings.ForemanIdleLimitSeconds);
        IReadOnlyList<ForemanCliRow> clis = !looked ? [] : [.. row.Clis.Select(c => new ForemanCliRow(c.Session, c.State, c.IdleSinceUtc?.ToString("o"),
            c.IdleSinceUtc is { } since && since + limit < nowUtc, c.Reason, c.Why, c.NextTicket))];
        return new(mode, daemonRunning, looked, clis.Count(c => c.State == "working"), clis.Count(c => c.State == "idle"),
            clis.Count(c => c.State == "left alone"), clis.Count(c => c.OverLimit), clis);
    }

    private static bool Same(ForemanSlice a, ForemanSlice b) => a with { Clis = [] } == b with { Clis = [] } && a.Clis.SequenceEqual(b.Clis);
}
