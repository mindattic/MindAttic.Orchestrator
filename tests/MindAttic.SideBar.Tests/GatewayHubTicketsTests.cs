using System.Text.Json.Nodes;
using MindAttic.SideBar.Gateway;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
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
        (await GatewayHubTickets.Ops(Open, MeshHubOptions.Default, _ => null)[op].Run("omni", args)).Result!.AsObject();

    /// <summary>A call from a kept node whose keeper's organization has only the repo A.</summary>
    private async Task<JsonObject> RunKept(string op, JsonObject args) =>
        (await GatewayHubTickets.Ops(Open, MeshHubOptions.Default, _ => repo => repo == "A")[op].Run("kept", args)).Result!.AsObject();

    /// <summary>Another organization's repo B, its ticket B-T1 part of A-T1 and required by A-T2.</summary>
    private void AddOtherOrg()
    {
        var dir = Path.Combine(root, "B");
        Directory.CreateDirectory(Path.Combine(dir, ".git"));
        Directory.CreateDirectory(Path.Combine(dir, "docs"));
        File.WriteAllText(Path.Combine(dir, "docs", "USER_STORIES.md"),
            "---\ncode: B\n---\n\n# B\n\n## Tickets\n\n| ID | Date | Type | Status | Summary | Ref |\n|---|---|---|---|---|---|\n| B-T1 | 2026-10-01 | fix | open | secret | — |\n");
        using var db = Open();
        db.Import([new Repo("A", Path.Combine(root, "A")), new Repo("B", dir)]);
        db.AddLink("B-T1", "A-T1", "part-of");
        db.AddLink("A-T2", "B-T1", "requires");
    }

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
    public async Task A_first_sync_pages_every_ticket_once_with_its_notes()
    {
        AddOtherOrg();
        await Run(GatewayHubTickets.Note, new() { ["id"] = "A-T3", ["markdown"] = "read me" });
        var (seen, notes) = (new List<string>(), new List<string>());
        JsonObject? page = null;
        do
        {
            page = await Run(GatewayHubTickets.Changes, page is null ? new() { ["since"] = 0, ["limit"] = 1 }
                : new() { ["since"] = 0, ["limit"] = 1, ["mark"] = page["version"]!.GetValue<long>(), ["after"] = page["next"]!.GetValue<string>() });
            seen.AddRange(Ids(page));
            notes.AddRange(page["tickets"]!.AsArray().SelectMany(t => t!["notes"]!.AsArray()).Select(n => n!["markdown"]!.GetValue<string>()));
        } while (page["next"] is not null && seen.Count < 10);

        Assert.That(seen, Is.EqualTo(new[] { "A-T1", "A-T2", "A-T3", "B-T1" }));
        Assert.That(notes, Is.EqualTo(new[] { "read me" }));
        Assert.That(Ids(await RunKept(GatewayHubTickets.Changes, new() { ["since"] = 0 })), Is.EqualTo(new[] { "A-T1", "A-T2", "A-T3" }));
    }

    [Test]
    public void No_operation_takes_a_root_or_another_param()
    {
        foreach (var (name, op) in GatewayHubTickets.Ops(Open, MeshHubOptions.Default, _ => null))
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

    [Test]
    public async Task A_kept_node_reads_nothing_of_another_organizations_tickets()
    {
        AddOtherOrg();
        foreach (var (op, args) in new (string, JsonObject)[]
        {
            (GatewayHubTickets.List, new()), (GatewayHubTickets.Queue, new()), (GatewayHubTickets.Changes, new() { ["since"] = 0 }),
            (GatewayHubTickets.Show, new() { ["id"] = "A-T1" }), (GatewayHubTickets.Show, new() { ["id"] = "A-T2" }),
        })
        {
            Assert.That((await Run(op, (JsonObject)args.DeepClone())).ToJsonString(), Does.Contain("B-T1"), $"{op}, the owner's machine");
            Assert.That((await RunKept(op, args)).ToJsonString(), Does.Contain("A-T").And.Not.Contain("B-T1"), op);
        }
        Assert.That(Ids(await RunKept(GatewayHubTickets.List, new() { ["repo"] = "B" })), Is.Empty);
        var queued = (await RunKept(GatewayHubTickets.Queue, new()))["tickets"]!.AsArray();
        Assert.That(queued.Select(t => t!["why"]!.GetValue<string>()), Is.All.Empty);
    }

    [Test]
    public void A_kept_node_is_refused_another_organizations_ticket_as_one_that_doesnt_exist()
    {
        AddOtherOrg();
        JsonObject New(string repo, string parent, string summary) => new() { ["repo"] = repo, ["type"] = "fix", ["summary"] = summary, ["parent"] = parent };
        string Why(string op, JsonObject args)
        {
            var refusal = Assert.ThrowsAsync<MeshStoreException>(() => RunKept(op, args), $"{op} {args.ToJsonString()}")!;
            Assert.That(refusal.Reason, Is.EqualTo(MeshStoreException.Refused));
            return refusal.Message;
        }
        foreach (var (op, args) in new (string, Func<string, string, JsonObject>)[]
        {
            (GatewayHubTickets.Show, (id, _) => new() { ["id"] = id }),
            (GatewayHubTickets.Note, (id, _) => new() { ["id"] = id, ["markdown"] = "x" }),
            (GatewayHubTickets.Link, (id, _) => new() { ["id"] = id, ["kind"] = "related", ["to"] = "A-T1" }),
            (GatewayHubTickets.Link, (id, _) => new() { ["id"] = "A-T1", ["kind"] = "related", ["to"] = id }),
            (GatewayHubTickets.Link, (id, _) => new() { ["id"] = "A-T2", ["kind"] = "requires", ["to"] = id, ["remove"] = true }),
            (GatewayHubTickets.Level, (id, _) => new() { ["id"] = id, ["level"] = "task" }),
            (GatewayHubTickets.Priority, (id, _) => new() { ["id"] = id, ["priority"] = 9 }),
            (GatewayHubTickets.Label, (id, _) => new() { ["id"] = id, ["add"] = new JsonArray("x") }),
            (GatewayHubTickets.Describe, (id, _) => new() { ["id"] = id, ["text"] = "x" }),
            (GatewayHubTickets.New, (_, repo) => New(repo, "A-T1", "x")),
            (GatewayHubTickets.New, (id, _) => New("A", id, "x")),
            (GatewayHubTickets.New, (id, _) => New("A", "A-T1", "blocked by " + id)),
        })
            Assert.That(Why(op, args("B-T1", "B")), Is.EqualTo(Why(op, args("B-T99", "Nowhere"))), op);
        using var db = Open();
        Assert.That((db.Tickets().Count, db.Notes("B-T1").Count, db.QueueState("B-T1").Priority), Is.EqualTo((4, 0, 0L)));
    }

    [Test]
    public async Task A_kept_nodes_priority_cascade_stops_at_its_own_repos()
    {
        AddOtherOrg();
        await RunKept(GatewayHubTickets.Link, new() { ["id"] = "A-T3", ["kind"] = "part-of", ["to"] = "A-T1" });
        await RunKept(GatewayHubTickets.Priority, new() { ["id"] = "A-T1", ["priority"] = 9, ["cascade"] = true });
        using var db = Open();
        Assert.That((db.QueueState("A-T1").Priority, db.QueueState("A-T3").Priority, db.QueueState("B-T1").Priority), Is.EqualTo((9L, 9L, 0L)));
    }

    [Test]
    public void The_roster_and_the_organizations_say_which_repos_a_node_may_see()
    {
        RosterMember Member(string machine, string? keeper) => new("node-" + machine, machine, [RosterMember.Node], "", DateTimeOffset.UtcNow, "test", Keeper: keeper);
        var roster = RosterBody.First("mesh", [Member("omni", null), Member("kept", "sam@example.com"), Member("blank", "")]);
        var orgs = new OrgDirectory([new Organization("sales", "Sales")], [new OrgMember("sales", "Sam", "sam@example.com")]);
        var settings = new OrchestratorSettings { RepoOrgs = new() { ["A"] = "sales" } };
        var repos = GatewayHubTicketScope.ByRoster(() => roster, () => orgs, () => settings);

        Assert.That(repos("omni"), Is.Null);
        Assert.That((repos("kept")!("a"), repos("kept")!("B")), Is.EqualTo((true, false)));
        string Fails(Func<string, Func<string, bool>?> given, string machine) => Assert.Throws<MeshStoreException>(() => given(machine))!.Reason;
        Assert.That(Fails(repos, "blank"), Is.EqualTo(MeshStoreException.Refused));
        Assert.That(Fails(repos, "stranger"), Is.EqualTo(MeshStoreException.Unavailable));
        Assert.That(Fails(GatewayHubTicketScope.ByRoster(null, () => orgs, () => settings), "omni"), Is.EqualTo(MeshStoreException.Unavailable));
        Assert.That(Fails(GatewayHubTicketScope.ByRoster(() => roster, () => orgs, () => null), "kept"), Is.EqualTo(MeshStoreException.Unavailable));
        Assert.That(Fails(GatewayHubTicketScope.ByRoster(() => roster, () => throw new IOException(), () => settings), "kept"), Is.EqualTo(MeshStoreException.Unavailable));
    }
}
