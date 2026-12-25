using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.Tickets.Data;

namespace MindAttic.SideBar.Gateway;

/// <summary>
/// The hub's <c>store.pins.*</c> (M.ORCH-T5712, docs/contracts/HUB_STORE.md), over the store opened as the caller. <c>mesh_pins</c> has no
/// owner trigger, so its rule is here. Any of the owner's own nodes sets, clears and reads any pin. A kept node sets and clears none: a
/// pin on a repo keeps every other machine and login off it, and clearing one lets them back, the owner's included. It reads the pins of
/// the repos mapped to its keeper's org, answered as though there were no others. Each write keeps its answer in its own transaction, so
/// a retry never undoes what someone else asked for since.
/// </summary>
internal static class GatewayHubPins
{
    // mesh_pins' columns.
    private const int TargetMax = 256, MachineMax = 128, LoginMax = 256;

    /// <summary>The operations: writes over <paramref name="store"/> with the node and operation asked for, whose answer it keeps, reads
    /// with none. <paramref name="seen"/> gives the pins a machine may see among all of them, null for the owner's own node.</summary>
    public static IReadOnlyDictionary<string, HubStoreOp> Ops(Func<string, MeshHubAnswer?, IMeshStore> store, Func<RosterBody?>? roster,
        Func<string, Func<IReadOnlyList<MeshPins.Pin>, IReadOnlyList<MeshPins.Pin>>?> seen, MeshHubOptions options)
    {
        HubStoreOp Write(Func<IMeshStore, string, JsonObject, Task<(JsonNode? Result, int Rows)>> run)
        {
            Task<(JsonNode? Result, int Rows)> Run(string machine, JsonObject args, MeshHubAnswer? asked)
            {
                if (Keepers(roster, machine).Count > 0)
                    throw GatewayHubStore.Refused("a kept node sets and clears no pins: they steer the owner's machines and logins too");
                return run(store(machine, asked), GatewayHubStore.Text(args, "requestId", 64)!, args);
            }

            return new(true, (machine, args) => Run(machine, args, null))
            {
                Durable = true, SameParams = true, NamesAnother = true, RunAndKeep = (machine, args, asked) => Run(machine, args, asked),
            };
        }

        return new Dictionary<string, HubStoreOp>
        {
            [HubMeshStore.PinsSet] = Write(async (pins, id, args) =>
            {
                var (target, machine, login) = (Target(args), GatewayHubStore.Text(args, "machine", MachineMax), GatewayHubStore.Text(args, "login", LoginMax));
                if (string.IsNullOrWhiteSpace(machine) && string.IsNullOrWhiteSpace(login)) throw GatewayHubStore.Refused("a pin names a machine, a login or both");
                if (args["hard"] is not JsonValue h || !h.TryGetValue<bool>(out var hard)) throw GatewayHubStore.Refused("hard isn't true or false");
                int? minutes = args["forMin"] is null ? null
                    : args["forMin"] is JsonValue f && f.TryGetValue<int>(out var given) && given > 0 ? given : throw GatewayHubStore.Refused("forMin isn't a number of minutes");
                return (MeshPins.AnswerOf(await pins.PinSetAsync(id, target, machine, login, hard, minutes).ConfigureAwait(false)), 1);
            }),
            [HubMeshStore.PinsClear] = Write(async (pins, id, args) =>
            {
                var cleared = await pins.PinClearAsync(id, Target(args)).ConfigureAwait(false);
                return (MeshPins.AnswerOf(cleared), cleared ? 1 : 0);
            }),
            [HubMeshStore.PinsRead] = new(false, async (machine, args) =>
            {
                var what = GatewayHubStore.Text(args, "what", 16);
                if (what is not (HubMeshStore.PinsAll or HubMeshStore.PinsPresent)) throw GatewayHubStore.Refused("what isn't all or present");
                var mine = seen(machine);
                var pins = store(machine, null);
                IReadOnlyList<MeshPins.Pin>? all = what == HubMeshStore.PinsAll || mine is not null ? await pins.PinsAsync().ConfigureAwait(false) : null;
                if (mine is not null) all = mine(all!);
                JsonObject answer;
                if (what == HubMeshStore.PinsAll) answer = new() { ["pins"] = new JsonArray([.. all!.Select(MeshPins.AnswerOf)]) };
                else
                {
                    var there = await pins.PinPresenceAsync().ConfigureAwait(false);
                    if (all is not null) there = MeshPins.Among(there, all);
                    answer = new() { ["machines"] = JsonSerializer.SerializeToNode(there.Machines), ["signedIn"] = JsonSerializer.SerializeToNode(there.SignedIn) };
                }
                // Refused, never cut short: a pin left out would read as work open to anyone.
                if (JsonSerializer.SerializeToUtf8Bytes(answer).Length > options.MaxRequestKb * 1024)
                    throw new MeshStoreException(MeshStoreException.TooLarge, $"the pins pass the hub's MeshHubMaxRequestKb ({options.MaxRequestKb} KB)");
                return (answer, all?.Count ?? 0);
            }),
        };
    }

    /// <summary>What each machine sees, for <see cref="Ops"/>: everything for one of the owner's own; for a kept node the pins of the repos
    /// someone mapped to its keeper's org, a ticket's by the repo <paramref name="tickets"/> has it in. When the roster, the orgs, the
    /// settings or the ticket store can't be read the call fails, whether or not there are pins it would have left out.</summary>
    public static Func<string, Func<IReadOnlyList<MeshPins.Pin>, IReadOnlyList<MeshPins.Pin>>?> ByRoster(Func<RosterBody?>? roster, Func<OrgDirectory>? orgs,
        Func<OrchestratorSettings?>? settings, Func<TicketsDb?> tickets) => machine =>
    {
        var keepers = Keepers(roster, machine);
        if (keepers.Count == 0) return null;
        if (keepers.Count > 1 || keepers[0].Length == 0) throw GatewayHubStore.Refused("the roster doesn't name this node's one keeper");
        if (settings?.Invoke() is not { } set || orgs is null) throw Unknown();
        return pins =>
        {
            try
            {
                var routing = new OrgRouting(orgs(), set.RepoOrgs);
                // A login no org names would count as the default org's, and that org's repos are the owner's.
                if (!routing.Orgs.Members.Any(m => m.IsClaude && m.Login == keepers[0])) throw GatewayHubStore.Refused("this node's keeper isn't in an org");
                var node = new KeptNode(keepers[0], () => routing, _ => null);
                using var db = tickets() ?? throw Unknown();
                return [.. pins.Where(p => node.Repo(p.Kind == MeshPins.RepoKind ? p.Target : db.Ticket(p.Target)?.Repo))];
            }
            catch (Exception e) when (e is DbException or InvalidOperationException or UnauthorizedAccessException or IOException and not MeshStoreException) { throw Unknown(); }
        };
    };

    /// <summary>Who keeps <paramref name="machine"/>, none for the owner's own; the call fails when the roster can't say.</summary>
    private static IReadOnlyList<string> Keepers(Func<RosterBody?>? roster, string machine) =>
        GatewayHubTicketScope.Keepers(roster?.Invoke(), machine) ?? throw new MeshStoreException(MeshStoreException.Unavailable, "the hub can't tell whether this node is the owner's own");

    private static MeshStoreException Unknown() => new(MeshStoreException.Unavailable, "the hub can't tell which pins this node may see");

    private static string Target(JsonObject args) =>
        GatewayHubStore.Text(args, "target", TargetMax) is { } target && !string.IsNullOrWhiteSpace(target) ? target : throw GatewayHubStore.Refused("target is missing");
}
