using MindAttic.Components.Electron.Host;
using MindAttic.Orchestrator.Ui.Contract;

namespace MindAttic.Orchestrator.UiHost;

/// <summary>
/// Who may call which UiHost method (M.ORCH-T3801, docs/electron/protocol.md section 2): the role a client declares in the
/// kit's hello (<c>role</c>, <see cref="HostSession.Role"/>). <c>host.info</c> and <c>cmd.*</c> are open to every caller;
/// a ChatHost-only method (<c>chat.launchEnv</c>, <c>log.write</c>) calls <see cref="RequireChatHost"/>
/// first, which answers the kit's <see cref="JsonRpcErrorCodes.Forbidden"/> (1006) to anyone else, the frontends included.
/// </summary>
internal static class CallerRoles
{
    /// <summary>The Electron renderer's bridge.</summary>
    public const string Electron = "electron";

    /// <summary>The Tauri shell's renderer (M.ORCH-T4163); a frontend with <see cref="Electron"/>'s rights.</summary>
    public const string Tauri = "tauri";

    /// <summary>The MAUI app (M.ORCH-T4163); a frontend with <see cref="Electron"/>'s rights.</summary>
    public const string Maui = "maui";

    /// <summary>The WPF shell (M.ORCH-T4333); a frontend with <see cref="Electron"/>'s rights.</summary>
    public const string WpfShell = "wpfshell";

    /// <summary>The Node ChatHost running the Agent SDK.</summary>
    public const string ChatHost = "chathost";

    /// <summary>A test fixture's client; held to the same rules as any caller the method doesn't name.</summary>
    public const string Test = "test";

    /// <summary>A paired remote client, as the Gateway relay (M.ORCH-T3960) declares it in hello (M.ORCH-T4761): it may call only
    /// <see cref="RemoteAllowed"/>. The kit's own <c>host.shutdown</c> and <c>state.*</c> are outside UiHost's reach, so the relay
    /// must not declare the shutdown capability.</summary>
    public const string Remote = "remote";

    /// <summary>The <c>cmd.*</c> methods a <see cref="Remote"/> caller may call: views and reads that change nothing on this machine
    /// but the caller's own view. Every other method, one added later included, is refused until it is listed here. A peer's chat
    /// (<c>/peer-chat</c>, M.ORCH-T4784) is not here and never goes through a relay: a remote caller must not drive another
    /// machine's chat through this node.</summary>
    public static readonly IReadOnlySet<string> RemoteAllowed = new HashSet<string>(StringComparer.Ordinal)
    {
        OrchestratorMethodNames.CmdTicketsExpand,
        OrchestratorMethodNames.CmdTicketsCollapse,
        OrchestratorMethodNames.CmdTicketsReveal,
        OrchestratorMethodNames.CmdSidebarSetExpanded,
        OrchestratorMethodNames.CmdSessionsPage,
        OrchestratorMethodNames.CmdNoticesDismiss,
        OrchestratorMethodNames.CmdNotificationsMarkRead,
        OrchestratorMethodNames.CmdWallWatch,
    };

    /// <summary>
    /// Refuses a <see cref="Remote"/> caller any method not in <see cref="RemoteAllowed"/> with <see cref="JsonRpcErrorCodes.Forbidden"/>
    /// (1006, <c>{ role, allowed }</c>) and one log line naming the session and the method, never the params. Every other role passes
    /// unchanged. <see cref="OrchestratorMethods"/> calls it as the kit creates it for each call, so every contract method is covered.
    /// </summary>
    public static void RefuseRemote(IHostCallContextAccessor calls)
    {
        if (calls.Context is not { } call || !string.Equals(call.Role, Remote, StringComparison.OrdinalIgnoreCase)) return;
        if (RemoteAllowed.Contains(call.Method)) return;
        call.Services.GetService<ILoggerFactory>()?.CreateLogger(typeof(CallerRoles).FullName!)
            .LogWarning("Refused {Method} to remote session {SessionId}: not on the remote allow-list", call.Method, call.Session.Id);
        throw new HostMethodException(JsonRpcErrorCodes.Forbidden, $"{call.Method} is not allowed for a remote caller.",
            new { role = call.Role, allowed = RemoteAllowed.Order(StringComparer.Ordinal).ToArray() });
    }

    /// <summary>
    /// Refuses the call this scope serves with <see cref="JsonRpcErrorCodes.Forbidden"/> unless its session declared
    /// <see cref="ChatHost"/>. A contract implementation takes <see cref="IHostCallContextAccessor"/> in its constructor and
    /// calls this at the top of each ChatHost-only method.
    /// </summary>
    public static void RequireChatHost(IHostCallContextAccessor calls)
    {
        var call = calls.Context ?? throw new InvalidOperationException("A ChatHost-only method ran outside a host call.");
        call.RequireRole(ChatHost);
    }
}
