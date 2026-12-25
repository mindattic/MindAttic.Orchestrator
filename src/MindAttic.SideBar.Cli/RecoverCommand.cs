using System.ComponentModel;
using MindAttic.SideBar.Activity;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Setup;
using MindAttic.SideBar.Term;
using MindAttic.SideBar.Ui.Dashboard;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary><c>orchestrator recover</c> (M.ORCH-T5770, docs/RECOVERY.md): the CLIs a crash or reboot cut off, from the open
/// <c>recovery.N.json</c> (<see cref="RecoveryStore"/>), whether each runs again, and what reopens the rest from its own saved tab,
/// so the workspace root (which <c>start</c> has no repo name for) comes back like any repo.</summary>
internal sealed class RecoverCommand : Command<RecoverCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--resume")]
        [Description("Reopen every lost CLI that isn't running, one after another, on its own conversation, login and tab. One whose conversation isn't known is left, with the likely ones listed; so is the rest once memory or disk is short (run it again later).")]
        public bool Resume { get; init; }

        [CommandOption("--session <HOST=ID>")]
        [Description("The conversation of a lost CLI the save doesn't have: its host id (the first column) and the Claude session id. Repeatable; kept in the recovery.")]
        public string[] Sessions { get; init; } = [];

        [CommandOption("--sign-off")]
        [Description("Close the recovery: it is done. Refused while a lost CLI isn't running, unless --force. Until then no new recovery is written.")]
        public bool SignOff { get; init; }

        [CommandOption("--force")]
        [Description("With --sign-off: sign off though some CLIs weren't reopened.")]
        public bool Force { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var store = new RecoveryStore();
        Recovery? open;
        try { open = store.Open(); }
        catch (InvalidDataException ex) { return Fail(ex.Message); }
        if (open is null) { Console.WriteLine("No open recovery: nothing was cut off, or it was signed off."); return 0; }

        if (settings.Sessions.Length > 0)
        {
            var tabs = open.State.Tabs.ToList();
            foreach (var pair in settings.Sessions)
            {
                var parts = pair.Split('=', 2, StringSplitOptions.TrimEntries);
                var at = tabs.FindIndex(t => t.HostId is { Length: > 0 } && string.Equals(t.HostId, parts[0], StringComparison.OrdinalIgnoreCase));
                if (parts.Length != 2 || at < 0 || !Guid.TryParse(parts[1], out _)) return Fail($"--session takes <host>=<session id> of a CLI listed here, not {pair}.");
                tabs[at] = tabs[at] with { SessionId = parts[1] };
            }
            open = open with { State = open.State with { Tabs = tabs } };
            store.Write(open);
        }

        Console.WriteLine($"Recovery {open.Number}: {open.State.Tabs.Count} tab(s) last saved {open.State.SavedUtc.ToLocalTime():yyyy-MM-dd h:mm tt}");
        var running = Running();
        int missing = 0, failed = 0;
        string? held = null;
        foreach (var tab in open.State.Tabs)
        {
            var what = $"{tab.HostId ?? "chat",-12}  {tab.Request.Title} in {tab.Request.Directory} on {tab.Login ?? "the global login"}";
            if (tab.HostId is not { Length: > 0 }) { Console.WriteLine($"{what}: a chat, ChatHost reopens it itself"); continue; }
            var session = tab.SessionId ?? SessionRestoreStore.ResumedSession(tab.Request);
            if (session is not null && running.Contains(session)) { Console.WriteLine($"{what}: running"); continue; }
            missing++;
            if (session is null)
            {
                Console.WriteLine($"{what}: which conversation isn't known. Name it with --session {tab.HostId}=<id>. Last written before the crash:");
                foreach (var line in Likely(tab, open.State.SavedUtc)) Console.WriteLine($"                {line}");
                continue;
            }
            if (!settings.Resume) { Console.WriteLine($"{what}: not running ({session})"); continue; }
            if (!Directory.Exists(tab.Request.Directory)) { failed++; Console.WriteLine($"{what}: not reopened, its folder is gone (renamed? orchestrator start <new repo> --account {tab.Login} --resume {session} --window --new)"); continue; }
            held ??= NodeAdmission.StartHeld(Ctx.Settings) ?? DiskGuard.StartHeld(Ctx.Settings);
            if (held is not null) { failed++; Console.WriteLine($"{what}: not reopened, {held}"); continue; }
            try
            {
                var request = SessionRestoreStore.ReopenRequest(tab with { SessionId = session },
                    login => login is null ? AgentGate.ClaudeDir : new AccountDirs().For(login).Directory);
                var id = NewCli.StartPaneThroughEngine(Ctx.Store(), request);
                missing--;
                Console.WriteLine($"{what}: reopened as {id} on {session}");
            }
            catch (InvalidOperationException ex) { failed++; Console.WriteLine($"{what}: not reopened, {ex.Message}"); }
        }

        if (settings.SignOff)
        {
            if (missing > 0 && !settings.Force) return Fail($"Not signed off: {missing} CLI(s) aren't running. --resume reopens them; --force signs off without them.");
            store.SignOff(open);
            Console.WriteLine($"Recovery {open.Number} signed off{(missing > 0 ? $" without {missing} CLI(s)" : "")}.");
            return 0;
        }
        Console.WriteLine(missing == 0 ? "Every CLI is back: orchestrator recover --sign-off closes it." : $"{missing} CLI(s) still to reopen: orchestrator recover --resume.");
        return failed > 0 ? 1 : 0;
    }

    private static int Fail(string why)
    {
        AnsiConsole.MarkupLine($"[red]{Markup.Escape(why)}[/]");
        return 1;
    }

    /// <summary>The Claude sessions of this machine's running CliHosts: what each badge says, and what each was started to resume,
    /// which a CLI with no turn yet has no badge for.</summary>
    private static HashSet<string> Running()
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var badges = TermActivity.Read(DateTime.UtcNow);
        foreach (var session in TermSessions.Enumerate().Where(s => !s.Exited))
        {
            if (badges.TryGetValue(session.Id, out var badge) && badge.SessionId is { Length: > 0 } now) found.Add(now);
            if (TermPaneFile.Read(session.Id) is { } request && SessionRestoreStore.ResumedSession(request) is { } resumed) found.Add(resumed);
        }
        return found;
    }

    /// <summary>The conversations in the tab's folder written in the six hours before its last save or since, newest first.</summary>
    private static IEnumerable<string> Likely(RestoreTab tab, DateTime savedUtc)
    {
        var projects = Path.Combine(tab.Request.ConfigDir ?? AgentGate.ClaudeDir, "projects",
            System.Text.RegularExpressions.Regex.Replace(tab.Request.Directory, "[^A-Za-z0-9]", "-"));
        if (!Directory.Exists(projects)) return [$"(no conversations in {projects})"];
        return new DirectoryInfo(projects).EnumerateFiles("*.jsonl").Where(f => f.LastWriteTimeUtc > savedUtc.AddHours(-6))
            .OrderByDescending(f => f.LastWriteTimeUtc).Take(6)
            .Select(f => $"{Path.GetFileNameWithoutExtension(f.Name)}  {f.LastWriteTime:h:mm tt}  {f.Length / 1024:N0} KB");
    }
}
