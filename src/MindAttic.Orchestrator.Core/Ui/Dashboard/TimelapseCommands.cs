using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard.Logins;

namespace MindAttic.Orchestrator.Ui.Dashboard;

/// <summary>Whether the window should capture a timelapse frame now (M.ORCH-T4068); finished 5-hour windows are stitched first.</summary>
public sealed record TimelapseDueCommand
{
    public const string Name = "cmd.timelapse.due";
}

/// <summary>A timelapse frame the window captured of itself (M.ORCH-T4068): <paramref name="Png"/> is the PNG in base64.</summary>
public sealed record TimelapseFrameCommand(string Png)
{
    public const string Name = "cmd.timelapse.frame";
}

/// <summary>
/// The dashboard timelapse for a window WPF's TimelapseCapture doesn't render (M.ORCH-T4068): Electron captures its own window and
/// hands the PNG over, and Core keeps the schedule and the files as TimelapseCapture does. A frame is due while the Timelapse
/// setting is on and the newest frame on disk (WPF's included, so the two never double up) is a TimelapseIntervalMinutes old;
/// it's saved in <see cref="TimelapseFrames.FramesDir"/> under its UTC time. At each 5-hour window's reset (the global login's,
/// as WPF's main tab reads it) the finished window's frames are stitched into <see cref="TimelapseFrames.GifName"/> under the
/// root with <see cref="TimelapseGif"/> at <see cref="OrchestratorSettings.TimelapseFrameRate"/> and removed.
/// </summary>
public sealed class TimelapseCommands(string root, Func<OrchestratorSettings> settings, Func<DateTime?> fiveHourReset, Func<DateTimeOffset>? clock = null)
{
    private static readonly Serilog.ILogger Log = OrchestratorLog.For("Timelapse");

    private readonly string dir = TimelapseFrames.FramesDir(root);
    private readonly Func<DateTimeOffset> clock = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly SemaphoreSlim gate = new(1, 1);
    // The running window's start and end as last read, and the one before it, so a GIF is named by its window's real start.
    private DateTimeOffset? windowStart, windowEnd, previousStart;

    /// <summary>Handles <see cref="TimelapseDueCommand"/> and <see cref="TimelapseFrameCommand"/> on <paramref name="commands"/> for
    /// <paramref name="model"/>: the default root, the settings read afresh and the global login's 5-hour reset from the last login
    /// cards pass.</summary>
    internal static void Add(DashboardCommands commands, DashboardModel model)
    {
        var timelapse = new TimelapseCommands(TimelapseFrames.DefaultRoot,
            () => model.Store.TryLoadSettings(out var s) ? s : new OrchestratorSettings(),
            () => model.LoginsFeed.Last is { } read ? FiveHourResetOf(read, DateTime.UtcNow) : null);
        commands.Declare<TimelapseDueCommand, bool>(TimelapseDueCommand.Name, "the dashboard timelapse's check (TimelapseCapture.TickAsync)");
        commands.Handle<TimelapseDueCommand, bool>(TimelapseDueCommand.Name, (_, ct) => timelapse.DueAsync(ct));
        commands.Declare<TimelapseFrameCommand, bool>(TimelapseFrameCommand.Name, "the dashboard timelapse's frame (TimelapseCapture.TickAsync)",
            p => Png(p.Png) is null ? ["Not a PNG in base64."] : []);
        commands.Handle<TimelapseFrameCommand, bool>(TimelapseFrameCommand.Name, (p, ct) => timelapse.SaveAsync(p.Png, ct));
    }

    /// <summary>When the global login's 5-hour window resets in <paramref name="read"/>: its budget's block, else the roster's, as
    /// WPF's main tab reads it.</summary>
    public static DateTime? FiveHourResetOf(LoginCardsRead read, DateTime nowUtc)
    {
        var current = read.Snapshot.Account == ClaudeAccount.ApiKey ? null : read.Snapshot.Account;
        return read.Snapshot.Budget?.CurrentBlock?.EndUtc ?? LoginCardsModel.RowFor(read.Rows, null, current)?.FiveHourResetAt(nowUtc);
    }

    /// <summary>Stitches the finished windows, then whether a frame is due: false while the Timelapse setting is off. Never throws.</summary>
    public async Task<bool> DueAsync(CancellationToken ct)
    {
        // Only where the OS has the capture and GIF stitching (M.ORCH-T4643).
        if (!MindAttic.Orchestrator.Platform.Capabilities.Has(MindAttic.Orchestrator.Platform.Capabilities.Timelapse)) return false;
        var s = settings();
        if (!s.Timelapse) return false;
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = clock();
            try { await Task.Run(() => StitchFinished(now, s.TimelapseFrameRate), ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException) { Log.Warning(ex, "Timelapse GIF not stitched"); }
            DateTimeOffset? last;
            try { last = TimelapseFrames.Latest(dir); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warning(ex, "Couldn't read the timelapse frames in {Dir:l}", dir);
                return false;
            }
            return TimelapseFrames.UntilNext(last, now, OrchestratorSettings.SecondsSpan(s.TimelapseIntervalMinutes * 60, 60)) <= TimeSpan.Zero;
        }
        finally { gate.Release(); }
    }

    /// <summary>Saves <paramref name="base64"/>'s PNG as the frame for now; false when it isn't one, the Timelapse setting is off or
    /// it couldn't be written. Never throws.</summary>
    public async Task<bool> SaveAsync(string base64, CancellationToken ct)
    {
        if (Png(base64) is not { } png || !settings().Timelapse) return false;
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await Task.Run(() => TimelapseFrames.Save(dir, clock(), png), ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "Timelapse frame not saved");
            return false;
        }
        finally { gate.Release(); }
    }

    /// <summary>At a 5-hour window's reset, stitches the frames from before the running window into one GIF per finished window and
    /// deletes them, as WPF's TimelapseCapture.StitchFinishedAsync does; the GIFs written. With no window known yet nothing is stitched.</summary>
    public IReadOnlyList<string> StitchFinished(DateTimeOffset now, int fps)
    {
        if (fiveHourReset() is { } reset)
        {
            var end = new DateTimeOffset(DateTime.SpecifyKind(reset, DateTimeKind.Utc));
            var start = end - TimelapseFrames.WindowLength;
            if (windowStart != start)
            {
                previousStart = windowStart;
                (windowStart, windowEnd) = (start, end);
            }
        }
        DateTimeOffset? boundary = windowEnd is { } e && e <= now ? e : windowStart;
        if (boundary is not { } b) return [];
        var starts = new[] { previousStart, windowStart }.OfType<DateTimeOffset>().ToList();
        var written = new List<string>();
        foreach (var (start, frames) in TimelapseFrames.Finished(TimelapseFrames.List(dir), b, starts))
        {
            var gif = Path.Combine(root, TimelapseFrames.GifName(start));
            if (TimelapseGif.Write(frames, gif, fps)) written.Add(gif);
            foreach (var frame in frames) File.Delete(frame);
            Log.Information("Timelapse window {Start} stitched into {Gif:l} from {Count} frames", start, gif, frames.Count);
        }
        return written;
    }

    private static readonly byte[] Signature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary><paramref name="base64"/>'s bytes when they're a PNG, else null.</summary>
    public static byte[]? Png(string? base64)
    {
        if (string.IsNullOrEmpty(base64)) return null;
        try { return Convert.FromBase64String(base64) is { Length: > 8 } bytes && bytes.AsSpan(0, 8).SequenceEqual(Signature) ? bytes : null; }
        catch (FormatException) { return null; }
    }
}
