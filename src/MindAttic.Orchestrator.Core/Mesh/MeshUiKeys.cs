namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// The registry of shared UI keys (docs/MESH_ARCHITECTURE.md j.5, M.ORCH-T3027): every key <see cref="MeshUiState"/> writes and
/// <see cref="MeshUiReplica"/> holds is a path in one of these families, one field per row; any other key is refused.
/// <list type="bullet">
/// <item><c>sidebar/expand/{machine}|{login}</c>, <c>sidebar/expand-node/{machine}</c>, <c>sidebar/panel/{panel}/collapsed|order</c>,
/// <c>sidebar/login-order/{machine}|{login}</c>
/// (where a login sits in its machine's group, M.ORCH-T2947), <c>sidebar/width</c> (the sidebar's width in pixels, one for every node,
/// M.ORCH-T4064), <c>sidebar/compact</c> (whether every node shows the phone layout, which drops the sidebar to a drawer,
/// M.ORCH-T4060); the retired <c>sidebar/family/</c> keys (M.ORCH-T3352) are refused like any unknown key</item>
/// <item><c>login/{email}/lock|unlocked-week|color</c></item>
/// <item><c>tab/{sessionId}/name|color|tabcolor|alias|order</c></item>
/// <item><c>group/{groupId}/name|color|order|collapsed</c>, <c>group/{groupId}/members/{x}</c></item>
/// <item><c>setting/{Name}</c>, unless the setting is <see cref="Settings.MachineLocalAttribute">machine-local</see></item>
/// <item><c>banner/{id}</c>, <c>badge/{target}/{kind}</c></item>
/// <item><c>presence/{machine}</c>: which CLI that machine's dashboard shows (<see cref="MeshPresence"/>), written only by that machine</item>
/// <item><c>chats/{machine}</c>: the chats that machine has open, ids, logins, folders, titles and statuses only (<see cref="MeshChats"/>), written only by that machine</item>
/// <item><c>queue/{sessionId}/{itemId}</c>: one prompt waiting in a CLI's queue (<see cref="PromptQueue"/>, M.ORCH-T3132)</item>
/// <item><c>queueimg/{sessionId}/{sha256}</c>: one image a queued prompt of that CLI carries, base64 (<see cref="PromptImages"/>, M.ORCH-T3333)</item>
/// </list>
/// The one UI state local to a machine, which CLI is selected or open, is never a key, and neither is ephemeral view state
/// (<see cref="Local"/>): no family has a field for it, so a key naming it is refused like any unknown key. Another machine's
/// <c>presence/</c> row only marks what it shows; it is never applied as this machine's selection.
/// </summary>
public static class MeshUiKeys
{
    /// <summary>The longest key the store holds (<c>mesh_ui_state.k</c>).</summary>
    public const int MaxLength = 400;

    public const string Sidebar = "sidebar/";
    public const string Login = "login/";
    public const string Tab = "tab/";
    public const string Group = "group/";
    public const string Setting = "setting/";
    public const string Banner = "banner/";
    public const string Badge = "badge/";
    public const string Presence = "presence/";
    public const string Chats = "chats/";
    public const string Queue = "queue/";
    public const string QueueImage = "queueimg/";

    /// <summary>Every shared key family, by its prefix.</summary>
    public static readonly IReadOnlyList<string> Families = [Sidebar, Login, Tab, Group, Setting, Banner, Badge, Presence, Chats, Queue, QueueImage];

    /// <summary>The fields a <c>login/{email}/</c> key may name: its lock, the weekly reset it was last unlocked in (M.ORCH-T2940) and its tab colour (M.ORCH-T2945).</summary>
    public static readonly IReadOnlyList<string> LoginFields = ["lock", "unlocked-week", "color"];

    /// <summary>The fields a <c>tab/{sessionId}/</c> key may name.</summary>
    public static readonly IReadOnlyList<string> TabFields = ["name", "color", "tabcolor", "alias", "order"];

    /// <summary>The fields a <c>group/{groupId}/</c> key may name besides <c>members/{x}</c>.</summary>
    public static readonly IReadOnlyList<string> GroupFields = ["name", "color", "order", "collapsed"];

    /// <summary>The fields a <c>sidebar/panel/{panel}/</c> key may name.</summary>
    public static readonly IReadOnlyList<string> PanelFields = ["collapsed", "order"];

    /// <summary>State that stays on each machine and is never a key: the selected or open CLI (open tabs, the active one,
    /// "open here"), focus, scroll, hover, half-typed text, a drag in progress and the window's geometry.</summary>
    public static readonly IReadOnlyList<string> Local =
        ["selected", "selection", "open", "active", "focus", "scroll", "hover", "draft", "drag", "window", "geometry", "size", "position", "monitor", "dpi"];

