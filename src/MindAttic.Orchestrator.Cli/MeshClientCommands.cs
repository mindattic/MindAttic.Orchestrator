using MindAttic.Orchestrator.Mesh.Transport;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// <c>orchestrator mesh client pair</c> (M.ORCH-T4742, docs/electron/remote-clients.md section 3): on an issuer node, makes a
/// one-time client pairing code (<see cref="ClientPairing"/>), live <c>ClientPairCodeMinutes</c> and burned after
/// <c>ClientPairCodeAttempts</c> wrong tries. The code is shown once on this console and kept nowhere but as a hash in
/// <see cref="ClientPairing.DefaultFile"/>. Exit 1 when this node isn't an issuer.
/// </summary>
internal sealed class MeshClientPairCommand : Command
{
    public override int Execute(CommandContext context)
    {
        using (var issuer = MeshCa.LoadIssuer(MeshCa.IssuerKeyFile, MeshCa.IssuerCertFile))
            if (issuer is null) { AnsiConsole.MarkupLine("[red]This machine isn't a mesh issuer; pair from an issuer node.[/]"); return 1; }
        var s = Ctx.Settings;
        var code = new ClientPairing(ClientPairing.DefaultFile).Issue(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(s.ClientPairCodeMinutes), s.ClientPairCodeAttempts);
        AnsiConsole.MarkupLine("Client pairing code (shown once, good for one device):");
        AnsiConsole.MarkupLine($"  [bold]{Markup.Escape(code.Text)}[/]");
        AnsiConsole.MarkupLine($"[grey]Live until {code.Expires.ToLocalTime():HH:mm}; enter it on the device to pair it with this mesh.[/]");
        return 0;
    }
}

/// <summary>
/// <c>orchestrator mesh client list</c> (M.ORCH-T4742): the client devices this node's roster lists, each with its id prefix,
/// name, when it was added, when it was last seen and whether it is revoked. Never a code or a key. Read-only.
/// </summary>
internal sealed class MeshClientListCommand : Command
{
    public override int Execute(CommandContext context)
    {
        var devices = new RosterStore(RosterStore.DefaultFile).Roster?.Devices() ?? [];
        if (devices.Count == 0) { AnsiConsole.MarkupLine("[grey]No client device is paired.[/]"); return 0; }
        var table = new Table().Border(TableBorder.Simple).AddColumns("Id", "Name", "Added", "Last seen", "Revoked");
        foreach (var d in devices)
            table.AddRow(Markup.Escape(d.Id[..8]), Markup.Escape(d.Name), Local(d.AddedAt), d.LastSeen is { } seen ? Local(seen) : "[grey]never[/]",
                d.RevokedAt is { } at ? $"[red]{Local(at)}[/] {Markup.Escape(d.RevokeReason ?? "")}" : "");
        AnsiConsole.Write(table);
        return 0;
    }

    private static string Local(DateTimeOffset at) => at.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
}

/// <summary>
/// <c>orchestrator mesh client revoke &lt;device&gt; [--reason &lt;why&gt;] [--yes]</c> (M.ORCH-T4742): on an issuer node, publishes the
/// next signed roster with the device (an id prefix of at least 8 characters, or its name) revoked; it stays listed as revoked
/// and every node refuses it. Asks first unless --yes. Exit 1 when this node can't sign or the revoke isn't confirmed, 2 when
/// the device isn't found (or is ambiguous) or the roster isn't taken.
/// </summary>
internal sealed class MeshClientRevokeCommand : Command<MeshClientRevokeCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<DEVICE>")]
        [System.ComponentModel.Description("The device's name, or an id prefix of at least 8 characters, as mesh client list shows it.")]
        public string Device { get; init; } = "";

        [CommandOption("--reason <WHY>")]
        [System.ComponentModel.Description("Why, kept in the roster.")]
        public string Reason { get; init; } = "revoked";

        [CommandOption("--yes")]
        [System.ComponentModel.Description("Revoke without asking.")]
        public bool Yes { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var now = DateTimeOffset.UtcNow;
        if (MeshRosters.Root() is not { } root) return 1;
        using (root)
        {
            using var signer = MeshCa.LoadIssuer(MeshCa.IssuerKeyFile, MeshCa.IssuerCertFile);
            if (signer is null) { AnsiConsole.MarkupLine("[red]This machine isn't a mesh issuer; revoke from an issuer node.[/]"); return 1; }
            var store = new RosterStore(RosterStore.DefaultFile);
            var roster = store.Roster ?? MeshRosters.First(signer, root, now);
            var text = settings.Device.Trim();
            var found = roster.FindDevices(text);
            if (found.Count == 0) { AnsiConsole.MarkupLine($"[red]The roster lists no device {Markup.Escape(text)}.[/]"); return 2; }
            if (found.Count > 1) { AnsiConsole.MarkupLine($"[red]{found.Count} devices match {Markup.Escape(text)}; name one by a longer id prefix.[/]"); return 2; }
            var device = found[0];
            var (next, problem) = roster.RevokeDevice(device.Id, settings.Reason, Environment.UserName, now);
            if (next is null) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(problem!)}[/]"); return 2; }
            if (!settings.Yes)
            {
                var ask = $"Revoke device {Markup.Escape(device.Name)} ({Markup.Escape(device.Id[..8])})? It will be refused on every node.";
                if (Console.IsInputRedirected) { AnsiConsole.MarkupLine($"[red]{ask} Run it again with --yes to confirm.[/]"); return 1; }
                if (!AnsiConsole.Confirm(ask, false)) { AnsiConsole.MarkupLine("[grey]Not revoked.[/]"); return 1; }
            }
            if (MeshRosters.Publish(store, next, signer, root, now) is { } refused) { AnsiConsole.MarkupLine($"[red]The roster wasn't taken: {Markup.Escape(refused)}[/]"); return 2; }
            AnsiConsole.MarkupLine($"[green]Revoked[/] device {Markup.Escape(device.Name)} ({Markup.Escape(device.Id[..8])}) in roster v{next.Version}.");
            return 0;
        }
    }
}
