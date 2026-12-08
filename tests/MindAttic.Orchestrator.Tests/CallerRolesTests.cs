using Microsoft.Extensions.DependencyInjection;
using MindAttic.Components.Electron.Host;
using MindAttic.Components.Electron.Host.Testing;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.UiHost;
using MindAttic.Vault.Credentials;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// UiHost's caller roles (M.ORCH-T3801): <c>host.info</c> and <c>cmd.*</c> answer each frontend (electron, tauri and maui, M.ORCH-T4163), and the ChatHost-only
/// <c>chat.launchEnv</c> (M.ORCH-T3767) answers 1006 Forbidden to every role but <c>chathost</c>, read from the kit hello's
/// <c>role</c> through <see cref="IHostCallContextAccessor"/>. The launch environment is a scratch one: made-up token and Vault
/// key, login folders and token store in a temp directory.
/// </summary>
public sealed class CallerRolesTests
{
    private const string Email = "someone@example.com";
    private const string Token = "made-up-login-token-for-tests";
    private const string VaultKey = "made-up-vault-key-for-tests";
    private static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    private static readonly string LaunchEnv =
        $$$"""{"jsonrpc":"2.0","id":2,"method":"{{{OrchestratorMethodNames.ChatLaunchEnv}}}","params":{"login":"{{{Email}}}","cwd":"C:\\repo"}}""";

    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    [TestCase(CallerRoles.Electron)]
    [TestCase(CallerRoles.Tauri)]
    [TestCase(CallerRoles.Maui)]
    public async Task Host_info_and_commands_answer_a_frontend(string role)
    {
        await using var host = await StartAsync();
        using var socket = await UiHostTestHost.HelloAsync(host, role);

        await ElectronTestHost.SendAsync(socket, """{"jsonrpc":"2.0","id":2,"method":"state.subscribe","params":{"paths":["host.info"]}}""");
        var snapshot = await UiHostTestHost.ReceiveAsync(socket, frame => (string?)frame["method"] == "state.snapshot");
        await ElectronTestHost.SendAsync(socket, $$$"""{"jsonrpc":"2.0","id":3,"method":"{{{OrchestratorMethodNames.CmdTicketsOpen}}}","params":{"id":"m.orch-t3801"}}""");
        var command = await UiHostTestHost.ReceiveAsync(socket, frame => (int?)frame["id"] == 3);

        Assert.Multiple(() =>
        {
            Assert.That((string?)snapshot["params"]!["path"], Is.EqualTo(OrchestratorStatePaths.HostInfo));
            Assert.That(snapshot["params"]!["value"], Is.Not.Null);
            Assert.That(command["result"], Is.Not.Null, command.ToJsonString());
        });
    }

    [TestCase(CallerRoles.Electron)]
    [TestCase(CallerRoles.Tauri)]
    [TestCase(CallerRoles.Maui)]
    [TestCase(CallerRoles.Test)]
    [TestCase(null)]
    public async Task A_chathost_only_method_refuses_any_other_caller(string? role)
    {
        await using var host = await StartAsync();
        using var socket = await UiHostTestHost.HelloAsync(host, role);

        await ElectronTestHost.SendAsync(socket, LaunchEnv);
        var reply = await UiHostTestHost.ReceiveAsync(socket, frame => (int?)frame["id"] == 2);

        Assert.Multiple(() =>
        {
            Assert.That((int?)reply["error"]?["code"], Is.EqualTo(JsonRpcErrorCodes.Forbidden), reply.ToJsonString());
            Assert.That((string?)reply["error"]?["data"]?["role"], Is.EqualTo(role ?? ""));
            Assert.That(reply["result"], Is.Null);
        });
    }

    [Test]
    public async Task A_chathost_only_method_answers_the_chathost()
    {
        await using var host = await StartAsync();
        using var socket = await UiHostTestHost.HelloAsync(host, CallerRoles.ChatHost);

        await ElectronTestHost.SendAsync(socket, LaunchEnv);
        var reply = await UiHostTestHost.ReceiveAsync(socket, frame => (int?)frame["id"] == 2);

        var launch = reply["result"]?.AsObject();
        Assert.That(launch, Is.Not.Null, (string?)reply["error"]?["message"]);
        var env = launch!["env"]!.AsObject();
        Assert.Multiple(() =>
        {
            Assert.That((string?)launch["claudeExe"], Is.EqualTo(@"C:\bin\claude.exe"));
            Assert.That((string?)launch["cwd"], Is.EqualTo(@"C:\repo"));
            Assert.That((string?)launch["billing"], Is.EqualTo(ClaudeLaunchEnv.Token));
            Assert.That((string?)env[LoginTokens.EnvVar], Is.EqualTo(Token));
            Assert.That(env["ANTHROPIC_API_KEY"], Is.Null, "a token login never bills a key");
            Assert.That(reply.ToJsonString(), Does.Not.Contain(VaultKey));
            Assert.That(launch["settingSources"]!.AsArray(), Is.Not.Empty);
        });
    }

    private Task<ElectronTestHost> StartAsync()
    {
        var root = temps.New();
        var tokens = new LoginTokens(new TokenStore(temps.New()));
        tokens.Save(Email, Token, Now.AddDays(-1));
        var launchEnv = new ClaudeLaunchEnv
        {
            Tokens = tokens,
            Dirs = new AccountDirs(Path.Combine(root, ".claude-accounts"), Path.Combine(root, ".claude"), Path.Combine(root, ".claude.json")),
            VaultKey = () => VaultKey, ClaudeExePath = () => @"C:\bin\claude.exe", Inherited = _ => null, UtcNow = () => Now,
        };
        return UiHostTestHost.StartAsync(temps, build: builder => builder.Services.AddSingleton(launchEnv));
    }
}
