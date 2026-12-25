using System.Data.Common;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// The hub's side of <c>store.org.write</c> (M.ORCH-T5651, docs/contracts/HUB_STORE.md): one change to the shared organization tables
/// for another node, by the checks and SQL <see cref="MemberRoster"/>, <see cref="OrgStore"/> and <see cref="AgentBook"/> use for this
/// machine's own, in one transaction under <see cref="MeshOrgTables.Lock"/>. It never seeds the tables. What can't be done is a
/// <see cref="MeshStoreException"/>.
/// </summary>
public static class MeshOrgWrites
{
    public const string MemberAdd = "member.add", MemberSet = "member.set", MemberRemove = "member.remove", OrgSet = "org.set", OrgRemove = "org.remove",
        OrgMemberSet = "orgMember.set", OrgMemberRemove = "orgMember.remove", AgentSet = "agent.set";

    /// <summary>Whether a write changed anything, and the row as the table has it after; null once removed.</summary>
    public sealed record Written(bool Changed, JsonObject? Row);

    /// <summary>Runs <paramref name="verb"/> on <paramref name="row"/> in <paramref name="config"/>'s database as its
    /// <see cref="MeshConfig.Caller"/>. A verb or row that can't be read is refused before any SQL.</summary>
    public static Written Run(MeshConfig config, string verb, JsonObject row, DateTime nowUtc)
    {
        try
        {
            var change = Change(verb, row, nowUtc);
            using var connection = new SqlConnection(config.ConnectionString);
            connection.Open();
            // Not MeshOrgTables.Open: that would copy this machine's own rows in under the caller's name.
            MeshSchema.Ensure(connection, config.ConnectionString);
            if (verb == AgentSet && MeshSchema.Read(connection).Version < MeshOrgTables.AgentsVersion)
                throw new MeshStoreException(MeshStoreException.Schema, "the shared database has no agents table yet: each machine keeps its own");
            if (verb == MemberSet && Flag(row, "seat") is false && !MemberRoster.HasSeat(connection, null))
                throw new MeshStoreException(MeshStoreException.Schema, $"the shared database is behind this build (no members.seat): {MeshSchema.UpdateNotice}");
            config.StampCaller(connection);
            using var tx = connection.BeginTransaction();
            try { MeshOrgTables.Lock(connection, tx); }
            catch (IOException e) { throw new MeshStoreException(MeshStoreException.Busy, e.Message, OrchestratorDb.BusyTimeoutMs); }
            var written = change(connection, tx);
            tx.Commit();
            return written;
        }
        // How the stores' own checks say what's wrong with a value.
        catch (ArgumentException e) { throw Refused(e.Message); }
    }

