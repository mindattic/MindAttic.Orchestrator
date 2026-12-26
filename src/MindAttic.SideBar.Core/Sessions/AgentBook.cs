using System.Data.Common;
using System.Globalization;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Setup;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Sessions;

/// <summary>
/// One <c>agents</c> row (M.ORCH-T1742, roadmap Phase 1): an agent by its stable id (<see cref="AgentIds"/>), the role it plays,
/// the login it runs on, its runtime, its state, its last heartbeat and the unit it's on now.
/// </summary>
public sealed record Agent
{
    /// <summary>Its stable id, <c>agt-</c> and 16 hex digits.</summary>
    public string Id { get; init; } = "";
    /// <summary>Its role, by name (a role file's <c>name</c>, e.g. <c>reviewer</c>).</summary>
    public string Role { get; init; } = "";
    /// <summary>The login it runs on, by account email.</summary>
    public string Owner { get; init; } = "";
    /// <summary>What runs it: <c>claude</c>, <c>codex</c>, ...</summary>
    public string Runtime { get; init; } = AgentBook.DefaultRuntime;
    /// <summary>One of <see cref="AgentBook.States"/>.</summary>
    public string State { get; init; } = AgentBook.Idle;
    /// <summary>When it last said it's alive; null: not yet.</summary>
    public DateTime? HeartbeatUtc { get; init; }
    /// <summary>The unit it's on now (a ticket id); null: none.</summary>
    public string? Unit { get; init; }
    /// <summary>When it was made.</summary>
    public DateTime CreatedUtc { get; init; }
    /// <summary>When its state last changed.</summary>
    public DateTime StateUtc { get; init; }

    /// <summary>Whether it's retired (<see cref="AgentBook.Terminated"/>): it takes no more work.</summary>
    public bool Terminated => State == AgentBook.Terminated;
}

/// <summary>
/// The <c>agents</c> table (M.ORCH-T1742): in a mesh the shared mesh database, so every node lists the same agents (M.ORCH-T3046),
/// read from the hub on a spoke (<see cref="OrchestratorDb.SharedSnapshot"/>, M.ORCH-T5667) and changed there
/// (<see cref="OrchestratorDb.HubWrite"/>, M.ORCH-T5652),
/// else <c>orchestrator.db</c> (SQL Server once configured, else the SQLite file), as <see cref="OrchestratorDb.OpenAgents"/> picks;
/// behind <c>orchestrator agents new|list|pause|resume|retire</c> (M.ORCH-T1744).
/// A retired agent's row is kept, state <see cref="Terminated"/>, so its id still names it. In the dump (M.ORCH-T3040): every node's dashboard
/// and CLI read the agents, and only <c>agents new|pause|resume|retire</c> writes them, so a change is history committed with the dump.
/// </summary>
public sealed class AgentBook(OrchestratorDb db)
{
    /// <summary>The orchestrator database table the agents are kept in.</summary>
    public const string Table = "agents";

    /// <summary>The states an agent is in.</summary>
    public const string Idle = "idle", Running = "running", Paused = "paused", Terminated = "terminated";

    /// <summary>Every state, in the order they're listed.</summary>
    public static readonly IReadOnlyList<string> States = [Running, Idle, Paused, Terminated];

    /// <summary>The runtime an agent gets when none is named.</summary>
    public const string DefaultRuntime = "claude";

    private const string Columns = "id, role, owner, runtime, state, heartbeat_utc, unit, created_utc, state_utc";

    /// <summary>
    /// Adds an <see cref="Idle"/> agent playing <paramref name="role"/> on <paramref name="owner"/>'s login under
    /// <paramref name="runtime"/>, by a new id (or <paramref name="id"/> when given: an id a started CLI already carries).
    /// Throws <see cref="ArgumentException"/> for a blank role or owner, a bad id, or an id already taken.
    /// </summary>
    public Agent New(string role, string owner, DateTime nowUtc, string? runtime = null, string? unit = null, string? id = null)
    {
        CheckNew(role, owner, id);
        Agent added = null!;
        return Write(new() { ["id"] = id, ["role"] = role, ["owner"] = owner, ["runtime"] = runtime, ["unit"] = unit }, (connection, tx) =>
        {
            added = NewRow(connection, tx, role, owner, nowUtc, runtime, unit, id);
            return true;
        }) ?? added;
    }

