using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;

namespace MindAttic.SideBar.Gateway;

/// <summary>One prompt-log row as the prompt hook writes it. <paramref name="RowId"/> is the sender's own id for it, which makes a
/// resent row land once.</summary>
internal sealed record HubActivityRow(Guid RowId, DateTime ReceivedAtUtc, string Project, string Cwd, string SessionId, string Content);

/// <summary>
/// The prompt log through the hub (M.ORCH-T5174, docs/contracts/HUB_STORE.md "Activity"). <c>store.activity.append</c> writes a batch
/// into <c>ClaudeActivity.dbo.UserInputLog</c> on the hub, each row stamped with the caller's roster machine; <see cref="Route"/>, on
/// loopback, is how this machine's prompt hook reaches it, over the link on a spoke and directly on the hub. Content is never logged
/// and never repeated in an error.
/// </summary>
internal static class GatewayHubActivity
{
    public const string Append = "store.activity.append", Route = "/mesh/hub/activity";

    /// <summary>The Vault Databases entry the hub writes through.</summary>
    public const string DatabaseEntry = "ClaudeActivity";

    // The columns' own lengths.
    private const int ProjectMax = 200, CwdMax = 500, SessionMax = 100;

    private static volatile bool ready;

    /// <summary>The operation, <paramref name="write"/> taking the caller's machine and the checked rows and answering how many were new.</summary>
    public static HubStoreOp Op(Func<string, IReadOnlyList<HubActivityRow>, Task<int>> write) => new(true, async (machine, args) =>
    {
        var rows = Rows(args, machine);
        var added = rows.Count == 0 ? 0 : await write(machine, rows).ConfigureAwait(false);
        return (new JsonObject { ["accepted"] = rows.Count }, added);
    });

    /// <summary>The call's rows. One that can't be stored refuses the whole batch, named by its place in it, so the sender can set it aside.</summary>
    internal static IReadOnlyList<HubActivityRow> Rows(JsonObject args, string machine)
    {
        if (args["rows"] is not JsonArray given) throw Refused("rows isn't a list");
        var rows = new List<HubActivityRow>(given.Count);
        for (var i = 0; i < given.Count; i++)
        {
            if (given[i] is not JsonObject row) throw Refused($"row {i} isn't an object");
            string Text(string name, int max)
            {
                if (row[name] is not { } value) return "";
                if (value is not JsonValue v || !v.TryGetValue<string>(out var text)) throw Refused($"row {i}: {name} isn't text");
                return text.Length <= max ? text : throw Refused($"row {i}: {name} is over {max} characters");
            }
            if (Text("machine", 128) is { Length: > 0 } named && !string.Equals(named, machine, StringComparison.OrdinalIgnoreCase))
                throw Refused($"row {i}: a node writes only its own rows");
            if (!Guid.TryParse(Text("rowId", 64), out var id)) throw Refused($"row {i}: rowId isn't a GUID");
            if (!DateTime.TryParse(Text("receivedAtUtc", 64), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at))
                throw Refused($"row {i}: receivedAtUtc isn't a time");
            var content = Text("content", int.MaxValue);
            if (string.IsNullOrWhiteSpace(content)) throw Refused($"row {i}: content is empty");
            rows.Add(new(id, at, Text("project", ProjectMax), Text("cwd", CwdMax), Text("sessionId", SessionMax), content));
        }
        return rows;
    }

    /// <summary>Writes <paramref name="rows"/> in one transaction, skipping those <paramref name="machine"/> already sent; answers how
    /// many were new.</summary>
    public static async Task<int> WriteAsync(string machine, IReadOnlyList<HubActivityRow> rows, int timeoutSeconds)
    {
        await using var sql = new SqlConnection(Connection(VaultDatabasesFile.Default, timeoutSeconds));
        await sql.OpenAsync().ConfigureAwait(false);
        if (!ready)
        {
            // Additive, so the hook's own INSERT on the hub goes on unchanged. Its index isn't filtered or unique: a filtered one
            // would refuse writers with QUOTED_IDENTIFIER off. Two batches, as the index can't name a column its own batch adds.
            foreach (var ddl in (string[])
            [
                """
                IF COL_LENGTH(N'dbo.UserInputLog', N'Machine') IS NULL ALTER TABLE dbo.UserInputLog ADD Machine nvarchar(128) NULL;
                IF COL_LENGTH(N'dbo.UserInputLog', N'RowId') IS NULL ALTER TABLE dbo.UserInputLog ADD RowId uniqueidentifier NULL;
                """,
                """
                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.UserInputLog') AND name = N'IX_UserInputLog_RowId')
                    CREATE INDEX IX_UserInputLog_RowId ON dbo.UserInputLog (RowId, Machine);
                """,
            ])
            {
                await using var ensure = new SqlCommand(ddl, sql) { CommandTimeout = timeoutSeconds };
                await ensure.ExecuteNonQueryAsync().ConfigureAwait(false);
            }
            ready = true;
        }
        await using var batch = (SqlTransaction)await sql.BeginTransactionAsync().ConfigureAwait(false);
        var added = 0;
        foreach (var row in rows)
        {
            await using var insert = new SqlCommand("""
                INSERT INTO dbo.UserInputLog (ReceivedAtUtc, Project, Cwd, SessionId, Content, Machine, RowId)
                SELECT @at, @project, @cwd, @session, @content, @machine, @row
                WHERE NOT EXISTS (SELECT 1 FROM dbo.UserInputLog WITH (UPDLOCK, HOLDLOCK) WHERE RowId = @row AND Machine = @machine);
                """, sql, batch) { CommandTimeout = timeoutSeconds };
            insert.Parameters.Add("@at", System.Data.SqlDbType.DateTime2).Value = row.ReceivedAtUtc;
            insert.Parameters.Add("@project", System.Data.SqlDbType.NVarChar, ProjectMax).Value = row.Project;
            insert.Parameters.Add("@cwd", System.Data.SqlDbType.NVarChar, CwdMax).Value = row.Cwd;
            insert.Parameters.Add("@session", System.Data.SqlDbType.NVarChar, SessionMax).Value = row.SessionId;
            insert.Parameters.Add("@content", System.Data.SqlDbType.NVarChar, -1).Value = row.Content;
            insert.Parameters.Add("@machine", System.Data.SqlDbType.NVarChar, 128).Value = machine;
            insert.Parameters.Add("@row", System.Data.SqlDbType.UniqueIdentifier).Value = row.RowId;
            added += await insert.ExecuteNonQueryAsync().ConfigureAwait(false);
        }
        await batch.CommitAsync().ConfigureAwait(false);
        return added;
    }

