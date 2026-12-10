using System.Diagnostics;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Activity;

/// <summary>
/// Brings localhost's SQL Server (MSSQLSERVER) back when it is found stopped (M.ORCH-T2901: it was shut down cleanly,
/// exit code 0, while commit charge was exhausted, and nothing restarted it, so every claim failed with Named Pipes
/// error 40). Nothing in this repo stops the service, so the daemon can't prevent an outside stop; it looks once a minute
/// and starts the service again. With the database on Azure SQL Database, or no such service on the machine, nothing is done.
/// </summary>
public sealed class SqlServerKeeper
{
    /// <summary>The Windows service name of the default SQL Server instance.</summary>
    public const string ServiceName = "MSSQLSERVER";

    private static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

    private DateTime checkedUtc = DateTime.MinValue;

    /// <summary>The service's state word from <c>sc query</c> (RUNNING, STOPPED, ...); null when there's no such service or sc failed.
    /// A test's stands in for the machine.</summary>
    internal Func<string?> ReadState { get; init; } = ReadStateFromSc;

    /// <summary>Starts the service and returns sc's output; a test's stands in for the machine.</summary>
    internal Func<string> Start { get; init; } = StartWithSc;

    /// <summary>Whether the database is on Azure SQL Database; a test's stands in for the machine's setting.</summary>
    internal Func<bool> OnAzure { get; init; } = OrchestratorServer.ConfiguredIsAzure;

    /// <summary>The time now; a test's moves it.</summary>
    internal Func<DateTime> Now { get; init; } = () => DateTime.UtcNow;

    /// <summary>What happened this call, for the daemon's log: null when the service is fine or wasn't looked at.</summary>
    public string? Observe()
    {
        var now = Now();
        if (now - checkedUtc < Every) return null;
        checkedUtc = now;
        if (OnAzure()) return null;
        var state = ReadState();
        if (state is null || !state.Equals("STOPPED", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var output = Start().Trim();
            return $"SQL Server ({ServiceName}) was stopped: started it again ({output.ReplaceLineEndings(" ")})";
        }
        catch (Exception ex)
        {
            return $"couldn't start SQL Server ({ServiceName}), which is stopped (trying again in a minute): {ex.Message}";
        }
    }

    private static string Sc(string args)
    {
        var info = new ProcessStartInfo("sc.exe", args) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        using var p = Process.Start(info) ?? throw new InvalidOperationException("sc.exe didn't start");
        var text = p.StandardOutput.ReadToEnd();
        if (!p.WaitForExit(30_000)) { try { p.Kill(); } catch { } throw new TimeoutException("sc.exe timed out"); }
        if (p.ExitCode != 0) throw new InvalidOperationException($"sc.exe {args} exited {p.ExitCode}: {text.Trim()}");
        return text;
    }

    private static string? ReadStateFromSc()
    {
        // sc.exe and the Windows service are Windows' own; elsewhere SQL Server is a container or remote (M.ORCH-T4646).
        if (!OperatingSystem.IsWindows()) return null;
        string text;
        try { text = Sc($"query {ServiceName}"); }
        catch (InvalidOperationException) { return null; } // 1060: no such service here
        foreach (var line in text.Split('\n'))
        {
            var t = line.Trim();
            if (!t.StartsWith("STATE", StringComparison.Ordinal)) continue;
            var words = t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return words.Length >= 4 ? words[3] : null;
        }
        return null;
    }

    private static string StartWithSc() => Sc($"start {ServiceName}");
}
