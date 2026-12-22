using System.Net.NetworkInformation;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Ui.Dashboard;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// The slow-link warning's rules (M.ORCH-T5206, docs/MESH_ARCHITECTURE.md "Slow-link warning"), pure: a peer is slow when the
/// median of its link's last <c>MeshSlowLinkSamples</c> round trips, all of them in, is over <c>MeshSlowLinkWarnMs</c>, so one
/// spike never warns and the line clears as soon as the median falls back; "ProtonVPN is off" is added only to a slow link's
/// line; and this machine's row says the VPN lowered the overlay's packet size while <see cref="MeshDoctor.Mtu"/> fails.
/// </summary>
public static class MeshLinkWarning
{
    /// <summary>What ProtonVPN's tunnel adapters are named: "ProtonVPN", "ProtonVPN TUN".</summary>
    public const string ProtonAdapter = "ProtonVPN";

    /// <summary>The admin fix that puts the Tailscale adapter back to Tailscale's own 1280.</summary>
    public const string MtuFix = $"netsh interface ipv4 set subinterface {MeshDoctor.TailscaleAdapter} mtu=1280 store=persistent";

    /// <summary>The median of <paramref name="samples"/>; the mean of the middle two for an even count.</summary>
    public static double Median(IReadOnlyList<double> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (samples.Count == 0) throw new ArgumentException("No samples.", nameof(samples));
        var sorted = samples.Order().ToArray();
        var mid = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }

    /// <summary>The median of the last <paramref name="window"/> of <paramref name="samples"/> when that many are in and it is
    /// over <paramref name="thresholdMs"/>; null otherwise (too few samples yet, or not slow).</summary>
    public static double? Slow(IReadOnlyList<double> samples, int window, int thresholdMs)
    {
        ArgumentNullException.ThrowIfNull(samples);
        window = Math.Max(1, window);
        if (samples.Count < window) return null;
        var median = Median([.. samples.Skip(samples.Count - window)]);
        return median > thresholdMs ? median : null;
    }

    /// <summary>"Slow link to Omni: 412 ms (over 300 ms)", with "; ProtonVPN is off" when <paramref name="protonOff"/>.</summary>
    public static string SlowLine(string name, double ms, int thresholdMs, bool protonOff) =>
        $"Slow link to {name}: {ms:0} ms (over {thresholdMs} ms)" + (protonOff ? "; ProtonVPN is off" : "");

    /// <summary>This machine's line while the Tailscale adapter's <paramref name="mtu"/> is too small for QUIC (the doctor's own
    /// <see cref="MeshDoctor.Mtu"/> check fails); null otherwise.</summary>
    public static string? MtuLine(int? mtu) =>
        MeshDoctor.Mtu(mtu).Verdict == MeshDoctor.Verdict.Fail
            ? $"VPN lowered the network packet size to {mtu}, so links use the slower fallback"
            : null;

    /// <summary>Whether an adapter named like <see cref="ProtonAdapter"/> is up among <paramref name="adapters"/> (name, up).</summary>
    public static bool ProtonUp(IEnumerable<(string Name, bool Up)> adapters) =>
        adapters.Any(a => a.Up && a.Name.StartsWith(ProtonAdapter, StringComparison.OrdinalIgnoreCase));

    /// <summary>The Tailscale adapter's IPv4 MTU, as the doctor's probe reads it; null when there's no such adapter.</summary>
    public static int? TailscaleMtu() => NetworkInterface.GetAllNetworkInterfaces()
        .FirstOrDefault(n => string.Equals(n.Name, MeshDoctor.TailscaleAdapter, StringComparison.OrdinalIgnoreCase))?.GetIPProperties().GetIPv4Properties()?.Mtu;

    /// <summary>This machine's adapters as <see cref="ProtonUp(IEnumerable{ValueTuple{string, bool}})"/> reads them.</summary>
    public static bool ProtonUp() =>
        ProtonUp(NetworkInterface.GetAllNetworkInterfaces().Select(n => (n.Name, n.OperationalStatus == OperationalStatus.Up)));
}

