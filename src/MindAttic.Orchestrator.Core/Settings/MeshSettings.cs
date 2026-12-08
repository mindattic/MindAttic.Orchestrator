using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using MindAttic.Orchestrator.Mesh;

namespace MindAttic.Orchestrator.Settings;

/// <summary>
/// Mesh-scoped settings live (M.ORCH-T2951): saving one through <see cref="Save"/> (the CLI's <c>settings</c>, the dashboard's own
/// choices) writes each mesh setting it changed as <c>setting/{Name}</c> (its JSON) to the shared UI state, and every node's daemon
/// (<see cref="Follow"/>) writes a row it catches up into its own settings, so OrchestratorSettings changes on every node within the
/// push. A <see cref="MachineLocalAttribute">machine-local</see> setting is never a key, so it never moves.
/// </summary>
public static class MeshSettings
{
    private static readonly Serilog.ILogger log = OrchestratorLog.For("MeshSettings");

    private static readonly Dictionary<string, PropertyInfo> shared = typeof(OrchestratorSettings)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.CanRead && p.SetMethod is { IsPublic: true } && p.GetIndexParameters().Length == 0
            && !p.IsDefined(typeof(JsonIgnoreAttribute), false) && MeshUiKeys.IsShared(MeshUiKeys.SettingKey(p.Name)))
        .ToDictionary(p => p.Name, StringComparer.Ordinal);

    /// <summary>The settings that are shared through the mesh, by name.</summary>
    public static IReadOnlyCollection<string> Shared => shared.Keys;

    private static string Json(object? value, Type type) => JsonSerializer.Serialize(value, type);

    /// <summary>Each mesh setting <paramref name="after"/> holds differently from <paramref name="before"/>: its key and its JSON.</summary>
    public static IReadOnlyList<(string Key, string Value)> Changes(OrchestratorSettings before, OrchestratorSettings after) =>
        [.. shared.Values
            .Select(p => (p, Was: Json(p.GetValue(before), p.PropertyType), Now: Json(p.GetValue(after), p.PropertyType)))
            .Where(c => c.Was != c.Now)
            .Select(c => (MeshUiKeys.SettingKey(c.p.Name), c.Now))];

    /// <summary><paramref name="settings"/> with the shared row <paramref name="key"/> = <paramref name="json"/> in force;
    /// <paramref name="changed"/> false (and <paramref name="settings"/> back) for a key that isn't a mesh setting, a value that
    /// doesn't read as one, or one it holds already.</summary>
    public static OrchestratorSettings Apply(OrchestratorSettings settings, string key, string? json, out bool changed)
    {
        changed = false;
        if (json is null || !key.StartsWith(MeshUiKeys.Setting, StringComparison.Ordinal)
            || !shared.TryGetValue(key[MeshUiKeys.Setting.Length..], out var p)) return settings;
        object? value;
        try { value = JsonSerializer.Deserialize(json, p.PropertyType); }
        catch (JsonException) { return settings; }
        if (Json(value, p.PropertyType) == Json(p.GetValue(settings), p.PropertyType)) return settings;
        var copy = settings with { };
        p.SetValue(copy, value);
        changed = true;
        return copy;
    }

    /// <summary>Changes the settings (<see cref="JsonStore.UpdateSettings"/>) and shares every mesh setting the change moved
    /// (<see cref="Share"/>). Returns the settings saved.</summary>
    public static OrchestratorSettings Save(JsonStore store, Func<OrchestratorSettings, OrchestratorSettings> change)
    {
        OrchestratorSettings? before = null, after = null;
        store.UpdateSettings(current =>
        {
            before = current;
            return after = change(current);
        });
        Share(store, before!, after!);
        return after!;
    }

    /// <summary>Writes each of <see cref="Changes"/> to the shared UI state through this machine's replica, sending it at once;
    /// an edit the store doesn't take now stays in the replica's outbox and is sent on its next pass. Nothing outside a mesh.
    /// Only the live store shares (<see cref="OrchestratorDb.MeshShare"/>, or a test's own TestMesh): a scratch store (the test
    /// suite's temp stores, any folder of its own) never reaches this machine's mesh config, since a value saved there is nobody's
    /// choice (M.ORCH-T3209: a test run's ThemeChoice.Save and <c>settings --provider codex</c> wrote Theme "Light" and
    /// DefaultProvider "Codex" over the mesh, and every node's daemon followed). Returns how many settings were shared.</summary>
    public static int Share(JsonStore store, OrchestratorSettings before, OrchestratorSettings after)
    {
        var changes = Changes(before, after);
        if (changes.Count == 0 || store.Db.MeshShare is not { } mesh || MeshUiState.For(after, mesh) is not { } state) return 0;
        var replica = new MeshUiReplica(store);
        foreach (var (key, value) in changes) replica.Edit(key, value);
        try { Mesh.Transport.SqlReplicaSync.For(replica, after, state)?.Flush(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log.Information("Couldn't send the shared settings now, they go on the next pass: {Message:l}", ex.Message);
        }
        return changes.Count;
    }

    /// <summary>Writes each <c>setting/</c> row <paramref name="replica"/> takes into <paramref name="store"/>'s settings, when it
    /// differs from what they hold.</summary>
    public static void Follow(MeshUiReplica replica, JsonStore store) => replica.Changed += (sender, change) =>
    {
        if (change.New is not { Deleted: false, Value: { } json } || !change.Key.StartsWith(MeshUiKeys.Setting, StringComparison.Ordinal)) return;
        try
        {
            if (!store.TryLoadSettings(out var now)) return;
            Apply(now, change.Key, json, out var differs);
            if (differs) store.UpdateSettings(current => Apply(current, change.Key, json, out _));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Data.Common.DbException)
        {
            log.Warning(ex, "Couldn't apply the shared setting {Key:l}", change.Key);
        }
    };
}
