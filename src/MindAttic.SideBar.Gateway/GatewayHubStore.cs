using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.Tickets.Data;

namespace MindAttic.SideBar.Gateway;

/// <summary>One <c>store.*</c> operation: <paramref name="Run"/> takes the caller's roster machine and the params, and answers the result
/// with how many rows it read or wrote. <paramref name="Write"/> takes a request id, is audited and may name no other machine, at the top or in a row of any list.</summary>
internal sealed record HubStoreOp(bool Write, Func<string, JsonObject, Task<(JsonNode? Result, int Rows)>> Run)
{
    /// <summary>Whether a write's answer is also kept in <c>mesh_hub_requests</c>, so its retry gets it after a Gateway restart
    /// (M.ORCH-T5597): for an operation that would do its work twice.</summary>
    public bool Durable { get; init; }

    /// <summary>A <see cref="Durable"/> write that keeps its own answer in its own transaction (M.ORCH-T5712), under the node and
    /// operation it is given; run in place of <see cref="Run"/>, with nothing kept after it.</summary>
    public Func<string, JsonObject, MeshHubAnswer, Task<(JsonNode? Result, int Rows)>>? RunAndKeep { get; init; }

    /// <summary>Whether a write's <c>machine</c> is what it asks about and may be another node's: spending a join nonce
    /// (M.ORCH-T5606), which the owner trigger holds to clearing it, and setting a pin (M.ORCH-T5712), where it says who works the target.</summary>
    public bool NamesAnother { get; init; }

    /// <summary>Whether a repeated request id must come with the params it came with first, or is refused with
    /// <see cref="MeshStoreException.Conflict"/> (M.ORCH-T5711): for mail, where the first one's answer would say another message was stored or marked.</summary>
    public bool SameParams { get; init; }
}