    public static string SidebarExpand(string machine, string login) => $"{Sidebar}expand/{machine}|{login}";
    public static string SidebarExpandNode(string machine) => $"{Sidebar}expand-node/{machine}";
    public static string SidebarPanel(string panel, string field) => $"{Sidebar}panel/{panel}/{field}";
    /// <summary>Where a login sits among its machine's logins in the sidebar (M.ORCH-T2947): a fractional order key.</summary>
    public static string SidebarLoginOrder(string machine, string login) => $"{Sidebar}login-order/{machine}|{login}";
    /// <summary>The sidebar's width in pixels, the same on every node (M.ORCH-T4064).</summary>
    public const string SidebarWidth = Sidebar + "width";
    /// <summary>Whether Compact layout is on: the phone layout at any width, the same on every node (M.ORCH-T4060).</summary>
    public const string SidebarCompact = Sidebar + "compact";
    public static string LoginLock(string email) => $"{Login}{email}/lock";
    public static string LoginUnlockedWeek(string email) => $"{Login}{email}/unlocked-week";
    public static string LoginColor(string email) => $"{Login}{email}/color";
    public static string TabField(string sessionId, string field) => $"{Tab}{sessionId}/{field}";
    public static string GroupField(string groupId, string field) => $"{Group}{groupId}/{field}";
    public static string GroupMember(string groupId, string member) => $"{Group}{groupId}/members/{member}";
    public static string SettingKey(string name) => Setting + name;
    public static string BannerKey(string id) => Banner + id;
    public static string BadgeKey(string target, string kind) => $"{Badge}{target}/{kind}";
    public static string PresenceKey(string machine) => Presence + machine;
    /// <summary>The chats <paramref name="machine"/> has open (<see cref="MeshChats"/>, M.ORCH-T4729).</summary>
    public static string ChatsKey(string machine) => Chats + machine;
    /// <summary>One prompt <paramref name="itemId"/> in the queue of the CLI <paramref name="sessionId"/> (<see cref="PromptQueue"/>, M.ORCH-T3132).</summary>
    public static string QueueItem(string sessionId, string itemId) => $"{Queue}{sessionId}/{itemId}";
    /// <summary>The prefix every item of <paramref name="sessionId"/>'s queue starts with.</summary>
    public static string QueuePrefix(string sessionId) => $"{Queue}{sessionId}/";
    /// <summary>The image <paramref name="sha256"/> a queued prompt of the CLI <paramref name="sessionId"/> carries (<see cref="PromptImages"/>, M.ORCH-T3333).</summary>
    public static string QueueImageKey(string sessionId, string sha256) => $"{QueueImage}{sessionId}/{sha256}";
    /// <summary>The prefix every image row of <paramref name="sessionId"/>'s queue starts with.</summary>
    public static string QueueImagePrefix(string sessionId) => $"{QueueImage}{sessionId}/";

    /// <summary>Whether <paramref name="key"/> is one of the registered shapes, each variable part non-empty and free of
    /// <c>/</c>, control characters and surrounding blanks.</summary>
    public static bool IsShared(string? key)
    {
        if (string.IsNullOrEmpty(key) || key.Length > MaxLength) return false;
        var p = key.Split('/');
        if (!p.All(Part)) return false;
        return p[0] switch
        {
            "sidebar" => p switch
            {
                [_, "expand", var pair] => pair.Split('|') is [var machine, var login] && Part(machine) && Part(login),
                [_, "expand-node", var machine] => !machine.Contains('|'),
                [_, "panel", _, var field] => PanelFields.Contains(field),
                [_, "login-order", var pair] => pair.Split('|') is [var machine, var login] && Part(machine) && Part(login),
                [_, "width" or "compact"] => true,
                _ => false,
            },
            "login" => p is [_, _, var field] && LoginFields.Contains(field),
            "tab" => p is [_, _, var field] && TabFields.Contains(field),
            "group" => p is [_, _, var field] && GroupFields.Contains(field) || p is [_, _, "members", _],
            "setting" => p is [_, var name] && Identifier(name) && !Settings.SettingScope.IsMachineLocal(name),
            "banner" => p.Length == 2,
            "badge" => p.Length == 3,
            "presence" => p.Length == 2,
            "chats" => p.Length == 2,
            "queue" => p.Length == 3,
            "queueimg" => p.Length == 3,
            _ => false,
        };
    }

    /// <summary>Throws <see cref="ArgumentException"/> unless <paramref name="key"/> <see cref="IsShared(string?)">is shared</see>.</summary>
    public static string Require(string key) => IsShared(key) ? key
        : throw new ArgumentException($"'{key}' is not a shared UI key (docs/MESH_ARCHITECTURE.md j.5)", nameof(key));

    private static bool Part(string s) => s.Length > 0 && s.Trim().Length == s.Length && !s.Any(char.IsControl);

    private static bool Identifier(string s) => char.IsAsciiLetter(s[0]) && s.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
}
