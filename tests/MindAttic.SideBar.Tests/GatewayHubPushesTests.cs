using System.Reflection;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Gateway;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5713: a spoke's recorded repo pushes go through the hub's Gateway with no SQL on the spoke. A late one never passes a
/// newer push, one the hub never got is kept and tried again, and a kept node reads its org's repos' pushes alone and records none.</summary>
public sealed class GatewayHubPushesTests
{
    private const string A = "e5da9d92c0ffee00000000000000000000000000", B = "0dc21d45c0ffee00000000000000000000000000";
    private static readonly MeshHubOptions Options = MeshHubOptions.Default with { Access = MeshHubOptions.Hub, HubMachine = "snowcrash" };
    private static readonly DateTime At = new(2026, 12, 25, 6, 30, 0, DateTimeKind.Utc);

    /// <summary>The store opened as one machine; only the pushes answer, as <c>mesh_repo_pushes</c> does.</summary>
    public class FakeStore : DispatchProxy
    {
        private List<RepoPushedEvent> rows = null!;

        internal static IMeshStore For(List<RepoPushedEvent> rows)
        {
            var store = Create<IMeshStore, FakeStore>();
            ((FakeStore)(object)store).rows = rows;
            return store;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method!.Name)
            {
                case nameof(IMeshStore.PushRecordAsync):
                    var e = (RepoPushedEvent)args![1]!;
                    if (rows.All(r => r.EventId != e.EventId)) rows.Add(e);
                    return Task.FromResult(true);
                case nameof(IMeshStore.PushesAsync):
                    return Task.FromResult<IReadOnlyList<RepoPushedEvent>>([.. rows.GroupBy(r => r.Repo + " " + r.Branch).Select(g => g.MaxBy(r => r.PushedUtc)!)]);
                default:
                    throw new NotSupportedException(method.Name);
            }
        }
    }

    private List<RepoPushedEvent> rows = [];

    [SetUp]
    public void SetUp() => rows = [];

    private static readonly RosterBody Roster = new("mesh", 1, [Member("node-hub", "snowcrash"), Member("node-omni", "omni"), Member("node-kept", "kept", "jordan@x.com")], []);

    private static RosterMember Member(string node, string machine, string? keeper = null) =>
        new(node, machine, [RosterMember.Node], "", DateTimeOffset.UtcNow, "test") { Keeper = keeper };

    private static RepoPushedEvent Push(string repo, DateTime? at = null, string after = B, string branch = "main") =>
        new(Guid.NewGuid(), repo, branch, A, after, RepoPushSource.FromGitHubWebhook(), at ?? At);

    private static KeptNode? Kept(string machine) => GatewayHubTicketScope.Kept(() => Roster,
        () => new OrgDirectory([new Organization("sales", "Sales")], [new OrgMember("sales", "Jordan", "jordan@x.com")]),
        () => new OrchestratorSettings { RepoOrgs = new() { ["Theirs"] = "sales", ["Twice"] = "sales" } }, machine);

    private GatewayHubStore Gateway(MeshHubOptions? options = null) =>
        new(() => Roster, "node-hub", Options, GatewayHubPushes.Ops(_ => FakeStore.For(rows), Kept, options ?? Options, () => At));

    private static MeshRepoPushes Spoke(GatewayHubStore gateway, string machine = "omni", Func<bool>? lose = null, NodeOwnership? ownership = null) =>
        new(new("Server=unreachable.invalid;Connect Timeout=1", machine))
        {
            Ownership = () => ownership ?? new(true, null),
            Hub = new HubMeshStore(async (method, args, cancel) =>
            {
                var answer = await gateway.CallAsync(method, "node-" + machine, args, cancel);
                return lose?.Invoke() is true ? throw new IOException("the link dropped") : JsonNode.Parse(answer?.ToJsonString() ?? "null");
            }, Options) { ClaimRetries = 2 },
        };

    [Test]
    public void A_spoke_records_a_push_and_reads_it_back()
    {
        var push = Push("mindattic/One");
        Assert.That(Spoke(Gateway()).Record(push));
        Assert.That(Spoke(Gateway()).Latest(), Is.EqualTo(new[] { push }));
    }

    [Test]
    public void A_lost_answer_is_asked_for_again_and_the_push_lands_once()
    {
        var left = 2;
        Assert.That(Spoke(Gateway(), lose: () => left-- > 0).Record(Push("mindattic/One")));
        Assert.That(rows, Has.Count.EqualTo(1));
    }

    [Test]
    public void One_recorded_late_or_again_never_passes_a_newer_push()
    {
        var (old, newer) = (Push("mindattic/One", At.AddMinutes(-9), A), Push("mindattic/One", At.AddMinutes(-1)));
        var spoke = Spoke(Gateway());
        spoke.Record(newer);
        spoke.Record(old);
        spoke.Record(old);
        Assert.That(spoke.Latest(), Is.EqualTo(new[] { newer }));
    }

    [Test]
    public void One_dated_in_the_future_is_taken_as_pushed_now()
    {
        Spoke(Gateway()).Record(Push("mindattic/One", At.AddYears(1)));
        Assert.That(rows.Single().PushedUtc, Is.EqualTo(At));
    }

    [Test]
    public void Every_page_is_read()
    {
        for (var i = 0; i < 7; i++) rows.Add(Push("mindattic/R" + i));
        rows.Add(Push("mindattic/R3", branch: "dev"));
        Assert.That(Spoke(Gateway(Options with { MaxBatchRows = 2 })).Latest(), Is.EquivalentTo(rows));
    }

    [Test]
    public void A_kept_node_records_nothing_not_even_its_orgs_repos()
    {
        var args = new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["event"] = JsonNode.Parse(Push("mindattic/Theirs").ToJson()) };
        Assert.That(Assert.ThrowsAsync<MeshStoreException>(() => Gateway().CallAsync(HubMeshStore.PushesRecord, "node-kept", args, default))!.Reason, Is.EqualTo(MeshStoreException.Refused));
        foreach (var here in new NodeOwnership[] { new(true, "jordan@x.com"), new(false, null) })
            Assert.That(Assert.Throws<MeshStoreException>(() => Spoke(Gateway(), ownership: here).Record(Push("mindattic/Theirs")))!.Reason, Is.EqualTo(MeshStoreException.Refused));
        Assert.That(rows, Is.Empty);
    }

    [Test]
    public void A_kept_node_reads_its_orgs_repos_pushes_alone()
    {
        rows.AddRange([Push("mindattic/Theirs"), Push("mindattic/Secret"), Push("mindattic/Twice"), Push("stranger/Twice")]);
        Assert.That(Spoke(Gateway(), "kept").Latest().Select(e => e.Repo), Is.EqualTo(new[] { "mindattic/Theirs" }), "a name under two owners can't be told apart");
        Assert.That(Spoke(Gateway()).Latest(), Has.Count.EqualTo(4));
    }

    [Test]
    public void When_the_hub_cant_tell_whose_a_node_is_it_answers_nothing()
    {
        var ops = GatewayHubPushes.Ops(_ => FakeStore.For(rows), machine => GatewayHubTicketScope.Kept(() => null, null, null, machine), Options);
        foreach (var op in ops.Values)
            Assert.That(Assert.ThrowsAsync<MeshStoreException>(() => op.Run("omni", []))!.Reason, Is.EqualTo(MeshStoreException.Unavailable));
    }

    [Test]
    public async Task A_push_the_hub_never_got_waits_and_lands_in_its_own_place()
    {
        var down = true;
        var gateway = Gateway();
        var recorder = new RepoPushRecorder(() => new(new("Server=unreachable.invalid;Connect Timeout=1", "omni"))
        {
            Ownership = () => new(true, null),
            Hub = new HubMeshStore(async (method, args, cancel) => down ? throw new IOException("no link") : await gateway.CallAsync(method, "node-omni", args, cancel), Options),
        }, Serilog.Core.Logger.None);
        var (first, second) = (Push("mindattic/One", At.AddMinutes(-9), A), Push("mindattic/One", At.AddMinutes(-8)));
        Assert.DoesNotThrow(() => recorder.Record(first));
        recorder.Record(second);
        recorder.Record(first);
        Assert.That(recorder.Waiting, Is.EqualTo(new[] { second }), "the newest of the branch");
        await recorder.Retry()!;
        Assert.That(recorder.Waiting, Has.Count.EqualTo(1), "still down");

        var newer = Push("mindattic/One", At.AddMinutes(-1), A);
        rows.Add(newer);
        down = false;
        await recorder.Retry()!;
        Assert.That(recorder.Waiting, Is.Empty);
        Assert.That(recorder.Retry(), Is.Null);
        Assert.That(rows, Is.EqualTo(new[] { newer, second }));
        Assert.That(Spoke(gateway).Latest(), Is.EqualTo(new[] { newer }));
    }

    [Test]
    public void A_refused_push_isnt_tried_again()
    {
        var recorder = new RepoPushRecorder(() => Spoke(Gateway(), ownership: new(true, "jordan@x.com")), Serilog.Core.Logger.None);
        recorder.Record(Push("mindattic/One"));
        Assert.That(recorder.Waiting, Is.Empty);
    }

    [Test]
    public void Sql_stays_the_default()
    {
        var omni = new MeshConfig("Server=unreachable.invalid;Connect Timeout=1", "omni");
        Assert.That(MeshRepoPushes.For(new OrchestratorSettings(), omni)!.Hub, Is.Null);
        Assert.That(MeshRepoPushes.For(new OrchestratorSettings { MeshStoreAccess = MeshHubOptions.Hub }, omni)!.Hub, Is.Not.Null);
    }
}
