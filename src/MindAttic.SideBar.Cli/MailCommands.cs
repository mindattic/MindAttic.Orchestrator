using System.ComponentModel;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using MindAttic.SideBar;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Term;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// <c>orchestrator mail send|list</c> (M.ORCH-T1745, roadmap Phase 1): the agent mailbox (<see cref="Mailbox"/>) by hand. A message
/// is left for an agent by its stable id; the daemon hands it to that agent's CLI on its next prompt and marks it read.
/// </summary>
internal static class MailCli
{
    public static Mailbox Box() => new(AgentsCli.Db());

    public static IReadOnlyList<LiveCli> Live() => MailTargets.Live(new ContextCycler(), new AccountDirs());
}

internal sealed class MailSendCommand : Command<MailSendCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<TO>")]
        [Description("Who it's for: an agent id (agt-...), or a running CLI's process id, login (email or the part before the @), session id or repo folder; orchestrator mail who lists them.")]
        public string To { get; init; } = "";

        [CommandArgument(1, "<BODY>")]
        [Description("What it says.")]
        public string Body { get; init; } = "";

        [CommandOption("--unit <ID>")]
        [Description("The unit (ticket) it's about.")]
        public string? Unit { get; init; }

        [CommandOption("--force")]
        [Description("Send to an id the agents table doesn't have.")]
        public bool Force { get; init; }

        [CommandOption("--json")]
        [Description("Print the message as JSON.")]
        public bool Json { get; init; }

        [CommandOption("--wait <SECONDS>")]
        [Description("Wait up to this many seconds and say when it was delivered and read, here or on another mesh machine.")]
        public int? Wait { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings) => AgentsCli.Guard(() =>
    {
        var live = MailCli.Live();
        // machine:name goes to that machine (M.ORCH-T2717); this machine's own name is the same as none.
        var (machine, name) = MeshMailTargets.Split(settings.To);
        var config = MeshConfig.Load();
        if (machine is not null && config is not null && machine.Equals(config.Machine, StringComparison.OrdinalIgnoreCase)) machine = null;
        string? to = null, error = null;
        if (machine is null) to = MailTargets.Resolve(name, live, out error);
        var cli = to is null ? null : live.FirstOrDefault(c => c.Agent.Equals(to, StringComparison.OrdinalIgnoreCase));
        // Not running here (or not found, though not when more than one CLI here matched): the mesh's agent directory is asked.
        var ambiguousHere = to is null && machine is null && error is not null && !error.StartsWith("No running CLI", StringComparison.Ordinal);
        if (!ambiguousHere && cli is null && SendRemote(settings, config, machine is null ? name : settings.To, mustReach: to is null, error) is { } sent)
            return sent;
        if (to is null)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(error ?? "No one named.")}[/]");
            return 1;
        }
        if (!settings.Force && cli is null && AgentsCli.Book().Find(to) is null)
        {
            AnsiConsole.MarkupLine($"[red]No running CLI or agent is {Markup.Escape(to)} (orchestrator mail who lists them; --force sends anyway).[/]");
            return 1;
        }
        var box = MailCli.Box();
        var message = box.Send(to, Sender(), settings.Body, DateTime.UtcNow, settings.Unit);
        if (settings.Json)
        {
            Console.WriteLine(JsonSerializer.Serialize(message, BranchesCommand.Indented));
            return 0;
        }
        var where = cli is null ? "" : $" (pid {cli.Pid}, {cli.Folder ?? "?"}, {cli.Login ?? "global login"})";
        AnsiConsole.MarkupLine($"Sent [bold]{message.Id}[/] to {Markup.Escape(message.To + where)} from {Markup.Escape(message.From)}" +
                               (message.Unit is { } u ? $" about {Markup.Escape(u)}" : "") + "; its CLI gets it on its next prompt.");
        if (settings.Wait is > 0 and var seconds)
            WaitFor(seconds, Ctx.Store().LoadSettings().MeshMailWaitPollSeconds, "this machine", () =>
                box.Find(message.Id) is { } m ? (m.SentUtc, message.To, m.ReadUtc) : (null, null, null));
        return 0;
    });

    // The sender is always who actually sent it (no --from), so a reply reaches them and no one can sign as another.
    private static string Sender() => AgentIds.Current() ?? new AccountDirs().Current()?.Email ?? "user";

    /// <summary>
    /// Sends to a CLI on another machine through <c>mesh_mail</c> (M.ORCH-T2717), found in the shared agent directory. Null when the
    /// target isn't there and needn't be (<paramref name="mustReach"/> false: an agent id or name that may still be this machine's),
    /// so the local mailbox takes it; otherwise the exit code, after saying where it went or why it couldn't go. On a kept node, or a
    /// spoke whose hub refuses or can't answer, it is never left in the local mailbox as though sent: whether that agent is on another
    /// machine isn't known, and nothing would take it there (M.ORCH-T5711).
    /// </summary>
    private static int? SendRemote(Settings settings, MeshConfig? config, string target, bool mustReach, string? localError)
    {
        string Why(string reason) => (localError is null ? "" : localError + " ") + reason;
        int NotSent(string reason)
        {
            AnsiConsole.MarkupLine($"[red]Not sent. {Markup.Escape(localError ?? $"No CLI running here is {target}.")} {Markup.Escape(reason)}[/]");
            return 1;
        }
        if (MeshMail.Refusal(NodeOwnership.Here()) is { } refusal) return NotSent($"Mail to other machines was refused: {refusal}.");
        // Without a mesh (or on an older shared schema) only a machine:name target is told why; anything else is mailed as before.
        var named = localError is null && mustReach;
        if (config is null)
        {
            if (!named) return null;
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(Why($"Cross-machine mail needs this machine in a mesh (no {MeshConfig.FilePath})."))}[/]");
            return 1;
        }
        var s = Ctx.Store().LoadSettings();
        var agents = MeshAgents.For(s, config)!;
        var mail = MeshMail.For(s, config)!;
        var sending = false;
        Guid? sent = null;
        try
        {
            if (!mail.Ready())
            {
                if (mail.ThroughHub) return NotSent($"The hub's shared mesh database is older than this build's mail needs; {MeshSchema.UpdateNotice}.");
                if (!named) return null;
                AnsiConsole.MarkupLine($"[red]{Markup.Escape(Why($"Cross-machine mail needs the shared mesh database at schema v{MeshAgents.SchemaVersion}; {MeshSchema.UpdateNotice}."))}[/]");
                return 1;
            }
            if (MeshMailTargets.Resolve(target, config.Machine, agents.List(), out var candidates, out var error) is not { } row)
            {
                if (candidates.Count < 2 && !mustReach) return null;
                AnsiConsole.MarkupLine($"[red]{Markup.Escape(candidates.Count > 1 ? error! : Why(error!))}[/]");
                return 1;
            }
            var from = Sender();
            sending = true;
            var id = mail.Send(row.Machine, row.AgentId, row.SessionId, row.Folder, from, null, settings.Body, settings.Unit);
            sent = id;
            if (settings.Json)
                Console.WriteLine(JsonSerializer.Serialize(new { Id = id, row.Machine, To = row.AgentId, row.SessionId, row.Folder, From = from, settings.Unit },
                    BranchesCommand.Indented));
            else
                AnsiConsole.MarkupLine($"Sent [bold]{id}[/] through the mesh to {Markup.Escape(MeshMailTargets.Describe(row))} from {Markup.Escape(from)}" +
                                       (settings.Unit is { } u ? $" about {Markup.Escape(u.Trim().ToUpperInvariant())}" : "") +
                                       $"; {Markup.Escape(row.Machine)}'s daemon puts it in that CLI's mailbox and it gets it on its next prompt.");
            if (settings.Wait is > 0 and var seconds)
                WaitFor(seconds, s.MeshMailWaitPollSeconds, row.Machine, () =>
                    mail.Find(id) is { } m ? (m.DeliveredUtc, m.DeliveredTo, m.ReadUtc) : (null, null, null));
            return 0;
        }
        catch (Exception ex) when (ex is MeshStoreException || mail.ThroughHub && ex is MeshSchemaException)
        {
            if (sent is not null)
            {
                AnsiConsole.MarkupLine($"[yellow]It was sent, but whether it was delivered can't be looked up: {Markup.Escape(ex.Message)}.[/]");
                return 0;
            }
            if (!sending || ex is not MeshStoreException { Reason: MeshStoreException.Unavailable }) return NotSent($"The mesh said: {ex.Message}.");
            // It was asked and its answer never came, so neither "sent" nor "not sent" is known.
            AnsiConsole.MarkupLine($"[red]Not confirmed: the hub didn't say the message was stored ({Markup.Escape(ex.Message)}). It may still arrive; sent again, it could arrive twice.[/]");
            return 1;
        }
        catch (Exception ex) when (ex is SqlException or MeshSchemaException)
        {
            if (!mustReach) return null;
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(Why(ex is SqlException sql ? MeshTls.Explain(sql, config.ConnectionString) : ex.Message))}[/]");
            return 1;
        }
    }

    /// <summary>Looks at a sent message every <paramref name="pollSeconds"/> for up to <paramref name="seconds"/>, saying when it was
    /// delivered (put in its CLI's mailbox on <paramref name="machine"/>) and when its CLI took it.</summary>
    private static void WaitFor(int seconds, int pollSeconds, string machine, Func<(DateTime? Delivered, string? To, DateTime? Read)> look)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        var saidDelivered = false;
        while (true)
        {
            var (delivered, to, read) = look();
            if (delivered is { } d && !saidDelivered)
            {
                AnsiConsole.MarkupLine($"Delivered to {Markup.Escape(to ?? "?")} on {Markup.Escape(machine)} at {Markup.Escape(AgentsCli.When(d))}.");
                saidDelivered = true;
            }
            if (read is { } r)
            {
                AnsiConsole.MarkupLine($"Read at {Markup.Escape(AgentsCli.When(r))}: its CLI took it into a turn.");
                return;
            }
            if (DateTime.UtcNow >= until) break;
            Thread.Sleep(TimeSpan.FromSeconds(Math.Max(1, pollSeconds)));
        }
        AnsiConsole.MarkupLine(saidDelivered
            ? $"[yellow]Not read after {seconds}s: its CLI takes it at its next prompt.[/]"
            : $"[yellow]Not delivered after {seconds}s: {Markup.Escape(machine)}'s daemon relays it on its next pass while it runs.[/]");
    }
}

