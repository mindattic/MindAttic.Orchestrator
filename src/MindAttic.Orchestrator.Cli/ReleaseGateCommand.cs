using System.Diagnostics;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Release;
using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Term;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// <c>orchestrator release gate [--json]</c> (M.ORCH-T2752): resolves the release candidate from the daemon's main-line suites
/// (<see cref="ReleaseGate.Candidate"/>), records it and step 1's outcome in the <c>release-gate</c> record, and prints each core
/// app's green commit and its age, then every step's status and reason. Exit 0 when every recorded step passed, 2 when one
/// failed, 3 when the store couldn't be read. <c>--run</c> also runs step 3 (M.ORCH-T2754), the schema checks, and records it,
/// and asks the daemon to run steps 2 and 3 again for the same candidate (M.ORCH-T2753): it runs them once per new candidate on
/// its own, the Release build being step 2.
/// </summary>
internal sealed class ReleaseGateCommand : Command<ReleaseGateCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--json")]
        [System.ComponentModel.Description("Print the gate as JSON instead of a table.")]
        public bool Json { get; init; }

        [CommandOption("--run")]
        [System.ComponentModel.Description("Also run step 3 now (orchestrator mesh schema --check and tickets db schema --check against the shared databases, M.ORCH-T2754), and have the daemon rebuild the candidate Release (step 2, M.ORCH-T2753) at its next check.")]
        public bool Run { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var store = Ctx.Store();
        if (!store.TryLoad<Dictionary<string, MainlineTests.RepoState>>(MainlineTests.StateName, out var suites))
        { AnsiConsole.MarkupLine("[red]The orchestrator's store couldn't be read; try again.[/]"); return 3; }

        var workspace = SetupConfig.Current.Workspace;
        var now = DateTime.UtcNow;
        var resolution = ReleaseGate.Candidate(suites, MeshBuildReport.CoreApps, (app, commit) => OnOriginMain(Path.Combine(workspace, app), commit));
        // Step 3 runs outside the store's lock: the checks talk to the shared server and can take their connect timeout. It
        // doesn't wait for a candidate (the shared databases are the same for any); a candidate that changes clears it.
        string?[]? schema = settings.Run ? ReleaseGateRunner.RunSchemaChecks(MindAttic.Orchestrator.ProcessRunner.Default, Environment.ProcessPath ?? "orchestrator") : null;
        ReleaseGate gate = null!;
        try
        {
            store.Update<ReleaseGate>(ReleaseGate.StateName, g =>
            {
                g.Record(resolution, now);
                if (schema is not null) g.RecordStep(ReleaseGate.SchemaStep, schema, DateTime.UtcNow);
                if (settings.Run) g.RunRequested = true;
                gate = g;
            });
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        { AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]"); return 3; }

        var failed = gate.Steps.Values.Any(s => s.Status != ReleaseGate.Pass);
        if (settings.Json)
        {
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
            {
                passed = !failed,
                candidates = gate.Candidates.Select(c => new { app = c.Key, commit = c.Value.Commit, greenAt = c.Value.GreenAt }),
                steps = gate.Steps.Select(s => new { step = s.Key, status = s.Value.Status, reason = s.Value.Reason, at = s.Value.At }),
            }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            return failed ? 2 : 0;
        }

        if (gate.Candidates.Count > 0)
        {
            var table = new Table().Border(TableBorder.Rounded).AddColumn("App").AddColumn("Green commit").AddColumn("Green for");
            foreach (var (app, c) in gate.Candidates.OrderBy(c => Array.IndexOf(MeshBuildReport.CoreApps, c.Key)))
                table.AddRow(Markup.Escape(app.Replace("MindAttic.", "")), Markup.Escape(c.Commit[..Math.Min(8, c.Commit.Length)]), ReleaseGate.Age(c.GreenAt, now));
            AnsiConsole.Write(table);
        }
        foreach (var (step, s) in gate.Steps)
            AnsiConsole.MarkupLine(s.Status == ReleaseGate.Pass
                ? $"[green]{Markup.Escape(step)}: pass[/] [grey]({s.At:yyyy-MM-dd HH:mm}Z)[/]"
                : $"[red]{Markup.Escape(step)}: {Markup.Escape(s.Status)}[/] {Markup.Escape(s.Reason ?? "")} [grey]({s.At:yyyy-MM-dd HH:mm}Z)[/]");
        if (gate.Candidates.Count > 0 && !gate.Steps.ContainsKey(ReleaseGate.BuildStep))
            AnsiConsole.MarkupLine(gate.RanFor == gate.CandidateKey && !gate.RunRequested
                ? $"[grey]{ReleaseGate.BuildStep}: running in the daemon[/]"
                : $"[grey]{ReleaseGate.BuildStep}: not run yet; the daemon starts it at its next check[/]");
        return failed ? 2 : 0;
    }

    /// <summary>Whether <paramref name="commit"/> is on origin/main of the checkout: fetched first; null when git couldn't say.</summary>
    private static bool? OnOriginMain(string checkout, string commit)
    {
        if (!Directory.Exists(Path.Combine(checkout, ".git"))) return null;
        Git(checkout, "fetch", "-q", "origin");
        return Git(checkout, "merge-base", "--is-ancestor", commit, "origin/main") switch { 0 => true, 1 => false, _ => null };
    }

    private static int Git(string checkout, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        psi.ArgumentList.Add("-C");
        psi.ArgumentList.Add(checkout);
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi);
            if (p is null) return -1;
            p.StandardInput.Close();
            var error = p.StandardError.ReadToEndAsync();
            _ = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            _ = error.Result;
            return p.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception) { return -1; }
    }
}
