using System.ComponentModel;
using System.Net;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Term;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// <c>orchestrator mesh repoint &lt;server&gt; [--address &lt;tailnet IP&gt;] [--cert &lt;file&gt;]</c> (M.ORCH-T2719): every node's step after
/// <c>tools/mesh-move.ps1</c> moved MindAttic.Tickets and MindAttic.Mesh to another server. Rewrites only the address in this
/// machine's mesh and Tickets <c>database.json</c> (<see cref="MeshRepoint"/>; the password stays sealed), then with <c>--cert</c>
/// pins the new server's certificate and checks it presents it (as <c>mesh tls --apply</c>); without, the old pin is cleared and
/// setup-node.ps1 pins the new one. Exit 0 done, 1 refused (no mesh, no address, no file), 2/3 as <c>mesh tls</c>.
/// </summary>
internal sealed class MeshRepointCommand : Command<MeshRepointCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<SERVER>")]
        [Description("The new server's Tailscale machine name.")]
        public string Server { get; init; } = "";

        [CommandOption("--address <IP>")]
        [Description("Its tailnet IPv4 address (default: tailscale ip -4 <server>).")]
        public string? Address { get; init; }

        [CommandOption("--cert <FILE>")]
        [Description("The new server's public certificate (PEM) to pin.")]
        public string? Cert { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (MeshConfig.Load() is null) { AnsiConsole.MarkupLine($"[red]This machine isn't in a mesh: no {Markup.Escape(MeshConfig.FilePath)}.[/]"); return 1; }
        if (Environment.GetEnvironmentVariable(MeshConfig.EnvVar) is { Length: > 0 })
        {
            AnsiConsole.MarkupLine($"[red]{MeshConfig.EnvVar} overrides the mesh connection here; change it by hand.[/]");
            return 1;
        }
        var address = settings.Address is { Length: > 0 } a ? a.Trim()
            : TermTailscale.Run("ip", "-4", settings.Server)?.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (address is null || !IPAddress.TryParse(address, out _))
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(settings.Server)} has no tailnet address here (tailscale ip -4 found nothing); pass --address.[/]");
            return 1;
        }
        string? cert = null;
        if (settings.Cert is { Length: > 0 } c)
        {
            cert = Path.GetFullPath(c);
            if (!File.Exists(cert)) { AnsiConsole.MarkupLine($"[red]No certificate file at {Markup.Escape(cert)}.[/]"); return 1; }
        }

        var changed = new List<string>();
        if (MeshRepoint.RewriteFile(MeshConfig.FilePath, address, null, settings.Server)) changed.Add(MeshConfig.FilePath);
        if (MeshRepoint.RewriteFile(MeshTls.TicketsFile, address, null)) changed.Add(MeshTls.TicketsFile);
        AnsiConsole.MarkupLine(changed.Count > 0
            ? $"[green]Pointed {Markup.Escape(string.Join(" and ", changed))} at {Markup.Escape(settings.Server)} (tcp:{Markup.Escape(address)}).[/]"
            : $"Both connections point at {Markup.Escape(settings.Server)} already.");
        if (cert is null)
        {
            AnsiConsole.MarkupLine("The connections are encrypted but the server's certificate isn't pinned yet: run setup-node.ps1 again (with the new " +
                "server's -Server and -ServerKind) or [bold]orchestrator mesh tls --cert <file> --apply[/] to pin it.");
            return 0;
        }
        return new MeshTlsCommand().Execute(context, new MeshTlsCommand.Settings { Cert = cert, Apply = true });
    }
}
