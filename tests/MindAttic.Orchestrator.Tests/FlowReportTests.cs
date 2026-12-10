using Microsoft.Extensions.DependencyInjection;
using MindAttic.Components.Electron.Host;
using MindAttic.Components.Electron.Host.Testing;
using MindAttic.Orchestrator.Flow;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.UiHost;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// UiHost's <c>flow.report</c> (M.ORCH-T4697): the ChatHost's report lands in <see cref="ChatHostFlow"/>'s registry and is answered
/// with the next interval; any other caller gets 1006 Forbidden, as <see cref="CallerRolesTests"/> checks for <c>chat.launchEnv</c>.
/// </summary>
public sealed class FlowReportTests
{
    private static readonly string Report =
        $$$"""{"jsonrpc":"2.0","id":2,"method":"{{{OrchestratorMethodNames.FlowReport}}}","params":{"chatsOpen":3,"turnsRunning":1,"heldMessages":2,"waitingAsks":1,"eventsTotal":40,"messagesTotal":7,"atUtc":"2026-12-10T12:00:00Z"}}""";

    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    [Test]
    public async Task A_chathost_report_updates_the_registry()
    {
        var flow = new ChatHostFlow(new FlowRegistry(FlowOptions.Default), "node");
        await using var host = await UiHostTestHost.StartAsync(temps, build: builder => builder.Services.AddSingleton(flow));
        using var socket = await UiHostTestHost.HelloAsync(host, CallerRoles.ChatHost);

        await ElectronTestHost.SendAsync(socket, Report);
        var reply = await UiHostTestHost.ReceiveAsync(socket, frame => (int?)frame["id"] == 2);

        var totals = flow.Registry.Counters.Single(counter => counter.Id == flow.Edge).Totals;
        Assert.Multiple(() =>
        {
            Assert.That((int?)reply["result"]?["intervalMs"], Is.EqualTo(new OrchestratorSettings().ChatHostFlowReportMs), reply.ToJsonString());
            Assert.That(flow.Latest?.ChatsOpen, Is.EqualTo(3));
            Assert.That(flow.Latest?.WaitingAsks, Is.EqualTo(1));
            Assert.That(totals.MessagesReceived, Is.EqualTo(40));
            Assert.That(totals.MessagesSent, Is.EqualTo(7));
        });
    }

    [Test]
    public async Task An_electron_caller_is_refused()
    {
        var flow = new ChatHostFlow(new FlowRegistry(FlowOptions.Default), "node");
        await using var host = await UiHostTestHost.StartAsync(temps, build: builder => builder.Services.AddSingleton(flow));
        using var socket = await UiHostTestHost.HelloAsync(host, CallerRoles.Electron);

        await ElectronTestHost.SendAsync(socket, Report);
        var reply = await UiHostTestHost.ReceiveAsync(socket, frame => (int?)frame["id"] == 2);

        Assert.Multiple(() =>
        {
            Assert.That((int?)reply["error"]?["code"], Is.EqualTo(JsonRpcErrorCodes.Forbidden), reply.ToJsonString());
            Assert.That(flow.Latest, Is.Null);
            Assert.That(flow.Registry.Counters, Is.Empty);
        });
    }
}
