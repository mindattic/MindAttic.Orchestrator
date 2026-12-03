using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Term;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// <c>orchestrator mesh serve</c> (docs/MESH_ARCHITECTURE.md b, M.ORCH-T2588): serves this machine's gateway to the mesh. Adds its
/// MagicDNS name and Tailscale address to the dev certificate, turns the gateway on bound to the Tailscale address (the gateway adds
/// loopback itself), waits for the daemon to start it, then writes its <c>https://100.x:port</c> URL and certificate pin on this
/// machine's own <c>mesh_members</c> row, where peers read the pin they trust it by.
/// </summary>
internal sealed class MeshServeCommand : Command
{
    public override int Execute(CommandContext context)
    {
        if (MeshConfig.Load() is not { } config) { AnsiConsole.MarkupLine($"[red]This machine isn't in a mesh: no {Markup.Escape(MeshConfig.FilePath)} (setup-node.ps1 makes it).[/]"); return 1; }
        if (TermTailscale.Ipv4() is not { } ip) { AnsiConsole.MarkupLine("[red]Tailscale isn't up here (tailscale ip -4 found nothing).[/]"); return 1; }

        var store = Ctx.Store();
        var s = store.LoadSettingsToChange();
        var names = s.Gateway.DevCertNames.ToList();
        foreach (var name in new[] { TermTailscale.DnsName(), ip })
            if (name is { Length: > 0 } && !names.Contains(name, StringComparer.OrdinalIgnoreCase)) names.Add(name);
        var g = s.Gateway with { Enabled = true, Bind = ip, DevCertNames = names };
        var changedUtc = DateTime.UtcNow;
        var changed = g != s.Gateway;
        if (changed)
        {
            store.SaveSettings(s with { Gateway = g });
            GatewayAcl.Publish();
            AnsiConsole.MarkupLine($"[green]Gateway on[/] at {Markup.Escape(ip)}:{g.Port}; waiting for the daemon to start it.");
        }

        var running = WaitForGateway(ip, changed ? changedUtc : null, TimeSpan.FromSeconds(s.MeshServeWaitSeconds));
        if (running is null)
        {
            AnsiConsole.MarkupLine($"[yellow]The gateway isn't serving on {Markup.Escape(ip)} after {s.MeshServeWaitSeconds}s; is the dashboard (or orchestrator daemon) running? Run this again once it is.[/]");
            return 2;
        }
        var url = $"https://{ip}:{running.Port}";
        try { new MeshMembers(config, s.MeshConnectTimeoutSeconds).Serve(url, GatewayRemotes.NormalizePin(running.CertSha256)); }
        catch (SqlException ex)
        {
            AnsiConsole.MarkupLine($"[red]The shared database didn't answer: {Markup.Escape(ex.Message)}[/]");
            return 3;
        }
        AnsiConsole.MarkupLine($"[green]Serving[/] {Markup.Escape(config.Machine)} to the mesh at {Markup.Escape(url)}, pin {Markup.Escape(running.CertSha256)}.");
        return 0;
    }

    /// <summary>The gateway once it serves on <paramref name="ip"/> (started after <paramref name="sinceUtc"/> when its settings just
    /// changed, so the restarted one with the new certificate), or null after <paramref name="wait"/>.</summary>
    internal static TermGatewayStatus? WaitForGateway(string ip, DateTime? sinceUtc, TimeSpan wait)
    {
        var until = DateTime.UtcNow + wait;
        while (true)
        {
            if (TermGateway.Running() is { } r && r.Bind == ip && !string.IsNullOrEmpty(r.CertSha256)
                && (sinceUtc is null || r.ProcessStartUtc >= sinceUtc.Value.AddSeconds(-2))) return r;
            if (DateTime.UtcNow >= until) return null;
            Thread.Sleep(1000);
        }
    }
}
