using System.ComponentModel;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Platform.Ipc;
using MindAttic.SideBar.Term;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// <c>orchestrator ui get|set|delete|list|dump [--json]</c> (M.ORCH-T3028, docs/MESH_ARCHITECTURE.md j): the shared UI state read and
/// written through this machine's <see cref="MeshUiReplica"/>, which catches up from the shared database first, so tests, the sync
/// soak and mesh compare can drive it. Values are JSON; <c>set</c> takes text that isn't JSON (or any text with <c>--string</c>) as a
/// JSON string, and <c>get</c>/<c>list</c> print a string value bare. Exit 1: not in a mesh; 2: a key outside
/// <see cref="MeshUiKeys"/>; 3: the shared database didn't answer or its schema is behind; 4: <c>get</c> found no value.
/// </summary>
internal static class UiCli
{
    internal static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Why <paramref name="key"/> is refused, naming the shared families; null when it is a shared key.</summary>
    internal static string? KeyProblem(string key) => MeshUiKeys.IsShared(key) ? null
        : $"'{key}' is not a shared UI key. The shared families are: sidebar/expand/{{machine}}|{{login}}, sidebar/expand-node/{{machine}}, " +
          "sidebar/panel/{panel}/collapsed|order, login/{email}/lock|unlocked-week, tab/{sessionId}/name|color|tabcolor|alias|order, " +
          "group/{groupId}/name|color|order|collapsed, group/{groupId}/members/{x}, setting/{Name}, banner/{id}, badge/{target}/{kind}, " +
          "presence/{machine}, queue/{sessionId}/{itemId} " +
          "(docs/MESH_ARCHITECTURE.md j.5).";

    /// <summary>The JSON stored for <paramref name="text"/>: the text itself (compacted) when it is JSON and <paramref name="asString"/>
    /// is off, otherwise the text as a JSON string.</summary>
    internal static string ParseValue(string text, bool asString = false)
    {
        if (!asString)
            try
            {
                using var doc = JsonDocument.Parse(text);
                return JsonSerializer.Serialize(doc.RootElement);
            }
            catch (JsonException) { }
        return JsonSerializer.Serialize(text);
    }

