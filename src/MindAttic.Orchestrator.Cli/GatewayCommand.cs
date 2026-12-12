using System.ComponentModel;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Term;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// <c>orchestrator gateway [on|off]</c> (M.ORCH-T933): shows the team gateway's settings and whether it runs, turns it on or off,
/// and changes where it listens and what certificate it serves. The daemon starts, restarts or stops it within a tick.
/// </summary>
internal sealed class GatewayCommand : Command<GatewayCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[ON_OFF]")]
        [Description("on or off; without it, only shows the gateway.")]
        public string? Switch { get; init; }

        [CommandOption("--bind <ADDRESS>")]
        [Description("Listen address: 127.0.0.1 (default), a Tailscale/VPN address, or 0.0.0.0; several comma-separated, one per mesh overlay.")]
        public string? Bind { get; init; }

        [CommandOption("--overlay <OVERLAY>")]
        [Description("Which mesh overlay this machine runs on: tailscale (default), mindattic-mesh, or both; orchestrator mesh serve binds on each one's address.")]
        public string? Overlay { get; init; }

        [CommandOption("--transport <TRANSPORT>")]
        [Description("How this machine reaches its mesh peers (mesh.transport): tailscale (default), mindattic, or both (the MindAttic transport first, Tailscale as the fallback).")]
        public string? Transport { get; init; }

        [CommandOption("--forbid-tailscale <ON_OFF>")]
        [Description("on: this machine uses no Tailscale address or name (100.64.0.0/10, fd7a:115c:a1e0::/48, *.ts.net) for the mesh; off (default) allows it.")]
        public string? ForbidTailscale { get; init; }

        [CommandOption("--port <PORT>")]
        public int? Port { get; init; }

        [CommandOption("--cert-path <PFX>")]
        [Description("A PFX certificate (its password from MINDATTIC_GATEWAY_CERT_PASSWORD); \"none\" clears.")]
        public string? CertPath { get; init; }

        [CommandOption("--cert-thumbprint <HEX>")]
        [Description("A certificate in CurrentUser\\My or LocalMachine\\My; \"none\" clears. With neither, a pinned self-signed dev certificate.")]
        public string? CertThumbprint { get; init; }

        [CommandOption("--dev-cert-names <NAMES>")]
        [Description("Extra DNS names or IPs for the dev certificate, comma-separated (a Tailscale name or 100.x address); \"none\" clears.")]
        public string? DevCertNames { get; init; }

        [CommandOption("--owner <IDENTITY>")]
        [Description("The machine owner's identity, its tokens' subject; \"none\" goes back to the Windows user.")]
        public string? Owner { get; init; }

        [CommandOption("--token-minutes <N>")]
        public int? TokenMinutes { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        // M.ORCH-T4837: as the gateway branch's default command Spectre leaves its options unbound, so "gateway --transport both"
        // printed the settings unchanged; an option that didn't bind is refused, naming the form that takes it.
        if (context.Remaining.Parsed.Count > 0)
        {
            var given = string.Join(" ", context.Remaining.Parsed.Select(p => p.Key + (p.FirstOrDefault() is { } v ? $" {v}" : "")));
            AnsiConsole.MarkupLine($"[red]Not saved: {Markup.Escape(given)} needs \"gateway on\" (or \"off\") before it: orchestrator gateway on {Markup.Escape(given)}.[/]");
            return 1;
        }
        var store = Ctx.Store();
        var s = store.LoadSettingsToChange();
        var g = s.Gateway;
        static string? Clear(string value) => value.Equals("none", StringComparison.OrdinalIgnoreCase) ? null : value.Trim();
        // "gateway on" and "gateway off" are subcommands of the gateway branch (M.ORCH-T934), beside grant, revoke and the rest.
        if ((settings.Switch ?? (context.Name is "on" or "off" ? context.Name : null)) is { } sw)
        {
            if (sw.Equals("on", StringComparison.OrdinalIgnoreCase)) g = g with { Enabled = true };
            else if (sw.Equals("off", StringComparison.OrdinalIgnoreCase)) g = g with { Enabled = false };
            else { AnsiConsole.MarkupLine("[red]Say on or off.[/]"); return 1; }
        }
        if (settings.Bind is { } bind)
        {
            var binds = GatewaySettings.BindList(bind);
            if (binds.Count == 0 || !binds.All(b => b is "*" or "0.0.0.0" or "::" or "localhost" || System.Net.IPAddress.TryParse(b, out _)))
            { AnsiConsole.MarkupLine("[red]--bind takes an IP address, or several comma-separated.[/]"); return 1; }
            g = g with { Bind = string.Join(',', binds) };
        }
        if (settings.Overlay is { } overlay)
        {
            if (MeshOverlayChoice.Normalize(overlay) is not { } chosen || overlay.Trim().Length == 0)
            { AnsiConsole.MarkupLine($"[red]--overlay is one of {string.Join(", ", MeshOverlayChoice.Names)}.[/]"); return 1; }
            g = g with { MeshOverlay = chosen };
        }
        if (settings.Transport is { } transport)
        {
            if (MeshTransportChoice.Normalize(transport) is not { } chosen || transport.Trim().Length == 0)
            { AnsiConsole.MarkupLine($"[red]--transport is one of {string.Join(", ", MeshTransportChoice.Names)}.[/]"); return 1; }
            g = g with { MeshTransport = chosen };
        }
        if (settings.ForbidTailscale is { } forbid)
        {
            if (forbid.Trim().ToLowerInvariant() is not ("on" or "off")) { AnsiConsole.MarkupLine("[red]--forbid-tailscale is on or off.[/]"); return 1; }
            g = g with { MeshForbidTailscale = forbid.Trim().Equals("on", StringComparison.OrdinalIgnoreCase) };
        }
        // M.ORCH-T4548: a choice that uses Tailscale is refused while the machine forbids it.
        if (g.MeshForbidTailscale)
        {
            if (settings.Overlay is not null && g.MeshOverlay is MeshOverlayChoice.Tailscale or MeshOverlayChoice.Both)
            {
                AnsiConsole.MarkupLine($"[red]--overlay {g.MeshOverlay} uses Tailscale, and this machine forbids Tailscale (MeshForbidTailscale); choose {MeshOverlayChoice.MindAtticMesh}, or turn it off with --forbid-tailscale off.[/]");
                return 1;
            }
            if (settings.Transport is not null && g.MeshTransport is MeshTransportChoice.Tailscale or MeshTransportChoice.Both)
            {
                AnsiConsole.MarkupLine($"[red]--transport {g.MeshTransport} uses Tailscale, and this machine forbids Tailscale (MeshForbidTailscale); choose {MeshTransportChoice.MindAttic}, or turn it off with --forbid-tailscale off.[/]");
                return 1;
            }
        }
        if (settings.Port is { } port)
        {
            if (port is < 1 or > 65535) { AnsiConsole.MarkupLine("[red]--port is 1 to 65535.[/]"); return 1; }
            g = g with { Port = port };
        }
        if (settings.CertPath is { } path) g = g with { CertPath = Clear(path) };
        if (settings.CertThumbprint is { } thumb) g = g with { CertThumbprint = Clear(thumb)?.Replace(" ", "").Replace(":", "") };
        if (settings.DevCertNames is { } names)
            g = g with { DevCertNames = Clear(names) is { } list ? [.. list.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)] : [] };
        if (settings.Owner is { } owner) g = g with { Owner = Clear(owner) };
        if (settings.TokenMinutes is { } minutes)
        {
            if (minutes is < 1 or > 60) { AnsiConsole.MarkupLine("[red]--token-minutes is 1 to 60.[/]"); return 1; }
            g = g with { TokenMinutes = minutes };
        }
        if (g != s.Gateway)
        {
            // Only the gateway's own fields: the remotes as they read now, so a peer kept meanwhile isn't dropped (M.ORCH-T2603).
            store.UpdateSettings(cur => cur with { Gateway = g with { Remotes = cur.Gateway.Remotes } });
            AnsiConsole.MarkupLine("[green]Saved.[/] [grey]The daemon starts, restarts or stops the gateway within a tick.[/]");
            // Its ACL ready before it starts (M.ORCH-T934); the owner may have changed with these settings.
            if (g.Enabled) GatewayAcl.Publish();
        }

        AnsiConsole.MarkupLine($"Team gateway: {(g.Enabled ? "[green]on[/]" : "[grey]off[/]")} · {Markup.Escape(string.Join(", ", GatewaySettings.BindList(g.Bind).Select(b => $"https://{b}:{g.Port}")))} · owner {Markup.Escape(g.Owner ?? Environment.UserName)} · tokens {g.TokenMinutes} min");
        AnsiConsole.MarkupLine($"Mesh overlay: {Markup.Escape(MeshOverlayChoice.Normalize(g.MeshOverlay) ?? g.MeshOverlay)}" +
                               (settings.Overlay is not null && g.Enabled ? " [grey](orchestrator mesh serve rebinds the gateway on its addresses)[/]" : ""));
        AnsiConsole.MarkupLine($"Mesh transport: {Markup.Escape(MeshTransportChoice.Normalize(g.MeshTransport) ?? g.MeshTransport)}");
        AnsiConsole.MarkupLine($"Forbid Tailscale: {(g.MeshForbidTailscale ? "[yellow]on[/]" : "off")}");
        AnsiConsole.MarkupLine("Certificate: " + Markup.Escape(
            !string.IsNullOrWhiteSpace(g.CertThumbprint) ? $"thumbprint {g.CertThumbprint}"
            : !string.IsNullOrWhiteSpace(g.CertPath) ? g.CertPath
            : "self-signed dev certificate" + (g.DevCertNames.Count > 0 ? $" (also {string.Join(", ", g.DevCertNames)})" : "")));
        if (TermGateway.Running() is { } running)
            AnsiConsole.MarkupLine($"Running: pid {running.Pid}, {Markup.Escape(running.Bind)}:{running.Port}, version {Markup.Escape(running.Version)}" +
                                   $"{(running.Managed ? "" : " (started by hand)")}, certificate SHA-256 [aqua]{running.CertSha256}[/]");
        else AnsiConsole.MarkupLine("[grey]Not running.[/]");
        AnsiConsole.MarkupLine($"[grey]Your token: {TermGateway.ExeName} token [[--scope watch]]; the owner key for POST /auth/token: {TermGateway.ExeName} owner-key.[/]");
        AnsiConsole.MarkupLine("[grey]A member's token: orchestrator gateway token <who>; who may do what: grants, grant <who> watch|interact, revoke <who>; who did: audit.[/]");
        return 0;
    }
}
