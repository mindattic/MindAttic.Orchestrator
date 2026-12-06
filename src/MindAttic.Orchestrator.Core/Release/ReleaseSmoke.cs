using System.Diagnostics;
using System.Net.Security;
using System.Text.Json;
using MindAttic.Orchestrator.Health;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Setup;
using MindAttic.Orchestrator.Term;
using MindAttic.Tickets.Data;
using MindAttic.Tickets.Log;

namespace MindAttic.Orchestrator.Release;

/// <summary>One smoke check's outcome: passed or not, and what it saw.</summary>
public sealed record SmokeResult(string Check, bool Ok, string Detail);

/// <summary>One check of <c>orchestrator release smoke</c> (M.ORCH-T2756), behind an interface so tests run the runner with fakes.</summary>
public interface ISmokeCheck
{
    /// <summary>The name its line and a failure go by ("gateway").</summary>
    string Name { get; }

    /// <summary>Runs the check within <paramref name="timeout"/>; ok with what it saw, or not ok with why. Cleans up after itself.</summary>
    Task<(bool Ok, string Detail)> RunAsync(TimeSpan timeout, CancellationToken ct);
}

/// <summary>
/// The release smoke run (M.ORCH-T2756, part of the release gate M.ORCH-T2751's canary): against the installed build on this
/// machine, the dashboard's window is up and responding, the daemon answers its status stream, the gateway answers
/// <c>/health</c> on its pinned certificate, a Claude CLI started under a TermHost on an idle login with room replies to a
/// one-line prompt on the cheapest model, and a note written on the scratch smoke ticket reads back. Each check runs on its own,
/// given <see cref="Settings.OrchestratorSettings.ReleaseSmokeTimeoutSeconds"/>.
/// </summary>
public static class ReleaseSmoke
{
    /// <summary>The five checks against this machine; <paramref name="workspaceRoot"/> is the ticket database's.</summary>
    public static IReadOnlyList<ISmokeCheck> Checks(string? workspaceRoot) =>
        [new DashboardCheck(), new DaemonCheck(), new GatewayCheck(), new CliCheck(), new TicketCheck(workspaceRoot)];

