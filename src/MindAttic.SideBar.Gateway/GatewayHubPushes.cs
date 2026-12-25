using System.Text;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Mesh;

namespace MindAttic.SideBar.Gateway;

/// <summary>
/// The hub's <c>store.pushes.*</c> (M.ORCH-T5713, docs/contracts/HUB_STORE.md), over the store opened as the caller. Any of the owner's
/// own nodes records a push, as its own row, and reads every branch's newest. A kept node records none, its org's repos' included: every
/// machine that finds a recorded push pulls that repo or marks its checkout stale, and only the newest of a branch is read, so a forged
/// one would hide the real ones. It reads the pushes of the repos mapped to its keeper's org, as though there were no others.
/// </summary>
internal static class GatewayHubPushes
{
    // mesh_repo_pushes' columns.
    private const int NameMax = 256, NodeMax = 128;

    /// <summary>The operations over <paramref name="store"/>. <paramref name="kept"/> gives the kept node a machine is, null for one of the
    /// owner's own, and throws when that can't be told.</summary>
    public static IReadOnlyDictionary<string, HubStoreOp> Ops(Func<string, IMeshStore> store, Func<string, KeptNode?> kept, MeshHubOptions options,
        Func<DateTime>? now = null) => new Dictionary<string, HubStoreOp>
    {
        [HubMeshStore.PushesRecord] = new(true, async (machine, args) =>
        {
            if (kept(machine) is not null) throw GatewayHubStore.Refused("a kept node records no pushes: the owner's machines pull on them");
            var ok = await store(machine).PushRecordAsync(GatewayHubStore.Text(args, "requestId", 64)!, Pushed(args, (now ?? (() => DateTime.UtcNow))())).ConfigureAwait(false);
            return (new JsonObject { ["ok"] = ok }, ok ? 1 : 0);
        }) { SameParams = true },
        [HubMeshStore.PushesLatest] = new(false, async (machine, args) =>
        {
            var after = After(args);
            var node = kept(machine);
            var all = await store(machine).PushesAsync().ConfigureAwait(false);
            if (node is not null) all = Seen(all, node);
            var (page, bytes, more) = (new JsonArray(), 0, false);
            foreach (var pushed in all.Where(e => after is null || string.CompareOrdinal(Key(e.Repo, e.Branch), after) > 0).OrderBy(e => Key(e.Repo, e.Branch), StringComparer.Ordinal))
            {
                var json = pushed.ToJson();
                bytes += Encoding.UTF8.GetByteCount(json) + 1;
                if (more = page.Count > 0 && (page.Count >= options.MaxBatchRows || bytes > options.MaxRequestKb * 1024 / 2)) break;
                page.Add(JsonNode.Parse(json));
            }
            return (new JsonObject { ["events"] = page, ["more"] = more }, page.Count);
        }),
    };

    /// <summary>The pushes <paramref name="node"/> may see. Orgs map a repo by its name alone, so one name recorded under two owners can't be
    /// told apart, and neither is shown.</summary>
    private static IReadOnlyList<RepoPushedEvent> Seen(IReadOnlyList<RepoPushedEvent> all, KeptNode node) =>
        [.. all.GroupBy(e => e.Repo.Split('/')[^1], StringComparer.OrdinalIgnoreCase)
            .Where(g => node.Repo(g.Key) && g.Select(e => e.Repo).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1).SelectMany(g => g)];

    /// <summary>The push to record. One dated in the future, by a caller whose clock is ahead, is taken as pushed now: it would hide the
    /// pushes after it.</summary>
    private static RepoPushedEvent Pushed(JsonObject args, DateTime now)
    {
        if (args["event"] is not JsonObject given || RepoPushedEvent.Parse(given.ToJsonString()) is not { } e) throw GatewayHubStore.Refused("event isn't a valid repo-pushed event");
        if (e.Repo.Length > NameMax || e.Branch.Length > NameMax || e.Source.Node?.Length > NodeMax || e.Source.Login?.Length > NameMax) throw GatewayHubStore.Refused("event has a name that's too long");
        if (e.PushedUtc < now - MeshRepoPushes.Window) throw GatewayHubStore.Refused($"event is over {MeshRepoPushes.Window.TotalDays:0} days old, and nothing reads it");
        return e.PushedUtc > now ? e with { PushedUtc = now } : e;
    }

    private static string? After(JsonObject args) => args["after"] is not { } given ? null
        : given is JsonObject o && GatewayHubStore.Text(o, "repo", NameMax) is { } repo && GatewayHubStore.Text(o, "branch", NameMax) is { } branch ? Key(repo, branch)
        : throw GatewayHubStore.Refused("after isn't a repo and branch");

    // Neither name holds a space.
    private static string Key(string repo, string branch) => repo + " " + branch;
}
