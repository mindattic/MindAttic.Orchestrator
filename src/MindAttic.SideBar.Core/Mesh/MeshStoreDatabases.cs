using System.Text.Json;
using System.Text.Json.Nodes;

namespace MindAttic.SideBar.Mesh;

/// <summary>The database registry on the seam (M.ORCH-T5645, docs/contracts/HUB_STORE.md): callers reach it through
/// <see cref="MeshDatabases"/>, which on a spoke asks the hub.</summary>
public partial interface IMeshStore
{
    /// <summary><c>store.databases.read</c>: <see cref="MeshDatabases.List"/>.</summary>
    Task<IReadOnlyList<MeshDatabases.Row>> DatabasesAsync(bool requireSchema = false, CancellationToken cancel = default);

    /// <summary><c>store.databases.upsert</c>: <see cref="MeshDatabases.Upsert"/>, hosted by the caller when
    /// <paramref name="hostMachine"/> is null.</summary>
    Task DatabaseUpsertAsync(string requestId, string name, string databaseName, string kind, string? hostMachine = null, CancellationToken cancel = default);
}

public sealed partial class SqlMeshStore
{
    public Task<IReadOnlyList<MeshDatabases.Row>> DatabasesAsync(bool requireSchema = false, CancellationToken cancel = default) =>
        Task.FromResult(new MeshDatabases(config, connectTimeoutSeconds).List(requireSchema));

    public Task DatabaseUpsertAsync(string requestId, string name, string databaseName, string kind, string? hostMachine = null, CancellationToken cancel = default)
    {
        new MeshDatabases(config, connectTimeoutSeconds).Upsert(name, databaseName, kind, hostMachine);
        return Task.CompletedTask;
    }
}

public sealed partial class HubMeshStore
{
    public const string DatabasesRead = "store.databases.read", DatabasesUpsert = "store.databases.upsert";

    public async Task<IReadOnlyList<MeshDatabases.Row>> DatabasesAsync(bool requireSchema = false, CancellationToken cancel = default) =>
        (await CallAsync(DatabasesRead, new JsonObject { ["requireSchema"] = requireSchema }, cancel).ConfigureAwait(false))
            .Deserialize<List<MeshDatabases.Row>>(Json) ?? throw NoAnswer(DatabasesRead);

    public Task DatabaseUpsertAsync(string requestId, string name, string databaseName, string kind, string? hostMachine = null, CancellationToken cancel = default)
    {
        var args = new JsonObject { ["requestId"] = requestId, ["name"] = name, ["db"] = databaseName, ["kind"] = kind };
        if (hostMachine is not null) args["host"] = hostMachine;
        return CallAsync(DatabasesUpsert, args, cancel);
    }
}
