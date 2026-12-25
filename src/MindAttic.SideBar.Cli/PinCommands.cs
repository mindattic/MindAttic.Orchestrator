using System.ComponentModel;
using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Sessions;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// <c>orchestrator pin &lt;repo|ticket-id&gt; [--machine NAME] [--login EMAIL]</c> (M.ORCH-T2624): pins a repo's or a ticket's work
/// to a machine and/or a login in the shared mesh database; no other machine or login is granted it. A ticket's pin overrides its
/// repo's. Exit 1: not in a mesh or nothing to pin to; 3: the shared database didn't answer or its schema is behind.
/// </summary>
internal sealed class PinCommand : Command<PinCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<TARGET>")]
        [Description("A repo name (MindAttic.Orchestrator) or a ticket ID (M.ORCH-T123).")]
        public string Target { get; init; } = "";

        [CommandOption("--machine <NAME>")]
        [Description("The mesh machine that alone works it.")]
        public string? Machine { get; init; }

        [CommandOption("--login <EMAIL>")]
        [Description("The login that alone works it.")]
        public string? Login { get; init; }

        [CommandOption("--soft")]
        [Description("Preferred, not required (M.ORCH-T2641): its machine and login take its work while they're there; any other may while they're away.")]
        public bool Soft { get; init; }

        [CommandOption("--for <DURATION>")]
        [Description("How long the pin lasts (30m, 2h, 1d); for good when left out.")]
        public string? For { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.Machine) && string.IsNullOrWhiteSpace(settings.Login))
        {
            AnsiConsole.MarkupLine("[red]Name a --machine, a --login, or both.[/]");
            return 1;
        }
        TimeSpan? span = null;
        if (settings.For is { } f && (span = TermGrants.ParseDuration(f)) is null)
        {
            AnsiConsole.MarkupLine("[red]--for takes a length of time: 30m, 2h, 1d.[/]");
            return 1;
        }
        return PinsCommand.With(pins =>
        {
            var pin = pins.Set(settings.Target, settings.Machine, AccountDirs.Normalize(settings.Login) ?? settings.Login, !settings.Soft,
                span is { } s ? (int)Math.Ceiling(s.TotalMinutes) : null);
            var until = pin.Expires is { } x ? $" until {x.ToLocalTime():yyyy-MM-dd HH:mm}" : "";
            AnsiConsole.MarkupLine($"[green]Pinned[/] {pin.Kind} {Markup.Escape(pin.Target)} to {Markup.Escape(MeshPins.Describe(pin))}" +
                $" ({(pin.Hard ? "hard" : "soft")}){until}.");
            if (MeshPins.Blocked(pin, pins.Present()) is { } blocked)
                AnsiConsole.MarkupLine($"[yellow]Its work is {Markup.Escape(blocked)}.[/]");
        });
    }
}

/// <summary><c>orchestrator unpin &lt;repo|ticket-id&gt;</c> (M.ORCH-T2624): clears its pin; its work goes anywhere again.</summary>
internal sealed class UnpinCommand : Command<UnpinCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<TARGET>")]
        [Description("The pinned repo name or ticket ID.")]
        public string Target { get; init; } = "";
    }

    public override int Execute(CommandContext context, Settings settings) => PinsCommand.With(pins =>
    {
        var (kind, target) = MeshPins.TargetOf(settings.Target);
        AnsiConsole.MarkupLine(pins.Clear(settings.Target)
            ? $"[green]Unpinned[/] {kind} {Markup.Escape(target)}."
            : $"[yellow]{kind} {Markup.Escape(target)} wasn't pinned.[/]");
    });
}

/// <summary><c>orchestrator pins</c> (M.ORCH-T2624): every pin in the mesh, who set it and when, and its state (M.ORCH-T2641):
/// hard or soft, until when, or blocked with the machine or login its work waits for.</summary>
internal sealed class PinsCommand : Command
{
    public override int Execute(CommandContext context) => With(pins =>
    {
        var all = pins.All();
        if (all.Count == 0) { AnsiConsole.MarkupLine("No pins: every repo and ticket goes to any machine and login."); return; }
        var presence = pins.Present();
        var table = new Table().AddColumns("Kind", "Target", "Machine", "Login", "State", "Set by", "Set at");
        foreach (var p in all)
        {
            var state = Markup.Escape(MeshPins.State(p, presence));
            table.AddRow(p.Kind, Markup.Escape(p.Target), Markup.Escape(p.Machine ?? "any"), Markup.Escape(p.Login ?? "any"),
                MeshPins.Blocked(p, presence) is null ? state : $"[yellow]{state}[/]",
                Markup.Escape(p.SetBy), p.SetAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
        }
        AnsiConsole.Write(table);
    });

    /// <summary>Runs <paramref name="act"/> on this machine's pins, saying why when it isn't in a mesh or the database didn't answer.</summary>
    internal static int With(Action<MeshPins> act)
    {
        if (MeshPins.For(Ctx.Settings) is not { } pins)
        {
            AnsiConsole.MarkupLine($"[red]This machine isn't in a mesh: no {Markup.Escape(MeshConfig.FilePath)} (setup-node.ps1 makes it).[/]");
            return 1;
        }
        try { act(pins); return 0; }
        catch (SqlException ex) { AnsiConsole.MarkupLine($"[red]The shared database didn't answer: {Markup.Escape(ex.Message)}[/]"); return 3; }
        catch (MeshSchemaException ex) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]"); return 3; }
        // On a spoke (M.ORCH-T5712): the hub refused the change, never answered it, or couldn't be asked for the pins.
        catch (MeshStoreException ex) when (ex.Reason == MeshStoreException.Unavailable)
        {
            AnsiConsole.MarkupLine($"[red]Not confirmed: {Markup.Escape(ex.Message)}. The change may or may not have been made; orchestrator pins shows it once the hub answers.[/]");
            return 3;
        }
        catch (MeshStoreException ex) { AnsiConsole.MarkupLine($"[red]Nothing was changed: {Markup.Escape(ex.Message)}.[/]"); return 3; }
        catch (InvalidOperationException ex) when (ex.InnerException is MeshStoreException) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}.[/]"); return 3; }
    }
}
