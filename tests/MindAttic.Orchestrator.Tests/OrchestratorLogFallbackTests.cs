using NUnit.Framework;
using Serilog;

namespace MindAttic.Orchestrator.Tests;

/// <summary>A log database that can't be opened leaves the process running on a silent logger (M.ORCH-T3544): the gateway's ui follow
/// crashed in a loop while a deploy was replacing e_sqlite3.</summary>
[TestFixture]
[NonParallelizable]
public class OrchestratorLogFallbackTests
{
    private ILogger? saved;

    [SetUp]
    public void Save() => saved = Serilog.Log.Logger;

    [TearDown]
    public void Restore()
    {
        Serilog.Log.Logger = saved!;
        OrchestratorLog.StartWith("test", () => { }, c => c, TextWriter.Null);
    }

    [Test]
    public void A_sink_whose_native_library_is_missing_falls_back_and_says_so()
    {
        var error = new StringWriter();
        var ok = OrchestratorLog.StartWith("test", () => { },
            _ => throw new TypeInitializationException("Microsoft.Data.Sqlite.SqliteConnection", new DllNotFoundException("Unable to load DLL 'e_sqlite3'")), error);
        Assert.Multiple(() =>
        {
            Assert.That(ok, Is.False);
            Assert.That(OrchestratorLog.Available, Is.False);
            Assert.That(error.ToString(), Does.Contain("logging is off"));
            Assert.DoesNotThrow(() => Serilog.Log.Information("still running"));
            Assert.That(OrchestratorLog.Prune(30, DateTime.UtcNow), Is.EqualTo(0));
        });
    }

    [Test]
    public void A_migration_that_hits_a_locked_file_falls_back_too() =>
        Assert.That(OrchestratorLog.StartWith("test", () => throw new IOException("locked"), c => c, TextWriter.Null), Is.False);

    [Test]
    public void A_working_sink_is_used() =>
        Assert.That(OrchestratorLog.StartWith("test", () => { }, c => c, TextWriter.Null), Is.True);

    [Test]
    public void A_programming_error_is_not_swallowed() =>
        Assert.Throws<InvalidOperationException>(() => OrchestratorLog.StartWith("test", () => throw new InvalidOperationException(), c => c, TextWriter.Null));
}