internal sealed class MailWhoCommand : Command<MailWhoCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--json")]
        [Description("Print them as JSON.")]
        public bool Json { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings) => AgentsCli.Guard(() =>
    {
        var live = MailCli.Live();
        if (settings.Json)
        {
            Console.WriteLine(JsonSerializer.Serialize(live, BranchesCommand.Indented));
            return 0;
        }
        if (live.Count == 0)
        {
            AnsiConsole.MarkupLine("[grey]No running CLI has an agent id to take mail.[/]");
            return 0;
        }
        var me = AgentIds.Current();
        var table = new Table().Border(TableBorder.Rounded).AddColumns("Pid", "Agent", "Login", "Folder", "State", "Last turn");
        foreach (var c in live)
            table.AddRow(
                c.Pid.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Markup.Escape(c.Agent) + (c.Agent.Equals(me, StringComparison.OrdinalIgnoreCase) ? " [grey](this CLI)[/]" : ""),
                Markup.Escape(c.Login ?? "global"),
                Markup.Escape(c.Folder ?? ""),
                c.Idle ? "idle" : "[yellow]busy[/]",
                c.TurnUtc == DateTime.MinValue ? "-" : Markup.Escape(AgentsCli.When(c.TurnUtc)));
        AnsiConsole.Write(table);
        AnsiConsole.MarkupLine("[grey]orchestrator tell <pid|login|folder|agt-id> \"...\" leaves one a message; it gets it on its next prompt.[/]");
        return 0;
    });
}

