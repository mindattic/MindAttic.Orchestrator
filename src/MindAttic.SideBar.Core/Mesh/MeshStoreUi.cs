using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace MindAttic.SideBar.Mesh;

/// <summary>The shared UI rows and the schema version on the seam (M.ORCH-T5171, docs/contracts/HUB_STORE.md): callers reach them
/// through <see cref="MeshUiState"/> and <see cref="MeshSchema"/>, which on a spoke ask the hub.</summary>
public partial interface IMeshStore
{
    /// <summary><c>store.schema</c>: the shared database's schema version. Asking never changes it.</summary>
    Task<int> SchemaVersionAsync(CancellationToken cancel = default);

    /// <summary><c>store.ui.flush</c>: takes each edit by its op id, answering one result per edit in order.</summary>
    Task<IReadOnlyList<MeshUiState.Result>> UiFlushAsync(string requestId, IReadOnlyList<MeshUiState.Edit> rows, CancellationToken cancel = default);

    /// <summary><c>store.ui.since</c>: <see cref="MeshUiState.Since"/> of the owner's scope, whole.</summary>
    Task<MeshUiState.Batch> UiSinceAsync(long epoch, long rev, CancellationToken cancel = default);

    /// <summary><c>store.ui.since</c> with <c>epochOnly</c>: the store's restore epoch.</summary>
    Task<long> UiEpochAsync(CancellationToken cancel = default);
}

/// <summary>One answer to <c>store.ui.since</c>: the rows above <paramref name="From"/> up to <paramref name="To"/>, with
/// <paramref name="More"/> to ask for from there.</summary>
public sealed record MeshUiPage(long Epoch, long From, long To, IReadOnlyList<MeshUiState.Row> Rows, bool More)
{
    /// <summary>Enums as text, the contract's names.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };

    /// <summary>The start of <paramref name="batch"/> that fits <paramref name="maxRows"/> and <paramref name="maxBytes"/>, never
    /// less than one row. Its rows are in revision order, so the next page starts at <see cref="To"/>.</summary>
    public static MeshUiPage Of(MeshUiState.Batch batch, int maxRows, int maxBytes)
    {
        var (count, bytes) = (0, 0L);
        foreach (var row in batch.Rows)
        {
            bytes += JsonSerializer.SerializeToUtf8Bytes(row, Json).Length + 1;
            if (count > 0 && (count >= maxRows || bytes > maxBytes)) break;
            count++;
        }
        return count == batch.Rows.Count ? new(batch.Epoch, batch.From, batch.To, batch.Rows, false)
            : new(batch.Epoch, batch.From, batch.Rows[count - 1].Rev, [.. batch.Rows.Take(count)], true);
    }
}

public sealed partial class SqlMeshStore
{
    /// <summary>Op ids a spoke's write leaves alone: the hub's own writes prune them, by its <c>MeshUiOpsSeenDays</c>.</summary>
    private const int KeepOpsSeenDays = 36500;

    private MeshUiState Ui => new(config, connectTimeoutSeconds, KeepOpsSeenDays);

    public Task<int> SchemaVersionAsync(CancellationToken cancel = default)
    {
        using var connection = new Microsoft.Data.SqlClient.SqlConnection(config.ConnectionString);
        connection.Open();
        return Task.FromResult(MeshSchema.Read(connection).Version);
    }

    public Task<IReadOnlyList<MeshUiState.Result>> UiFlushAsync(string requestId, IReadOnlyList<MeshUiState.Edit> rows, CancellationToken cancel = default)
    {
        var ui = Ui;
        return Task.FromResult<IReadOnlyList<MeshUiState.Result>>([.. rows.Select(r =>
            r.Mode == MeshUiState.Edit.IfUnchanged ? ui.SetIfUnchanged(r.Key, r.Value, r.Rev ?? 0, r.OpId, r.By)
            : r.Value is { } value ? ui.Set(r.Key, value, r.OpId, r.By) : ui.Delete(r.Key, r.OpId, r.By))]);
    }

    public Task<MeshUiState.Batch> UiSinceAsync(long epoch, long rev, CancellationToken cancel = default) => Task.FromResult(Ui.Since(epoch, rev));

    public Task<long> UiEpochAsync(CancellationToken cancel = default) => Task.FromResult(Ui.Epoch());
}

public sealed partial class HubMeshStore
{
    public const string SchemaRead = "store.schema", UiFlush = "store.ui.flush", UiSince = "store.ui.since";

    public async Task<int> SchemaVersionAsync(CancellationToken cancel = default) =>
        (await CallAsync(SchemaRead, [], cancel).ConfigureAwait(false))?["version"]?.GetValue<int>() ?? throw NoAnswer(SchemaRead);

    public async Task<IReadOnlyList<MeshUiState.Result>> UiFlushAsync(string requestId, IReadOnlyList<MeshUiState.Edit> rows, CancellationToken cancel = default)
    {
        var args = new JsonObject { ["requestId"] = requestId, ["rows"] = JsonSerializer.SerializeToNode(rows, MeshUiPage.Json) };
        return (await CallAsync(UiFlush, args, cancel).ConfigureAwait(false)).Deserialize<List<MeshUiState.Result>>(MeshUiPage.Json) ?? throw NoAnswer(UiFlush);
    }

    public async Task<MeshUiState.Batch> UiSinceAsync(long epoch, long rev, CancellationToken cancel = default)
    {
        List<MeshUiState.Row> rows = [];
        long? from = null;
        while (true)
        {
            var args = new JsonObject { ["epoch"] = epoch, ["rev"] = rev };
            var page = (await CallAsync(UiSince, args, cancel).ConfigureAwait(false)).Deserialize<MeshUiPage>(MeshUiPage.Json) ?? throw NoAnswer(UiSince);
            // The store went back to an earlier state between two pages: this one starts a snapshot over.
            if (from is null || page.Epoch != epoch || page.From != rev)
            {
                rows.Clear();
                from = page.From;
            }
            rows.AddRange(page.Rows);
            (epoch, rev) = (page.Epoch, page.To);
            if (!page.More) return new(epoch, from.Value, rev, rows);
            if (page.Rows.Count == 0) throw NoAnswer(UiSince);
        }
    }

    public async Task<long> UiEpochAsync(CancellationToken cancel = default) =>
        (await CallAsync(UiSince, new JsonObject { ["epochOnly"] = true }, cancel).ConfigureAwait(false))?["epoch"]?.GetValue<long>() ?? throw NoAnswer(UiSince);

    private static MeshStoreException NoAnswer(string method) => new(MeshStoreException.Unavailable, $"the hub's answer to {method} is empty");
}
