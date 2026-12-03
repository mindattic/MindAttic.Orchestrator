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

/// <summary>
/// <c>orchestrator mesh admit &lt;machine&gt; --nonce &lt;nonce&gt;</c> (M.ORCH-T2589): the gateway's <c>/mesh/join</c> runs it here
/// once Tailscale whois says the caller is a node of this machine's own Tailscale user. The joiner's peer key for this machine comes
/// on standard input, never the command line. It checks the nonce against the joiner's <c>mesh_members</c> row, mints a peer key for
/// the joiner, keeps the joiner as a peer remote pinned from that row, and prints the minted key as its last line. Exit 2: refused;
/// 3: the shared database didn't answer.
/// </summary>
internal sealed class MeshAdmitCommand : Command<MeshAdmitCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<MACHINE>")]
        public string Machine { get; init; } = "";

        [CommandOption("--nonce <NONCE>")]
        public string Nonce { get; init; } = "";
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (MeshConfig.Load() is not { } config) { Console.Error.WriteLine("This machine isn't in a mesh."); return 2; }
        var peerKey = Console.In.ReadLine()?.Trim() ?? "";
        var store = Ctx.Store();
        var s = store.LoadSettingsToChange();
        string? refusal, key;
        GatewayRemote? remote;
        try
        {
            refusal = MeshJoin.Admit(new MeshMembers(config, s.MeshConnectTimeoutSeconds), settings.Machine, settings.Nonce, peerKey, s.MeshJoinNonceMinutes,
                null, DateTime.UtcNow, out key, out remote);
        }
        catch (SqlException ex) { Console.Error.WriteLine("The shared database didn't answer: " + ex.Message); return 3; }
        if (refusal is not null || key is null || remote is null) { Console.Error.WriteLine(refusal ?? "refused"); return 2; }
        store.SaveSettings(s with { Gateway = MeshJoin.WithRemote(s.Gateway, remote) });
        Console.WriteLine(key);
        return 0;
    }
}
