using System.ComponentModel;
using System.Diagnostics;
using MindAttic.SideBar;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Term;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// <c>orchestrator attach &lt;SESSION&gt;</c> (M.ORCH-T4980): makes this console window a hosted CLI's own terminal. It joins the
/// CLI's CliHost session as an interactive viewer (<see cref="TermAttach"/>), writes its VT output to the console, sends the
/// console's keys and size back, and holds the session's viewer slot (<see cref="TermViewerSlot"/>) so no fallback viewer or
/// Show CLI window doubles it. It ends when the CLI exits or its host goes away; closing the window ends only this process, and
/// the CLI runs on under its host.
/// <para><c>--supervised</c> (M.ORCH-T5459), as a Windows Terminal tab runs it: runs the attach as its own child and starts it
/// again when something outside ends it (any exit but 0 or 2), unless the window is being closed on purpose
/// (<see cref="AttachClosing"/>), so a killed attach no longer leaves a dead tab.</para>
/// </summary>
internal sealed class AttachCommand : AsyncCommand<AttachCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<SESSION>")]
        [Description("A hosted CLI's session id, or the start of one, from orchestrator term list.")]
        public string Session { get; init; } = "";

        [CommandOption("--supervised")]
        [Description("Run the attach as a child and reattach when it is ended from outside, unless its window is being closed on purpose.")]
        public bool Supervised { get; init; }
    }

    /// <summary>How long after an attach was ended from outside it starts again.</summary>
    private static readonly TimeSpan ReattachDelay = TimeSpan.FromSeconds(1);

    /// <summary>At most this many reattaches within <see cref="ReattachWindow"/>; past it the tab stays to say why.</summary>
    private const int MaxReattaches = 5;

    private static readonly TimeSpan ReattachWindow = TimeSpan.FromMinutes(1);

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.Session))
        { AnsiConsole.MarkupLine("[red]Name the session to attach to (orchestrator term list lists them).[/]"); return 1; }
        var (session, error) = DockTarget.Resolve(settings.Session);
        if (session is null) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(error!)}[/]"); return 1; }
        if (string.Equals(session.Id, Environment.GetEnvironmentVariable("MINDATTIC_TERM_ID"), StringComparison.OrdinalIgnoreCase))
        { AnsiConsole.MarkupLine("[red]That is this CLI's own session: attach to it from another window.[/]"); return 1; }
        if (!OperatingSystem.IsWindows()) { AnsiConsole.MarkupLine("[red]attach runs on Windows only.[/]"); return 1; }
        if (settings.Supervised) return await SuperviseAsync(session).ConfigureAwait(false);

        using var slot = TermAttach.TryHoldSlot(session.Id);
        if (slot is null)
        { AnsiConsole.MarkupLine($"[yellow]{Markup.Escape(session.Repo ?? session.Id)} already has a window of its own.[/]"); return 2; }

        using var raw = RawConsole.Enter(out var rawError);
        if (raw is null) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(rawError!)}[/]"); return 1; }

        var pipe = string.IsNullOrWhiteSpace(session.Pipe) ? TermProtocol.PipeName(session.Id) : session.Pipe;
        var name = session.Repo ?? session.Title ?? session.Id;
        Console.Title = name;
        await using var console = Console.OpenStandardOutput();
        await using var keys = Console.OpenStandardInput();
        TermAttach.Ended ended;
        try
        {
            ended = await TermAttach.AttachAsync(pipe, console, keys, raw.Size, title => { try { Console.Title = title; } catch (IOException) { } },
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException)
        {
            ended = new TermAttach.Ended(null, $"Couldn't attach to {name}: {ex.Message}");
        }
        await console.WriteAsync(System.Text.Encoding.UTF8.GetBytes(TermAttach.ResetModes + "\r\n")).ConfigureAwait(false);
        raw.Dispose();
        AnsiConsole.MarkupLine($"[grey]{Markup.Escape(ended.Message)}[/]");
        // A CLI that was stopped (SideBar's ×, orchestrator clis stop) takes its host and session record with it: exit clean then,
        // so Windows Terminal closes the tab instead of leaving "[process exited with code 2]" (M.ORCH-T5116). A host that
        // went away while its session is still listed is a lost link, and the tab stays to say so.
        // The pipe breaks a moment before the host removes its record, so the record gets a few seconds to go (live, 2026-12-14:
        // checked at once, a stopped CLI's tab stayed open).
        return ended.ExitCode is not null || await SessionGoneAsync(session.Id, TimeSpan.FromSeconds(5)).ConfigureAwait(false) ? 0 : 2;
    }

    /// <summary>Runs <c>attach &lt;id&gt;</c> as a child in this console until it exits 0 or 2, which this exits with too. Any
    /// other exit (-1 when it was killed) starts it again after <see cref="ReattachDelay"/>, unless the session is marked as
    /// closing on purpose (exit 0, so the tab closes) or it has already come back <see cref="MaxReattaches"/> times in a minute.</summary>
    private static async Task<int> SuperviseAsync(TermSessionRecord session)
    {
        if (Environment.ProcessPath is not { } self) { AnsiConsole.MarkupLine("[red]This CLI's own exe can't be found to run the attach.[/]"); return 1; }
        // The keys belong to the attach: Ctrl+C or Ctrl+Break never ends the supervisor under it.
        Console.CancelKeyPress += (_, e) => e.Cancel = true;
        var log = OrchestratorLog.For("Attach");
        var name = session.Repo ?? session.Title ?? session.Id;
        var restarts = new Queue<DateTime>();
        while (true)
        {
            var psi = new ProcessStartInfo(self) { UseShellExecute = false };
            psi.ArgumentList.Add("attach");
            psi.ArgumentList.Add(session.Id);
            int code;
            using (var child = Process.Start(psi))
            {
                if (child is null) { AnsiConsole.MarkupLine("[red]The attach couldn't start.[/]"); return 1; }
                await child.WaitForExitAsync().ConfigureAwait(false);
                code = child.ExitCode;
            }
            if (code is 0 or 2) return code;
            if (AttachClosing.IsMarked(session.Id))
            {
                log.Information("{Id:l}'s attach ended (exit {Code}) while its window closes on purpose; the tab closes", session.Id, code);
                return 0;
            }
            // Its CLI is gone (bughunt M.ORCH-T5465): every reattach would exit 1 at once and the tab would end up dead after the cap.
            if (TermSessions.Get(session.Id) is null)
            {
                log.Information("{Id:l}'s attach ended (exit {Code}) and its session is gone; the tab closes", session.Id, code);
                return 0;
            }
            var now = DateTime.UtcNow;
            while (restarts.Count > 0 && now - restarts.Peek() > ReattachWindow) restarts.Dequeue();
            if (restarts.Count >= MaxReattaches)
            {
                log.Warning("{Id:l}'s attach ended (exit {Code}) {Count} times within {Window}; not reattaching", session.Id, code, restarts.Count + 1, ReattachWindow);
                AnsiConsole.MarkupLine($"[red]{Markup.Escape(name)}'s attach keeps being ended (exit {code}); not reattaching. Close this tab and show the CLI again.[/]");
                return code;
            }
            restarts.Enqueue(now);
            log.Warning("{Id:l}'s attach was ended from outside (exit {Code}); reattaching", session.Id, code);
            AnsiConsole.MarkupLine($"[yellow]The attach to {Markup.Escape(name)} was ended (exit {code}); reattaching...[/]");
            await Task.Delay(ReattachDelay).ConfigureAwait(false);
            // Closed on purpose while it waited to reattach (M.ORCH-T5563).
            if (AttachClosing.IsMarked(session.Id)) return 0;
        }
    }

    /// <summary>Whether session <paramref name="id"/>'s record is gone within <paramref name="wait"/>: its CLI was stopped.
    /// <paramref name="exists"/> stands in for <see cref="TermSessions.Get"/> in tests.</summary>
    internal static async Task<bool> SessionGoneAsync(string id, TimeSpan wait, Func<string, bool>? exists = null)
    {
        exists ??= s => TermSessions.Get(s) is not null;
        var until = DateTime.UtcNow + wait;
        while (true)
        {
            if (!exists(id)) return true;
            if (DateTime.UtcNow >= until) return false;
            await Task.Delay(250).ConfigureAwait(false);
        }
    }
}
