using System.ComponentModel;
using System.Globalization;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Soak;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// <c>orchestrator soak --agents N --hours H [--mb-per-agent M]</c> (M.ORCH-T3152): runs N cheap fake agents (this CLI's hidden
/// <c>soak-stub</c> under unlisted TermHosts, started through NodeAdmission, each holding M MB, writing output and exiting to be
/// started again every few minutes) for H hours, samples the node's health every minute to a CSV, and exits 2 when the node crossed
/// its emergency line or a long-running process grew past the leak settings (<see cref="SoakVerdict"/>). <c>--verdict &lt;CSV&gt;</c>
/// judges an earlier soak's CSV without running one. Spends no LLM usage.
/// </summary>
internal sealed class SoakCommand : Command<SoakCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--agents <N>")]
        [Description("How many fake agents to keep running (default 4).")]
        public int Agents { get; init; } = 4;

        [CommandOption("--hours <H>")]
        [Description("How long the soak runs, in hours (default 1).")]
        public double Hours { get; init; } = 1;

        [CommandOption("--mb-per-agent <M>")]
        [Description("MB each fake agent allocates and holds (default 200).")]
        public int MbPerAgent { get; init; } = 200;

        [CommandOption("--agent-minutes <MIN>")]
        [Description("About how long each fake agent lives before it exits and is started again (default 3, each within a quarter of it).")]
        public double AgentMinutes { get; init; } = 3;

        [CommandOption("--sample-seconds <S>")]
        [Description("Seconds between health samples (default 60).")]
        public int SampleSeconds { get; init; } = 60;

        [CommandOption("--long-running-minutes <MIN>")]
        [Description("Least minutes a process must be sampled over to be judged for a leak (default 60).")]
        public double LongRunningMinutes { get; init; } = SoakLimits.DefaultLongRunning.TotalMinutes;

        [CommandOption("--csv <PATH>")]
        [Description("Where the samples go (default soak-<time>.csv in the current folder).")]
        public string? Csv { get; init; }

        [CommandOption("--verdict <CSV>")]
        [Description("Only judge an existing soak CSV and exit 0 or 2; runs nothing.")]
        public string? Verdict { get; init; }

        public override ValidationResult Validate()
        {
            if (Verdict is not null) return ValidationResult.Success();
            if (Agents is < 1 or > 500) return ValidationResult.Error("--agents must be 1 to 500.");
            if (Hours is <= 0 or > 24 * 14) return ValidationResult.Error("--hours must be over 0 and at most 336.");
            if (MbPerAgent is < 0 or > 64 * 1024) return ValidationResult.Error("--mb-per-agent must be 0 to 65536.");
            if (AgentMinutes <= 0) return ValidationResult.Error("--agent-minutes must be over 0.");
            if (SampleSeconds < 5) return ValidationResult.Error("--sample-seconds must be at least 5.");
            return ValidationResult.Success();
        }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var loaded = new JsonStore().TryLoadSettings(out var s) ? s : new OrchestratorSettings();
        var limits = new SoakLimits(loaded.LeakGrowthMbPerDay, loaded.LeakGrowthHandlesPerDay,
            TimeSpan.FromMinutes(Math.Max(1, settings.LongRunningMinutes)));

        string csv;
        if (settings.Verdict is { } existing)
        {
            if (!File.Exists(existing)) { AnsiConsole.MarkupLine($"[red]No such CSV:[/] {Markup.Escape(existing)}"); return 1; }
            csv = existing;
        }
        else
        {
            csv = Path.GetFullPath(settings.Csv ?? $"soak-{DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.csv");
            var options = new SoakOptions
            {
                Agents = settings.Agents,
                Duration = TimeSpan.FromHours(settings.Hours),
                MbPerAgent = settings.MbPerAgent,
                AgentLife = TimeSpan.FromMinutes(settings.AgentMinutes),
                SampleEvery = TimeSpan.FromSeconds(settings.SampleSeconds),
                CsvPath = csv,
                StubCommandLine = StubCommandLine,
            };
            AnsiConsole.MarkupLine(Markup.Escape(
                $"Soak: {options.Agents} fake agents x {options.MbPerAgent} MB for {settings.Hours:0.##} h, sampling every {settings.SampleSeconds}s to {csv}. Ctrl+C ends it early."));
            using var cancel = new CancellationTokenSource();
            ConsoleCancelEventHandler onCtrlC = (_, e) => { e.Cancel = true; cancel.Cancel(); };
            Console.CancelKeyPress += onCtrlC;
            try { new SoakRun(options, loaded, line => AnsiConsole.MarkupLine(Markup.Escape(line))).Run(cancel.Token); }
            finally { Console.CancelKeyPress -= onCtrlC; }
        }

        var outcome = SoakVerdict.Judge(SoakCsv.Read(csv), limits);
        foreach (var note in outcome.Notes) AnsiConsole.MarkupLine($"[grey]{Markup.Escape(note)}[/]");
        foreach (var failure in outcome.Failures) AnsiConsole.MarkupLine($"[red]FAIL[/] {Markup.Escape(failure)}");
        AnsiConsole.MarkupLine(outcome.Passed ? "[green]Soak passed.[/]" : "[red]Soak failed.[/]");
        return outcome.ExitCode;
    }

    /// <summary>The command line that runs this CLI's <c>soak-stub</c>: the exe itself, or <c>dotnet</c> with the dll when run that way.</summary>
    internal static string StubCommandLine(int mb, double minutes)
    {
        var exe = Environment.ProcessPath ?? "orchestrator.exe";
        var self = string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase)
            ? $"\"{exe}\" \"{typeof(SoakCommand).Assembly.Location}\""
            : $"\"{exe}\"";
        return $"{self} soak-stub --mb {mb.ToString(CultureInfo.InvariantCulture)} --minutes {minutes.ToString("0.###", CultureInfo.InvariantCulture)}";
    }
}

/// <summary>The soak's fake agent (M.ORCH-T3152, hidden): holds <c>--mb</c> MB, writes a line every two seconds and exits after
/// <c>--minutes</c>. <c>orchestrator soak</c> starts it under a TermHost; it is not meant to be run by hand.</summary>
internal sealed class SoakStubCommand : Command<SoakStubCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--mb <M>")]
        public int Mb { get; init; } = 200;

        [CommandOption("--minutes <MIN>")]
        public double Minutes { get; init; } = 3;
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        using var cancel = new CancellationTokenSource();
        ConsoleCancelEventHandler onCtrlC = (_, e) => { e.Cancel = true; cancel.Cancel(); };
        Console.CancelKeyPress += onCtrlC;
        try { SoakRun.Stub(Math.Clamp(settings.Mb, 0, 64 * 1024), settings.Minutes, Console.Out, cancel.Token); }
        finally { Console.CancelKeyPress -= onCtrlC; }
        return 0;
    }
}
