using MindAttic.Components.Electron.Host;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Ui.Contract;

namespace MindAttic.SideBar.UiHost.Handlers;

/// <summary>
/// <c>chat.launchEnv</c> (M.ORCH-T3767, docs/electron/protocol.md section 5): what Core's <see cref="ClaudeLaunchEnv.For"/> builds
/// for a login, so a chat's claude.exe starts exactly as a dashboard Claude pane on that login does, its folder trusted in that
/// login's <c>.claude.json</c> first (<see cref="ClaudeFolderTrust.BeforeStart(ClaudeLaunch)"/>, M.ORCH-T3662). A chat of another provider also gets
/// that provider's Vault key, as its pane does (<see cref="ProviderCredentials.EnvironmentFor"/>, M.ORCH-T5618). For the ChatHost only
/// (<see cref="CallerRoles.RequireChatHost"/>). The result's <see cref="ChatLaunch.Env"/> holds the login's token or the Vault key
/// in plain text: never log it or the result.
/// </summary>
internal sealed class ChatLaunchHandler(IHostCallContextAccessor calls, ClaudeLaunchEnv env)
{
    public ChatLaunch LaunchEnv(ChatLaunchEnvParams parameters)
    {
        CallerRoles.RequireChatHost(calls);
        var launch = env.For(parameters.Login, parameters.Cwd, parameters.Billing);
        ClaudeFolderTrust.BeforeStart(launch);
        var variables = new Dictionary<string, string?>(launch.Env, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in ProviderCredentials.EnvironmentFor(parameters.Provider)) variables[name] = value;
        return new ChatLaunch(launch.ClaudeExe, launch.Cwd ?? "", variables, launch.Billing, launch.SettingSources);
    }
}
