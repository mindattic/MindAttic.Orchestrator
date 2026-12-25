using System.Diagnostics;
using MindAttic.SideBar.Sessions;

namespace MindAttic.SideBar.Ui.Dashboard.Sessions;

/// <summary>
/// Session restore for a host with no panes (M.ORCH-T4085), as WPF's SessionRestore does for its own: at start the last run's
/// file is read and rotated aside, and its tabs whose CliHost died since come back on their own (M.ORCH-T1867) through the
/// open-CLI seam (<see cref="IOpenClis.Reopen"/>); from then on the open CLIs are written to <see cref="SessionRestoreStore"/>'s
/// file whenever the tabs slice changes, and once more, marked clean, at exit. While another running dashboard owns the current
/// file (WPF, which keeps more of its tabs, wrote it and still runs) this host neither reads nor writes it, so the two never
/// reopen the same tab. The tab a window reports on screen (<c>cmd.presence.report</c>) is written too, as the one selected
/// and its login's chosen one (M.ORCH-T4302), and both are kept on the sessions slice (M.ORCH-T4349). Every step is contained: nothing here may take the host down.
/// </summary>
public sealed class StartRestore(DashboardModel model, SessionRestoreStore? store = null, Func<int, bool>? processAlive = null,
    Func<string, bool>? hostAlive = null) : IDisposable
{
    private static readonly Serilog.ILogger Log = OrchestratorLog.For("Restore");

    /// <summary>How long a burst of tab changes is gathered into one write.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(1);

    private readonly SessionRestoreStore store = store ?? new();
    private readonly object gate = new();
    private readonly HashSet<string> reopened = new(StringComparer.OrdinalIgnoreCase);
    private RestoreState? last;
    private bool owned, tracking, frozen;
    private int pending;

    /// <summary>The last run's state, read at <see cref="Begin"/> before it was rotated aside; null when there was none, or
    /// another running dashboard owns the file.</summary>
    public RestoreState? Previous { get; private set; }

    /// <summary>At start: reads the last run's file, rotates it to <c>session.1.json</c> and reopens its tabs whose host is gone
    /// (every tab after an unclean exit, only hosted ones after a clean one). One line per tab it tried; none when there was
    /// nothing to reopen.</summary>
    public IReadOnlyList<string> Begin()
    {
        try
        {
            var current = store.Load();
            if (current is { Pid: > 0 } other && other.Pid != Environment.ProcessId && (processAlive ?? Alive)(other.Pid))
            {
                Log.Information("Session restore: the file is process {Pid}'s, which still runs; left to it", other.Pid);
                return [];
            }
            owned = true;
            Previous = current;
            var own = OpenClis.For(model) as CliHostOpenClis;
            if (own is not null) own.Previous = current;
            var rotated = store.Rotate();
            if (Previous is not { } previous) return [];
            Log.Information("Last run's session-restore file ({Reason:l}, {Clean:l}, {Count} tab(s), saved {Saved:u}) kept as {Path:l}",
                previous.Reason ?? "?", previous.Clean ? "clean exit" : "not a clean exit", previous.Tabs.Count, previous.SavedUtc, rotated ?? "(not rotated)");
            var unhosted = SessionRestoreStore.Unhosted(previous, hostAlive);
            if (!SessionRestoreStore.ShouldOffer(unhosted)) return [];
            KeepRecovery(unhosted);
            var clis = OpenClis.For(model);
            var lines = new List<string>();
            foreach (var tab in SessionRestoreStore.ToReopen(unhosted).Tabs)
            {
                var (cli, line) = clis.Reopen(tab);
                if (cli?.TermId is { Length: > 0 } id)
                {
                    reopened.Add(id);
                    own?.Moved(tab.HostId, id);
                }
                Log.Information("Restore: {Line:l}", line);
                lines.Add(line);
            }
            return lines;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error(ex, "Restoring the last session's tabs failed; contained");
            return [];
        }
    }

    /// <summary>Opens a recovery (M.ORCH-T5769) for the CLIs an unclean exit took with it, before anything is reopened, so a
    /// reopen that fails loses nothing; while an earlier one isn't signed off, that one stays and none is written.</summary>
    private void KeepRecovery(RestoreState unhosted)
    {
        if (unhosted.Clean || !unhosted.Tabs.Any(t => t.HostId is { Length: > 0 })) return;
        try
        {
            var opened = new RecoveryStore(store.Directory).Begin(unhosted);
            if (opened is null) Log.Warning("Recovery: an earlier one isn't signed off, so no new one was written (orchestrator recover)");
            else Log.Warning("Recovery {Number} opened: {Count} tab(s) lost; orchestrator recover lists, resumes and signs it off", opened.Number, unhosted.Tabs.Count);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { Log.Error(ex, "Recovery: not written; contained"); }
    }

    /// <summary>After <see cref="Begin"/> (M.ORCH-T4290, as WPF's RestoreAllOnStartAsync, M.ORCH-T2069): when the newer of the
    /// last save state and the last run's autosave was saved after the state last restored, Quick Load All runs on its own
    /// (<see cref="OpenCliLoadAll"/>). A saved tab's CLI that still runs and wasn't reopened by this start outlived the last run,
    /// so it gets only its /crossrepo and /allocate back; one reopened gets <c>/quickload</c> on its handoff, else a "carry on".
    /// Null when there was nothing newer, another dashboard owns the file, or it failed (contained).</summary>
    public async Task<QuickAllResult?> RestoreAllAsync(SaveStateStore? saves = null, TimeSpan? ready = null, TimeSpan? poll = null)
    {
        if (!owned) return null;
        try
        {
            saves ??= new();
            var clis = OpenClis.For(model);
            var state = SaveStateStore.Pick(saves.Latest(), clis.Previous);
            if (state is null || !SaveStateStore.IsNewer(state, saves.LastLoadedUtc())) return null;
            var alive = state.Tabs.Select(clis.OpenOf).OfType<IOpenCli>().Where(c => c.TermId is not { } id || !reopened.Contains(id)).ToHashSet();
            var result = await OpenCliLoadAll.RunAsync(model.Sessions, clis, alive, saves, ready, poll).ConfigureAwait(false);
            OrchestratorLog.For("SaveState").Information("Restore all on start: {Acted} of {Total} CLI(s) resumed in {Seconds:0.0}s. {Note:l}",
                result.Acted, result.Total, result.Elapsed.TotalSeconds, result.Note);
            return result;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error(ex, "Restore all on start failed; contained");
            return null;
        }
    }

    /// <summary>Starts writing the open CLIs whenever the tabs slice changes; nothing while another dashboard owns the file.</summary>
    public void Track()
    {
        lock (gate)
        {
            if (!owned || tracking) return;
            tracking = true;
        }
        model.Tabs.Changed += Changed;
        model.Presence.Reported += Reported;
        model.Sessions.PageChanged += Changed;
        Changed();
    }

    private void Reported(string? shown)
    {
        if (OpenClis.For(model) is CliHostOpenClis own && own.Chose(shown)) Changed();
    }

    private void Changed()
    {
        if (OpenClis.For(model) is CliHostOpenClis own)
        {
            var (shown, chosen) = own.Kept();
            model.Sessions.Keep(shown, chosen);
        }
        if (frozen || Interlocked.Exchange(ref pending, 1) == 1) return;
        _ = Task.Delay(Settle).ContinueWith(_ =>
        {
            Interlocked.Exchange(ref pending, 0);
            Write();
        }, TaskScheduler.Default);
    }

    /// <summary>Writes the open CLIs now, as an unclean state: what a crash or a kill leaves behind.</summary>
    public void Write()
    {
        lock (gate)
        {
            if (!owned || frozen) return;
            try
            {
                last = OpenClis.For(model).Capture("change", clean: false);
                store.Save(last);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { Log.Error(ex, "Writing the session-restore file failed; contained"); }
        }
    }

    /// <summary>The host is exiting on its own: the last state written again, marked clean, and nothing after it. Its CLIs run
    /// on in their CliHosts, so the next start reopens only the ones whose host died meanwhile.</summary>
    public void Exit(string reason = "exit")
    {
        lock (gate)
        {
            if (!owned || frozen) return;
            frozen = true;
            try
            {
                if (last is not null) store.Save(last with { Reason = reason, Clean = true, SavedUtc = DateTime.UtcNow });
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { Log.Warning(ex, "Rewriting the last session-restore state failed; contained"); }
        }
    }

    public void Dispose()
    {
        if (!tracking) return;
        model.Tabs.Changed -= Changed;
        model.Presence.Reported -= Reported;
        model.Sessions.PageChanged -= Changed;
    }

    private static bool Alive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }
}
