using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Ui.Dashboard.Presence;

/// <summary>
/// Which CLI this dashboard shows, published for the other nodes (M.ORCH-T2959), and the marks of the nodes that show ours
/// (M.ORCH-T2961). <see cref="Publish"/> writes this machine's <c>presence/{machine}</c> row through the shared UI replica when what
/// is on screen changed or the row is due for renewal, and clears it once it shows none or the person is idle; <see cref="End"/>
/// deletes it on exit. The mesh config and settings it works from are read on the thread pool (<see cref="ReadAsync"/>,
/// M.ORCH-T3557), so <see cref="Publish"/> and <see cref="Snapshot"/> touch only memory. Nothing outside a mesh. A host publishes
/// the last snapshot through <see cref="Source"/> (M.ORCH-T3772).
/// </summary>
public sealed class PresenceModel(MeshUiFollower ui, JsonStore store)
{
    private sealed record PresenceRead(MeshConfig? Config, OrchestratorSettings Settings);

    private static readonly OrchestratorSettings defaults = new();
    private volatile PresenceRead? read;
    private readonly object readGate = new();
    private Task reading = Task.CompletedTask;
    private MeshPresence.Publisher? publisher;
    private Task write = Task.CompletedTask;
    private bool ended;

    /// <summary>Guards <see cref="publisher"/>'s creation and the <see cref="write"/> chain (bughunt M.ORCH-T5465): windows report at
    /// once, and an unguarded swap ran two writes side by side and dropped one from the chain End waits on. Also guards <see cref="ended"/>,
    /// so no write joins the chain once End has taken it.</summary>
    private readonly object writeGate = new();

    private MeshPresence.Publisher Target(string machine)
    {
        lock (writeGate) return publisher ??= new(ui.Replica, machine);
    }

    private void Chain(Action publish)
    {
        lock (writeGate)
            if (!ended) write = write.ContinueWith(_ => publish(), TaskScheduler.Default);
    }

    /// <summary>One window's last report (M.ORCH-T4851): each of the machine's windows selects on its own, and the row names them all.</summary>
    private sealed record WindowReport(string? Shown, IReadOnlyList<string> Open, DateTime LastInputUtc, DateTime At);

    private readonly Dictionary<string, WindowReport> windows = new(StringComparer.Ordinal);

