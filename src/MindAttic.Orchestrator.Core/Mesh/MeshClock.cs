using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// The clock check (M.ORCH-T2638). Every lease, join nonce and staleness judgement in the mesh runs on the shared database's
/// clock (<c>SYSUTCDATETIME()</c>), so no machine's own clock decides anything; this only watches that the two stay close and
/// that the database clock never jumps. It reads the database clock, takes this machine's UTC at the midpoint of the round trip,
/// and warns when the skew is over <c>MeshClockOffsetAlertSeconds</c> (Vault) or changed by more than that since the last read
/// (a step on either side). The server's own NTP offset is watched on the server by <c>tools/server/mesh-clock-check</c>.
/// </summary>
public static class MeshClock
{
    private static long lastSkewTicks = long.MinValue;

    /// <summary>The skew (database clock minus this machine's) the last <see cref="Watch"/> read in this process measured; null
    /// before one has. The UI sync latency puts its <c>now</c> on the store's clock with it (M.ORCH-T3022).</summary>
    public static TimeSpan? LastSkew
    {
        get => Interlocked.Read(ref lastSkewTicks) is var t && t != long.MinValue ? TimeSpan.FromTicks(t) : null;
        set => Interlocked.Exchange(ref lastSkewTicks, value?.Ticks ?? long.MinValue);
    }

    /// <summary>The database clock minus this machine's, with this machine's read at the midpoint of the round trip from
    /// <paramref name="sentUtc"/> to <paramref name="receivedUtc"/>.</summary>
    public static TimeSpan Skew(DateTime dbUtc, DateTime sentUtc, DateTime receivedUtc) =>
        DateTime.SpecifyKind(dbUtc, DateTimeKind.Utc) - (sentUtc + (receivedUtc - sentUtc) / 2);

    /// <summary>The warning <paramref name="skew"/> earns against <paramref name="limitSeconds"/>, given the skew of the read
    /// before it (null on the first): a jump since <paramref name="previous"/> first, then the skew itself, which is said once
    /// while it stays over (<paramref name="previous"/> over the limit too means it was said); null when neither is over the limit.</summary>
    public static string? Judge(TimeSpan? previous, TimeSpan skew, int limitSeconds)
    {
        var limit = TimeSpan.FromSeconds(Math.Max(1, limitSeconds));
        if (previous is { } p && (skew - p).Duration() > limit)
            return $"mesh: a clock stepped: this machine's skew to the shared database went from {Seconds(p)} to {Seconds(skew)} (limit {limitSeconds}s)";
        if (skew.Duration() > limit && !(previous?.Duration() > limit))
            return $"mesh: this machine's clock is {Seconds(skew.Negate())} off the shared database's (limit {limitSeconds}s); mesh timing uses the database clock, but check this PC's time sync";
        return null;
    }

    private static string Seconds(TimeSpan t) => $"{t.TotalSeconds:+0.0;-0.0;0.0}s";

    /// <summary>The daemon's side: every <c>MeshDashboardReadSeconds</c> (Vault) a background task reads the database clock and
    /// hands back the warning <see cref="Judge"/> finds, if any. Never waits on the shared database; an unreachable one is left to
    /// the lease pass to report.</summary>
    public sealed class Watch(Func<OrchestratorSettings, Func<DateTime>?>? dbNowFor = null, Func<DateTime>? localUtc = null)
    {
        private readonly object gate = new();
        private readonly List<(bool, string)> pending = [];
        private Task? pass;
        private DateTime last = DateTime.MinValue;
        private TimeSpan? previous;

        /// <summary>Starts a read when one is due and none is running, and hands back the lines finished ones left.</summary>
        public IReadOnlyList<(bool Warn, string Line)> Tick(OrchestratorSettings settings, DateTime nowUtc)
        {
            if ((dbNowFor ?? DbNowFor)(settings) is { } dbNow && (pass is null || pass.IsCompleted)
                && nowUtc - last >= TimeSpan.FromSeconds(Math.Max(1, settings.MeshDashboardReadSeconds)))
            {
                last = nowUtc;
                pass = Task.Run(() => Pass(dbNow, settings.MeshClockOffsetAlertSeconds));
            }
            lock (gate)
            {
                var lines = pending.ToList();
                pending.Clear();
                return lines;
            }
        }

        /// <summary>Waits for a running read (tests and shutdown).</summary>
        public void Wait() => pass?.Wait();

        /// <summary>One read, run synchronously. A round trip longer than the limit says too little about the skew and is dropped.</summary>
        public void Pass(Func<DateTime> dbNow, int limitSeconds)
        {
            var clock = localUtc ?? (() => DateTime.UtcNow);
            try
            {
                var sent = clock();
                var db = dbNow();
                var received = clock();
                if (received - sent > TimeSpan.FromSeconds(Math.Max(1, limitSeconds))) return;
                var skew = Skew(db, sent, received);
                var line = Judge(previous, skew, limitSeconds);
                previous = skew;
                LastSkew = skew;
                if (line is not null) lock (gate) pending.Add((true, line));
            }
            catch (Exception ex) when (ex is SqlException or InvalidOperationException or IOException or UnauthorizedAccessException) { }
        }

        private static Func<DateTime>? DbNowFor(OrchestratorSettings settings) =>
            MeshConfig.Load() is { } c ? new MeshMembers(c, settings.MeshConnectTimeoutSeconds).DbNow : null;
    }
}
