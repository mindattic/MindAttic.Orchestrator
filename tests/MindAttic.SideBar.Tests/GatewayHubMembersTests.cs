using System.Reflection;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Gateway;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Settings;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5606: a spoke's gateway address, join nonces, database clock and peers read go through the hub's Gateway, with no
/// SQL on the spoke, and only spending a nonce may name another machine's row.</summary>
public sealed class GatewayHubMembersTests
{
    private static readonly MeshHubOptions Options = MeshHubOptions.Default with { Access = MeshHubOptions.Hub, HubMachine = "snowcrash" };
    private static readonly MeshConfig Omni = new("Server=unreachable.invalid;Connect Timeout=1", "omni");
    private static readonly DateTime At = new(2026, 12, 25, 6, 30, 0, DateTimeKind.Utc);

    /// <summary>The hub's rows in memory, in place of its SQL Server.</summary>
    private sealed class Rows
    {
        public Dictionary<string, (string Url, string? Pin)> Served { get; } = [];
        public Dictionary<string, string> Nonces { get; } = [];
        public List<int> Windows { get; } = [];
    }

    /// <summary>The store opened as one machine; only the members' operations answer.</summary>
    public class FakeStore : DispatchProxy
    {
        private string machine = "";
        private Rows rows = null!;

        internal static IMeshStore For(string machine, object rows)
        {
            var store = Create<IMeshStore, FakeStore>();
            ((FakeStore)(object)store).machine = machine;
            ((FakeStore)(object)store).rows = (Rows)rows;
            return store;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method!.Name)
            {
                case nameof(IMeshStore.MemberServeAsync):
                    rows.Served[machine] = ((string)args![1]!, (string?)args[2]);
                    return Task.CompletedTask;
                case nameof(IMeshStore.MemberNonceAsync):
                    return Task.FromResult(rows.Nonces[machine] = Guid.NewGuid().ToString("N"));
                case nameof(IMeshStore.NonceMatchesAsync):
                    rows.Windows.Add((int)args![2]!);
                    return Task.FromResult(rows.Nonces.GetValueOrDefault((string)args[0]!) == (string)args[1]!);
                case nameof(IMeshStore.SpendNonceAsync):
                    rows.Windows.Add((int)args![3]!);
                    return Task.FromResult(rows.Nonces.GetValueOrDefault((string)args[1]!) == (string)args[2]! && rows.Nonces.Remove((string)args[1]!));
                case nameof(IMeshStore.NowAsync):
                    return Task.FromResult(At);
                case nameof(IMeshStore.PeersAsync):
                    return Task.FromResult(MeshPeers.Build(machine,
                        [new("omni", MeshClaims.Protocol, "1", null, null, At, null), new("snowcrash", MeshClaims.Protocol, "1", null, null, At.AddHours(-1), null)],
                        [new("M.ORCH-T1", "snowcrash", 42, At.AddMinutes(-10))], At, 600, 30, null));
                default:
                    throw new NotSupportedException(method.Name);
            }
        }
    }

    private static RosterMember Member(string node, string machine) => new(node, machine, [RosterMember.Node], "", DateTimeOffset.UtcNow, "test");

    private static GatewayHubStore Gateway(Rows rows, Action<string>? log = null) =>
        new(() => new RosterBody("mesh", 1, [Member("node-hub", "snowcrash"), Member("node-omni", "omni"), Member("node-box", "box")], []), "node-hub", Options,
            GatewayHubMembers.Ops(machine => FakeStore.For(machine, rows), machine => FakeStore.For(machine, rows)), log);

    private static HubMeshStore Hub(GatewayHubStore gateway, string node) =>
        new(async (method, args, cancel) => JsonNode.Parse((await gateway.CallAsync(method, node, args, cancel))?.ToJsonString() ?? "null"), Options);

    private static MeshMembers Spoke(GatewayHubStore gateway, string machine = "omni") =>
        new(Omni with { Machine = machine }) { Hub = Hub(gateway, "node-" + machine) };

    [Test]
    public void Serving_writes_the_callers_own_row()
    {
        var rows = new Rows();
        Spoke(Gateway(rows)).Serve("https://100.64.0.1:7443", "AB");
        Assert.That(rows.Served, Is.EqualTo(new Dictionary<string, (string, string?)> { ["omni"] = ("https://100.64.0.1:7443", "AB") }));
    }

    [Test]
    public void A_spokes_nonce_is_matched_and_spent_once_by_another_spoke()
    {
        var rows = new Rows();
        var gateway = Gateway(rows);
        var nonce = Spoke(gateway).NewJoinNonce();
        var box = Spoke(gateway, "box");
        Assert.That(box.NonceMatches("omni", nonce, 10), Is.True);
        Assert.That(box.NonceMatches("omni", null, 10), Is.False);
        Assert.That(box.SpendNonce("omni", nonce, 10), Is.True);
        Assert.That(box.SpendNonce("omni", nonce, 10), Is.False, "a replayed nonce fails");
        Assert.That(rows.Windows, Is.All.EqualTo(600));
    }

    [Test]
    public void The_nonce_never_reaches_the_audit_line()
    {
        var lines = new List<string>();
        var gateway = Gateway(new(), lines.Add);
        var nonce = Spoke(gateway).NewJoinNonce();
        Spoke(gateway, "box").SpendNonce("omni", nonce, 10);
        Assert.That(lines, Has.Count.EqualTo(2));
        Assert.That(lines, Has.None.Contains(nonce));
    }

    [Test]
    public void Serving_or_a_nonce_for_another_machine_is_refused()
    {
        var rows = new Rows();
        var gateway = Gateway(rows);
        foreach (var method in new[] { HubMeshStore.MembersServe, HubMeshStore.MembersNonce })
        {
            var args = new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["machine"] = "snowcrash", ["url"] = "https://x" };
            Assert.That(Assert.ThrowsAsync<MeshStoreException>(() => gateway.CallAsync(method, "node-omni", args, default))!.Reason, Is.EqualTo(MeshStoreException.Refused), method);
        }
        Assert.That(rows.Served, Is.Empty);
        Assert.That(rows.Nonces, Is.Empty);
    }

    [Test]
    public void The_clock_is_the_hubs_databases() => Assert.That(Spoke(Gateway(new())).DbNow(), Is.EqualTo(At));

    [Test]
    public void The_peers_are_every_machine_but_the_caller()
    {
        var snapshot = Hub(Gateway(new()), "node-omni").PeersAsync().GetAwaiter().GetResult();
        Assert.That(snapshot.Peers.Select(p => (p.Machine, p.Lost)), Is.EqualTo(new[] { ("snowcrash", true) }));
        Assert.That(snapshot.Orphans.Single().FreesUtc, Is.EqualTo(At.AddMinutes(20)));
        Assert.That(snapshot.DbNowUtc, Is.EqualTo(At));
    }

    [Test]
    public void A_spoke_never_removes_a_member() =>
        Assert.That(Assert.Throws<MeshStoreException>(() => Spoke(Gateway(new())).Remove("box"))!.Reason, Is.EqualTo(MeshStoreException.Refused));

    [Test]
    public void For_on_a_spoke_with_no_hub_named_says_unavailable_and_never_tries_sql()
    {
        var settings = new OrchestratorSettings { MeshStoreAccess = MeshHubOptions.Hub };
        var members = MeshMembers.For(settings, Omni)!;
        Assert.That(Assert.Throws<MeshStoreException>(() => members.List())!.Reason, Is.EqualTo(MeshStoreException.Unavailable));
        Assert.That(Assert.Throws<MeshStoreException>(() => members.DbNow())!.Reason, Is.EqualTo(MeshStoreException.Unavailable));
        Assert.That(Assert.Throws<MeshStoreException>(() => MeshPeers.Read(settings, Omni))!.Reason, Is.EqualTo(MeshStoreException.Unavailable));
    }
}
