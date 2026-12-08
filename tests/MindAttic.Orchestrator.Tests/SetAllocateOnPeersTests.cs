using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard.Sidebar;
using MindAttic.Orchestrator.Ui.Dashboard.Unattended;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>cmd.allocate.set reaches the other mesh machines' CLIs (M.ORCH-T4293): others and all go to every other member a
/// gateway is paired with here, sessions named only when they aren't this machine's, and what each machine changed is counted.
/// Over a fake gateway: nothing here sets /allocate anywhere.</summary>
[TestFixture]
public sealed class SetAllocateOnPeersTests
{
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private JsonStore Store(params string[] remotes)
    {
        var store = new JsonStore(Path.Combine(temps.New(), "store"));
        store.SaveSettings(new OrchestratorSettings
        {
            Gateway = new GatewaySettings { Remotes = [.. remotes.Select(r => new GatewayRemote { Name = r, Url = $"https://{r.ToLowerInvariant()}:7443" })] },
        });
        return store;
    }

    private static MeshDashboardRead Mesh(params string[] members) =>
        new("Here", [], members, [], [], new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase), [], 60, false, DateTime.UtcNow, 60, true, 30, [], "");

    private static UnattendedSlice Slice(params string[] sessions) =>
        UnattendedSlice.Empty with { Unplaced = [.. sessions.Select((s, i) => new UnattendedCli(s, i + 1, "Repo", null, false, [], true))] };

    private sealed class Fake(string machine, List<(string Machine, SetAllocateCommand Sent)> sent, int? changed) : UnattendedCommands.IAllocateGateway
    {
        public Task<(int? Changed, string Why)> SetAsync(SetAllocateCommand p, CancellationToken ct)
        {
            lock (sent) sent.Add((machine, p));
            return Task.FromResult((changed, changed is null ? "it answered 500" : ""));
        }

        public void Dispose() { }
    }

    [Test]
    public void Others_and_all_are_asked_of_the_peers_as_they_are()
    {
        var slice = Slice("A");
        var others = new SetAllocateCommand(["A"], SetAllocateCommand.Others, true);
        var all = new SetAllocateCommand(null, SetAllocateCommand.All);

        Assert.That(UnattendedCommands.ForPeers(slice, others), Is.SameAs(others));
        Assert.That(UnattendedCommands.ForPeers(slice, all), Is.SameAs(all));
    }

    [Test]
    public void Sessions_named_go_to_the_peers_only_when_they_are_not_this_machines()
    {
        var slice = Slice("A", "B");

        var elsewhere = UnattendedCommands.ForPeers(slice, new(["a", "Z"], On: true));

        Assert.That(UnattendedCommands.ForPeers(slice, new(["A", "b"])), Is.Null);
        Assert.That(elsewhere?.SessionIds, Is.EqualTo(new[] { "Z" }));
        Assert.That(elsewhere?.On, Is.True);
    }

    [Test]
    public async Task Every_other_member_paired_here_is_asked_and_what_they_changed_is_added()
    {
        var sent = new List<(string Machine, SetAllocateCommand Sent)>();
        var command = new SetAllocateCommand(null, SetAllocateCommand.All);

        var changed = await UnattendedCommands.OnPeersAsync(Store("Omni", "Laptop", "Hub"), Mesh("Here", "Omni", "Laptop", "Unpaired"), command, CancellationToken.None,
            r => new Fake(r.Name, sent, r.Name == "Omni" ? 2 : 1));

        Assert.That(changed, Is.EqualTo(3));
        Assert.That(sent.Select(s => s.Machine), Is.EquivalentTo(new[] { "Omni", "Laptop" }));
        Assert.That(sent.Select(s => s.Sent), Is.All.SameAs(command));
    }

    [Test]
    public async Task A_machine_that_does_not_take_it_counts_none()
    {
        var sent = new List<(string Machine, SetAllocateCommand Sent)>();

        var changed = await UnattendedCommands.OnPeersAsync(Store("Omni", "Laptop"), Mesh("Here", "Omni", "Laptop"), new(null, SetAllocateCommand.All), CancellationToken.None,
            r => new Fake(r.Name, sent, r.Name == "Omni" ? null : 4));

        Assert.That(changed, Is.EqualTo(4));
    }

    [Test]
    public async Task Nothing_is_sent_outside_a_mesh_or_with_nothing_for_the_peers()
    {
        var sent = new List<(string Machine, SetAllocateCommand Sent)>();
        UnattendedCommands.IAllocateGateway Gateway(GatewayRemote r) => new Fake(r.Name, sent, 1);

        var noMesh = await UnattendedCommands.OnPeersAsync(Store("Omni"), null, new(null, SetAllocateCommand.All), CancellationToken.None, Gateway);
        var nothing = await UnattendedCommands.OnPeersAsync(Store("Omni"), Mesh("Here", "Omni"), null, CancellationToken.None, Gateway);

        Assert.That((noMesh, nothing), Is.EqualTo((0, 0)));
        Assert.That(sent, Is.Empty);
    }
}