    /// <summary><paramref name="json"/> as a person reads it: a JSON string unquoted, anything else as it is.</summary>
    internal static string Plain(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.String ? doc.RootElement.GetString()! : json;
        }
        catch (JsonException) { return json; }
    }

    /// <summary>The live (not deleted) rows under <paramref name="prefix"/>, by key.</summary>
    internal static IReadOnlyList<MeshUiState.Row> Live(IReadOnlyDictionary<string, MeshUiState.Row> rows, string? prefix) =>
        [.. rows.Values.Where(r => !r.Deleted && r.Value is not null && (string.IsNullOrEmpty(prefix) || r.Key.StartsWith(prefix, StringComparison.Ordinal)))
            .OrderBy(r => r.Key, StringComparer.Ordinal)];

    /// <summary><c>list</c>'s lines: <c>key = value</c>, one per live row.</summary>
    internal static IEnumerable<string> ListLines(IReadOnlyList<MeshUiState.Row> rows) => rows.Select(r => $"{r.Key} = {Plain(r.Value!)}");

    /// <summary><c>list --json</c>: one object, each key's value as JSON.</summary>
    internal static string ListJson(IReadOnlyList<MeshUiState.Row> rows)
    {
        var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            foreach (var row in rows)
            {
                writer.WritePropertyName(row.Key);
                using var doc = JsonDocument.Parse(row.Value!);
                doc.RootElement.WriteTo(writer);
            }
            writer.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary><c>dump --json</c>: the replica's scope, epoch, watermark and every row, tombstones included, by revision.</summary>
    internal static string DumpJson(MeshUiReplica replica) => JsonSerializer.Serialize(new
    {
        replica.Scope,
        replica.Epoch,
        replica.Watermark,
        Rows = replica.Rows.Values.OrderBy(r => r.Rev).ToList(),
    }, Indented);

    /// <summary>The replica, caught up from the shared database (with <c>replica.sync = peer</c> as kept, the store left alone,
    /// M.ORCH-T3913); null after printing why it couldn't be (<paramref name="exit"/>).</summary>
    internal static MeshUiReplica? CaughtUp(out MeshUiState? state, out int exit)
    {
        exit = 0;
        state = MeshUiState.For(Ctx.Settings);
        if (state is not { } shared)
        {
            AnsiConsole.MarkupLine($"[red]This machine isn't in a mesh: no {Markup.Escape(MeshConfig.FilePath)} (setup-node.ps1 makes it).[/]");
            exit = 1;
            return null;
        }
        var replica = new MeshUiReplica(Ctx.Store());
        if (MindAttic.SideBar.Mesh.Transport.SqlReplicaSync.For(replica, Ctx.Settings, shared) is not { } store) return replica;
        return Guard(() => store.CatchUp(), out exit) ? replica : null;
    }

    /// <summary>Runs <paramref name="action"/> against the shared database, printing a failure; false (exit 3) when it failed.</summary>
    internal static bool Guard(Action action, out int exit)
    {
        exit = 0;
        try
        {
            action();
            return true;
        }
        catch (SqlException ex) when (ex.Number == 2812)
        {
            AnsiConsole.MarkupLine("[red]The shared database has no dbo.mesh_ui_set yet: its schema is older than version " +
                $"{MeshUiState.SchemaVersion}: {Markup.Escape(MeshSchema.UpdateNotice)}, and try again.[/]");
        }
        catch (SqlException ex) { AnsiConsole.MarkupLine($"[red]The shared database didn't answer: {Markup.Escape(ex.Message)}[/]"); }
        catch (MeshStoreException ex) { AnsiConsole.MarkupLine($"[red]The hub didn't take it: {Markup.Escape(ex.Message)}[/]"); }
        catch (MeshSchemaException ex)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}" +
                (ex.Message.Contains("setup-node", StringComparison.OrdinalIgnoreCase) ? "" : $" To bring it up to date, {Markup.Escape(MeshSchema.UpdateNotice)}.") + "[/]");
        }
        exit = 3;
        return false;
    }

    internal static int RefuseKey(string key)
    {
        if (KeyProblem(key) is not { } problem) return 0;
        AnsiConsole.MarkupLine($"[red]{Markup.Escape(problem)}[/]");
        return 2;
    }

    /// <summary>Tells the mesh peers a shared UI revision was written here, so their replicas catch up now rather than at their
    /// next timed read (M.ORCH-T3021); waits for the poke to go, as the command exits straight after.</summary>
    internal static void PokePeers(long rev, long epoch)
    {
        if (rev < 1) return;
        MeshPoker.PokeUi(rev, epoch, () => Ctx.Settings);
        MeshPoker.Flush(Ctx.Settings);
    }
}

internal sealed class UiGetCommand : Command<UiGetCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<key>")]
        [Description("The shared UI key, e.g. tab/<session>/name.")]
        public string Key { get; init; } = "";

        [CommandOption("--json")]
        [Description("Print the key's whole row (value, revision, who set it and when) as JSON.")]
        public bool Json { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (UiCli.RefuseKey(settings.Key) is var refused and > 0) return refused;
        if (UiCli.CaughtUp(out _, out var exit) is not { } replica) return exit;
        var row = replica.Get(settings.Key);
        if (settings.Json)
        {
            Console.WriteLine(JsonSerializer.Serialize(row, UiCli.Indented));
            return row is { Deleted: false } ? 0 : 4;
        }
        if (replica.Value(settings.Key) is not { } value)
        {
            AnsiConsole.MarkupLine($"[yellow]{Markup.Escape(settings.Key)} has no value{(row is { Deleted: true } ? $" (deleted at revision {row.Rev})" : "")}.[/]");
            return 4;
        }
        Console.WriteLine(UiCli.Plain(value));
        return 0;
    }
}

