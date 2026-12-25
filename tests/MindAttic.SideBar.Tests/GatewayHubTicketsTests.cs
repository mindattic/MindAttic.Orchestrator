using System.Text.Json.Nodes;
using MindAttic.SideBar.Gateway;
using MindAttic.SideBar.Mesh;
using MindAttic.Tickets;
using MindAttic.Tickets.Data;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5598 (docs/contracts/HUB_STORE.md "Tickets"): the hub's ticket operations over its own ticket store, which take no
/// param but their own, and the change feed.</summary>
public sealed class GatewayHubTicketsTests
{
    private string root = "";

    [SetUp]
    public void SetUp()
    {
        root = Path.Combine(Path.GetTempPath(), "hub-tickets-" + Guid.NewGuid().ToString("N"));
        var dir = Path.Combine(root, "A");
        Directory.CreateDirectory(Path.Combine(dir, ".git"));
        Directory.CreateDirectory(Path.Combine(dir, "docs"));
        File.WriteAllText(Path.Combine(dir, "docs", "USER_STORIES.md"),
            "---\ncode: A\n---\n\n# A\n\n## Tickets\n\n| ID | Date | Type | Status | Summary | Ref |\n|---|---|---|---|---|---|\n" +
            "| A-T1 | 2026-10-01 | fix | open | one | — |\n| A-T2 | 2026-10-01 | fix | open | two | — |\n| A-T3 | 2026-10-01 | fix | open | three | — |\n");
        using var db = Open();
        db.Import([new Repo("A", dir)]);
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(root, recursive: true); } catch (IOException) { }
    }

    private TicketsDb Open() => TicketsDb.Open(TicketsDb.DefaultPath(root));

    private async Task<JsonObject> Run(string op, JsonObject args) =>
        (await GatewayHubTickets.Ops(Open, MeshHubOptions.Default)[op].Run("omni", args)).Result!.AsObject();

    private static string[] Ids(JsonObject answer) => [.. answer["tickets"]!.AsArray().Select(t => t!["id"]!.GetValue<string>())];

    [Test]
    public async Task The_feed_returns_the_tickets_changed_after_a_version()
    {
        long since;
        using (var db = Open()) since = db.LatestEventSeq();
        Assert.That(Ids(await Run(GatewayHubTickets.Changes, new() { ["since"] = since })), Is.Empty);

        await Run(GatewayHubTickets.Priority, new() { ["id"] = "A-T2", ["priority"] = 7 });
        var answer = await Run(GatewayHubTickets.Changes, new() { ["since"] = since });
        Assert.That(Ids(answer), Is.EqualTo(new[] { "A-T2" }));
        Assert.That(answer["tickets"]![0]!["priority"]!.GetValue<long>(), Is.EqualTo(7));
        var version = answer["version"]!.GetValue<long>();
        Assert.That(version, Is.GreaterThan(since));
        Assert.That(Ids(await Run(GatewayHubTickets.Changes, new() { ["since"] = version })), Is.Empty);
    }

    [Test]
    public async Task The_feeds_pages_keep_the_first_ones_version()
    {
        long since;
        using (var db = Open()) since = db.LatestEventSeq();
        foreach (var id in new[] { "A-T1", "A-T2" }) await Run(GatewayHubTickets.Priority, new() { ["id"] = id, ["priority"] = 7 });
        var first = await Run(GatewayHubTickets.Changes, new() { ["since"] = since, ["limit"] = 1 });
        var version = first["version"]!.GetValue<long>();
        await Run(GatewayHubTickets.Priority, new() { ["id"] = "A-T1", ["priority"] = 8 });
        var second = await Run(GatewayHubTickets.Changes, new() { ["since"] = since, ["limit"] = 1, ["mark"] = version, ["after"] = first["next"]!.GetValue<string>() });

        Assert.That((Ids(first).Single(), Ids(second).Single()), Is.EqualTo(("A-T1", "A-T2")));
        Assert.That(second["next"], Is.Null);
        Assert.That(second["version"]!.GetValue<long>(), Is.EqualTo(version));
        Assert.That(Ids(await Run(GatewayHubTickets.Changes, new() { ["since"] = version })), Is.EqualTo(new[] { "A-T1" }));
    }

    [Test]
    public void No_operation_takes_a_root_or_another_param()
    {
        foreach (var (name, op) in GatewayHubTickets.Ops(Open, MeshHubOptions.Default))
            foreach (var param in new[] { "root", "--root", "file" })
                Assert.That(Assert.ThrowsAsync<MeshStoreException>(() => op.Run("omni", new() { ["id"] = "A-T1", [param] = "C:/" }))!.Reason,
                    Is.EqualTo(MeshStoreException.Refused), $"{name} {param}");
    }

    [Test]
    public async Task An_option_given_as_a_value_is_only_text()
    {
        await Run(GatewayHubTickets.Note, new() { ["id"] = "A-T1", ["markdown"] = "--root=C:/elsewhere" });
        var note = (await Run(GatewayHubTickets.Show, new() { ["id"] = "A-T1" }))["notes"]!.AsArray().Single()!;
        Assert.That((note["markdown"]!.GetValue<string>(), note["author"]!.GetValue<string>()), Is.EqualTo(("--root=C:/elsewhere", "omni")));
    }

    [Test]
    public async Task A_new_ticket_is_filed_whole_and_a_refused_one_not_at_all()
    {
        JsonObject Args(string parent) => new() { ["repo"] = "A", ["type"] = "fix", ["summary"] = "four", ["parent"] = parent, ["level"] = "task", ["approved"] = true };
        Assert.That(Assert.ThrowsAsync<MeshStoreException>(() => Run(GatewayHubTickets.New, Args("A-T99")))!.Reason, Is.EqualTo(MeshStoreException.Refused));
        Assert.That(Ids(await Run(GatewayHubTickets.List, new() { ["repo"] = "A" })), Has.Length.EqualTo(3));

        var filed = await Run(GatewayHubTickets.New, Args("A-T1"));
        Assert.That((filed["level"]!.GetValue<string>(), filed["approval"]!.GetValue<string>()), Is.EqualTo(("task", TicketsDb.Approved)));
        Assert.That(filed["links"]!.AsArray().Single()!["to"]!.GetValue<string>(), Is.EqualTo("A-T1"));
    }

    [Test]
    public async Task The_list_comes_in_pages()
    {
        var first = await Run(GatewayHubTickets.List, new() { ["limit"] = 2 });
        var second = await Run(GatewayHubTickets.List, new() { ["limit"] = 2, ["skip"] = first["next"]!.GetValue<int>() });
        Assert.That(Ids(first).Concat(Ids(second)), Is.EquivalentTo(new[] { "A-T1", "A-T2", "A-T3" }));
        Assert.That(second["next"], Is.Null);
    }
}
