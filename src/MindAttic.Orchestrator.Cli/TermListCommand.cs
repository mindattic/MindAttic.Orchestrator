using System.ComponentModel;
using System.IO.Pipes;
using System.Text.Json;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Term;
using Spectre.Console;
using Spectre.Console.Cli;
using MindAttic.Orchestrator.Platform.Ipc;

/// <summary><c>orchestrator term list [--json]</c> (M.ORCH-T4625): every headless CLI on this machine, each under its own TermHost,
/// read from the session registry (<see cref="TermSessions"/>), which needs no frontend, no UiHost and no daemon running. It is how
/// to check that CLIs outlive every UI: close all four frontends and the list is the same.</summary>
internal sealed class TermListCommand : Command<TermListCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--json")]
        [Description("One JSON array of the session records instead of the table.")]
        public bool Json { get; init; }
    }

    private static readonly JsonSerializerOptions JsonOut = new() { WriteIndented = true };

    public override int Execute(CommandContext context, Settings settings)
    {
        var live = TermSessions.Enumerate(null, out var complete);
        if (settings.Json)
        {
            Console.Out.WriteLine(JsonSerializer.Serialize(live, JsonOut));
            return complete ? 0 : 3;
        }
        if (live.Count == 0) AnsiConsole.MarkupLine("[grey]No headless CLI is running on this machine.[/]");
        else
        {
            var table = new Table().AddColumns("Id", "Repo", "Login", "State", "Size", "Host pid", "Started");
            foreach (var s in live)
                table.AddRow(
                    Markup.Escape(s.Id.Length > 12 ? s.Id[..12] : s.Id),
                    Markup.Escape(s.Repo ?? s.Title ?? ""),
                    Markup.Escape(s.Login ?? s.Account ?? ""),
                    Markup.Escape(s.ExitCode is { } code ? $"{s.State} ({code})" : s.State),
                    $"{s.Cols}x{s.Rows}",
                    s.HostPid.ToString(),
                    s.StartedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
            AnsiConsole.Write(table);
            AnsiConsole.MarkupLine($"[grey]{live.Count} headless CLI(s), each under its own TermHost; any frontend attaches to them through UiHost /term.[/]");
        }
        if (!complete) { AnsiConsole.MarkupLine("[yellow]A session record couldn't be read just now; the list may be short.[/]"); return 3; }
        return 0;
    }
}

/// <summary><c>orchestrator term screen &lt;SESSION&gt;</c> (M.ORCH-T4627): a headless CLI's visible screen as plain text, read with
/// the host's one-shot screen request (<see cref="TermScreenText.RequestAsync"/>, which never joins its viewers or sizes it), so a
/// CLI's state is checkable with no frontend open. SESSION is an id or its start, as <c>orchestrator term list</c> shows.</summary>
internal sealed class TermScreenCommand : AsyncCommand<TermScreenCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<SESSION>")]
        [Description("A headless CLI's session id, or the start of one, from orchestrator term list.")]
        public string Session { get; init; } = "";
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings)
    {
        var (session, error) = DockTarget.Resolve(settings.Session);
        if (session is null) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(error!)}[/]"); return 1; }
        try
        {
            using var limit = new CancellationTokenSource(TermSendKeys.Timeout);
            await using var pipe = new NamedPipeClientStream(".", IpcPipes.Name(string.IsNullOrWhiteSpace(session.Pipe) ? TermProtocol.PipeName(session.Id) : session.Pipe),
                PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(limit.Token);
            var viewer = TermProtocol.LogSafeId(TermProtocol.ViewerIdOn($"term-screen-{Environment.ProcessId}"));
            if (await TermScreenText.RequestAsync(pipe, viewer, limit.Token) is not { } screen)
            { AnsiConsole.MarkupLine("[yellow]The host didn't answer with its screen.[/]"); return 2; }
            foreach (var line in screen.Lines) Console.Out.WriteLine(line);
            AnsiConsole.MarkupLine($"[grey]{Markup.Escape(session.Repo ?? session.Title ?? session.Id)}: {screen.Cols}x{screen.Rows}{(screen.Asking ? ", asking" : "")}[/]");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or TimeoutException or UnauthorizedAccessException)
        {
            AnsiConsole.MarkupLine($"[red]Couldn't read {Markup.Escape(session.Id)}'s screen: {Markup.Escape(ex.Message)}[/]");
            return 2;
        }
    }
}
