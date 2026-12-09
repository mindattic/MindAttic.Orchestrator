using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace MindAttic.Orchestrator.Term;

/// <summary>
/// This machine's Tailscale, through its own CLI talking to the local tailscaled (docs/MESH_ARCHITECTURE.md b, M.ORCH-T2588): the
/// 100.x address and MagicDNS name a mesh node serves its gateway on. Null whenever Tailscale isn't installed, isn't up, or doesn't
/// answer in time. It is also the Tailscale <see cref="IMeshOverlay"/> (docs/contracts/OVERLAY.md, M.ORCH-T3386): callers that only need
/// the overlay's addresses, peers or name resolution take <see cref="Overlay"/>; the static helpers stay for what is Tailscale's alone
/// (whois, ping, the CLI path, raw status).
/// </summary>
public sealed class TermTailscale : IMeshOverlay
{
    /// <summary>The Tailscale overlay on this machine.</summary>
    public static IMeshOverlay Overlay { get; } = new TermTailscale();

    /// <inheritdoc />
    public MeshOverlayKind Kind => MeshOverlayKind.Tailscale;

    /// <inheritdoc />
    public IReadOnlyList<IPAddress> SelfAddresses =>
        Run("ip")?.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(l => IPAddress.TryParse(l, out var a) ? a : null).OfType<IPAddress>().ToList() ?? [];

    /// <inheritdoc />
    public IReadOnlyList<MeshOverlayPeer> Peers()
    {
        if (Run("status", "--json") is not { } json) return [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("Peer", out var peers)
                || peers.ValueKind != JsonValueKind.Object) return [];
            var list = new List<MeshOverlayPeer>();
            foreach (var p in peers.EnumerateObject())
            {
                var n = p.Value;
                if (n.ValueKind != JsonValueKind.Object) continue;
                var dns = n.TryGetProperty("DNSName", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString()?.TrimEnd('.') ?? "" : "";
                var host = n.TryGetProperty("HostName", out var h) && h.ValueKind == JsonValueKind.String ? h.GetString() ?? "" : "";
                var name = dns.Length > 0 ? dns.Split('.')[0] : host;
                var addresses = n.TryGetProperty("TailscaleIPs", out var ips) && ips.ValueKind == JsonValueKind.Array
                    ? ips.EnumerateArray().Select(i => i.ValueKind == JsonValueKind.String && IPAddress.TryParse(i.GetString(), out var a) ? a : null).OfType<IPAddress>().ToList()
                    : [];
                var online = n.TryGetProperty("Online", out var o) && o.ValueKind == JsonValueKind.True;
                list.Add(new MeshOverlayPeer(name, dns, addresses, online, n.TryGetProperty("UserID", out var id) ? Id(id) : null,
                    n.TryGetProperty("OS", out var os) && os.ValueKind == JsonValueKind.String ? os.GetString() : null, host.Length > 0 ? host : null));
            }
            return list;
        }
        catch (JsonException) { return []; }
    }

    /// <inheritdoc />
    public Task<IPAddress?> ResolveAsync(string name, CancellationToken ct = default) => Task.Run(() =>
    {
        ct.ThrowIfCancellationRequested();
        return Run("ip", "-4", name)?.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() is { } ip
               && IPAddress.TryParse(ip, out var a) ? a : null;
    }, ct);

    /// <inheritdoc />
    public bool IsOverlayAddress(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        var a = ip.GetAddressBytes();
        return a[0] == 100 && (a[1] & 0xC0) == 0x40;
    }

