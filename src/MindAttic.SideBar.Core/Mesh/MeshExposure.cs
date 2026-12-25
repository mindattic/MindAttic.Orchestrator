using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.Json;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Platform;
using MindAttic.SideBar.Settings;
using static MindAttic.SideBar.Mesh.MeshDoctor;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// The <c>exposure</c> check of <c>orchestrator mesh doctor</c> (M.ORCH-T5195): every socket the Orchestrator's processes and SQL
/// Server listen on beyond loopback, held against docs/electron/mesh-transport.md section 11.1. With <c>mesh.transport</c> =
/// <c>mindattic</c> nothing reaches a node but its mesh link, so the gateway's HTTPS or SQL Server off loopback fails, and the
/// firewall rule enable-sql-tailnet.ps1 added warns until it is removed. While Tailscale is still a selected transport both are in
/// use, so they are only listed. The mesh's own UDP ports are listed with the scope of their firewall rules.
/// </summary>
public static partial class MeshExposure
{
    /// <summary>SQL Server's registered TCP port, which the tailnet rule opens.</summary>
    private const int SqlPort = 1433;
    private const string SqlProcess = "sqlservr";

    /// <summary>The display names' start of the rules setup-node.ps1 adds (<c>$MeshTransportRuleGroup</c> in setup-common.ps1).</summary>
    public const string TransportRulePrefix = "MindAttic mesh transport";

    /// <summary>A listening socket: its owner's process name (null when the system doesn't say, then the port tells), "TCP" or "UDP".</summary>
    public sealed record Listener(string? Process, string Protocol, IPAddress Address, int Port);

    /// <summary>One of the mesh's inbound firewall rules: the tailnet SQL rule or a transport rule.</summary>
    public sealed record Rule(string Name, string DisplayName, bool Enabled, string Protocol, string LocalPorts, string RemoteAddresses, string Profiles);

    /// <summary>What the check reads: the listening sockets, and the rules (null when the firewall couldn't be read).</summary>
    public sealed record Snapshot(IReadOnlyList<Listener> Listeners, IReadOnlyList<Rule>? Rules);

    private enum Owner { Other, Gateway, Sql, Orchestrator }

    public static Check Judge(Snapshot seen, OrchestratorSettings settings)
    {
        var strict = !MeshPaths.UsesTailscale(settings.Gateway.MeshTransport);
        var ports = new Dictionary<int, string>
        {
            [settings.MeshPunchPort] = "hole punch", [LanDiscovery.Port] = "LAN discovery", [settings.MeshQuicPort] = "QUIC links",
        };
        List<string> open = [], fails = [], warns = [], fixes = [];
        var groups = seen.Listeners.Where(l => !IPAddress.IsLoopback(l.Address))
            .Select(l => (Listener: l, Owner: OwnerOf(l, settings, ports)))
            .Where(l => l.Owner != Owner.Other)
            .GroupBy(l => (Process: l.Listener.Process ?? "unknown process", l.Listener.Protocol, l.Listener.Port, l.Owner))
            .OrderBy(g => g.Key.Protocol, StringComparer.Ordinal).ThenBy(g => g.Key.Port).ThenBy(g => g.Key.Process, StringComparer.OrdinalIgnoreCase);
        foreach (var g in groups)
        {
            var (process, protocol, port, owner) = g.Key;
            var at = $"{process} {protocol} {port} on {string.Join(", ", g.Select(l => l.Listener.Address.ToString()).Distinct())}";
            if (protocol == "UDP")
            {
                if (!ports.TryGetValue(port, out var purpose)) { open.Add(at); continue; }
                var rules = seen.Rules?.Where(r => r.Enabled && r.DisplayName.StartsWith(TransportRulePrefix, StringComparison.OrdinalIgnoreCase)
                    && r.Protocol is "UDP" or "17" && r.LocalPorts.Split(',', StringSplitOptions.TrimEntries).Contains(port.ToString())).ToList();
                open.Add($"{at} ({purpose}; {Scope(rules)})");
                foreach (var wide in rules?.Where(r => IsPublic(r.Profiles)) ?? [])
                {
                    warns.Add($"firewall rule '{wide.DisplayName}' admits UDP {port} on Public networks");
                    fixes.Add($"Set-NetFirewallRule -Name '{wide.Name}' -Profile Private,Domain");
                }
                continue;
            }
            open.Add(at);
            if (owner == Owner.Gateway && strict)
            {
                fails.Add($"the gateway listens beyond loopback ({at})");
                fixes.Add("set Gateway.Bind to localhost and restart the gateway");
            }
            else if (owner == Owner.Sql && strict)
            {
                fails.Add($"SQL Server listens beyond loopback ({at})");
                fixes.Add("bind SQL Server's TCP/IP to 127.0.0.1 only (SQL Server Configuration Manager: Listen All = No) and restart it");
            }
            else if (owner == Owner.Orchestrator && !IsPart(process, SideBarNames.Rendezvous))
            {
                warns.Add($"{at} isn't one of the mesh's listeners (docs/electron/mesh-transport.md 11.1)");
                fixes.Add($"bind {process} to loopback");
            }
        }

        if (seen.Rules is null) { warns.Add("couldn't read Windows Firewall's rules"); fixes.Add("run Get-NetFirewallRule by hand to check"); }
        else if (strict && seen.Rules.FirstOrDefault(r => string.Equals(r.Name, SqlRuleName, StringComparison.OrdinalIgnoreCase)) is { } old)
        {
            warns.Add($"the old firewall rule {SqlRuleName} for TCP {old.LocalPorts} is still here{(old.Enabled ? "" : " (disabled)")}");
            fixes.Add($"once the owner has signed off, as administrator: Remove-NetFirewallRule -Name {SqlRuleName}");
        }

        var listing = open.Count == 0 ? "Nothing listens beyond loopback." : "Beyond loopback: " + string.Join("; ", open) + ".";
        var problems = fails.Concat(warns).Distinct().ToList();
        var figures = new { listeners = open, problems };
        return problems.Count == 0
            ? new("exposure", Verdict.Ok, listing, Figures: figures)
            : new("exposure", fails.Count > 0 ? Verdict.Fail : Verdict.Warn, $"{Sentence(string.Join("; ", problems))}. {listing}",
                Sentence(string.Join("; ", fixes.Distinct())) + ".", figures);
    }