/// <summary>
/// The slow-link warning as the sidebar shows it (M.ORCH-T5206): every <c>MeshSlowLinkSampleSeconds</c> it reads the round trips
/// this machine's gateway already measures on each peer link (<see cref="MeshPaths.Route"/>, no prober of its own), keeps each
/// peer's last samples, and judges them by <see cref="MeshLinkWarning"/>. A link that is closed or missing loses its samples, so
/// it is never called slow on old numbers. <see cref="Changed"/> is raised when a line appears, changes or clears.
/// </summary>
public sealed class MeshLinkWatch(Func<OrchestratorSettings> settings) : IDisposable
{
    private readonly Dictionary<string, List<double>> samples = new(StringComparer.OrdinalIgnoreCase);
    private readonly object gate = new();
    private BackgroundPoll? poll;
    private IReadOnlyDictionary<string, Slowness> slow = new Dictionary<string, Slowness>(StringComparer.OrdinalIgnoreCase);

    private sealed record Slowness(double Ms, int ThresholdMs, bool ProtonOff);
    private string? mtu;

    /// <summary>Raised on the timer's thread when <see cref="SlowLine"/> or <see cref="MtuLine"/> changed.</summary>
    public event Action? Changed;

    /// <summary>This machine's packet-size line; null while the overlay's MTU fits QUIC.</summary>
    public string? MtuLine { get { lock (gate) return mtu; } }

    /// <summary>The slow line for the peer reached as <paramref name="machine"/> or <paramref name="name"/>; null when its link
    /// isn't slow.</summary>
    public string? SlowLine(string machine, string name)
    {
        Slowness? found;
        lock (gate) found = slow.GetValueOrDefault(machine) ?? slow.GetValueOrDefault(name);
        return found is null ? null : MeshLinkWarning.SlowLine(name, found.Ms, found.ThresholdMs, found.ProtonOff);
    }

    /// <summary>Reads now and then as a <see cref="BackgroundPoll"/>, every <c>MeshSlowLinkSampleSeconds</c> when that is longer.</summary>
    public void Start() => poll ??= new(Tick, () => TimeSpan.FromSeconds(settings().MeshSlowLinkSampleSeconds), overNetwork: true);

    private void Tick()
    {
        try
        {
            var s = settings();
            var inMesh = MeshConfig.Load() is not null && MeshPaths.UsesTransport(s.Gateway.MeshTransport);
            var links = inMesh ? MeshPaths.Fetch(s.Gateway.Port, TimeSpan.FromSeconds(3)) : null;
            int? adapterMtu = inMesh ? MeshLinkWarning.TailscaleMtu() : null;
            if (Update(links, s.MeshSlowLinkSamples, s.MeshSlowLinkWarnMs, MeshLinkWarning.ProtonUp, adapterMtu)) Changed?.Invoke();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "The slow-link warning couldn't read the mesh links");
        }
    }

    /// <summary>Adds one read of <paramref name="links"/> (null when the gateway didn't answer) and judges every peer; true when a
    /// line changed. <paramref name="protonUp"/> is asked only when a link is slow.</summary>
    public bool Update(IReadOnlyList<MeshPaths.Link>? links, int window, int thresholdMs, Func<bool> protonUp, int? adapterMtu)
    {
        window = Math.Max(1, window);
        lock (gate)
        {
            var open = (links ?? []).Where(l => l.Open && l.RttMs > 0).GroupBy(l => l.Machine, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Min(l => l.RttMs), StringComparer.OrdinalIgnoreCase);
            foreach (var gone in samples.Keys.Where(k => !open.ContainsKey(k)).ToList()) samples.Remove(gone);
            foreach (var (machine, ms) in open)
            {
                if (!samples.TryGetValue(machine, out var list)) samples[machine] = list = [];
                list.Add(ms);
                if (list.Count > window) list.RemoveRange(0, list.Count - window);
            }
            var medians = samples.Select(p => (p.Key, Median: MeshLinkWarning.Slow(p.Value, window, thresholdMs)))
                .Where(p => p.Median is not null).ToList();
            var protonOff = medians.Count > 0 && !protonUp();
            var next = medians.ToDictionary(p => p.Key, p => new Slowness(Math.Round(p.Median!.Value), thresholdMs, protonOff),
                StringComparer.OrdinalIgnoreCase);
            var nextMtu = MeshLinkWarning.MtuLine(adapterMtu);
            var changed = nextMtu != mtu || next.Count != slow.Count || next.Any(p => slow.GetValueOrDefault(p.Key) != p.Value);
            slow = next;
            mtu = nextMtu;
            return changed;
        }
    }

    public void Dispose()
    {
        poll?.Dispose();
        poll = null;
    }
}
