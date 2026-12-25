using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Mesh.Transport;

namespace MindAttic.SideBar.Mesh;

/// <summary>The organization tables on the seam (M.ORCH-T5650, docs/contracts/HUB_STORE.md).</summary>
public partial interface IMeshStore
{
    /// <summary><c>store.org.snapshot</c>: every row of the shared organization tables. Asking never seeds them.</summary>
    Task<MeshOrgSnapshot> OrgSnapshotAsync(CancellationToken cancel = default);
}

/// <summary>
/// The answer to <c>store.org.snapshot</c>: each table's rows as the database has them, a row its columns by name, so a spoke reads
/// its records and writes the same dump from it. <see cref="Agents"/> is null while the shared schema (<see cref="Schema"/>) is older
/// than <see cref="MeshOrgTables.AgentsVersion"/> and each machine keeps its own. <see cref="MeshMembers"/> holds only the columns the
/// dump lists.
/// </summary>
public sealed record MeshOrgSnapshot(
    [property: JsonPropertyName("schema")] int Schema,
    [property: JsonPropertyName("members")] IReadOnlyList<JsonObject> Members,
    [property: JsonPropertyName("organizations")] IReadOnlyList<JsonObject> Organizations,
    [property: JsonPropertyName("org_members")] IReadOnlyList<JsonObject> OrgMembers,
    [property: JsonPropertyName("agents")] IReadOnlyList<JsonObject>? Agents,
    [property: JsonPropertyName("mesh_members")] IReadOnlyList<JsonObject> MeshMembers)
{
    /// <summary>How many rows it holds.</summary>
    [JsonIgnore]
    public int Count => Members.Count + Organizations.Count + OrgMembers.Count + (Agents?.Count ?? 0) + MeshMembers.Count;

    /// <summary><paramref name="row"/>'s <paramref name="column"/> as text; null when it's NULL or not there.</summary>
    internal static string? OptionalText(JsonObject row, string column) => row[column] is not { } v ? null
        : v is JsonValue value && value.TryGetValue<string>(out var text) ? text : throw Unreadable(column);

    /// <summary><paramref name="row"/>'s <paramref name="column"/>, which is never NULL, as text.</summary>
    internal static string Text(JsonObject row, string column) => OptionalText(row, column) ?? throw Unreadable(column);

    /// <summary><paramref name="row"/>'s <paramref name="column"/> as a number; null when it's NULL or not there.</summary>
    internal static double? OptionalReal(JsonObject row, string column) => row[column] is not { } v ? null
        : v.GetValueKind() == JsonValueKind.Number ? double.Parse(v.ToJsonString(), CultureInfo.InvariantCulture) : throw Unreadable(column);

    /// <summary><paramref name="row"/>'s <paramref name="column"/>, which is never NULL, as a number.</summary>
    internal static double Real(JsonObject row, string column) => OptionalReal(row, column) ?? throw Unreadable(column);

    /// <summary>The hub's rows aren't the table's: no answer.</summary>
    internal static MeshStoreException Unreadable(string column) =>
        new(MeshStoreException.Unavailable, $"the hub's {column} column can't be read from its answer about the organization tables");

    /// <summary>One row of <paramref name="r"/>, its columns in the query's order.</summary>
    internal static JsonObject Row(DbDataReader r)
    {
        var row = new JsonObject();
        for (var i = 0; i < r.FieldCount; i++)
            row[r.GetName(i)] = r.IsDBNull(i) ? null : r.GetValue(i) switch
            {
                long n => JsonValue.Create(n),
                int n => JsonValue.Create(n),
                double d => JsonValue.Create(d),
                string s => JsonValue.Create(s),
                var v => throw new InvalidOperationException($"the shared column {r.GetName(i)} is a {v.GetType().Name}, which the snapshot doesn't carry"),
            };
        return row;
    }
}

public sealed partial class SqlMeshStore
{
    public Task<MeshOrgSnapshot> OrgSnapshotAsync(CancellationToken cancel = default)
    {
        using var connection = new SqlConnection(connectTimeoutSeconds > 0
            ? new SqlConnectionStringBuilder(config.ConnectionString) { ConnectTimeout = connectTimeoutSeconds }.ConnectionString
            : config.ConnectionString);
        connection.Open();
        // Not MeshOrgTables.Open: that copies this machine's own rows in, and a read changes nothing.
        MeshSchema.Ensure(connection, config.ConnectionString);
        var schema = MeshSchema.Read(connection).Version;
        List<JsonObject> Rows(string table, string order) =>
            Settings.Sql.Read(connection, null, $"SELECT {Settings.OrchestratorDb.Columns(table)} FROM {table} ORDER BY {order};", MeshOrgSnapshot.Row);
        return Task.FromResult(new MeshOrgSnapshot(schema, Rows("members", "email"), Rows("organizations", "id"), Rows("org_members", "provider, login"),
            schema >= MeshOrgTables.AgentsVersion ? Rows("agents", "id") : null, Rows("mesh_members", "machine")));
    }
}

public sealed partial class HubMeshStore
{
    public const string OrgSnapshot = "store.org.snapshot", OrgWrite = "store.org.write";

    public async Task<MeshOrgSnapshot> OrgSnapshotAsync(CancellationToken cancel = default)
    {
        MeshOrgSnapshot? answer;
        try { answer = (await CallAsync(OrgSnapshot, [], cancel).ConfigureAwait(false)).Deserialize<MeshOrgSnapshot>(Json); }
        catch (JsonException) { throw new MeshStoreException(MeshStoreException.Unavailable, $"the hub's answer to {OrgSnapshot} can't be read"); }
        // A hub whose build doesn't have the method yet.
        catch (PeerRpcException e) when (e is not MeshStoreException) { throw new MeshStoreException(MeshStoreException.Unavailable, $"the hub couldn't answer {OrgSnapshot}: {e.Message}"); }
        // A table the answer leaves out is no answer, never an organization with nobody in it.
        return answer is { Members: not null, Organizations: not null, OrgMembers: not null, MeshMembers: not null }
            && (answer.Agents is not null || answer.Schema < MeshOrgTables.AgentsVersion) ? answer : throw NoAnswer(OrgSnapshot);
    }

    /// <summary><c>store.org.write</c> (M.ORCH-T5652): one <see cref="MeshOrgWrites"/> verb on its row, made by the hub. What it
    /// can't do is a <see cref="MeshStoreException"/> in the words the hub's own command says.</summary>
    public async Task<MeshOrgWrites.Written> OrgWriteAsync(string requestId, string verb, JsonObject row, CancellationToken cancel = default)
    {
        JsonNode? answer;
        try { answer = await CallAsync(OrgWrite, new() { ["requestId"] = requestId, ["verb"] = verb, ["row"] = row }, cancel).ConfigureAwait(false); }
        // A hub whose build doesn't have the method yet.
        catch (PeerRpcException e) when (e is not MeshStoreException) { throw new MeshStoreException(MeshStoreException.Unavailable, $"the hub couldn't answer {OrgWrite}: {e.Message}"); }
        return answer is JsonObject o && o["changed"] is JsonValue c && c.TryGetValue<bool>(out var changed) && o["row"] is null or JsonObject
            ? new(changed, o["row"] as JsonObject) : throw NoAnswer(OrgWrite);
    }
}