    private static string Sentence(string text) => char.ToUpperInvariant(text[0]) + text[1..];

    private static bool IsPart(string process, string part) => SideBarNames.Both(part).Contains(process, StringComparer.OrdinalIgnoreCase);

    /// <summary>Whose socket it is: by its process, or by its port when the process isn't known.</summary>
    private static Owner OwnerOf(Listener l, OrchestratorSettings settings, Dictionary<int, string> meshPorts)
    {
        if (l.Process is null)
            return l.Protocol == "UDP" ? meshPorts.ContainsKey(l.Port) ? Owner.Orchestrator : Owner.Other
                : l.Port == settings.Gateway.Port ? Owner.Gateway : l.Port == SqlPort ? Owner.Sql : Owner.Other;
        if (l.Process.Equals(SqlProcess, StringComparison.OrdinalIgnoreCase)) return Owner.Sql;
        if (IsPart(l.Process, SideBarNames.Gateway)) return Owner.Gateway;
        return SideBarNames.IsOurs(l.Process) || l.Process.ToLowerInvariant() is SideBarNames.Cli or SideBarNames.CliAlias or SideBarNames.HelmCliAlias
            ? Owner.Orchestrator : Owner.Other;
    }

    private static bool IsPublic(string profiles) => profiles.Split(',', StringSplitOptions.TrimEntries)
        .Any(p => p.Equals("Any", StringComparison.OrdinalIgnoreCase) || p.Equals("Public", StringComparison.OrdinalIgnoreCase));

    private static string Scope(List<Rule>? rules) =>
        rules is null ? "firewall not read"
        : rules.Count == 0 ? "no mesh firewall rule"
        : "firewall: " + string.Join(" and ", rules.Select(r => $"{r.Profiles} profiles from {(r.RemoteAddresses is "Any" ? "any address" : r.RemoteAddresses)}"));

    /// <summary>This machine's listening sockets and mesh firewall rules.</summary>
    public static Snapshot Read() => new(ReadListeners(), OperatingSystem.IsWindows() ? ReadRules() : []);

