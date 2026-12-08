using MindAttic.Components.Electron.Host;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Ui.Contract;

namespace MindAttic.Orchestrator.UiHost.Handlers;

/// <summary>
/// <c>chat.launchEnv</c> (M.ORCH-T3767, docs/electron/protocol.md section 5): what Core's <see cref="ClaudeLaunchEnv.For"/> builds
/// for a login, so a chat's claude.exe starts exactly as a dashboard Claude pane on that login does. For the ChatHost only
/// (<see cref="CallerRoles.RequireChatHost"/>). The result's <see cref="ChatLaunch.Env"/> holds the login's token or the Vault key
/// in plain text: never log it or the result.
/// </summary>
internal sealed class ChatLaunchHandler(IHostCallContextAccessor calls, ClaudeLaunchEnv env)
{
    public ChatLaunch LaunchEnv(ChatLaunchEnvParams parameters)
    {
        CallerRoles.RequireChatHost(calls);
        var launch = env.For(parameters.Login, parameters.Cwd, parameters.Billing);
        return new ChatLaunch(launch.ClaudeExe, launch.Cwd ?? "", launch.Env, launch.Billing, launch.SettingSources);
    }
}