    /// <inheritdoc />
    public MeshOverlayHealth Health
    {
        get
        {
            if (Exe() is null) return MeshOverlayHealth.Missing;
            if (Run("status", "--json") is not { } json) return MeshOverlayHealth.Down;
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("BackendState", out var s) || s.GetString() != "Running")
                    return MeshOverlayHealth.Down;
                return root.TryGetProperty("Health", out var h) && h.ValueKind == JsonValueKind.Array && h.GetArrayLength() > 0
                    ? MeshOverlayHealth.Degraded : MeshOverlayHealth.Up;
            }
            catch (JsonException) { return MeshOverlayHealth.Down; }
        }
    }

    /// <inheritdoc />
    public string? SelfDnsName => DnsName();

    /// <inheritdoc />
    public string RemoteSelfAddressCommand => "tailscale ip -4 | head -1";

    /// <inheritdoc />
    public ProcessStartInfo? SshStart(string user, string host, string remoteCommand) =>
        Start(["ssh", user + "@" + host, remoteCommand]);

    /// <inheritdoc />
    public ProcessStartInfo? SendFilesStart(string peer, IReadOnlyList<string> files) =>
        Start([.. new[] { "file", "cp" }, .. files, peer + ":"]);

    private static ProcessStartInfo? Start(IEnumerable<string> args)
    {
        if (Exe() is not { } exe) return null;
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    /// <summary>How long one tailscale command may take.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <summary>The tailscale CLI: on PATH, else where its installer puts it.</summary>
    public static string? Exe()
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim().Trim('"'), "tailscale.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException) { }
        }
        var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale.exe");
        return File.Exists(installed) ? installed : null;
    }

    /// <summary>This machine's Tailscale IPv4 address (<c>tailscale ip -4</c>).</summary>
    public static string? Ipv4() =>
        Run("ip", "-4")?.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();

    /// <summary>This machine's MagicDNS name, without the trailing dot (<c>tailscale status --json</c>'s <c>Self.DNSName</c>).</summary>
    public static string? DnsName() => Self(self =>
        self.TryGetProperty("DNSName", out var n) && n.ValueKind == JsonValueKind.String && n.GetString()?.TrimEnd('.') is { Length: > 0 } name ? name : null);

    /// <summary>The Tailscale user this machine's node belongs to (<c>Self.UserID</c>), as text.</summary>
    public static string? SelfUserId() => Self(self => self.TryGetProperty("UserID", out var id) ? Id(id) : null);

    /// <summary>The Tailscale user the node at <paramref name="address"/> belongs to (<c>tailscale whois --json</c>'s
    /// <c>UserProfile.ID</c>), as text; null when it isn't a node of this tailnet.</summary>
    public static string? WhoisUserId(string address)
    {
        if (Run("whois", "--json", address) is not { } json) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("UserProfile", out var profile)
                   && profile.ValueKind == JsonValueKind.Object && profile.TryGetProperty("ID", out var id) ? Id(id) : null;
        }
        catch (JsonException) { return null; }
    }

    private static string? Self(Func<JsonElement, string?> read)
    {
        if (Run("status", "--json") is not { } json) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("Self", out var self)
                   && self.ValueKind == JsonValueKind.Object ? read(self) : null;
        }
        catch (JsonException) { return null; }
    }

    private static string? Id(JsonElement id) => id.ValueKind switch
    {
        JsonValueKind.Number => id.GetRawText(),
        JsonValueKind.String when id.GetString() is { Length: > 0 } s => s,
        _ => null,
    };

    /// <summary><c>tailscale ping -c 1 &lt;target&gt;</c>'s output whatever it exits with (it exits 1 when the pong came over a DERP
    /// relay, not direct); null when the CLI isn't there or doesn't finish in time.</summary>
    public static string? Ping(string target) => Exec(["ping", "-c", "1", target]) is { } r ? r.Output : null;

    /// <summary>Runs the tailscale CLI with <paramref name="args"/>: its output when it exits 0 in time, else null. Null without
    /// starting it while this node forbids Tailscale (<see cref="MeshOverlayChoice.ForbidTailscale"/>, M.ORCH-T4441).</summary>
    public static string? Run(params string[] args) => Exec(args) is { ExitCode: 0 } r ? r.Output : null;

    private static (int ExitCode, string Output)? Exec(string[] args)
    {
        if (MeshOverlayChoice.ForbidTailscale || Exe() is not { } exe) return null;
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(Timeout))
            {
                try { p.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                return null;
            }
            return output.Wait(TimeSpan.FromSeconds(2)) ? (p.ExitCode, output.Result.Trim()) : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return null; }
    }
}
