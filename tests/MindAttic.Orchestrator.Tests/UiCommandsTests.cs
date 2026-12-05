using System.Text.Json;
using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;
using Spectre.Console;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3028: <c>orchestrator ui get|set|list|dump</c> parses values as JSON (text that isn't JSON as a string), prints
/// string values bare, refuses a key outside the shared families before touching the mesh, and lists and dumps the replica.</summary>
[NonParallelizable] // Ctx.StoreDirectory and AnsiConsole.Console are process-wide
public sealed class UiCommandsTests
{
    private string dir = "";
    private string? previousStore;
    private IAnsiConsole previousConsole = null!;
    private StringWriter output = null!;

    [SetUp]
    public void SetUp()
    {
        dir = Path.Combine(Path.GetTempPath(), "orch-ui-" + Guid.NewGuid().ToString("N"));
        previousStore = Ctx.StoreDirectory;
        Ctx.StoreDirectory = dir;
        previousConsole = AnsiConsole.Console;
        output = new StringWriter();
        AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(output),
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Interactive = InteractionSupport.No,
        });
    }

    [TearDown]
    public void TearDown()
    {
        Ctx.StoreDirectory = previousStore;
        AnsiConsole.Console = previousConsole;
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
    }

    private string Printed => string.Concat(output.ToString().Where(c => !char.IsWhiteSpace(c)));

    private static MeshUiState.Row Row(string key, string? value, long rev, bool deleted = false) =>
        new(MeshUiState.OwnerScope, key, value, deleted, rev, Guid.NewGuid(), "rig", null, new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc));

    [TestCase("ui", "get", "selected/tab")]
    [TestCase("ui", "set", "window/geometry", "1")]
    [TestCase("ui", "get", "tab/abc/focus", "--json")]
    public void A_key_outside_the_shared_families_is_refused_with_exit_2_naming_them(params string[] args)
    {
        Assert.That(CliApp.Create().Run(args), Is.EqualTo(2));
        Assert.That(Printed, Does.Contain("isnotasharedUIkey").And.Contain("tab/{sessionId}/name|color|tabcolor|alias|order")
            .And.Contain("setting/{Name}").And.Contain("badge/{target}/{kind}"));
    }

    [Test]
    public void A_shared_key_has_no_problem() =>
        Assert.That(UiCli.KeyProblem(MeshUiKeys.TabField("4f2a", "name")), Is.Null);

    [TestCase("true", "true")]
    [TestCase("3", "3")]
    [TestCase("{ \"a\" : [1, 2] }", "{\"a\":[1,2]}")]
    [TestCase("\"blue\"", "\"blue\"")]
    [TestCase("blue", "\"blue\"")]
    [TestCase("Ryan's tab", "\"Ryan\\u0027s tab\"")]
    public void A_value_is_json_or_else_a_json_string(string text, string stored) =>
        Assert.That(UiCli.ParseValue(text), Is.EqualTo(stored));

    [Test]
    public void String_keeps_json_looking_text_as_a_string()
    {
        Assert.That(UiCli.ParseValue("true", asString: true), Is.EqualTo("\"true\""));
        Assert.That(UiCli.Plain(UiCli.ParseValue("true", asString: true)), Is.EqualTo("true"));
    }

    [TestCase("\"blue\"", "blue")]
    [TestCase("true", "true")]
    [TestCase("[1,2]", "[1,2]")]
    [TestCase("not json", "not json")]
    public void A_string_value_prints_bare_and_anything_else_as_json(string json, string printed) =>
        Assert.That(UiCli.Plain(json), Is.EqualTo(printed));

    [Test]
    public void Set_then_get_round_trips_plain_text() =>
        Assert.That(UiCli.Plain(UiCli.ParseValue("Build queue")), Is.EqualTo("Build queue"));

    [Test]
    public void List_shows_live_keys_in_order_under_the_prefix_and_skips_tombstones()
    {
        var rows = new Dictionary<string, MeshUiState.Row>
        {
            ["tab/b/name"] = Row("tab/b/name", "\"Beta\"", 3),
            ["tab/a/name"] = Row("tab/a/name", "\"Alpha\"", 5),
            ["tab/c/name"] = Row("tab/c/name", null, 6, deleted: true),
            ["group/g1/collapsed"] = Row("group/g1/collapsed", "true", 2),
        };
        Assert.That(UiCli.ListLines(UiCli.Live(rows, "tab/")), Is.EqualTo(new[] { "tab/a/name = Alpha", "tab/b/name = Beta" }));
        Assert.That(UiCli.Live(rows, null).Select(r => r.Key), Is.EqualTo(new[] { "group/g1/collapsed", "tab/a/name", "tab/b/name" }));

        using var doc = JsonDocument.Parse(UiCli.ListJson(UiCli.Live(rows, null)));
        Assert.That(doc.RootElement.GetProperty("group/g1/collapsed").GetBoolean(), Is.True);
        Assert.That(doc.RootElement.GetProperty("tab/a/name").GetString(), Is.EqualTo("Alpha"));
        Assert.That(doc.RootElement.TryGetProperty("tab/c/name", out _), Is.False);
    }

    [Test]
    public void Dump_json_carries_the_epoch_watermark_and_every_row_by_revision()
    {
        var replica = new MeshUiReplica(null);
        replica.Apply(new MeshUiState.Batch(4, 0, 9, [Row("tab/a/name", "\"Alpha\"", 9), Row("tab/b/name", null, 7, deleted: true)]));

        using var doc = JsonDocument.Parse(UiCli.DumpJson(replica));
        var root = doc.RootElement;
        Assert.That(root.GetProperty("scope").GetString(), Is.EqualTo("owner"));
        Assert.That(root.GetProperty("epoch").GetInt64(), Is.EqualTo(4));
        Assert.That(root.GetProperty("watermark").GetInt64(), Is.EqualTo(9));
        var rows = root.GetProperty("rows").EnumerateArray().ToList();
        Assert.That(rows.Select(r => r.GetProperty("rev").GetInt64()), Is.EqualTo(new long[] { 7, 9 }));
        Assert.That(rows[0].GetProperty("deleted").GetBoolean(), Is.True);
        Assert.That(rows[1].GetProperty("value").GetString(), Is.EqualTo("\"Alpha\""));
    }
}