    /// <summary>Makes one change to the agents where <see cref="All"/> reads them: on a spoke whose hub shares them, <paramref
    /// name="row"/> is sent to it (<c>agent.set</c>) and the agent it saved is returned; else <paramref name="change"/> runs, in this
    /// machine's own store on a spoke whose hub doesn't, and null is returned.</summary>
    private Agent? Write(JsonObject row, Func<DbConnection, DbTransaction, bool> change)
    {
        var snapshot = db.SharedSnapshot();
        if (snapshot?.Agents is not null && db.HubWrite(MeshOrgWrites.AgentSet, row) is { } written)
        {
            StoreChanges.Note(db, StoreChanges.Agents);
            return Row(written.Row ?? throw MeshOrgSnapshot.Unreadable("id"));
        }
        var changed = false;
        bool Noted(DbConnection connection, DbTransaction tx) => changed = change(connection, tx);
        if (snapshot is null) db.WriteAgentsIf(Noted);
        else db.WriteDataIf(Noted);
        if (changed) StoreChanges.Note(db, StoreChanges.Agents);
        return null;
    }

    /// <summary>What <see cref="New"/> checks before it opens anything.</summary>
    internal static void CheckNew(string role, string owner, string? id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        if (id is not null && AgentIds.Normalize(id) is null) throw new ArgumentException($"\"{id}\" isn't an agent id.");
    }

    /// <summary><see cref="New"/>'s write in the caller's transaction, here or on the hub for a spoke (<see cref="MeshOrgWrites"/>,
    /// M.ORCH-T5651). Throws <see cref="ArgumentException"/> for an id already taken.</summary>
    internal static Agent NewRow(DbConnection connection, DbTransaction tx, string role, string owner, DateTime nowUtc, string? runtime, string? unit, string? id)
    {
        nowUtc = Utc(nowUtc);
        var chosen = AgentIds.Normalize(id);
        if (chosen is not null && Find(connection, tx, chosen) is not null) throw new ArgumentException($"{chosen} is already an agent.");
        if (chosen is null)
            do chosen = AgentIds.New();
            while (Find(connection, tx, chosen) is not null);
        var added = new Agent
        {
            Id = chosen,
            Role = role.Trim().ToLowerInvariant(),
            Owner = owner.Trim().ToLowerInvariant(),
            Runtime = string.IsNullOrWhiteSpace(runtime) ? DefaultRuntime : runtime.Trim().ToLowerInvariant(),
            State = Idle,
            Unit = string.IsNullOrWhiteSpace(unit) ? null : unit.Trim().ToUpperInvariant(),
            CreatedUtc = nowUtc,
            StateUtc = nowUtc,
        };
        Save(connection, tx, added);
        return added;
    }

