using System.Text.Json;
using NUnit.Framework;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace MindAttic.Orchestrator.Tests;

/// <summary>No case of the shared redaction corpus (tests/redaction-corpus.json) reaches OrchestratorLog's sink, whether it comes
/// in the message text, a property, a nested structure or an exception (M.ORCH-T3716).</summary>
[TestFixture]
[NonParallelizable]
public class LogRedactionTests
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

    public static IEnumerable<TestCaseData> Corpus()
    {
        using var corpus = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "tests", "redaction-corpus.json")));
        foreach (var item in corpus.RootElement.GetProperty("cases").EnumerateArray())
        {
            var secret = item.GetProperty("prefix").GetString()
                + string.Concat(Enumerable.Repeat(item.GetProperty("unit").GetString(), item.GetProperty("count").GetInt32()));
            yield return new TestCaseData(secret, item.GetProperty("line").GetString()!.Replace("{secret}", secret))
                .SetName("No secret reaches the sink: " + item.GetProperty("name").GetString());
        }
    }

    [TestCaseSource(nameof(Corpus))]
    public void No_secret_reaches_the_sink(string secret, string line)
    {
        var capture = new Capture();
        OrchestratorLog.StartWith("test", () => { }, c => c.WriteTo.Sink(capture), TextWriter.Null);
        var log = OrchestratorLog.For("Redaction");

#pragma warning disable CA2254, Serilog004 // The corpus line itself is the message text on purpose.
        log.Information(line);
        log.Warning(new InvalidOperationException(line), line);
#pragma warning restore CA2254, Serilog004
        log.Information("A line {Line}", line);
        log.Information("A value {@Value}", new { Text = line, List = new[] { line }, Map = new Dictionary<string, string> { ["k"] = line } });
        log.Information("A link {Link}", new Uri("https://auth.example/cb?refresh_token=" + secret));
        log.Error(new InvalidOperationException("failed", new IOException(line)), "Failed");

        Assert.That(capture.Events, Has.Count.EqualTo(6));
        foreach (var written in capture.Events)
        {
            var text = written.RenderMessage() + "\n" + string.Join("\n", written.Properties.Values) + "\n" + written.Exception;
            Assert.That(text, Does.Not.Contain(secret), text);
        }
    }

    [Test]
    public void Ordinary_text_is_left_alone()
    {
        var capture = new Capture();
        OrchestratorLog.StartWith("test", () => { }, c => c.WriteTo.Sink(capture), TextWriter.Null);
        const string text = "Tab 3f2b8c1e-4d5a-4b6c-9e7f-0a1b2c3d4e5f at commit e4f4d2213 for ryan@example.com";

        OrchestratorLog.For("Redaction").Information("Opened {Text}", text);

        Assert.That(capture.Events.Single().RenderMessage(), Is.EqualTo($"Opened \"{text}\""));
    }

    private sealed class Capture : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "run.ps1"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("run.ps1 not found above the test output folder.");
    }
}
