using System.ComponentModel;
using System.Net;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Term;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// <c>orchestrator mesh repoint &lt;server&gt; [--address &lt;tailnet IP&gt;] [--cert &lt;file&gt;]</c> (M.ORCH-T2719): every node's step after
/// <c>tools/mesh-move.ps1</c> moved MindAttic.Tickets and MindAttic.Mesh to another server. Rewrites only the address in this
/// machine's mesh and Tickets <c>database.json</c> (<see cref="MeshRepoint"/>; the password stays sealed), then with <c>--cert</c>
/// pins the new server's certificate and checks it presents it (as <c>mesh tls --apply</c>); without, the old pin is cleared and
/// setup-node.ps1 pins the new one. <c>orchestrator mesh repoint --tunnel</c> (M.ORCH-T4516) instead points both at this machine's
/// db tunnel, <c>tcp:127.0.0.1,&lt;MeshDbTunnelPort&gt;</c>, keeping the pin, the sealed login and a certificate check by the server's
/// name (<see cref="MeshRepoint.Tunnel"/>). On a spoke it says it doesn't apply and changes nothing. Exit 0 done, 1 refused (no mesh, no address, no file, no tunnel port), 2/3 as <c>mesh tls</c>.
/// </summary>
internal sealed class MeshRepointCommand : Command<MeshRepointCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[SERVER]")]
        [Description("The new server's overlay machine name (with --tunnel, the name its certificate is checked by; default the mesh file's Server).")]
        public string Server { get; init; } = "";

        [CommandOption("--address <IP>")]
        [Description("Its overlay IPv4 address (default: what the overlay resolves <server> to).")]
        public string? Address { get; init; }

        [CommandOption("--cert <FILE>")]
        [Description("The new server's public certificate (PEM) to pin.")]
        public string? Cert { get; init; }

        [CommandOption("--tunnel")]
        [Description("Point both connections at this machine's db tunnel (127.0.0.1, the MeshDbTunnelPort setting) instead of an address.")]
        public bool Tunnel { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (MeshHubOptions.From(Ctx.Settings).NotOnSpoke(MeshConfig.Load()?.Machine ?? Environment.MachineName, "Repointing the shared connections") is { } spoke) { AnsiConsole.WriteLine(spoke); return 0; }
        if (MeshConfig.Load() is null) { AnsiConsole.MarkupLine($"[red]This machine isn't in a mesh: no {Markup.Escape(MeshConfig.FilePath)}.[/]"); return 1; }
        if (Environment.GetEnvironmentVariable(MeshConfig.EnvVar) is { Length: > 0 })
        {
            AnsiConsole.MarkupLine($"[red]{MeshConfig.EnvVar} overrides the mesh connection here; change it by hand.[/]");
            return 1;
        }
        if (settings.Tunnel) return Tunnel(context, settings);
        if (settings.Server is not { Length: > 0 }) { AnsiConsole.MarkupLine("[red]Name the server to point at, or pass --tunnel.[/]"); return 1; }
        var address = settings.Address is { Length: > 0 } a ? a.Trim()
            : MeshOverlays.Current.ResolveAsync(settings.Server).GetAwaiter().GetResult()?.ToString();
        if (address is null || !IPAddress.TryParse(address, out _))
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(settings.Server)} has no overlay address here (the overlay found nothing); pass --address.[/]");
            return 1;
        }
        if (!CertOf(settings, out var cert)) return 1;

        var changed = new List<string>();
        if (MeshRepoint.RewriteFile(MeshConfig.FilePath, address, null, settings.Server)) changed.Add(MeshConfig.FilePath);
        if (MeshRepoint.RewriteFile(MeshTls.TicketsFile, address, null)) changed.Add(MeshTls.TicketsFile);
        AnsiConsole.MarkupLine(changed.Count > 0
            ? $"[green]Pointed {Markup.Escape(string.Join(" and ", changed))} at {Markup.Escape(settings.Server)} (tcp:{Markup.Escape(address)}).[/]"
            : $"Both connections point at {Markup.Escape(settings.Server)} already.");
        return Pin(context, cert);
    }

    private static int Tunnel(CommandContext context, Settings settings)
    {
        if (settings.Address is { Length: > 0 }) { AnsiConsole.MarkupLine("[red]--tunnel and --address don't go together: the tunnel is always 127.0.0.1.[/]"); return 1; }
        var port = Ctx.Store().LoadSettings().Gateway.MeshDbTunnelPort;
        if (port is <= 0 or > 65535)
        {
            AnsiConsole.MarkupLine($"[red]The db tunnel is off here (MeshDbTunnelPort is {port}): set the Gateway's MeshDbTunnelPort and MeshDbTunnelHost first.[/]");
            return 1;
        }
        if (!CertOf(settings, out var cert)) return 1;
        var server = settings.Server is { Length: > 0 } s ? s.Trim() : MeshRepoint.ServerOf(MeshConfig.FilePath);
        var changed = new List<string>();
        if (MeshRepoint.RewriteFileTunnel(MeshConfig.FilePath, port, server)) changed.Add(MeshConfig.FilePath);
        if (MeshRepoint.RewriteFileTunnel(MeshTls.TicketsFile, port, server)) changed.Add(MeshTls.TicketsFile);
        AnsiConsole.MarkupLine(changed.Count > 0
            ? $"[green]Pointed {Markup.Escape(string.Join(" and ", changed))} at the db tunnel (tcp:{MeshRepoint.TunnelAddress},{port}).[/]"
            : $"Both connections go through the db tunnel (tcp:{MeshRepoint.TunnelAddress},{port}) already.");
        AnsiConsole.MarkupLine("Run [bold]orchestrator mesh doctor[/]: its db mesh and db tickets checks open them through the tunnel.");
        if (cert is not null) return new MeshTlsCommand().Execute(context, new MeshTlsCommand.Settings { Cert = cert, Apply = true });
        return 0;
    }

    private static bool CertOf(Settings settings, out string? cert)
    {
        cert = null;
        if (settings.Cert is not { Length: > 0 } c) return true;
        cert = Path.GetFullPath(c);
        if (File.Exists(cert)) return true;
        AnsiConsole.MarkupLine($"[red]No certificate file at {Markup.Escape(cert)}.[/]");
        return false;
    }

    private static int Pin(CommandContext context, string? cert)
    {
        if (cert is null)
        {
            AnsiConsole.MarkupLine("The connections are encrypted but the server's certificate isn't pinned yet: run setup-node.ps1 again (with the new " +
                "server's -Server and -ServerKind) or [bold]orchestrator mesh tls --cert <file> --apply[/] to pin it.");
            return 0;
        }
        return new MeshTlsCommand().Execute(context, new MeshTlsCommand.Settings { Cert = cert, Apply = true });
    }
}
