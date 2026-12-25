using System.Reflection;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Gateway;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Settings;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5604: a spoke's accounts, builds and burn rows go to the hub's store through its Gateway as the spoke's own, with
/// no SQL on the spoke.</summary>
public sealed class GatewayHubNodeRowsTests
{
    private static readonly MeshHubOptions Options = MeshHubOptions.Default with { Access = MeshHubOptions.Hub, HubMachine = "snowcrash" };
    private static readonly MeshConfig Omni = new("Server=unreachable.invalid;Connect Timeout=1", "omni");
    private static readonly DateTime At = new(2026, 12, 25, 6, 30, 0, DateTimeKind.Utc);

    /// <summary>The hub's rows in memory, in place of its SQL Server.</summary>
    private sealed class Rows
    {
        public List<MeshAccounts.Row> Accounts { get; } = [];
        public List<MeshBuilds.Row> Builds { get; } = [];
        public List<MeshBurn.Row> Burn { get; } = [];
        public List<int> Protocols { get; } = [];
    }

    /// <summary>The store opened as one machine; only this ticket's operations answer.</summary>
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
                case nameof(IMeshStore.AccountsPublishAsync):
                    rows.Accounts.AddRange(((IReadOnlyList<AccountRow>)args![1]!).Select(r => new MeshAccounts.Row(machine, r)));
                    return Task.FromResult(true);
                case nameof(IMeshStore.AccountsAsync):
                    return Task.FromResult<IReadOnlyList<MeshAccounts.Row>>([.. rows.Accounts]);
                case nameof(IMeshStore.BuildReportAsync):
                    rows.Builds.Add(new(machine, (string)args![1]!, (string)args[2]!, (string?)args[3], (bool)args[4]!, (DateTime?)args[5], At));
                    return Task.FromResult(true);
                case nameof(IMeshStore.BuildsAsync):
                    return Task.FromResult<IReadOnlyList<MeshBuilds.Row>>([.. rows.Builds]);
                case nameof(IMeshStore.BurnPublishAndReadAsync):
                    rows.Protocols.Add((int)args![2]!);
                    rows.Burn.RemoveAll(r => r.Machine == machine);
                    rows.Burn.AddRange(((IReadOnlyList<MeshBurn.Row>)args[1]!).Select(r => r with { PublishedUtc = At }));
                    return Task.FromResult(new MeshBurn.Snapshot([.. rows.Burn], At));
                case nameof(IMeshStore.BurnAsync):
                    rows.Protocols.Add((int)args![0]!);
                    return Task.FromResult(new MeshBurn.Snapshot([.. rows.Burn], At));
                default:
                    throw new NotSupportedException(method.Name);
            }
        }
    }

    private static RosterMember Member(string node, string machine) => new(node, machine, [RosterMember.Node], "", DateTimeOffset.UtcNow, "test");

    private static GatewayHubStore Gateway(Rows rows) =>
        new(() => new RosterBody("mesh", 1, [Member("node-hub", "snowcrash"), Member("node-omni", "omni")], []), "node-hub", Options,
            GatewayHubNodeRows.Ops(machine => FakeStore.For(machine, rows)));

    private static HubMeshStore Spoke(Rows rows)
    {
        var gateway = Gateway(rows);
        return new(async (method, args, cancel) => JsonNode.Parse((await gateway.CallAsync(method, "node-omni", args, cancel))?.ToJsonString() ?? "null"), Options);
    }

    private static MeshBurn.Row Burn(string machine, string login) => new(machine, login, 41, At.AddHours(2), null, null, At, 30, 2, 3);

    [Test]
    public void Accounts_are_published_as_the_callers_and_every_nodes_are_read()
    {
        var rows = new Rows();
        rows.Accounts.Add(new("snowcrash", new AccountRow { Account = "a", ReadUtc = At }));
        var accounts = new MeshAccounts(Omni) { Hub = Spoke(rows) };
        Assert.That(accounts.Publish([new AccountRow { Account = "a", Email = "a@x.com", WeekPercent = 12, ReadUtc = At }, new AccountRow { Account = "unread" }]), Is.True);

        var read = accounts.Read();
        Assert.That(read.Select(r => (r.Machine, r.Reading.Account)), Is.EqualTo(new[] { ("snowcrash", "a"), ("omni", "a") }));
        Assert.That(read[1].Reading, Is.EqualTo(new AccountRow { Account = "a", Email = "a@x.com", WeekPercent = 12, ReadUtc = At }));
        Assert.That(read[1].Reading.ReadUtc!.Value.Kind, Is.EqualTo(DateTimeKind.Utc));
    }

    [Test]
    public void A_build_is_reported_as_the_callers()
    {
        var rows = new Rows();
        var builds = new MeshBuilds(Omni) { Hub = Spoke(rows) };
        Assert.That(builds.Report("MindAttic.Vault", "abc", null, true, At), Is.True);
        Assert.That(builds.List(), Is.EqualTo(new[] { new MeshBuilds.Row("omni", "MindAttic.Vault", "abc", null, true, At, At) }));
        Assert.That(Assert.Throws<MeshStoreException>(() => builds.Report("MindAttic.Vault", new string('c', 65), null, false, At))!.Reason, Is.EqualTo(MeshStoreException.Refused));
    }

    [Test]
    public void Burn_is_published_as_the_callers_and_read_on_the_callers_protocol()
    {
        var rows = new Rows();
        rows.Burn.Add(Burn("snowcrash", "a@x.com") with { PublishedUtc = At });
        var burn = new MeshBurn(Omni) { Hub = Spoke(rows), Protocol = 77 };
        var snapshot = burn.PublishAndRead([Burn("", "a@x.com")]);

        Assert.That(snapshot.DbNowUtc, Is.EqualTo(At));
        Assert.That(snapshot.Rows, Is.EqualTo(new[] { Burn("snowcrash", "a@x.com") with { PublishedUtc = At }, Burn("omni", "a@x.com") with { PublishedUtc = At } }));
        Assert.That(burn.Read().Rows, Has.Count.EqualTo(2));
        Assert.That(rows.Protocols, Is.EqualTo(new[] { 77, 77 }));
    }

    [Test]
    public void Another_machines_burn_row_is_refused()
    {
        var rows = new Rows();
        var refused = Assert.ThrowsAsync<MeshStoreException>(() => Spoke(rows).BurnPublishAndReadAsync(Guid.NewGuid().ToString(), [Burn("snowcrash", "a@x.com")], 1));
        Assert.That(refused!.Reason, Is.EqualTo(MeshStoreException.Refused));
        Assert.That(rows.Burn, Is.Empty);
    }

    [Test]
    public void A_burn_pass_with_the_hub_down_leaves_the_keeper_offline_and_says_why()
    {
        var down = MeshBurn.For(new OrchestratorSettings { MeshStoreAccess = MeshHubOptions.Hub }, Omni)!;
        var keeper = new MeshBurn.Keeper(_ => down);
        keeper.Pass(down, [Burn("omni", "a@x.com")], 120);
        Assert.That(keeper.Down, Does.Contain("no hub named"));
    }

    [Test]
    public void For_on_a_spoke_with_no_hub_named_says_unavailable_and_never_tries_sql()
    {
        var settings = new OrchestratorSettings { MeshStoreAccess = MeshHubOptions.Hub };
        Assert.That(Assert.Throws<MeshStoreException>(() => MeshAccounts.For(settings, Omni)!.Read())!.Reason, Is.EqualTo(MeshStoreException.Unavailable));
        Assert.That(Assert.Throws<MeshStoreException>(() => MeshBuilds.For(settings, Omni)!.List())!.Reason, Is.EqualTo(MeshStoreException.Unavailable));
    }
}
