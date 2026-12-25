using System.Text.Json;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// What a member's own machine lets out of itself (M.ORCH-T5006, docs/MESH_ARCHITECTURE.md section l): its CLIs working its keeper's
/// org's repos and its lent logins, nothing else. Everything this machine writes to the shared store or a peer link about a CLI or a
/// login asks this first. <see cref="Here"/> is null on the owner's own machines, which publish everything. What can't be worked out
/// (whose machine this is, the orgs, a repo nobody mapped to an org, a session not running here) is not let out.
/// </summary>
/// <param name="keeper">The member who keeps this machine; null when its certificate doesn't say, and then nothing is let out.</param>
/// <param name="orgs">The orgs and the repo-to-org map; null when they can't be read now.</param>
/// <param name="session">The CLI hosted here under a session id; null when none is.</param>
public sealed class KeptNode(string? keeper, Func<OrgRouting?> orgs, Func<string, TermSessionRecord?> session)
{
    private static readonly Lock gate = new();
    private static (DateTime Cert, DateTime Roster)? stamp;
    private static KeptNode? here;

    /// <summary>The member who keeps this machine; null when its certificate doesn't say.</summary>
    public string? Keeper => keeper;

    /// <summary>This machine's, or null when it is the owner's own (<see cref="NodeOwnership"/>). Worked out again when its certificate
    /// or roster changes; one that can't be read just then leaves the last answer, and with none yet lets nothing out.</summary>
    public static KeptNode? Here()
    {
        var now = (File.GetLastWriteTimeUtc(EnrolWire.NodeCertFile), File.GetLastWriteTimeUtc(RosterStore.DefaultFile));
        lock (gate)
        {
            if (stamp == now) return here;
            var ownership = NodeOwnership.Here();
            if (!ownership.Known) return stamp is null ? new(null, () => null, _ => null) : here;
            stamp = now;
            return here = ownership.OwnersOwn ? null : new(ownership.Keeper, new OrgRead().Get,
                id => TermSessions.Enumerate().FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase)));
        }
    }

    /// <summary>Whether <paramref name="login"/> is lent to the org. No login is until its keeper can lend one: the MemberLending
    /// switch (M.ORCH-T5005) is read here, and by <see cref="Lending"/> for what the sidebar says, and nowhere else.</summary>
    public bool Lent(string? login) => false;

    /// <summary>Whether <paramref name="machine"/>, a kept node, lends a login (M.ORCH-T5005, as <see cref="Lent"/>).</summary>
    public static bool Lending(string machine) => false;

    /// <summary>Whether <paramref name="repo"/> is mapped to the keeper's org. A repo no one mapped is the default org's to dispatch,
    /// but could as well be the keeper's own, so here it is nobody's.</summary>
    public bool Repo(string? repo)
    {
        if (string.IsNullOrWhiteSpace(keeper) || string.IsNullOrWhiteSpace(repo) || orgs() is not { } routing) return false;
        var mapped = routing.RepoOrgs.FirstOrDefault(kv => kv.Key.Equals(repo.Trim(), StringComparison.OrdinalIgnoreCase)).Value;
        return routing.Orgs.Find(mapped?.Trim()) is { } org && org.Id == routing.OrgOfLogin(keeper);
    }

    /// <summary>Whether the CLI hosted here under <paramref name="key"/> (a session id, or the mesh's <c>machine|id</c> or
    /// <c>machine/id</c>) runs in one of the org's repos, both by its folder and by what it was started for.</summary>
    public bool Session(string? key) =>
        key?.Split('|', '/')[^1] is { Length: > 0 } id && session(id) is { IsMenu: false } cli && Folder(cli.Cwd)
            && (string.IsNullOrWhiteSpace(cli.Repo) || Repo(cli.Repo));

    /// <summary>Whether <paramref name="chat"/> runs in one of the org's repos on a lent login: a chat's row can't leave its login out.</summary>
    public bool Chat(MeshChats.Chat chat) => Lent(chat.Login) && Folder(chat.Cwd);

    private bool Folder(string? path) => !string.IsNullOrWhiteSpace(path) && Repo(Path.GetFileName(Path.TrimEndingDirectorySeparator(path)));

    /// <summary>Whether the shared UI key <paramref name="key"/> (<see cref="MeshUiKeys"/>) may leave this machine with
    /// <paramref name="value"/> (JSON). A row about a CLI follows <see cref="Session"/> and one about a login <see cref="Lent"/>;
    /// a setting goes only as a number or a yes or no, since its text or list can name a login, a repo or a folder; notices, badges and
    /// groups are free text about anything, so they stay.</summary>
    public bool Shares(string key, string? value) => key.Split('/') switch
    {
        ["sidebar", "expand" or "login-order", var pair] => Lent(pair.Split('|')[^1]),
        ["sidebar", ..] => true,
        ["login", var login, _] => Lent(login),
        ["tab" or "queue" or "queueimg", var id, _] => Session(id),
        ["presence", var machine] => MeshPresence.Parse(machine, value) is { } seen
            && seen.Open.Concat(seen.Shown).Concat(seen.Focused is { } focused ? [focused] : []).All(Session),
        ["chats", var machine] => MeshChats.Parse(machine, value) is { } open && open.Chats.All(Chat),
        ["setting", _] => Plain(value),
        _ => false,
    };

    private static bool Plain(string? json)
    {
        if (json is null) return false;
        try
        {
            using var value = JsonDocument.Parse(json);
            return value.RootElement.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False;
        }
        catch (JsonException) { return false; }
    }

    /// <summary>The live store's orgs and repo map, read at most once in <c>MeshAgentPublishSeconds</c> (on a spoke each read asks the
    /// hub); null, for as long, when either can't be read.</summary>
    private sealed class OrgRead
    {
        private readonly Lock gate = new();
        private OrgRouting? held;
        private DateTime until = DateTime.MinValue;

        public OrgRouting? Get()
        {
            lock (gate)
            {
                if (DateTime.UtcNow < until) return held;
                var seconds = new OrchestratorSettings().MeshAgentPublishSeconds;
                held = null;
                try
                {
                    var store = new JsonStore();
                    if (store.TryLoadSettings(out var settings))
                    {
                        seconds = settings.MeshAgentPublishSeconds;
                        held = new(store.Db.LoadOrgs(), settings.RepoOrgs);
                    }
                }
                catch (Exception ex) when (ex is not OutOfMemoryException) { }
                until = DateTime.UtcNow.AddSeconds(Math.Max(1, seconds));
                return held;
            }
        }
    }
}