internal sealed class MailListCommand : Command<MailListCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[AGENT]")]
        [Description("Only this agent's mail. Default: this CLI's own agent (MINDATTIC_AGENT_ID), else everyone's.")]
        public string? To { get; init; }

        [CommandOption("--all")]
        [Description("The read messages too.")]
        public bool All { get; init; }

        [CommandOption("--everyone")]
        [Description("Every agent's mail, even in a CLI that runs as an agent.")]
        public bool Everyone { get; init; }

        [CommandOption("--limit <N>")]
        [Description("At most this many, newest first (default 50).")]
        public int Limit { get; init; } = 50;

        [CommandOption("--json")]
        [Description("Print them as JSON.")]
        public bool Json { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings) => AgentsCli.Guard(() =>
    {
        var to = settings.To is { } t && !string.IsNullOrWhiteSpace(t) ? t : settings.Everyone ? null : AgentIds.Current();
        var messages = MailCli.Box().List(to, settings.All, settings.Limit);
        if (settings.Json)
        {
            Console.WriteLine(JsonSerializer.Serialize(messages, BranchesCommand.Indented));
            return 0;
        }
        if (messages.Count == 0)
        {
            AnsiConsole.MarkupLine($"[grey]No {(settings.All ? "" : "unread ")}mail{(to is null ? "" : $" for {Markup.Escape(to)}")}.[/]");
            return 0;
        }
        var table = new Table().Border(TableBorder.Rounded).AddColumns("Id", "To", "From", "Unit", "Sent", "Read", "Body");
        foreach (var m in messages)
            table.AddRow(
                m.Id,
                Markup.Escape(m.To),
                Markup.Escape(m.From),
                Markup.Escape(m.Unit ?? ""),
                Markup.Escape(AgentsCli.When(m.SentUtc)),
                m.ReadUtc is { } r ? Markup.Escape(AgentsCli.When(r)) : "[yellow]unread[/]",
                Markup.Escape(m.Body.Length > 80 ? m.Body[..77] + "..." : m.Body));
        AnsiConsole.Write(table);
        return 0;
    });
}