    private static List<Listener> ReadListeners()
    {
        if (!OperatingSystem.IsWindows())
        {
            // No owner without root here; the ports tell.
            var ip = IPGlobalProperties.GetIPGlobalProperties();
            return [.. ip.GetActiveTcpListeners().Select(e => new Listener(null, "TCP", e.Address, e.Port)),
                .. ip.GetActiveUdpListeners().Select(e => new Listener(null, "UDP", e.Address, e.Port))];
        }
        var names = new Dictionary<int, string?>();
        string? NameOf(int pid)
        {
            if (names.TryGetValue(pid, out var name)) return name;
            try { using var p = Process.GetProcessById(pid); name = p.ProcessName; }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
            return names[pid] = name;
        }
        // Row layouts: MIB_TCPROW_OWNER_PID, MIB_TCP6ROW_OWNER_PID, MIB_UDPROW_OWNER_PID, MIB_UDP6ROW_OWNER_PID.
        return
        [
            .. Rows(tcp: true, AfInet, size: 24, address: 4, port: 8, pid: 20, NameOf),
            .. Rows(tcp: true, AfInet6, size: 56, address: 0, port: 20, pid: 52, NameOf),
            .. Rows(tcp: false, AfInet, size: 12, address: 0, port: 4, pid: 8, NameOf),
            .. Rows(tcp: false, AfInet6, size: 28, address: 0, port: 20, pid: 24, NameOf),
        ];
    }

    private const int AfInet = 2, AfInet6 = 23, TcpTableOwnerPidListener = 3, UdpTableOwnerPid = 1;
    private const uint InsufficientBuffer = 122;

    private static List<Listener> Rows(bool tcp, int family, int size, int address, int port, int pid, Func<int, string?> nameOf)
    {
        var buffer = Array.Empty<byte>();
        var length = 0;
        uint error;
        // The table can grow between the call that sizes it and the one that fills it.
        for (var tries = 0; ; tries++)
        {
            error = tcp ? GetExtendedTcpTable(buffer, ref length, false, family, TcpTableOwnerPidListener, 0)
                : GetExtendedUdpTable(buffer, ref length, false, family, UdpTableOwnerPid, 0);
            if (error != InsufficientBuffer || tries == 5) break;
            buffer = new byte[length];
        }
        if (error != 0) throw new InvalidOperationException($"Windows didn't list the {(tcp ? "TCP" : "UDP")} listeners (error {error}).");
        var found = new List<Listener>();
        if (buffer.Length < 4) return found;
        var count = BitConverter.ToInt32(buffer, 0);
        for (var i = 0; i < count; i++)
        {
            var row = buffer.AsSpan(4 + i * size, size);
            found.Add(new(nameOf(BitConverter.ToInt32(row[pid..])), tcp ? "TCP" : "UDP",
                new IPAddress(row.Slice(address, family == AfInet ? 4 : 16)), (row[port] << 8) | row[port + 1]));
        }
        return found;
    }

    [LibraryImport("iphlpapi.dll")]
    private static partial uint GetExtendedTcpTable([Out] byte[] table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool order, int family, int tableClass, uint reserved);

    [LibraryImport("iphlpapi.dll")]
    private static partial uint GetExtendedUdpTable([Out] byte[] table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool order, int family, int tableClass, uint reserved);

    private const string RulesScript = $$"""
        $ErrorActionPreference = 'Stop'
        $rules = @(Get-NetFirewallRule -PolicyStore ActiveStore -Direction Inbound -Action Allow |
            Where-Object { $_.Name -eq '{{SqlRuleName}}' -or $_.DisplayName -like '{{TransportRulePrefix}}*' })
        $out = @(foreach ($r in $rules) {
            $p = $r | Get-NetFirewallPortFilter
            [pscustomobject]@{ Name = $r.Name; DisplayName = [string]$r.DisplayName; Enabled = ([string]$r.Enabled -eq 'True');
                Protocol = [string]$p.Protocol; LocalPorts = (@($p.LocalPort) -join ',');
                RemoteAddresses = (@(($r | Get-NetFirewallAddressFilter).RemoteAddress) -join ','); Profiles = [string]$r.Profile }
        })
        ConvertTo-Json -InputObject $out -Compress
        """;

    private static List<Rule>? ReadRules()
    {
        try
        {
            var psi = new ProcessStartInfo("powershell.exe")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            };
            foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-Command", RulesScript }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(TimeSpan.FromSeconds(60))) { try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } return null; }
            if (p.ExitCode != 0 || !output.Wait(TimeSpan.FromSeconds(2))) return null;
            return JsonSerializer.Deserialize<List<Rule>>(output.Result, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or JsonException) { return null; }
    }
}
