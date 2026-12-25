using System.Text.Json.Nodes;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Scheduling;
using MindAttic.SideBar.Settings;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5649: the keeper, the claim paths and the <c>dump_commit</c> lease of a spoke, through a fake hub. The mesh config's
/// connection string names no server, so anything opening SQL fails.</summary>
public sealed class HubLeasesTests
{
    private const string Ticket = "TEST-T1";
    private static readonly MeshHubOptions Options = MeshHubOptions.Default with { Access = MeshHubOptions.Hub, HubMachine = "snowcrash" };

    private readonly List<string> calls = [];
    private Func<string, JsonNode?> answer = null!;
    private INodeClaims omni = null!;

    [SetUp]
    public void SetUp()
    {
        calls.Clear();
        answer = Up;
        omni = new HubClaims(new HubMeshStore((method, _, _) =>
        {
            calls.Add(method);
            return Task.FromResult(answer(method));
        }, Options), "omni", 10);
    }

    private static JsonNode? Up(string method) => method switch
    {
        HubMeshStore.Claim => new JsonObject { ["granted"] = true, ["generation"] = 7, ["holder"] = "omni" },
        HubMeshStore.ClaimsRead => new JsonObject { ["held"] = new JsonArray(new JsonObject { ["ticket"] = Ticket, ["cli"] = 42, ["session"] = "s1", ["generation"] = 7 }) },
        HubMeshStore.Renew or HubMeshStore.Release => new JsonObject { ["ok"] = true },
        _ => new JsonObject(),
    };

    private static Func<string, JsonNode?> Fails(string reason) => _ => throw new MeshStoreException(reason, "no");

    private static Assignment Local => new(Ticket, "Repo", "D:\\Repo", "Claude", DateTime.UtcNow, true) { Cli = 42, CliSession = "s1" };

    [Test]
    public void A_spoke_claims_through_the_hub_and_any_other_node_on_its_own_sql()
    {
        var config = new MeshConfig("Server=none;Database=none", "omni");
        var spoke = new OrchestratorSettings { MeshStoreAccess = "hub", MeshHubMachine = "snowcrash" };
        Assert.That(MeshLeases.For(spoke, config), Is.InstanceOf<HubClaims>());
        Assert.That(MeshLeases.For(spoke, config with { Machine = "snowcrash" }), Is.InstanceOf<MeshClaims>());
        Assert.That(MeshLeases.For(new OrchestratorSettings(), config), Is.InstanceOf<MeshClaims>());
    }

    [Test]
    public void An_unreachable_hub_refuses_new_claims_and_the_dump_lease()
    {
        Assert.That(MeshLeases.Claim(omni, Ticket, "Repo", 42, "s1", null), Is.Null);
        Assert.That(MeshLeases.TakeDumpCommit(omni, "DUMP_COMMIT:Repo", out _), Is.EqualTo(7));

        answer = Fails(MeshStoreException.Unavailable);
        Assert.That(MeshLeases.IsUnreachable(MeshLeases.Claim(omni, Ticket, "Repo", 42, "s1", null)!), Is.True);
        Assert.That(MeshLeases.TakeDumpCommit(omni, "DUMP_COMMIT:Repo", out var why), Is.Null);
        Assert.That(why, Does.Contain("unreachable"));
        Assert.DoesNotThrow(() => MeshLeases.ReleaseDumpCommit(omni, "DUMP_COMMIT:Repo", 7));
    }

    [TestCase(MeshStoreException.Refused, false)]
    [TestCase(MeshStoreException.Busy, true)]
    [TestCase(MeshStoreException.Schema, true)]
    public void A_hub_that_answers_no_claims_nothing_and_stops_the_asking_only_when_it_takes_none(string reason, bool stops)
    {
        answer = Fails(reason);
        var why = MeshLeases.Claim(omni, Ticket, "Repo", 42, "s1", null);
        Assert.That(why, Is.Not.Null.And.Not.Contains("unreachable"));
        Assert.That(MeshLeases.IsUnreachable(why!), Is.EqualTo(stops));
        Assert.That(MeshLeases.TakeDumpCommit(omni, "DUMP_COMMIT:Repo", out _), Is.Null);
    }

    [Test]
    public void The_keeper_marks_the_recovery_after_an_outage_once_its_claims_are_renewed()
    {
        var keeper = new MeshLeases.Keeper(nudge: (_, _) => true);
        answer = Fails(MeshStoreException.Unavailable);
        keeper.Pass(omni, [Local], "test");
        Assert.That(keeper.DownSinceUtc, Is.Not.Null);

        calls.Clear();
        answer = Up;
        keeper.Pass(omni, [Local], "test");
        Assert.That(calls, Is.EqualTo(new[] { HubMeshStore.ClaimsRead, HubMeshStore.Renew, HubMeshStore.Heartbeat, HubMeshStore.Recovered }));
        Assert.That(keeper.DownSinceUtc, Is.Null);
    }

    [TestCase(MeshStoreException.Refused)]
    [TestCase(MeshStoreException.Busy)]
    public void A_hub_that_answers_no_is_no_outage_to_the_keeper(string reason)
    {
        var keeper = new MeshLeases.Keeper(nudge: (_, _) => true);
        answer = Fails(reason);
        var lines = keeper.Pass(omni, [Local], "test");
        Assert.That(keeper.DownSinceUtc, Is.Null);
        Assert.That(lines, Has.Some.Matches<(bool Warn, string Line)>(l => l.Warn));
        answer = Up;
        keeper.Pass(omni, [Local], "test");
        Assert.That(calls, Does.Not.Contain(HubMeshStore.Recovered));
    }

    [Test]
    public void A_fenced_renewal_is_a_lost_lease_and_a_held_claim_is_released_at_its_generation()
    {
        Assert.That(HeldClaimRelease.ReleaseLease(omni, Local), Is.True);
        Assert.That(calls, Is.EqualTo(new[] { HubMeshStore.ClaimsRead, HubMeshStore.Release }));
        answer = Fails(MeshStoreException.Fenced);
        Assert.That(omni.Renew(Ticket, 7), Is.False);
    }
}
