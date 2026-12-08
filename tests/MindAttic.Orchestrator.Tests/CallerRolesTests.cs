using Microsoft.AspNetCore.Builder;
using MindAttic.Components.Electron.Host;
using MindAttic.Components.Electron.Host.Testing;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.UiHost;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// UiHost's caller roles (M.ORCH-T3801): <c>host.info</c> and <c>cmd.*</c> answer an Electron caller, and a ChatHost-only
/// method (a test one here until <c>chat.launchEnv</c>, M.ORCH-T3767, reaches the contract) answers 1006 Forbidden to every
/// role but <c>chathost</c>, read from the kit hello's <c>role</c> through <see cref="IHostCallContextAccessor"/>.
/// </summary>
public sealed class CallerRolesTests
{
    private const string ChatHostOnly = "test.chatHostOnly";

    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    [Test]
    public async Task Host_info_and_commands_answer_an_electron_caller()
    {
        await using var host = await StartAsync();
        using var socket = await UiHostTestHost.HelloAsync(host, CallerRoles.Electron);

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
    [TestCase(CallerRoles.Test)]
    [TestCase(null)]
    public async Task A_chathost_only_method_refuses_any_other_caller(string? role)
    {
        await using var host = await StartAsync();
        using var socket = await UiHostTestHost.HelloAsync(host, role);

        await ElectronTestHost.SendAsync(socket, $$$"""{"jsonrpc":"2.0","id":2,"method":"{{{ChatHostOnly}}}","params":{}}""");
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

        await ElectronTestHost.SendAsync(socket, $$$"""{"jsonrpc":"2.0","id":2,"method":"{{{ChatHostOnly}}}","params":{}}""");
        var reply = await UiHostTestHost.ReceiveAsync(socket, frame => (int?)frame["id"] == 2);

        Assert.That((bool?)reply["result"], Is.True, reply.ToJsonString());
    }

    private Task<ElectronTestHost> StartAsync() =>
        UiHostTestHost.StartAsync(temps, map: app => app.MapMethod(ChatHostOnly, (IHostCallContextAccessor calls) =>
        {
            CallerRoles.RequireChatHost(calls);
            return true;
        }));
}