internal sealed class UiSetCommand : Command<UiSetCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<key>")]
        [Description("The shared UI key, e.g. tab/<session>/name.")]
        public string Key { get; init; } = "";

        [CommandArgument(1, "<value>")]
        [Description("The value: JSON (true, 3, \"text\", [[1,2]], {...}); text that isn't JSON is kept as a JSON string.")]
        public string Value { get; init; } = "";

        [CommandOption("--string")]
        [Description("Keep the value as a JSON string even when it parses as JSON (\"true\" rather than true).")]
        public bool AsString { get; init; }

        [CommandOption("--json")]
        [Description("Print the write's result (status, revision and the key's row) as JSON.")]
        public bool Json { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (UiCli.RefuseKey(settings.Key) is var refused and > 0) return refused;
        if (UiCli.CaughtUp(out var state, out var exit) is not { } replica) return exit;
        var value = UiCli.ParseValue(settings.Value, settings.AsString);
        MeshUiState.Result? result = null;
        if (!UiCli.Guard(() => result = state!.Set(settings.Key, value, Guid.NewGuid()), out exit)) return exit;
        if (result!.Current is { } current) replica.Apply(current);
        UiCli.PokePeers(result.Rev, replica.Epoch);
        if (settings.Json)
            Console.WriteLine(JsonSerializer.Serialize(new { Status = result.Status.ToString().ToLowerInvariant(), result.Rev, result.Current }, UiCli.Indented));
        else
            AnsiConsole.MarkupLine($"{Markup.Escape(settings.Key)} = {Markup.Escape(UiCli.Plain(value))} [grey](revision {result.Rev}, {result.Status.ToString().ToLowerInvariant()})[/]");
        return 0;
    }
}

internal sealed class UiDeleteCommand : Command<UiDeleteCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<key>")]
        [Description("The shared UI key to delete, e.g. banner/<id>.")]
        public string Key { get; init; } = "";

        [CommandOption("--json")]
        [Description("Print the delete's result (status, revision and the key's row) as JSON.")]
        public bool Json { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (UiCli.RefuseKey(settings.Key) is var refused and > 0) return refused;
        if (UiCli.CaughtUp(out var state, out var exit) is not { } replica) return exit;
        MeshUiState.Result? result = null;
        if (!UiCli.Guard(() => result = state!.Delete(settings.Key, Guid.NewGuid()), out exit)) return exit;
        if (result!.Current is { } current) replica.Apply(current);
        UiCli.PokePeers(result.Rev, replica.Epoch);
        if (settings.Json)
            Console.WriteLine(JsonSerializer.Serialize(new { Status = result.Status.ToString().ToLowerInvariant(), result.Rev, result.Current }, UiCli.Indented));
        else
            AnsiConsole.MarkupLine($"{Markup.Escape(settings.Key)} deleted [grey](revision {result.Rev}, {result.Status.ToString().ToLowerInvariant()})[/]");
        return 0;
    }
}

internal sealed class UiListCommand : Command<UiListCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[prefix]")]
        [Description("Only the keys that start with this, e.g. tab/ or group/g1/.")]
        public string? Prefix { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON object of key to value.")]
        public bool Json { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (UiCli.CaughtUp(out _, out var exit) is not { } replica) return exit;
        var rows = UiCli.Live(replica.Rows, settings.Prefix);
        if (settings.Json) Console.WriteLine(UiCli.ListJson(rows));
        else foreach (var line in UiCli.ListLines(rows)) Console.WriteLine(line);
        return 0;
    }
}

internal sealed class UiDumpCommand : Command<UiDumpCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--json")]
        [Description("Print the scope, epoch, watermark and every row as JSON.")]
        public bool Json { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (UiCli.CaughtUp(out _, out var exit) is not { } replica) return exit;
        if (settings.Json)
        {
            Console.WriteLine(UiCli.DumpJson(replica));
            return 0;
        }
        AnsiConsole.MarkupLine($"Scope {Markup.Escape(replica.Scope)}, restore epoch {replica.Epoch}, watermark {replica.Watermark}.");
        var table = new Table().AddColumns("Key", "Value", "Rev", "Set by", "Set at");
        foreach (var row in replica.Rows.Values.OrderBy(r => r.Key, StringComparer.Ordinal))
            table.AddRow(Markup.Escape(row.Key), row.Deleted ? "[grey](deleted)[/]" : Markup.Escape(UiCli.Plain(row.Value ?? "null")),
                row.Rev.ToString(), Markup.Escape(row.SetByUser is { } who ? $"{row.SetBy} ({who})" : row.SetBy), row.SetAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"));
        AnsiConsole.Write(table);
        return 0;
    }
}

/// <summary>
/// What <c>orchestrator ui follow</c> has sent (M.ORCH-T3044): the restore epoch and watermark of its last line. Each read of
/// <see cref="MeshUiState.Since"/> from them gives a line when it is the first, names another epoch or carries rows; an empty read
/// gives none, so a quiet store prints nothing.
/// </summary>
internal sealed class UiFollowCursor
{
    private bool sent;

