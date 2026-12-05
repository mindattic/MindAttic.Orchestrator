using System.Diagnostics;
using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Settings;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The orchestrator's history in orchestrator.db (M.ORCH-T494): two processes writing at once, and a Python hook
/// reading while the daemon writes.</summary>
[NonParallelizable]
public sealed class OrchestratorHistoryTests
{
    private static readonly DateTime Base = new(2026, 10, 15, 0, 0, 0, DateTimeKind.Utc);
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private static UsageSample Sample(int minute, double percent = 10) =>
        new(Base.AddMinutes(minute), percent, Base.AddHours(5), 1_000L * minute);

    private static LedgerWindow Window(int n, string? account = null) =>
        new(Base.AddHours(5 * n), Base.AddHours(5 * (n + 1)), WindowGrade.Under, "ended at 90%", 91, 90.5, 12_345_678, 59, 0, null, null,
            3, 1.5, 0, 0, [new MeterGap(Base.AddHours(5 * n + 1), Base.AddHours(5 * n + 1.5), 77)], 1, account);

    [Test]
    public void Readings_older_than_the_week_are_trimmed_as_new_ones_are_added()
    {
        var db = new OrchestratorDb(Path.Combine(temps.New(), "orchestrator.db"));
        db.AddUsageSamples([Sample(1), Sample(2)], DateTime.MinValue);
        db.AddUsageSamples([Sample(2, 50), Sample(3)], Base.AddMinutes(2));
        Assert.That(db.LoadUsageSamples(), Is.EqualTo(new[] { Sample(2), Sample(3) }), "the first trimmed; a reading already kept isn't replaced");
    }

    [Test]
    public void Readings_lists_a_windows_readings_at_or_above_the_minimum_for_one_account()
    {
        var db = new OrchestratorDb(Path.Combine(temps.New(), "orchestrator.db"));
        var end = Base.AddHours(10);
        db.AddUsageSamples([Sample(0, 99), Sample(301, 99), Sample(310, 97.9), Sample(320, 98), Sample(330, 100), Sample(601, 99)], DateTime.MinValue);
        db.AddUsageSamples([Sample(340, 99)], DateTime.MinValue, "a@example.com");
        Assert.That(db.LoadReadings(end).Select(s => s.Percent), Is.EqualTo(new[] { 99.0, 98.0, 100.0 }), "global login; the 5 hours to end; 98 and up");
        Assert.That(db.LoadReadings(end, minPercent: 99).Select(s => s.Percent), Is.EqualTo(new[] { 99.0, 100.0 }));
        Assert.That(db.LoadReadings(end, "a@example.com").Select(s => s.AtUtc), Is.EqualTo(new[] { Base.AddMinutes(340) }));
    }

    [Test]
    public void A_logins_readings_round_trip_under_its_account()
    {
        var db = new OrchestratorDb(Path.Combine(temps.New(), "orchestrator.db"));
        db.AddUsageSamples([Sample(1, 20), Sample(2, 30)], DateTime.MinValue, "a@example.com");
        db.AddUsageSamples([Sample(2, 99)], DateTime.MinValue, "a@example.com");
        Assert.That(db.LoadUsageSamples("a@example.com"), Is.EqualTo(new[] { Sample(1, 20), Sample(2, 30) }), "kept as written; one already kept isn't replaced");
        Assert.That(db.TryLoadUsageSamples(out var loaded, "a@example.com"), Is.True);
        Assert.That(loaded, Is.EqualTo(new[] { Sample(1, 20), Sample(2, 30) }));
        Assert.That(db.TryUsageSamplesStamp(out var stamp, "a@example.com"), Is.True);
        Assert.That(stamp.Count, Is.EqualTo(2));
    }

    [Test]
    public void The_global_logins_readings_and_a_per_login_accounts_are_kept_apart()
    {
        var db = new OrchestratorDb(Path.Combine(temps.New(), "orchestrator.db"));
        db.AddUsageSamples([Sample(1, 10), Sample(2, 11)], DateTime.MinValue);
        db.AddUsageSamples([Sample(2, 50), Sample(3, 51)], DateTime.MinValue, "a@example.com");
        db.AddUsageSamples([Sample(3, 70)], DateTime.MinValue, "b@example.com");

        Assert.That(db.LoadUsageSamples(), Is.EqualTo(new[] { Sample(1, 10), Sample(2, 11) }), "the global login's alone, as before");
        Assert.That(db.LoadUsageSamples("a@example.com"), Is.EqualTo(new[] { Sample(2, 50), Sample(3, 51) }), "the same time under another login is its own reading");
        Assert.That(db.LoadUsageSamples("b@example.com"), Is.EqualTo(new[] { Sample(3, 70) }));
        Assert.That(db.TryUsageSamplesStamp(out var global), Is.True);
        Assert.That(global.Count, Is.EqualTo(2), "the global stamp counts only the global login's");

        db.AddUsageSamples([], Base.AddMinutes(3), "a@example.com");
        Assert.That(db.LoadUsageSamples("a@example.com"), Is.EqualTo(new[] { Sample(3, 51) }), "a login's trim drops its own old readings");
        Assert.That(db.LoadUsageSamples(), Has.Count.EqualTo(2), "and leaves the global login's alone");
    }

