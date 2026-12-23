using System.ComponentModel;
using System.Diagnostics;
using MindAttic.SideBar;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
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
/// <para><c>attach &lt;MACHINE&gt;:&lt;SESSION&gt;</c> (M.ORCH-T5479) does the same for a CLI on another mesh machine, its frames over
/// that machine's link through this machine's gateway (<see cref="PeerAttach"/>). It exits <see cref="LinkLost"/> when the link
/// drops or isn't there; a supervised one then waits for the link and attaches again. Closing the window never stops the CLI.</para>
/// </summary>
internal sealed class AttachCommand : AsyncCommand<AttachCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<SESSION>")]
        [Description("A hosted CLI's session id, or the start of one, from orchestrator term list; machine:session for one on another mesh machine.")]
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

    /// <summary>A peer attach's exit code when its machine's link isn't there or dropped while its CLI may still run.</summary>
    private const int LinkLost = 3;

    /// <summary>What a supervisor keeps attached.</summary>
    /// <param name="Target">The attach child's argument, which also names the closing mark.</param>
    /// <param name="Name">What the tab calls it.</param>
    /// <param name="State">Whether its CLI still runs, as far as can be told.</param>
    /// <param name="HoldsSlot">Whether the supervisor holds the viewer slot itself, for as long as it runs: while it waits for a lost
    /// link there is no attach to hold it, and another window would open.</param>
    private sealed record Supervised(string Target, string Name, Func<Task<PeerSessionState>> State, bool HoldsSlot = false);

    /// <summary>Tells a supervisor's attach which target's viewer slot the supervisor already holds.</summary>
    private const string SlotHeldVariable = "MINDATTIC_ATTACH_SLOT";

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.Session))
        { AnsiConsole.MarkupLine("[red]Name the session to attach to (orchestrator term list lists them).[/]"); return 1; }
        if (!PeerSession.IsSafeTarget(settings.Session.Trim()))
        { AnsiConsole.MarkupLine("[red]That isn't a session id or machine:session: only letters, digits, dots, underscores and hyphens.[/]"); return 1; }
        var peer = PeerSession.Parse(settings.Session);
        if (peer is { IsHere: false }) return await PeerAsync(peer, settings.Supervised).ConfigureAwait(false);
        var (session, error) = DockTarget.Resolve(peer?.Id ?? settings.Session);
        if (session is null) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(error!)}[/]"); return 1; }
        if (string.Equals(session.Id, Environment.GetEnvironmentVariable("MINDATTIC_TERM_ID"), StringComparison.OrdinalIgnoreCase))
        { AnsiConsole.MarkupLine("[red]That is this CLI's own session: attach to it from another window.[/]"); return 1; }
        if (!OperatingSystem.IsWindows()) { AnsiConsole.MarkupLine("[red]attach runs on Windows only.[/]"); return 1; }
        if (settings.Supervised)
            return await SuperviseAsync(new Supervised(session.Id, session.Repo ?? session.Title ?? session.Id,
                () => Task.FromResult(TermSessions.Get(session.Id) is null ? PeerSessionState.Gone : PeerSessionState.Running))).ConfigureAwait(false);

        using var slot = TermAttach.TryHoldSlot(session.Id);
        if (slot is null)
        { AnsiConsole.MarkupLine($"[yellow]{Markup.Escape(session.Repo ?? session.Id)} already has a window of its own.[/]"); return 2; }

        var pipe = string.IsNullOrWhiteSpace(session.Pipe) ? TermProtocol.PipeName(session.Id) : session.Pipe;
        var name = session.Repo ?? session.Title ?? session.Id;
        if (await InConsoleAsync(name, (console, keys, size, title) => TermAttach.AttachAsync(pipe, console, keys, size, title, CancellationToken.None))
            .ConfigureAwait(false) is not { } ended) return 1;
        // A CLI that was stopped (SideBar's ×, orchestrator clis stop) takes its host and session record with it: exit clean then,
        // so Windows Terminal closes the tab instead of leaving "[process exited with code 2]" (M.ORCH-T5116). A host that
        // went away while its session is still listed is a lost link, and the tab stays to say so.
        // The pipe breaks a moment before the host removes its record, so the record gets a few seconds to go (live, 2026-12-14:
        // checked at once, a stopped CLI's tab stayed open).
        return ended.ExitCode is not null || await SessionGoneAsync(session.Id, TimeSpan.FromSeconds(5)).ConfigureAwait(false) ? 0 : 2;
    }

    /// <summary>Runs <paramref name="attach"/> (the console, its keys, its size and where titles go) with this console in raw VT
    /// mode, titled <paramref name="name"/>, and says how it ended; null, having said why, when there is no such console.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static async Task<TermAttach.Ended?> InConsoleAsync(string name,
        Func<Stream, Stream, Func<(ushort Cols, ushort Rows)>, Action<string>, Task<TermAttach.Ended>> attach)
    {
        using var raw = RawConsole.Enter(out var rawError);
        if (raw is null) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(rawError!)}[/]"); return null; }
        Console.Title = name;
        await using var console = Console.OpenStandardOutput();
        await using var keys = Console.OpenStandardInput();
        TermAttach.Ended ended;
        try
        {
            ended = await attach(console, keys, raw.Size, title => { try { Console.Title = title; } catch (IOException) { } }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException)
        {
            ended = new TermAttach.Ended(null, $"Couldn't attach to {name}: {ex.Message}");
        }
        await console.WriteAsync(System.Text.Encoding.UTF8.GetBytes(TermAttach.ResetModes + "\r\n")).ConfigureAwait(false);
        raw.Dispose();
        AnsiConsole.MarkupLine($"[grey]{Markup.Escape(ended.Message)}[/]");
        return ended;
    }

    /// <summary><c>attach machine:session</c> (M.ORCH-T5479): 0 when its CLI exited or is gone, 1 when it can't be attached to, 2
    /// when it already has a window here, <see cref="LinkLost"/> when its machine can't be reached.</summary>
    private static async Task<int> PeerAsync(PeerSession peer, bool supervised)
    {
        if (!OperatingSystem.IsWindows()) { AnsiConsole.MarkupLine("[red]attach runs on Windows only.[/]"); return 1; }
        new JsonStore().TryLoadSettings(out _); // the gateway's and the reattach's timings
        if (supervised)
            return await SuperviseAsync(new Supervised(peer.Address, peer.Address,
                async () => (await PeerAttach.FindAsync(peer, CancellationToken.None).ConfigureAwait(false)).State, HoldsSlot: true)).ConfigureAwait(false);

        var found = await PeerAttach.FindAsync(peer, CancellationToken.None).ConfigureAwait(false);
        if (found.Session is not { } session)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(found.Problem)}[/]");
            return found.State == PeerSessionState.Unreachable ? LinkLost : 1;
        }
        peer = peer with { Id = session.Id };
        var name = $"{peer.Machine}: {session.Repo ?? session.Title ?? session.Id}";
        var held = Environment.GetEnvironmentVariable(SlotHeldVariable) == peer.Address;
        using var slot = held ? null : TermAttach.TryHoldSlot(peer.Address);
        if (slot is null && !held)
        { AnsiConsole.MarkupLine($"[yellow]{Markup.Escape(name)} already has a window of its own here.[/]"); return 2; }
        if (string.Equals(session.Access, TermStreamChannel.Watch, StringComparison.OrdinalIgnoreCase)) name += " (watching only)";
        if (await InConsoleAsync(name, (console, keys, size, title) => PeerAttach.AttachAsync(peer, console, keys, size, title, CancellationToken.None))
            .ConfigureAwait(false) is not { } ended) return 1;
        if (ended.ExitCode is not null) return 0;
        // As a local attach's: a stopped CLI leaves its machine's list a moment after its stream ends.
        for (var tries = 0; tries < SessionTimings.PeerAttachGoneTries; tries++)
        {
            var state = (await PeerAttach.FindAsync(peer, CancellationToken.None).ConfigureAwait(false)).State;
            if (state == PeerSessionState.Gone) return 0;
            if (state != PeerSessionState.Running) break;
            await Task.Delay(SessionTimings.PeerAttachGoneWait).ConfigureAwait(false);
        }
        return LinkLost;
    }

    /// <summary>Waits <paramref name="wait"/>; true, at once, when <paramref name="target"/>'s window is being closed on purpose.</summary>
    private static async Task<bool> ClosingWithinAsync(string target, TimeSpan wait)
    {
        var until = DateTime.UtcNow + wait;
        while (true)
        {
            if (AttachClosing.IsMarked(target)) return true;
            var left = until - DateTime.UtcNow;
            if (left <= TimeSpan.Zero) return false;
            await Task.Delay(left < TimeSpan.FromMilliseconds(250) ? left : TimeSpan.FromMilliseconds(250)).ConfigureAwait(false);
        }
    }

    /// <summary>Runs <c>attach &lt;id&gt;</c> as a child in this console until it exits 0 or 2, which this exits with too. Any
    /// other exit (-1 when it was killed) starts it again after <see cref="ReattachDelay"/>, unless the session is marked as
    /// closing on purpose (exit 0, so the tab closes) or it has already come back <see cref="MaxReattaches"/> times in a minute.
    /// A peer's CLI whose link is lost is attached to again once its machine answers, as <see cref="PeerReattach"/> waits and stops.</summary>
    private static async Task<int> SuperviseAsync(Supervised session)
    {
        if (Environment.ProcessPath is not { } self) { AnsiConsole.MarkupLine("[red]This CLI's own exe can't be found to run the attach.[/]"); return 1; }
        using var slot = session.HoldsSlot ? TermAttach.TryHoldSlot(session.Target) : null;
        if (session.HoldsSlot && slot is null)
        { AnsiConsole.MarkupLine($"[yellow]{Markup.Escape(session.Name)} already has a window of its own here.[/]"); return 2; }
        // The keys belong to the attach: Ctrl+C or Ctrl+Break never ends the supervisor under it.
        Console.CancelKeyPress += (_, e) => e.Cancel = true;
        var log = OrchestratorLog.For("Attach");
        var name = session.Name;
        var restarts = new Queue<DateTime>();
        var lost = new PeerReattach(SessionTimings.PeerTermReattach, SessionTimings.PeerAttachReattachMax, SessionTimings.PeerAttachGiveUp);
        while (true)
        {
            var psi = new ProcessStartInfo(self) { UseShellExecute = false };
            psi.ArgumentList.Add("attach");
            psi.ArgumentList.Add(session.Target);
            if (session.HoldsSlot) psi.Environment[SlotHeldVariable] = session.Target;
            int code;
            var ran = Stopwatch.StartNew();
            using (var child = Process.Start(psi))
            {
                if (child is null) { AnsiConsole.MarkupLine("[red]The attach couldn't start.[/]"); return 1; }
                await child.WaitForExitAsync().ConfigureAwait(false);
                code = child.ExitCode;
            }
            if (code is 0 or 2) return code;
            lost.Ended(ran.Elapsed);
            if (AttachClosing.IsMarked(session.Target))
            {
                log.Information("{Id:l}'s attach ended (exit {Code}) while its window closes on purpose; the tab closes", session.Target, code);
                return 0;
            }
            // Its CLI is gone (bughunt M.ORCH-T5465): every reattach would exit 1 at once and the tab would end up dead after the cap.
            var state = await session.State().ConfigureAwait(false);
            if (state == PeerSessionState.Gone)
            {
                log.Information("{Id:l}'s attach ended (exit {Code}) and its session is gone; the tab closes", session.Target, code);
                return 0;
            }
            if (code == LinkLost || state is PeerSessionState.Unreachable or PeerSessionState.Refused)
            {
                log.Warning("{Id:l}'s link is lost (exit {Code}); waiting for its machine", session.Target, code);
                AnsiConsole.MarkupLine($"[yellow]Waiting for {Markup.Escape(name)}'s machine; this tab attaches again once it answers...[/]");
                do
                {
                    var (wait, stop) = lost.Next(state, DateTime.UtcNow);
                    if (stop is not null)
                    {
                        log.Warning("{Id:l}: not attaching again: {Why:l}", session.Target, stop);
                        AnsiConsole.MarkupLine($"[red]Not attaching to {Markup.Escape(name)} again: {Markup.Escape(stop)}. Its CLI, if it runs, is untouched. Close this tab, and open the CLI from the sidebar once its machine is back.[/]");
                        return 1;
                    }
                    if (await ClosingWithinAsync(session.Target, wait).ConfigureAwait(false)) return 0;
                    state = await session.State().ConfigureAwait(false);
                }
                while (state is PeerSessionState.Unreachable or PeerSessionState.Refused);
                if (state == PeerSessionState.Gone) return 0;
                continue;
            }
            var now = DateTime.UtcNow;
            while (restarts.Count > 0 && now - restarts.Peek() > ReattachWindow) restarts.Dequeue();
            if (restarts.Count >= MaxReattaches)
            {
                log.Warning("{Id:l}'s attach ended (exit {Code}) {Count} times within {Window}; not reattaching", session.Target, code, restarts.Count + 1, ReattachWindow);
                AnsiConsole.MarkupLine($"[red]{Markup.Escape(name)}'s attach keeps being ended (exit {code}); not reattaching. Close this tab and show the CLI again.[/]");
                return code;
            }
            restarts.Enqueue(now);
            log.Warning("{Id:l}'s attach was ended from outside (exit {Code}); reattaching", session.Target, code);
            AnsiConsole.MarkupLine($"[yellow]The attach to {Markup.Escape(name)} was ended (exit {code}); reattaching...[/]");
            // Closed on purpose while it waited to reattach (M.ORCH-T5563).
            if (await ClosingWithinAsync(session.Target, ReattachDelay).ConfigureAwait(false)) return 0;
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