    /// <summary>The restore epoch of the last line; -1 before the first, so the first read is a snapshot.</summary>
    public long Epoch { get; private set; } = -1;

    /// <summary>The highest revision sent.</summary>
    public long Watermark { get; private set; }

    /// <summary><paramref name="batch"/> as one <see cref="MeshUiStreamWire"/> line, moving the cursor to it; null when it is nothing new.</summary>
    public string? Take(MeshUiState.Batch batch)
    {
        if (sent && batch.Epoch == Epoch && batch.Rows.Count == 0) return null;
        (sent, Epoch, Watermark) = (true, batch.Epoch, batch.To);
        return MeshUiStreamWire.Write(Wire(batch));
    }

    /// <summary><paramref name="batch"/> in the UI stream's wire shape.</summary>
    internal static MeshUiStreamBatch Wire(MeshUiState.Batch batch) => new()
    {
        Epoch = batch.Epoch, From = batch.From, To = batch.To,
        Rows = [.. batch.Rows.Select(r => new MeshUiWireRow
        {
            Scope = r.Scope, Key = r.Key, Value = r.Value, Deleted = r.Deleted, Rev = r.Rev, OpId = r.OpId, SetBy = r.SetBy, SetByUser = r.SetByUser, SetAt = r.SetAt,
        })],
    };
}

/// <summary>
/// <c>orchestrator ui follow [--poll-ms N]</c> (M.ORCH-T3044): the gateway runs it to feed <c>GET /mesh/ui/stream</c>, as it can't
/// read the shared database itself. Prints one <see cref="MeshUiStreamBatch"/> JSON line on standard output (a snapshot first), then
/// a line each time <see cref="MeshUiState.Since"/> from what it sent finds newer rows or another epoch, reading every
/// <c>--poll-ms</c> and at once on each line of standard input (the gateway writes one on a peer's <c>mesh-ui</c> poke) or each set of
/// <see cref="MeshPoker.UiWrittenEvent"/> (a row this machine wrote, M.ORCH-T3482). A failed read
/// goes to standard error and is tried again; it ends when standard input or output closes. Exit 1: not in a mesh.
/// </summary>
internal sealed class UiFollowCommand : Command<UiFollowCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--poll-ms <MS>")]
        [Description("How often to read the newer rows, 100 to 60000 milliseconds (default the gateway's UI stream poll setting).")]
        public int? PollMs { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (MeshUiState.For(Ctx.Settings) is not { } state)
        {
            Console.Error.WriteLine($"This machine isn't in a mesh: no {MeshConfig.FilePath} (setup-node.ps1 makes it).");
            return 1;
        }
        var poll = TimeSpan.FromMilliseconds(Math.Clamp(settings.PollMs ?? Ctx.Settings.Gateway.UiFollowPollMs,
            MindAttic.SideBar.Settings.GatewaySettings.MinUiFollowPollMs, MindAttic.SideBar.Settings.GatewaySettings.MaxUiFollowPollMs));
        var wake = new SemaphoreSlim(0);
        var inputClosed = false;
        new Thread(() =>
        {
            try { while (Console.In.ReadLine() is not null) wake.Release(); }
            catch (IOException) { }
            Volatile.Write(ref inputClosed, true);
            wake.Release();
        }) { IsBackground = true, Name = "ui follow hints" }.Start();
        // M.ORCH-T3482: a row this machine wrote wakes it too, through MeshPoker.PokeUi.
        using var written = LocalSignal.Current.Listen(MeshPoker.UiWrittenEvent, () => wake.Release());
        var cursor = new UiFollowCursor();
        var failing = false;
        while (!Volatile.Read(ref inputClosed))
        {
            try
            {
                if (cursor.Take(state.Since(cursor.Epoch, cursor.Watermark)) is { } line)
                {
                    Console.Out.WriteLine(line);
                    Console.Out.Flush();
                }
                failing = false;
            }
            catch (IOException ex) when (ex is not MeshStoreException) { return 0; }
            catch (Exception ex) when (ex is SqlException or MeshStoreException or MeshSchemaException or InvalidOperationException)
            {
                if (!failing) Console.Error.WriteLine($"Couldn't read the shared UI state: {ex.Message}");
                failing = true;
            }
            wake.Wait(poll);
            while (wake.Wait(0)) { }
        }
        return 0;
    }
}