    /// <summary>What <paramref name="verb"/> does, its row's columns read and checked.</summary>
    private static Func<DbConnection, DbTransaction, Written> Change(string verb, JsonObject row, DateTime nowUtc)
    {
        switch (verb)
        {
            case MemberAdd:
            {
                Only(row, "email", "name", "alias", "role", "tier", "status");
                var member = MemberRoster.Check(Required(row, "email", 320), Text(row, "name", 256), Required(row, "role", 64), Required(row, "tier", 64),
                    Text(row, "status", 64) ?? MemberRoster.Statuses[0], Text(row, "alias", 256)) with { JoinedUtc = nowUtc, UpdatedUtc = nowUtc };
                return (connection, tx) => MemberRoster.AddRow(connection, tx, member) is { } problem ? throw Refused(problem)
                    : new(true, Saved(connection, tx, "members", ("email", member.Email)));
            }
            case MemberSet:
            {
                Only(row, "email", "name", "alias", "role", "tier", "status", "seat", "unique");
                var key = MemberRoster.Key(Required(row, "email", 320));
                var (name, alias, role, tier, status) = (Text(row, "name", 256), Text(row, "alias", 256), Text(row, "role", 64), Text(row, "tier", 64), Text(row, "status", 64));
                var (seat, unique) = (Flag(row, "seat"), Flag(row, "unique") ?? false);
                return (connection, tx) =>
                {
                    var (_, changed, problem) = MemberRoster.SetRow(connection, tx, key, name, role, tier, status, nowUtc, unique, alias, seat);
                    return problem is not null ? throw Refused(problem) : new(changed, Saved(connection, tx, "members", ("email", key)));
                };
            }
            case MemberRemove:
            {
                Only(row, "email");
                var key = MemberRoster.Key(Required(row, "email", 320));
                return (connection, tx) => new(MemberRoster.RemoveRow(connection, tx, key), null);
            }
            case OrgSet:
            {
                Only(row, "id", "name", "position");
                var org = new Organization(Required(row, "id", 450), Required(row, "name", 256),
                    row["position"] is JsonValue p && p.TryGetValue<int>(out var position) ? position : throw Refused("position isn't a number"));
                OrgStore.CheckOrg(org);
                return (connection, tx) =>
                {
                    OrgStore.SaveOrgRow(connection, tx, org);
                    return new(true, Saved(connection, tx, "organizations", ("id", org.Id)));
                };
            }
            case OrgRemove:
            {
                Only(row, "id");
                var id = Required(row, "id", 450);
                OrgStore.CheckRemovable(id);
                return (connection, tx) => new(OrgStore.RemoveOrgRow(connection, tx, id), null);
            }
            case OrgMemberSet:
            {
                Only(row, "orgId", "person", "login", "provider");
                var member = OrgStore.CheckMember(new OrgMember(Required(row, "orgId", 450), Required(row, "person", 256), Login(row), Text(row, "provider", 64) ?? Providers.Claude));
                return (connection, tx) =>
                {
                    OrgStore.SetMemberRow(connection, tx, member);
                    return new(true, Saved(connection, tx, "org_members", ("provider", member.Provider), ("login", member.Login)));
                };
            }
            case OrgMemberRemove:
            {
                Only(row, "provider", "login");
                var provider = OrgMember.NormalizeProvider(Text(row, "provider", 64));
                var login = OrgMember.NormalizeLogin(provider, Login(row));
                return (connection, tx) => new(OrgStore.RemoveMemberRow(connection, tx, provider, login), null);
            }
            case AgentSet when row["state"] is not null:
            {
                Only(row, "id", "state");
                var (id, state) = (Required(row, "id", 64), Required(row, "state", 16));
                return (connection, tx) =>
                {
                    var (agent, problem) = AgentBook.SetStateRow(connection, tx, id, state, nowUtc);
                    return agent is null ? throw Refused(problem!) : new(true, Saved(connection, tx, AgentBook.Table, ("id", agent.Id)));
                };
            }
            case AgentSet:
            {
                Only(row, "id", "role", "owner", "runtime", "unit", "state");
                var (role, owner, id) = (Required(row, "role", 128), Required(row, "owner", 256), Text(row, "id", 64));
                var (runtime, unit) = (Text(row, "runtime", 32), Text(row, "unit", 128));
                AgentBook.CheckNew(role, owner, id);
                return (connection, tx) => new(true, Saved(connection, tx, AgentBook.Table, ("id", AgentBook.NewRow(connection, tx, role, owner, nowUtc, runtime, unit, id).Id)));
            }
            default: throw Refused("no such verb");
        }
    }

    /// <summary>The row <paramref name="keys"/> name, as <c>store.org.snapshot</c> gives it.</summary>
    private static JsonObject? Saved(DbConnection connection, DbTransaction tx, string table, params (string Column, string Value)[] keys) =>
        Sql.Read(connection, tx, $"SELECT {OrchestratorDb.Columns(table)} FROM {table} WHERE {string.Join(" AND ", keys.Select(k => $"{k.Column} = @{k.Column}"))};",
            MeshOrgSnapshot.Row, [.. keys.Select(k => ("@" + k.Column, (object?)k.Value))]).FirstOrDefault();

    private static void Only(JsonObject row, params string[] columns)
    {
        if (row.Select(c => c.Key).FirstOrDefault(c => !columns.Contains(c)) is not null) throw Refused($"row takes only {string.Join(", ", columns)}");
    }

    private static string? Text(JsonObject row, string column, int max)
    {
        if (row[column] is not { } value) return null;
        if (value is not JsonValue v || !v.TryGetValue<string>(out var text)) throw Refused($"{column} isn't text");
        return text.Length <= max ? text : throw Refused($"{column} is over {max} characters");
    }

    private static string Required(JsonObject row, string column, int max) =>
        Text(row, column, max) is { } text && !string.IsNullOrWhiteSpace(text) ? text : throw Refused($"no {column}");

    /// <summary>The login, which is "" for the global one but never left out.</summary>
    private static string Login(JsonObject row) => Text(row, "login", 386) ?? throw Refused("no login");

    private static bool? Flag(JsonObject row, string column) => row[column] is not { } value ? null
        : value is JsonValue v && v.TryGetValue<bool>(out var flag) ? flag : throw Refused($"{column} isn't true or false");

    private static MeshStoreException Refused(string why) => new(MeshStoreException.Refused, why);
}
