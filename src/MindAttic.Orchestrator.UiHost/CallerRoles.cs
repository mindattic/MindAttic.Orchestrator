using MindAttic.Components.Electron.Host;

namespace MindAttic.Orchestrator.UiHost;

/// <summary>
/// Who may call which UiHost method (M.ORCH-T3801, docs/electron/protocol.md section 2): the role a client declares in the
/// kit's hello (<c>role</c>, <see cref="HostSession.Role"/>). <c>host.info</c> and <c>cmd.*</c> are open to every caller;
/// a ChatHost-only method (<c>chat.launchEnv</c>, <c>usage.chatTurn</c>, <c>log.write</c>) calls <see cref="RequireChatHost"/>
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
