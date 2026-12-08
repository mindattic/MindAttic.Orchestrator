using MindAttic.Orchestrator.Sessions;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>Whether each machine's login nodes and each other machine's pane are expanded (M.ORCH-T2908), so the state outlives the
/// sidebar's rebuilds. With a <see cref="MeshUiReplica"/> it is the shared UI state (M.ORCH-T2937): <c>sidebar/expand/{machine}|{login}</c>
/// and <c>sidebar/expand-node/{machine}</c>, lower-cased, <c>true</c>/<c>false</c>, so a toggle on one node shows on every node, and
/// <see cref="Changed"/> names the node whose row changed (on the thread that applied it) so the tree re-reads it without a rebuild.
/// Without one, or for a name no key can hold, it is kept here. A node no one has toggled is expanded.
/// <para>It also holds where each login sits among its machine's logins (M.ORCH-T2947): <c>sidebar/login-order/{machine}|{login}</c>,
/// a fractional order key as a JSON string, <see cref="LoginOrderChanged"/>.</para></summary>
public sealed class MeshNodeExpansion
{
    private readonly Dictionary<string, string> local = new(StringComparer.Ordinal);
    private readonly MeshUiReplica? replica;

    public MeshNodeExpansion(MeshUiReplica? replica = null)
    {
        this.replica = replica;
        if (replica is not null)
            replica.Changed += (_, change) =>
            {
                if (Node(change.Key) is { } node) Changed?.Invoke(this, node);
                else if (OrderNode(change.Key) is { } machine) LoginOrderChanged?.Invoke(this, machine);
            };
    }

    /// <summary>A node's shared row changed: its machine, and its login (null for the machine's pane).</summary>
    public event EventHandler<(string Machine, string? Login)>? Changed;

    /// <summary>Where a login sits in a machine's group changed: that machine (M.ORCH-T2947).</summary>
    public event EventHandler<string>? LoginOrderChanged;

    public bool IsExpanded(string machine, string login) => Shared(machine, login) ?? true;

    /// <summary>What was last chosen for the login node, null when nothing was.</summary>
    public bool? Shared(string machine, string login) => Read(MeshUiKeys.SidebarExpand(Key(machine), Key(login)));

    /// <summary><see cref="Shared(string, string)"/>, and for <paramref name="globalEmail"/> (the global login of
    /// <paramref name="machine"/>) the key with no login while its email has none (M.ORCH-T3555), as <see cref="LoginOrder(string, string, string?)"/>.</summary>
    public bool? Shared(string machine, string login, string? globalEmail) =>
        Shared(machine, login)
        ?? (globalEmail is { Length: > 0 } global && login.Equals(global, StringComparison.OrdinalIgnoreCase) ? Shared(machine, "") : null);

    public void Set(string machine, string login, bool open) => Write(MeshUiKeys.SidebarExpand(Key(machine), Key(login)), open);

    public bool IsNodeExpanded(string machine) => Read(MeshUiKeys.SidebarExpandNode(Key(machine))) ?? true;

    public void SetNode(string machine, bool open) => Write(MeshUiKeys.SidebarExpandNode(Key(machine)), open);

    /// <summary>The order key <paramref name="login"/> sits at among <paramref name="machine"/>'s logins (M.ORCH-T2947); null when
    /// no one has moved it.</summary>
    public string? LoginOrder(string machine, string login) => TabOrder.OrderFrom(Raw(MeshUiKeys.SidebarLoginOrder(Key(machine), Key(login))));

    /// <summary><see cref="LoginOrder(string, string)"/>, and for <paramref name="globalEmail"/> (the global login of
    /// <paramref name="machine"/>) the key with no login its own node once kept that tab's order under, while its email has none
    /// (M.ORCH-T3552), so an order set before still holds.</summary>
    public string? LoginOrder(string machine, string login, string? globalEmail) =>
        LoginOrder(machine, login)
        ?? (globalEmail is { Length: > 0 } global && login.Equals(global, StringComparison.OrdinalIgnoreCase) ? LoginOrder(machine, "") : null);

    public void SetLoginOrder(string machine, string login, string order) =>
        WriteRaw(MeshUiKeys.SidebarLoginOrder(Key(machine), Key(login)), TabOrder.ValueOf(order));

    private static string Key(string name) => name.Trim().ToLowerInvariant();

    private bool? Read(string key) => Raw(key) switch { "true" => true, "false" => false, _ => null };

    private void Write(string key, bool open)
    {
        if (Read(key) != open) WriteRaw(key, open ? "true" : "false");
    }

    private string? Raw(string key)
    {
        if (replica is not null && MeshUiKeys.IsShared(key)) return replica.Value(key);
        return local.TryGetValue(key, out var value) ? value : null;
    }

    private void WriteRaw(string key, string value)
    {
        if (replica is not null && MeshUiKeys.IsShared(key))
        {
            if (replica.Value(key) != value) replica.Edit(key, value);
        }
        else local[key] = value;
    }

    /// <summary>The machine a <c>sidebar/login-order</c> key's login sits under; null for any other key.</summary>
    internal static string? OrderNode(string key)
    {
        var prefix = MeshUiKeys.Sidebar + "login-order/";
        return key.StartsWith(prefix, StringComparison.Ordinal) && key[prefix.Length..].Split('|') is [var machine, _] ? machine : null;
    }

    /// <summary>The node a <c>sidebar/expand</c> key names; null for any other key.</summary>
    internal static (string Machine, string? Login)? Node(string key)
    {
        if (key.StartsWith(MeshUiKeys.SidebarExpandNode(""), StringComparison.Ordinal))
            return (key[MeshUiKeys.SidebarExpandNode("").Length..], null);
        if (key.StartsWith(MeshUiKeys.Sidebar + "expand/", StringComparison.Ordinal)
            && key[(MeshUiKeys.Sidebar.Length + "expand/".Length)..].Split('|') is [var machine, var login])
            return (machine, login);
        return null;
    }
}