    [Test]
    public void Step_24_keeps_a_version_23_databases_readings_as_the_global_logins()
    {
        var path = Path.Combine(temps.New(), "orchestrator.db");
        var db = new OrchestratorDb(path);
        db.AddUsageSamples([Sample(1), Sample(2)], DateTime.MinValue);
        using (var c = db.Open())
            OrchestratorDb.Execute(c, """
                CREATE TABLE old_samples (at TEXT PRIMARY KEY, percent REAL NOT NULL, reset TEXT NOT NULL, window_fresh INTEGER NOT NULL);
                INSERT INTO old_samples SELECT at, percent, reset, window_fresh FROM usage_samples;
                DROP TABLE usage_samples;
                ALTER TABLE old_samples RENAME TO usage_samples;
                PRAGMA user_version = 23;
                """);
        var again = new OrchestratorDb(path);
        Assert.That(again.LoadUsageSamples(), Is.EqualTo(new[] { Sample(1), Sample(2) }), "the old readings are the global login's");
        again.AddUsageSamples([Sample(1, 40)], DateTime.MinValue, "a@example.com");
        Assert.That(again.LoadUsageSamples("a@example.com"), Is.EqualTo(new[] { Sample(1, 40) }), "a login's reading at a time already kept is added");
    }

    /// <summary>One writer process (<see cref="SnapshotWriterProgram.HistoryVerb"/>): <paramref name="count"/> meter readings and
    /// ledger windows of its own, each its own transaction, as the daemon and the dashboard each write theirs.</summary>
    internal static int Writer(string dbPath, int offset, int count)
    {
        try
        {
            var db = new OrchestratorDb(dbPath);
            for (var k = 0; k < count; k++)
            {
                db.AddUsageSamples([Sample(offset * count + k)], DateTime.MinValue);
                if (k % 10 == 0) db.AppendLedger([Window(offset * count + k)]);
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    [Test]
    public void Two_processes_writing_at_once_lose_nothing()
    {
        const int count = 60;
        var dbPath = Path.Combine(temps.New(), "orchestrator.db");
        new OrchestratorDb(dbPath).Open().Dispose(); // created up front, so the writers race on rows, not on making the schema
        var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } h && File.Exists(h) ? h : "dotnet";
        var assembly = typeof(OrchestratorHistoryTests).Assembly.Location;
        var writers = new[] { 0, 1 }.Select(offset =>
        {
            var psi = new ProcessStartInfo(host) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            foreach (var arg in new[] { "exec", assembly, SnapshotWriterProgram.HistoryVerb, dbPath, offset.ToString(), count.ToString() }) psi.ArgumentList.Add(arg);
            return Process.Start(psi)!;
        }).ToList();
        foreach (var w in writers)
        {
            var error = w.StandardError.ReadToEnd();
            Assert.That(w.WaitForExit(120_000), Is.True, "the writer finished");
            Assert.That(w.ExitCode, Is.Zero, error);
        }

        var db = new OrchestratorDb(dbPath);
        Assert.That(db.LoadUsageSamples().Select(s => s.AtUtc), Is.EqualTo(Enumerable.Range(0, 2 * count).Select(m => Base.AddMinutes(m))), "every reading from both");
        Assert.That(db.LoadLedger(), Has.Count.EqualTo(2 * count / 10), "every window from both");
        using (var c = db.Open())
        using (var check = c.CreateCommand())
        {
            check.CommandText = "PRAGMA integrity_check;";
            Assert.That(check.ExecuteScalar(), Is.EqualTo("ok"));
        }
        Assert.That(File.ReadAllText(db.DumpPath).Split('\n').Count(l => l.StartsWith("INSERT INTO usage_samples ", StringComparison.Ordinal)),
            Is.EqualTo(2 * count), "the dump holds what the last writer committed: all of it");
        Assert.That(Directory.GetFiles(Path.GetDirectoryName(dbPath)!, "*.tmp"), Is.Empty, "no temp dump left behind");
    }

    [Test]
    public void A_python_hook_reads_the_tables_while_the_daemon_writes()
    {
        var db = new OrchestratorDb(Path.Combine(temps.New(), "orchestrator.db"));
        db.Open().Dispose();
        // As a hook would: the stdlib sqlite3 module, a fresh connection each read, its default busy timeout (5 s).
        const string script = """
            import sqlite3, sys, time
            path, until = sys.argv[1], time.time() + float(sys.argv[2])
            reads, errors, last = 0, [], -1
            while time.time() < until:
                try:
                    con = sqlite3.connect(path, timeout=5)
                    try:
                        n = con.execute("SELECT count(*) FROM usage_samples").fetchone()[0]
                        con.execute("SELECT end_utc, grade FROM pace_ledger").fetchall()
                    finally:
                        con.close()
                    if n < last: errors.append("went back from %d to %d" % (last, n))
                    last, reads = n, reads + 1
                except Exception as e:
                    errors.append(repr(e))
            print(reads, last)
            for e in errors: print(e, file=sys.stderr)
            sys.exit(1 if errors else 0)
            """;
        Process python;
        try
        {
            var psi = new ProcessStartInfo("python") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in new[] { "-I", "-c", script, db.Path, "4" }) psi.ArgumentList.Add(arg);
            python = Process.Start(psi)!;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Assert.Ignore("python isn't on PATH");
            return;
        }

        var written = 0;
        var until = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < until)
        {
            db.AddUsageSamples([Sample(written)], DateTime.MinValue);
            if (written % 20 == 0) db.AppendLedger([Window(written)]);
            written++;
        }
        var output = python.StandardOutput.ReadToEndAsync();
        var error = python.StandardError.ReadToEnd();
        Assert.That(python.WaitForExit(30_000), Is.True);
        Assert.That(python.ExitCode, Is.Zero, error);
        var parts = output.Result.Split(' ', StringSplitOptions.TrimEntries);
        Assert.That(int.Parse(parts[0]), Is.GreaterThan(0), "it read while the writes went on");
        Assert.That(int.Parse(parts[1]), Is.EqualTo(written), "and sees every reading once they're done");
        Assert.That(written, Is.GreaterThan(10));
    }
}