    /// <summary>The hub's own Vault entry as a connection string, its sealed password opened in memory only.</summary>
    private static string Connection(VaultDatabasesFile registry, int timeoutSeconds)
    {
        if (registry.Get(DatabaseEntry) is not { } entry)
            throw new MeshStoreException(MeshStoreException.Unavailable, $"the hub's Vault has no {DatabaseEntry} database entry");
        var b = new SqlConnectionStringBuilder
        {
            DataSource = entry.Host, InitialCatalog = entry.Database, Encrypt = true, TrustServerCertificate = entry.TrustServerCertificate,
            ConnectTimeout = timeoutSeconds, ApplicationName = "MindAttic.Orchestrator.Gateway",
        };
        if (entry.User is null) { b.IntegratedSecurity = true; return b.ConnectionString; }
        var file = entry.PasswordFile is { } f ? Path.Combine(Path.GetDirectoryName(registry.FilePath)!, Environment.ExpandEnvironmentVariables(f.Trim())) : null;
        if (file is null || MeshSqlLogin.Read(file) is not { } login || !string.Equals(login.Login, entry.User, StringComparison.OrdinalIgnoreCase))
            throw new MeshStoreException(MeshStoreException.Unavailable, $"the hub's {DatabaseEntry} database entry has no password it can open");
        (b.UserID, b.Password) = (entry.User, login.Password);
        return b.ConnectionString;
    }

    /// <summary>The route's way to the hub: <paramref name="hub"/> itself when the roster says this node (<paramref name="self"/>) is it,
    /// otherwise <paramref name="link"/> (<see cref="HubMeshStore.Over"/>), a batch over the row cap refused before it is sent.</summary>
    public static Func<JsonObject, CancellationToken, Task<JsonNode?>> For(GatewayHubStore hub, string self, Func<RosterBody?> roster,
        Func<string, JsonNode?, CancellationToken, Task<JsonNode?>>? link, MeshHubOptions options) => (args, cancel) =>
    {
        if (roster()?.Member(self) is { } here && options.IsHub(here.Machine)) return hub.CallAsync(Append, self, args, cancel);
        if (args["rows"] is JsonArray rows && rows.Count > options.MaxBatchRows)
            throw new MeshStoreException(MeshStoreException.TooLarge, $"the batch passes MeshHubMaxBatchRows ({options.MaxBatchRows})");
        return new HubMeshStore(link, options).CallAsync(Append, args, cancel);
    };

    /// <summary>Forwards <c>{ requestId?, rows[] }</c> and answers <c>{ accepted }</c>, or <c>{ code, error, retryAfterMs }</c> with the
    /// contract's code. The caller has already checked it came from loopback.</summary>
    public static async Task<IResult> ServeAsync(GatewayServices g, HttpRequest request, CancellationToken cancel)
    {
        if (g.HubActivity is not { } send) return Results.NotFound();
        // A web page can post to loopback only as a simple request, which can't be JSON.
        if (!request.HasJsonContentType()) return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        try
        {
            var limit = g.Options.MeshHub.MaxRequestKb * 1024;
            var body = new MemoryStream();
            var buffer = new byte[16 * 1024];
            for (int n; (n = await request.Body.ReadAsync(buffer, cancel).ConfigureAwait(false)) > 0;)
            {
                body.Write(buffer, 0, n);
                if (body.Length > limit) throw new MeshStoreException(MeshStoreException.TooLarge, $"the batch passes MeshHubMaxRequestKb ({g.Options.MeshHub.MaxRequestKb} KB)");
            }
            JsonObject? args;
            try
            {
                args = JsonNode.Parse(body.ToArray()) as JsonObject;
                if (args is not null && args["requestId"] is null) args["requestId"] = Guid.NewGuid().ToString();
            }
            catch (Exception e) when (e is JsonException or ArgumentException) { args = null; }
            if (args is null) return Results.Text("the body isn't a JSON object", statusCode: StatusCodes.Status400BadRequest);
            return Results.Json(await send(args, cancel).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return Results.Empty; }
        catch (MeshStoreException e)
        {
            return Results.Json(new { code = e.Reason, error = e.Message, retryAfterMs = e.RetryAfterMs }, statusCode: e.Reason switch
            {
                MeshStoreException.Refused => StatusCodes.Status403Forbidden,
                MeshStoreException.TooLarge => StatusCodes.Status413PayloadTooLarge,
                MeshStoreException.Busy => StatusCodes.Status429TooManyRequests,
                MeshStoreException.Unavailable => StatusCodes.Status503ServiceUnavailable,
                _ => StatusCodes.Status409Conflict,
            });
        }
        catch (PeerRpcException)
        {
            // A hub from before this operation answers "no such method".
            return Results.Json(new { code = MeshStoreException.Unavailable, error = "the hub couldn't take the call" }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static MeshStoreException Refused(string why) => new(MeshStoreException.Refused, why);
}