    /// <summary>The agent <paramref name="id"/> (any case); null when there's none.</summary>
    public Agent? Find(string id)
    {
        var snapshot = db.SharedSnapshot();
        if (snapshot?.Agents is { } shared)
            return shared.Select(Row).FirstOrDefault(a => a.Id.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase));
        using var connection = snapshot is null ? db.OpenAgents() : db.OpenData();
        return Find(connection, null, id);
    }

    /// <summary>Every agent, retired ones last, each group newest first.</summary>
    public IReadOnlyList<Agent> All()
    {
        var snapshot = db.SharedSnapshot();
        if (snapshot?.Agents is { } shared) return Listed(shared.Select(Row));
        using var connection = snapshot is null ? db.OpenAgents() : db.OpenData();
        return Listed(Sql.Read(connection, null, $"SELECT {Columns} FROM {Table};", Row));
    }

    private static IReadOnlyList<Agent> Listed(IEnumerable<Agent> agents) =>
        [.. agents.OrderBy(a => a.Terminated ? 1 : 0).ThenByDescending(a => a.CreatedUtc).ThenBy(a => a.Id, StringComparer.Ordinal)];

    /// <summary>
    /// Moves agent <paramref name="id"/> to <paramref name="state"/>, when <see cref="Problem"/> allows it; the agent as saved and
    /// null for the problem, or null and why not.
    /// </summary>
    public (Agent? Agent, string? Problem) SetState(string id, string state, DateTime nowUtc)
    {
        Agent? saved = null;
        string? problem = null;
        try
        {
            saved = Write(new() { ["id"] = id.Trim(), ["state"] = state }, (connection, tx) =>
            {
                (saved, problem) = SetStateRow(connection, tx, id, state, nowUtc);
                return saved is not null;
            }) ?? saved;
        }
        catch (MeshStoreException e) when (e.Reason == MeshStoreException.Refused) { return (null, e.Message); }
        return (saved, problem);
    }

    /// <summary><see cref="SetState"/>'s check and write in the caller's transaction, here or on the hub for a spoke.</summary>
    internal static (Agent? Agent, string? Problem) SetStateRow(DbConnection connection, DbTransaction tx, string id, string state, DateTime nowUtc)
    {
        if (Find(connection, tx, id) is not { } agent) return (null, $"There's no agent {id.Trim()}.");
        if (Problem(agent.State, state) is { } why) return (null, $"{agent.Id} {why}.");
        var saved = agent with { State = state, StateUtc = Utc(nowUtc), Unit = state == Terminated ? null : agent.Unit };
        Save(connection, tx, saved);
        return (saved, null);
    }

    /// <summary>Why an agent in <paramref name="from"/> can't move to <paramref name="to"/>; null when it can. Paused only from
    /// idle or running, resumed (to idle) only from paused, retired from anything but retired.</summary>
    public static string? Problem(string from, string to) => to switch
    {
        Paused when from is Idle or Running => null,
        Paused => from == Paused ? "is already paused" : "is retired",
        Idle when from == Paused => null,
        Idle => from == Terminated ? "is retired" : "isn't paused",
        Terminated when from != Terminated => null,
        Terminated => "is already retired",
        _ => $"can't be set to {to}",
    };

    /// <summary>
    /// The roles an agent can play: the <c>roles</c> table's names and the role files under
    /// <c>&lt;workspace&gt;\MindAttic.Agency\shared\roles\*.md</c> (M.ORCH-T1931, its README left out), lowercased.
    /// Empty when neither can be read.
    /// </summary>
    public IReadOnlySet<string> Roles(string? workspaceRoot)
    {
        var roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var connection = db.OpenData();
            foreach (var name in Sql.Read(connection, null, "SELECT name FROM roles;", r => r.GetString(0))) roles.Add(name.Trim().ToLowerInvariant());
        }
        catch (DbException) { }
        if (!string.IsNullOrWhiteSpace(workspaceRoot))
            try
            {
                var folder = RolesFolder(workspaceRoot);
                if (Directory.Exists(folder))
                    foreach (var file in Directory.EnumerateFiles(folder, "*.md"))
                        if (Path.GetFileNameWithoutExtension(file) is var name && !name.Equals("README", StringComparison.OrdinalIgnoreCase))
                            roles.Add(name.ToLowerInvariant());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return roles;
    }

    /// <summary>Where the role files are in <paramref name="workspaceRoot"/> (<see cref="AgentStandard"/>).</summary>
    public static string RolesFolder(string workspaceRoot) => AgentStandard.PathOf(workspaceRoot, Path.Combine("shared", "roles"));

    private static Agent? Find(DbConnection connection, DbTransaction? tx, string id) =>
        Sql.Read(connection, tx, $"SELECT {Columns} FROM {Table} WHERE LOWER(id) = @id;", Row, ("@id", id.Trim().ToLowerInvariant())).FirstOrDefault();

    private static void Save(DbConnection connection, DbTransaction tx, Agent a) =>
        Sql.Upsert(connection, tx, Table, ["id"],
            ("id", a.Id), ("role", a.Role), ("owner", a.Owner), ("runtime", a.Runtime), ("state", a.State),
            ("heartbeat_utc", a.HeartbeatUtc is { } h ? Text(h) : null), ("unit", a.Unit),
            ("created_utc", Text(a.CreatedUtc)), ("state_utc", Text(a.StateUtc)));

    private static Agent Row(DbDataReader r) => new()
    {
        Id = r.GetString(0),
        Role = r.GetString(1),
        Owner = r.GetString(2),
        Runtime = r.GetString(3),
        State = r.GetString(4),
        HeartbeatUtc = Sql.OptionalText(r, 5) is { } h ? Parse(h) : null,
        Unit = Sql.OptionalText(r, 6),
        CreatedUtc = Parse(r.GetString(7)),
        StateUtc = Parse(r.GetString(8)),
    };

    /// <summary>The same agent from a row the hub answered (<see cref="OrchestratorDb.SharedSnapshot"/>, M.ORCH-T5667).</summary>
    private static Agent Row(JsonObject r) => new()
    {
        Id = MeshOrgSnapshot.Text(r, "id"),
        Role = MeshOrgSnapshot.Text(r, "role"),
        Owner = MeshOrgSnapshot.Text(r, "owner"),
        Runtime = MeshOrgSnapshot.Text(r, "runtime"),
        State = MeshOrgSnapshot.Text(r, "state"),
        HeartbeatUtc = MeshOrgSnapshot.OptionalText(r, "heartbeat_utc") is { } h ? Parse(h) : null,
        Unit = MeshOrgSnapshot.OptionalText(r, "unit"),
        CreatedUtc = Parse(MeshOrgSnapshot.Text(r, "created_utc")),
        StateUtc = Parse(MeshOrgSnapshot.Text(r, "state_utc")),
    };

    private static DateTime Utc(DateTime t) => t.Kind switch
    {
        DateTimeKind.Utc => t,
        DateTimeKind.Local => t.ToUniversalTime(),
        _ => DateTime.SpecifyKind(t, DateTimeKind.Utc),
    };

    private static string Text(DateTime t) => Utc(t).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    private static DateTime Parse(string text) =>
        DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
}
