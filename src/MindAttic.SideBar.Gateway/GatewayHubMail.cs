using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Sessions;

namespace MindAttic.SideBar.Gateway;

/// <summary>
/// The hub's <c>store.mail.*</c> (M.ORCH-T5711, docs/contracts/HUB_STORE.md), over the store opened as the caller: it sends only as
/// itself, sees only mail it sent or is sent, and marks only mail it is sent. All of it is for the owner's own nodes: a kept node, or one
/// the roster can't say, is refused before any SQL, since a message names an agent, a session or a folder and nothing ties those to a
/// keeper's org. One message goes to one machine, which the roster must name as the owner's own, so none is stored that no one may take.
/// </summary>
internal static class GatewayHubMail
{
    // mesh_mail's columns.
    private const int MachineMax = 128, AgentMax = 64, SessionMax = 128, FolderMax = 260, SenderMax = 256, UnitMax = 64;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static IReadOnlyDictionary<string, HubStoreOp> Ops(Func<string, IMeshStore> store, Func<RosterBody?>? roster, MeshHubOptions options)
    {
        IMeshStore For(string machine)
        {
            if (GatewayHubTicketScope.Keepers(roster?.Invoke(), machine) is not { } keepers)
                throw new MeshStoreException(MeshStoreException.Unavailable, "the hub can't tell whether this node is the owner's own");
            return keepers.Count == 0 ? store(machine) : throw GatewayHubStore.Refused("a kept node sends and takes no mail between machines");
        }

        return new Dictionary<string, HubStoreOp>
        {
            [HubMeshStore.MailSend] = new(true, async (machine, args) =>
            {
                var mail = For(machine);
                var draft = Draft(args);
                if (GatewayHubTicketScope.Keepers(roster?.Invoke(), draft.ToMachine) is not { } keepers)
                    throw GatewayHubStore.Refused("to: the mesh's roster names no such machine");
                if (keepers.Count > 0) throw GatewayHubStore.Refused("to: that machine is a member's own, which takes no mail between machines");
                var id = Guid.Parse(GatewayHubStore.Text(args, "requestId", 64)!);
                await mail.MailSendAsync(id.ToString(), draft).ConfigureAwait(false);
                return (new JsonObject { ["id"] = id.ToString() }, 1);
            }) { SameParams = true },
            [HubMeshStore.MailUndelivered] = new(false, async (machine, args) =>
            {
                var mail = For(machine);
                if (args["max"] is not JsonValue v || !v.TryGetValue<int>(out var max) || max < 1) throw GatewayHubStore.Refused("max isn't a number of messages");
                var page = await mail.MailUndeliveredAsync(Math.Min(max, options.MaxBatchRows), From(args)).ConfigureAwait(false);
                // One answer holds half the request cap, and one message at least, so the relay always moves on.
                var (messages, room) = (new JsonArray(), options.MaxRequestKb * 1024 / 2);
                foreach (var message in page.Messages)
                {
                    var bytes = JsonSerializer.SerializeToUtf8Bytes(message, Json);
                    if (messages.Count > 0 && bytes.Length > room) break;
                    room -= bytes.Length;
                    messages.Add(JsonNode.Parse(bytes));
                }
                var count = messages.Count;
                return (new JsonObject { ["messages"] = messages, ["more"] = page.More || count < page.Messages.Count }, count);
            }),
            [HubMeshStore.MailFind] = new(false, async (machine, args) =>
            {
                var found = await For(machine).MailFindAsync(Message(args)).ConfigureAwait(false);
                // Another two machines' message reads as one that doesn't exist.
                if (found is not null && !Same(found.FromMachine, machine) && !Same(found.ToMachine, machine)) found = null;
                return (new JsonObject { ["message"] = JsonSerializer.SerializeToNode(found, Json) }, found is null ? 0 : 1);
            }),
            [HubMeshStore.MailDelivered] = new(true, async (machine, args) =>
                Ok(await For(machine).MailDeliveredAsync(GatewayHubStore.Text(args, "requestId", 64)!, Message(args), Required(args, "to", SenderMax)).ConfigureAwait(false))) { SameParams = true },
            [HubMeshStore.MailRead] = new(true, async (machine, args) =>
                Ok(await For(machine).MailReadAsync(GatewayHubStore.Text(args, "requestId", 64)!, Message(args)).ConfigureAwait(false))) { SameParams = true },
        };
    }

    private static MeshMail.Draft Draft(JsonObject args)
    {
        var (to, agent, session, folder) = (Required(args, "to", MachineMax), GatewayHubStore.Text(args, "toAgent", AgentMax),
            GatewayHubStore.Text(args, "toSession", SessionMax), GatewayHubStore.Text(args, "toFolder", FolderMax));
        var (from, fromSession, unit) = (Required(args, "fromAgent", SenderMax), GatewayHubStore.Text(args, "fromSession", SessionMax), GatewayHubStore.Text(args, "unit", UnitMax));
        var body = Required(args, "body", Mailbox.MaxBody);
        try { return MeshMail.Draft.Checked(to, agent, session, folder, from, fromSession, body, unit); }
        catch (ArgumentException e) { throw GatewayHubStore.Refused(e.Message); }
    }

    private static MeshMail.After? From(JsonObject args)
    {
        if (args["after"] is not { } given) return null;
        try
        {
            if (given.Deserialize<MeshMail.After>(Json) is { } after && after.Id != Guid.Empty)
                return after.CreatedUtc.Kind == DateTimeKind.Local ? after with { CreatedUtc = after.CreatedUtc.ToUniversalTime() } : after;
        }
        catch (JsonException) { }
        throw GatewayHubStore.Refused("after isn't a message's time and id");
    }

    private static Guid Message(JsonObject args) =>
        Guid.TryParse(GatewayHubStore.Text(args, "id", 64), out var id) ? id : throw GatewayHubStore.Refused("id isn't a GUID");

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static (JsonNode? Result, int Rows) Ok(bool ok) => (new JsonObject { ["ok"] = ok }, ok ? 1 : 0);

    private static string Required(JsonObject args, string name, int max) =>
        GatewayHubStore.Text(args, name, max) is { } text && !string.IsNullOrWhiteSpace(text) ? text : throw GatewayHubStore.Refused($"{name} is missing");
}