/// <summary>
/// The shared mesh data, served by the hub's gateway to the other nodes on their links' rpc channels (M.ORCH-T5166,
/// docs/contracts/HUB_STORE.md). The caller is the NodeId its link authenticated and the machine <paramref name="roster"/> names for it,
/// never anything the params say; a node the roster doesn't name or refuses (revoked, or a rotated key past its grace) is refused, as is
/// every call when <c>MeshHubMachine</c> isn't this node (<paramref name="self"/>). Params over the caps are refused before any SQL. A
/// write's request id is remembered for <c>MeshHubRequestKeepMinutes</c>, in memory: a repeat gets the first one's answer, or joins it
/// while it runs. A <see cref="HubStoreOp.Durable"/> one's answer is kept in <paramref name="requests"/> too, the hub's own table unless
/// given, and looked up there first. Each write leaves one line in <paramref name="log"/>, its op, caller, request id, rows and status, never a value.
/// </summary>
internal sealed class GatewayHubStore(Func<RosterBody?> roster, string self, MeshHubOptions options, IReadOnlyDictionary<string, HubStoreOp> ops,
    Action<string>? log = null, Func<DateTimeOffset>? clock = null, IMeshHubRequests? requests = null)
{
    private sealed record Remembered(string NodeId, string Op, DateTimeOffset At, Lazy<Task<(JsonNode? Result, int Rows)>> Answer)
    {
        /// <summary>The params' hash, for a <see cref="HubStoreOp.SameParams"/> operation; never the params themselves.</summary>
        public string? Params { get; init; }
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly ConcurrentDictionary<Guid, Remembered> recent = new();
    private readonly Func<DateTimeOffset> now = clock ?? (() => DateTimeOffset.UtcNow);

    /// <summary>The rpc methods, for <see cref="GatewayPeerRpc.Register"/>.</summary>
    public IReadOnlyDictionary<string, Func<string, JsonNode?, CancellationToken, Task<JsonNode?>>> Methods =>
        ops.Keys.ToDictionary(m => m, m => (Func<string, JsonNode?, CancellationToken, Task<JsonNode?>>)((nodeId, args, cancel) => CallAsync(m, nodeId, args, cancel)));

    /// <summary>The operations over the hub's own SQL Server, each run as its caller (<see cref="MeshConfig.Caller"/>).
    /// The ticket operations tell a kept node by <paramref name="roster"/> and its repos by <paramref name="orgs"/>, and refuse every call without them;
    /// the organization write and mail refuse a kept node by <paramref name="roster"/> too, and the pins and repo pushes show it its org's repos' alone.</summary>
    public static IReadOnlyDictionary<string, HubStoreOp> Sql(MeshHubOptions options, Func<OrchestratorSettings?>? settings = null,
        Func<RosterBody?>? roster = null, Func<OrgDirectory>? orgs = null)
    {
        SqlMeshStore For(string machine) => new(HubConfig(options) with { Machine = machine, Caller = "mesh_" + machine });
        // The lease and the grace are the hub's own settings, so nothing is granted while they can't be read.
        SqlMeshStore Judged(string machine) => new(For(machine).Config)
        {
            ClaimSettings = settings?.Invoke() ?? throw new MeshStoreException(MeshStoreException.Unavailable, "the hub's settings can't be read"),
        };

        return new Dictionary<string, HubStoreOp>(GatewayHubUi.Ops(For, options).Concat(GatewayHubOrg.Ops(For, options))
            .Concat(GatewayHubOrg.WriteOps(roster, (machine, verb, row) => MeshOrgWrites.Run(For(machine).Config, verb, row, DateTime.UtcNow))).Concat(GatewayHubDatabases.Ops(For)).Concat(GatewayHubNodeRows.Ops(For)).Concat(GatewayHubClaims.Ops(Judged))
            .Concat(GatewayHubMembers.Ops(machine => For(machine), Judged)).Concat(GatewayHubMail.Ops(For, roster, options))
            .Concat(GatewayHubPins.Ops((machine, asked) =>
            {
                var judged = Judged(machine);
                return new SqlMeshStore(judged.Config) { ClaimSettings = judged.ClaimSettings, Asked = asked };
            }, roster, GatewayHubPins.ByRoster(roster, orgs, settings, () => TicketsDb.OpenIfMigrated(TicketsRunner.WorkspaceRoot)), options))
            .Concat(GatewayHubPushes.Ops(For, machine => GatewayHubTicketScope.Kept(roster, orgs, settings, machine), options))
            .Concat(GatewayHubTickets.Ops(() => TicketsDb.OpenIfMigrated(TicketsRunner.WorkspaceRoot), options,
                GatewayHubTicketScope.ByRoster(roster, orgs, settings))))
        {
            [HubMeshStore.MembersRead] = new(false, async (machine, args) =>
            {
                var members = await For(machine).MembersAsync(Text(args, "machine", 128)).ConfigureAwait(false);
                return (JsonSerializer.SerializeToNode(members, Json), members.Count);
            }),
            [HubMeshStore.Heartbeat] = new(true, async (machine, args) =>
            {
                if (args["protocol"] is not JsonValue p || !p.TryGetValue<int>(out var protocol)) throw Refused("protocol isn't a number");
                var beat = new MeshBeat(Text(args, "version", 64), protocol, Text(args, "displayName", 128), Text(args, "runtimeId", 32));
                await For(machine).HeartbeatAsync(beat).ConfigureAwait(false);
                return (new JsonObject(), 1);
            }),
            [GatewayHubActivity.Append] = GatewayHubActivity.Op((machine, rows) => GatewayHubActivity.WriteAsync(machine, rows, options.CallTimeoutSeconds)),
        };
    }

    /// <summary>The mesh database on the hub's own SQL Server, as its administrator.</summary>
    private static MeshConfig HubConfig(MeshHubOptions options)
    {
        var config = MeshConfig.Load();
        if (config is not { IsOnThisMachine: true })
            throw new MeshStoreException(MeshStoreException.Unavailable, "the hub's mesh database isn't on its own SQL Server");
        var local = new SqlConnectionStringBuilder(config.LocalAdminConnection(options.CallTimeoutSeconds)) { CommandTimeout = options.CallTimeoutSeconds };
        return new(local.ConnectionString, config.Machine);
    }

    /// <summary>One call of <paramref name="method"/> from the node whose link proved <paramref name="nodeId"/>. Every refusal and
    /// failure is a <see cref="MeshStoreException"/>, which the rpc answers as its <c>error.data.code</c>.</summary>
    public async Task<JsonNode?> CallAsync(string method, string nodeId, JsonNode? given, CancellationToken cancel)
    {
        var op = ops[method];
        var body = roster();
        if (body?.Member(self) is not { } here || !options.IsHub(here.Machine)) throw Refused("this node isn't the mesh's hub");
        string? machine = null;
        Guid? id = null;
        var (rows, status) = (0, "ok");
        try
        {
            if (body.Refuses(nodeId, now()) || body.Member(nodeId) is not { } member) throw Refused("the hub's roster doesn't take this node");
            machine = member.Machine;
            var args = given as JsonObject ?? (given is null ? new JsonObject() : throw Refused("the params aren't an object"));
            CheckCaps(method, args);
            if (!op.Write) return (await RunAsync(op, machine, args).WaitAsync(cancel).ConfigureAwait(false)).Result;

            if (!Guid.TryParse(Text(args, "requestId", 64), out var request)) throw Refused("requestId isn't a GUID");
            id = request;
            if (!op.NamesAnother && Text(args, "machine", 128) is { } named && !string.Equals(named, machine, StringComparison.OrdinalIgnoreCase))
                throw Refused("a node writes only its own rows");
            CheckRows(args, machine);
            Prune();
            if (op.Durable && !recent.ContainsKey(request)
                && await GuardAsync(() => Kept().FindAsync(request)).WaitAsync(cancel).ConfigureAwait(false) is { } earlier)
            {
                if (earlier.NodeId != nodeId || earlier.Op != method) throw UsedElsewhere();
                status = "replayed";
                return earlier.Answer is null ? null : JsonNode.Parse(earlier.Answer);
            }
            var mine = new Remembered(nodeId, method, now(), new(() => op.Durable ? RunAndKeepAsync(op, machine, args, request, nodeId, method) : RunAsync(op, machine, args)))
            {
                Params = op.SameParams ? Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(args))) : null,
            };
            var kept = recent.GetOrAdd(request, mine);
            if (!ReferenceEquals(kept, mine))
            {
                if (kept.NodeId != nodeId || kept.Op != method || kept.Params != mine.Params) throw UsedElsewhere();
                status = "replayed";
            }
            try
            {
                // The write goes on when the caller's channel drops, so its retry finds the answer.
                var answer = await kept.Answer.Value.WaitAsync(cancel).ConfigureAwait(false);
                rows = ReferenceEquals(kept, mine) ? answer.Rows : 0;
                return answer.Result?.DeepClone();
            }
            catch (Exception) when (kept.Answer.Value is { IsCompleted: true, IsCompletedSuccessfully: false })
            {
                // One that failed is done again by its retry.
                recent.TryRemove(new KeyValuePair<Guid, Remembered>(request, kept));
                throw;
            }
        }
        catch (Exception e)
        {
            status = e is MeshStoreException store ? store.Reason : e is OperationCanceledException ? "caller gone" : "failed";
            throw;
        }
        finally
        {
            if (op.Write) log?.Invoke($"hub store write: {method} by {machine ?? "?"} ({nodeId}), request {id?.ToString() ?? "-"}, {rows} rows, {status}");
        }
    }

    private void CheckCaps(string method, JsonObject args)
    {
        if (JsonSerializer.SerializeToUtf8Bytes(args).Length > options.MaxRequestKb * 1024)
            throw new MeshStoreException(MeshStoreException.TooLarge, $"{method}'s params pass the hub's MeshHubMaxRequestKb ({options.MaxRequestKb} KB)");
        if (args.Any(a => a.Value is JsonArray rows && rows.Count > options.MaxBatchRows))
            throw new MeshStoreException(MeshStoreException.TooLarge, $"{method}'s batch passes the hub's MeshHubMaxBatchRows ({options.MaxBatchRows})");
    }

    /// <summary>Refuses a write with a row that names another machine than <paramref name="machine"/>, its caller, whichever way the call came.</summary>
    private static void CheckRows(JsonObject args, string machine)
    {
        foreach (var rows in args.Select(a => a.Value).OfType<JsonArray>())
            for (var i = 0; i < rows.Count; i++)
                if (rows[i] is JsonObject row && Text(row, "machine", 128) is { Length: > 0 } named && !string.Equals(named, machine, StringComparison.OrdinalIgnoreCase))
                    throw Refused($"row {i}: a node writes only its own rows");
    }

    private void Prune()
    {
        var oldest = now() - TimeSpan.FromMinutes(options.RequestKeepMinutes);
        foreach (var r in recent)
            if (r.Value.At < oldest) recent.TryRemove(r);
    }

    /// <summary>Where durable answers are kept: the hub's own database, opened as itself and not as the caller.</summary>
    private IMeshHubRequests Kept() => requests ?? new MeshHubRequests(HubConfig(options), options.RequestKeepMinutes);

    /// <summary>Runs a durable write, then keeps its answer. One that ran but couldn't be kept still answers: it is done, and this
    /// Gateway remembers it.</summary>
    private async Task<(JsonNode? Result, int Rows)> RunAndKeepAsync(HubStoreOp op, string machine, JsonObject args, Guid request, string nodeId, string method)
    {
        if (op.RunAndKeep is { } own) return await GuardAsync(() => own(machine, args, new(nodeId, method, null))).ConfigureAwait(false);
        var answer = await RunAsync(op, machine, args).ConfigureAwait(false);
        try { await GuardAsync(async () => { await Kept().KeepAsync(request, new(nodeId, method, answer.Result?.ToJsonString())).ConfigureAwait(false); return true; }).ConfigureAwait(false); }
        catch (Exception e) { log?.Invoke($"hub store: the answer of request {request} wasn't kept past a restart: {(e as MeshStoreException)?.Reason ?? e.GetType().Name}"); }
        return answer;
    }

    private Task<(JsonNode? Result, int Rows)> RunAsync(HubStoreOp op, string machine, JsonObject args) => GuardAsync(() => op.Run(machine, args));

    /// <summary>Runs <paramref name="work"/> off the link's own loop, its SQL failures as the contract's codes: an owner trigger's refusal
    /// is <c>refused</c>, and a server that can't answer <c>unavailable</c>, its text kept to this machine's log.</summary>
    private Task<T> GuardAsync<T>(Func<Task<T>> work) => Task.Run(async () =>
    {
        try { return await work().ConfigureAwait(false); }
        catch (SqlException e) when (e.Number == MeshOwners.NotYours) { throw Refused("a node writes only its own rows"); }
        catch (MeshSchemaException e) { throw new MeshStoreException(MeshStoreException.Schema, e.Message); }
        catch (Exception e) when (e is SqlException or InvalidOperationException or TimeoutException)
        {
            log?.Invoke($"hub store: its SQL Server failed a call: {e.GetType().Name}{(e is SqlException s ? " " + s.Number : "")}");
            throw new MeshStoreException(MeshStoreException.Unavailable, "the hub's SQL Server can't answer");
        }
    });

    internal static string? Text(JsonObject args, string name, int max)
    {
        if (args[name] is not { } value) return null;
        if (value is not JsonValue v || !v.TryGetValue<string>(out var text)) throw Refused($"{name} isn't text");
        return text.Length <= max ? text : throw Refused($"{name} is over {max} characters");
    }

    private static MeshStoreException UsedElsewhere() => new(MeshStoreException.Conflict, "that request id was used for another call");

    internal static MeshStoreException Refused(string why) => new(MeshStoreException.Refused, why);
}