    /// <summary>Runs every check in order, each given <paramref name="timeout"/>; a check that throws or overruns fails with why.</summary>
    public static async Task<IReadOnlyList<SmokeResult>> RunAsync(IEnumerable<ISmokeCheck> checks, TimeSpan timeout, CancellationToken ct = default)
    {
        var results = new List<SmokeResult>();
        foreach (var check in checks)
        {
            (bool Ok, string Detail) outcome;
            try { outcome = await check.RunAsync(timeout, ct).WaitAsync(timeout + TimeSpan.FromSeconds(5), ct).ConfigureAwait(false); }
            catch (TimeoutException) { outcome = (false, $"no answer in {timeout.TotalSeconds:0} s"); }
            catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException) { outcome = (false, OneLine(ex.Message)); }
            results.Add(new SmokeResult(check.Name, outcome.Ok, outcome.Detail));
        }
        return results;
    }

    /// <summary>The first failed check, or null when every one passed.</summary>
    public static SmokeResult? FirstFailure(IEnumerable<SmokeResult> results) => results.FirstOrDefault(r => !r.Ok);

    internal static string OneLine(string text) =>
        string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>The dashboard's window is up and responding; when no dashboard runs, the installed one is started and waited for.</summary>
    public sealed class DashboardCheck : ISmokeCheck
    {
        public string Name => "dashboard";

        public async Task<(bool Ok, string Detail)> RunAsync(TimeSpan timeout, CancellationToken ct)
        {
            var started = "";
            if (Window() is null)
            {
                var exe = Path.Combine(new Installer().InstallDir, Installer.ExeName);
                if (!File.Exists(exe)) return (false, $"not running, and no installed {Installer.ExeName} at {exe}");
                Breakaway.Start(Breakaway.CommandLine(exe, []), Path.GetDirectoryName(exe), BreakawayConsole.Inherit);
                started = "started it, ";
            }
            var until = DateTime.UtcNow + timeout;
            while (true)
            {
                if (Window() is { } p)
                {
                    using (p)
                    {
                        if (p.Responding) return (true, $"{started}pid {p.Id}, window responding");
                        if (DateTime.UtcNow >= until) return (false, $"{started}pid {p.Id}'s window isn't responding");
                    }
                }
                else if (DateTime.UtcNow >= until) return (false, started.Length > 0 ? "started it, but no window came up" : "no dashboard window");
                await Task.Delay(500, ct).ConfigureAwait(false);
            }
        }

        private static Process? Window()
        {
            Process? found = null;
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Installer.ExeName)))
            {
                bool has;
                try { has = found is null && p.MainWindowHandle != IntPtr.Zero; }
                catch (InvalidOperationException) { has = false; }
                if (has) found = p;
                else p.Dispose();
            }
            return found;
        }
    }

    /// <summary>The daemon answers on its status stream (<see cref="LinkProbe.ReachAsync"/>).</summary>
    public sealed class DaemonCheck : ISmokeCheck
    {
        public string Name => "daemon";

        public async Task<(bool Ok, string Detail)> RunAsync(TimeSpan timeout, CancellationToken ct)
        {
            var reach = await LinkProbe.ReachAsync(null, timeout, ct).ConfigureAwait(false);
            return reach.Ms is { } ms ? (true, $"answered in {ms:0} ms") : (false, reach.Error ?? "the daemon didn't answer");
        }
    }

    /// <summary>The gateway this machine runs answers <c>GET /health</c> on the certificate its status file pins.</summary>
    public sealed class GatewayCheck : ISmokeCheck
    {
        public string Name => "gateway";

        public async Task<(bool Ok, string Detail)> RunAsync(TimeSpan timeout, CancellationToken ct)
        {
            if (TermGateway.Running() is not { } running) return (false, "not running");
            // One address per overlay, comma-separated (M.ORCH-T3388): the first is enough to check.
            var bind = Settings.GatewaySettings.BindList(running.Bind) is [var first, ..] ? first : "";
            var host = bind is "" or "0.0.0.0" or "*" or "localhost" ? "127.0.0.1" : bind is "::" ? "[::1]" : bind;
            using var handler = new SocketsHttpHandler
            {
                ConnectTimeout = timeout,
                SslOptions = new SslClientAuthenticationOptions
                {
                    RemoteCertificateValidationCallback = (_, cert, _, errors) => GatewayClient.PinMatches(cert, running.CertSha256, errors),
                },
            };
            using var http = new HttpClient(handler) { Timeout = timeout };
            var watch = Stopwatch.StartNew();
            try
            {
                using var response = await http.GetAsync($"https://{host}:{running.Port}/health", ct).ConfigureAwait(false);
                var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return (false, $"/health said {(int)response.StatusCode} {response.ReasonPhrase}");
                string? version = null;
                try { using var doc = JsonDocument.Parse(text); if (doc.RootElement.TryGetProperty("version", out var v)) version = v.ToString(); }
                catch (JsonException) { }
                return (true, $"answered in {watch.Elapsed.TotalMilliseconds:0} ms on port {running.Port}" + (version is null ? "" : $", version {version}"));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
            {
                return (false, $"port {running.Port}: {OneLine(ex.Message)}");
            }
        }
    }

    /// <summary>
    /// A Claude CLI started under its own unlisted TermHost (no dashboard tab) on the idle login with the most room
    /// (<see cref="LoginPicker"/>) answers a one-line prompt on the cheapest model, with no tools or MCP servers, from a scratch
    /// folder; its host is ended and the folder removed whatever happened.
    /// </summary>
    public sealed class CliCheck : ISmokeCheck
    {
        public const string Prompt = "Reply with the single word ok.";

        public string Name => "cli";

        public async Task<(bool Ok, string Detail)> RunAsync(TimeSpan timeout, CancellationToken ct)
        {
            var pick = new LoginPicker().Pick(DateTime.UtcNow, claim: true);
            if (pick.Account is not { } account) return (false, "no login to run it on: " + pick.Reason);
            var scratch = Path.Combine(Path.GetTempPath(), "MindAttic", "ReleaseSmoke", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
            var replyPath = Path.Combine(scratch, "reply.txt");
            var environment = new Dictionary<string, string?>
            {
                [AccountDirs.EnvVar] = account.Directory,
                [LoginTokens.EnvVar] = LoginTokens.Default.For(account.Email) is { } token ? LoginTokens.Reveal(token) : null,
            };
            foreach (var outranking in LoginTokens.Outranking) environment[outranking] = null;
            TermSessionRecord? record = null;
            try
            {
                record = TermLauncher.Start(new TermLaunchSpec
                {
                    CommandLine = $"cmd.exe /d /s /c \"claude --model haiku --tools \"\" --strict-mcp-config -p \"{Prompt}\" > \"{replyPath}\" 2>&1\"",
                    Directory = scratch,
                    Title = "release smoke",
                    Login = account.Email,
                    Unlisted = true,
                    Linger = TimeSpan.Zero,
                    Environment = environment,
                });
                var until = DateTime.UtcNow + timeout;
                while (TermSessions.HostStartOf(record.HostPid) is not null)
                {
                    if (DateTime.UtcNow >= until) return (false, $"{account.Email}: no reply in {timeout.TotalSeconds:0} s");
                    await Task.Delay(500, ct).ConfigureAwait(false);
                }
                var reply = File.Exists(replyPath) ? OneLine(await File.ReadAllTextAsync(replyPath, ct).ConfigureAwait(false)) : "";
                return reply.Contains("ok", StringComparison.OrdinalIgnoreCase)
                    ? (true, $"{account.Email} replied \"{Clip(reply)}\"")
                    : (false, $"{account.Email}: " + (reply.Length == 0 ? "the CLI said nothing" : $"unexpected reply \"{Clip(reply)}\""));
            }
            finally
            {
                if (record is not null && TermSessions.HostStartOf(record.HostPid) is not null)
                {
                    try { using var host = Process.GetProcessById(record.HostPid); host.Kill(entireProcessTree: true); host.WaitForExit(5000); }
                    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
                }
                try { Directory.Delete(scratch, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }

        private static string Clip(string text) => text.Length <= 80 ? text : text[..80] + "...";
    }

    /// <summary>
    /// A note written on the scratch smoke ticket reads back. The scratch ticket is this repo's one ticket with
    /// <see cref="ScratchSummary"/>, filed wont-do so it is never queued or worked; it is filed on the first run. Never a real ticket.
    /// </summary>
    public sealed class TicketCheck(string? workspaceRoot) : ISmokeCheck
    {
        public const string Repo = "MindAttic.Orchestrator";
        public const string ScratchSummary = "Release smoke scratch ticket: orchestrator release smoke writes a note here and reads it back; never worked (M.ORCH-T2756)";
        public const string Author = "orchestrator release smoke";

        public string Name => "ticket";

        public Task<(bool Ok, string Detail)> RunAsync(TimeSpan timeout, CancellationToken ct) => Task.Run(() =>
        {
            using var db = TicketsDb.OpenIfMigrated(workspaceRoot);
            if (db is null) return (false, "the workspace has no ticket database");
            var scratch = db.Tickets(Repo).Select(t => t.Ticket).FirstOrDefault(t => t.Summary == ScratchSummary)
                ?? db.Add(Repo, "chore", TicketRules.WontDo, ScratchSummary, "M.ORCH-T2756", name: "Release smoke scratch");
            var text = $"smoke {Environment.MachineName} {DateTime.UtcNow:O}";
            var note = db.AddNote(scratch.Id, Author, text);
            return db.Notes(scratch.Id).Any(n => n.Seq == note.Seq && n.Markdown == text)
                ? (true, $"note {note.Seq} on {scratch.Id} read back")
                : (false, $"note {note.Seq} on {scratch.Id} didn't read back");
        }, ct);
    }
}
