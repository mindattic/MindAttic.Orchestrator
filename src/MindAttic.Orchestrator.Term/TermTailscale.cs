using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace MindAttic.Orchestrator.Term;

/// <summary>
/// This machine's Tailscale, through its own CLI talking to the local tailscaled (docs/MESH_ARCHITECTURE.md b, M.ORCH-T2588): the
/// 100.x address and MagicDNS name a mesh node serves its gateway on. Null whenever Tailscale isn't installed, isn't up, or doesn't
/// answer in time.
/// </summary>
public static class TermTailscale
{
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

    /// <summary>Runs the tailscale CLI with <paramref name="args"/>: its output when it exits 0 in time, else null.</summary>
    public static string? Run(params string[] args) => Exec(args) is { ExitCode: 0 } r ? r.Output : null;

    private static (int ExitCode, string Output)? Exec(string[] args)
    {
        if (Exe() is not { } exe) return null;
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