    /// <summary>Publishes window <paramref name="window"/>'s report with every other window of this machine that reported within the
    /// expiry and isn't idle: the row names each CLI one of them shows, so four frontends on one machine each keep their own
    /// selection and all four are marked on the other nodes (M.ORCH-T4851). A window that closed stops reporting and drops out.</summary>
    public void PublishWindow(string window, string? shown, IReadOnlyList<string> open, DateTime lastInputUtc, DateTime now)
    {
        try
        {
            if (read is not { Config: { } config, Settings: var settings }) return;
            var target = Target(config.Machine);
            var expiry = TimeSpan.FromSeconds(Math.Max(1, settings.PresenceExpirySeconds));
            // Chained under the same lock as the snapshot, so a later report's row is never written before an earlier one's.
            lock (windows)
            {
                windows[window] = new(shown, open, lastInputUtc, now);
                foreach (var gone in windows.Where(w => now - w.Value.At >= expiry).Select(w => w.Key).ToList()) windows.Remove(gone);
                List<WindowReport> live = [.. windows.Values.Where(w => !MeshPresence.Idle(w.LastInputUtc, now, settings.PresenceIdleMinutes))];
                var latest = live.OrderByDescending(w => w.LastInputUtc).FirstOrDefault();
                Chain(() =>
                {
                    try
                    {
                        if (target.Publish(latest?.Shown ?? live.Select(w => w.Shown).FirstOrDefault(s => s is not null), live.SelectMany(w => w.Open),
                                live.Count == 0, now, settings.PresenceExpirySeconds, live.Select(w => w.Shown).OfType<string>())) ui.Tick();
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        OrchestratorLog.For("Dashboard").Error(ex, "Publishing this dashboard's presence failed; contained");
                    }
                });
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Error(ex, "Publishing this dashboard's presence failed; contained");
        }
    }

    /// <summary>The presence slice as <see cref="Snapshot(PresenceMesh?, DateTime, Func{string, string})"/> last worked it out.</summary>
    public UiSliceValue<PresenceSlice> Source { get; } = new(Contract.OrchestratorStatePaths.Presence, PresenceSlice.Empty);

    /// <summary>The settings of the last read; the defaults until one lands.</summary>
    public OrchestratorSettings Settings => read?.Settings ?? defaults;

    /// <summary>Raised when a window reports the CLI tab it shows (null for none), on the reporting call's thread.</summary>
    public event Action<string?>? Reported;

    /// <summary>Whether this dashboard has published its presence, so there is a row to clear.</summary>
    public bool Publishing => publisher is not null;

    /// <summary>Reads the mesh config and settings on the thread pool; one read at a time, which a call made during it waits for
    /// too, and the last one kept when a read fails. Never throws.</summary>
    public Task ReadAsync()
    {
        lock (readGate) return reading.IsCompleted ? reading = ReadNowAsync() : reading;
    }

    private async Task ReadNowAsync()
    {
        try
        {
            read = await Task.Run(() => new PresenceRead(MeshConfig.Load(), store.TryLoadSettings(out var s) ? s : new OrchestratorSettings()));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Error(ex, "Reading the settings for this dashboard's presence failed; contained");
        }
    }

    /// <summary>Publishes <paramref name="shown"/> on screen and <paramref name="open"/> open, or clears the row when idle since
    /// <paramref name="lastInputUtc"/>, from the last read; the write runs on the thread pool, one after another in order. Does
    /// nothing before the first read. Never throws.</summary>
    public void Publish(string? shown, IReadOnlyList<string> open, DateTime lastInputUtc, DateTime now)
    {
        try
        {
            if (read is not { Config: { } config, Settings: var settings }) return;
            var target = Target(config.Machine);
            var idle = MeshPresence.Idle(lastInputUtc, now, settings.PresenceIdleMinutes);
            Chain(() =>
            {
                try
                {
                    if (target.Publish(shown, open, idle, now, settings.PresenceExpirySeconds)) ui.Tick();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    OrchestratorLog.For("Dashboard").Error(ex, "Publishing this dashboard's presence failed; contained");
                }
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Error(ex, "Publishing this dashboard's presence failed; contained");
        }
    }

    /// <summary>The presence slice: for each CLI, every other live node in <paramref name="mesh"/> that has it on screen, named by
    /// <paramref name="nameOf"/> and in its presence colour, from the replica's presence rows; empty outside a mesh. Reads only
    /// memory, so it's safe on any thread.</summary>
    public PresenceSlice Snapshot(PresenceMesh? mesh, DateTime now, Func<string, string> nameOf)
    {
        if (mesh is null)
        {
            Source.Set(PresenceSlice.Empty);
            return PresenceSlice.Empty;
        }
        var others = MeshPresence.Others(ui.Replica.Rows, mesh.Self, now, Settings.PresenceExpirySeconds, mesh.Members);
        var colours = MeshNodeColours.Assign(mesh.Members.Append(mesh.Self).Concat(mesh.Machines), mesh.NodeColours);
        PresenceSlice slice = new(MeshPresence.Viewers(others).ToDictionary(v => v.Key, v => (IReadOnlyList<PresenceMarkInfo>)[.. v.Value.Select(m =>
            new PresenceMarkInfo(m, nameOf(m), colours.GetValueOrDefault(m)))], StringComparer.Ordinal));
        Source.Set(slice);
        return slice;
    }

    /// <summary>The presence slice with each node named as the sidebar names it (<see cref="Sidebar.SidebarRules.Name(string, string?, string, string?)"/>):
    /// this machine as <paramref name="hereName"/>, any other by the name it published in <paramref name="displayNames"/>.</summary>
    public PresenceSlice Snapshot(PresenceMesh? mesh, DateTime now, string hereName, IReadOnlyDictionary<string, string?> displayNames) =>
        Snapshot(mesh, now, m => Sidebar.SidebarRules.Name(m, mesh?.Self, hereName, displayNames.TryGetValue(m, out var display) ? display : null));

    /// <summary>Handles <see cref="ReportPresenceCommand"/>: a window without the WPF timer (Electron, M.ORCH-T4057) reports what it
    /// shows, and this reads the settings afresh and <see cref="Publish"/>es it, as WPF's presence timer does every tick.</summary>
    internal static void Add(DashboardCommands commands, PresenceModel presence)
    {
        commands.Declare<ReportPresenceCommand, bool>(ReportPresenceCommand.Name, "what the window shows, for presence (MainViewModel.PublishPresence)",
            p => p.Open is null || p.Open.Any(string.IsNullOrWhiteSpace) ? ["An open tab is blank."] : []);
        commands.Handle<ReportPresenceCommand, bool>(ReportPresenceCommand.Name, async (p, ct) =>
        {
            presence.Reported?.Invoke(p.Shown);
            await presence.ReadAsync().WaitAsync(ct);
            if (string.IsNullOrWhiteSpace(p.Window)) presence.Publish(p.Shown, p.Open, p.LastInputAt.ToUniversalTime(), DateTime.UtcNow);
            else presence.PublishWindow(p.Window, p.Shown, p.Open, p.LastInputAt.ToUniversalTime(), DateTime.UtcNow);
            return true;
        });
    }

    /// <summary>The dashboard is exiting: its presence row is deleted from the shared store straight away (the replica's outbox
    /// would only send it on the next start), within the mesh connect timeout. Never throws.</summary>
    public void End()
    {
        Task last;
        MeshPresence.Publisher? target;
        lock (writeGate) (ended, last, target) = (true, write, publisher);
        if (target is null) return;
        try
        {
            last.Wait(TimeSpan.FromSeconds(Math.Max(1, Settings.MeshConnectTimeoutSeconds)));
            if (!target.Clear()) return;
            if (store.TryLoadSettings(out var settings) && store.Db.MeshShare is { } mesh && MeshUiState.For(settings, mesh) is { } state)
                state.Delete(target.Key, ui.Replica.Pending(target.Key)?.OpId ?? Guid.NewGuid());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Information("Couldn't clear this dashboard's presence on exit: {Message:l}", ex.Message);
        }
    }
}

/// <summary><c>cmd.presence.report</c>: tab <see cref="Shown"/> on screen (null for none), every tab in <see cref="Open"/> open, and
/// the person's last input at <see cref="LastInputAt"/> (M.ORCH-T4057).</summary>
public sealed record ReportPresenceCommand(string? Shown, IReadOnlyList<string> Open, DateTime LastInputAt, string? Window = null)
{
    public const string Name = "cmd.presence.report";
}
