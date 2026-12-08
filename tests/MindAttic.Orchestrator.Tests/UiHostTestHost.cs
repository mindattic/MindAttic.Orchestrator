using System.Net.WebSockets;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using MindAttic.Components.Electron.Host.Testing;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.UiHost;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>UiHost as <see cref="UiHostStartup.Configure"/> wires it, on the kit's in-memory <see cref="ElectronTestHost"/>.</summary>
internal static class UiHostTestHost
{
    public static readonly UiHostOptions Options = new(TimeSpan.FromMinutes(10));

    /// <summary>The host with <paramref name="build"/>'s registrations after UiHost's own and <paramref name="map"/> after the kit's.
    /// Its <see cref="DashboardModel"/> reads no login cards (M.ORCH-T4020) and no mesh (M.ORCH-T4030), so no test builds a snapshot from this machine.</summary>
    public static Task<ElectronTestHost> StartAsync(Action<WebApplicationBuilder>? build = null, Action<WebApplication>? map = null) =>
        ElectronTestHost.StartAsync(
            host => UiHostStartup.ConfigureHost(host, Options),
            builder =>
            {
                UiHostStartup.AddServices(builder, Options);
                builder.Services.AddSingleton(services => new DashboardModel(new ThreadPoolUiScheduler(),
                    services.GetRequiredService<JsonStore>(), services.GetRequiredService<OrchestratorOptions>()) { ReadLoginCards = static _ => null, ReadMesh = static _ => null, ReadNotices = static (_, _) => null, ReadInbox = static (_, _) => null, ReadConsents = static _ => [], ReadPresence = static _ => null, FollowStatus = static (_, _) => Task.CompletedTask });
                build?.Invoke(builder);
            },
            map);

    /// <summary>The host with its <see cref="DashboardModel"/> over a store and workspace in a new directory of <paramref name="temps"/>.</summary>
    public static Task<ElectronTestHost> StartAsync(TempDirs temps, Action<WebApplicationBuilder>? build = null, Action<WebApplication>? map = null)
    {
        var dir = temps.New();
        return StartAsync(builder =>
        {
            builder.Services.AddSingleton(new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir })
                { ReadLoginCards = static _ => null, ReadMesh = static _ => null, ReadNotices = static (_, _) => null, ReadInbox = static (_, _) => null, ReadConsents = static _ => [], ReadPresence = static _ => null, FollowStatus = static (_, _) => Task.CompletedTask });
            build?.Invoke(builder);
        }, map);
    }

    /// <summary>Completes <c>session.hello</c> as <paramref name="role"/> and checks it was answered.</summary>
    public static async Task<WebSocket> HelloAsync(ElectronTestHost host, string? role = null)
    {
        var (socket, hello) = await host.HelloAsync(role);
        Assert.That(hello, Is.Not.Null);
        return socket;
    }

    /// <summary>The first frame <paramref name="match"/> accepts, skipping the others (e.g. a hello's own snapshots).</summary>
    public static async Task<JsonObject> ReceiveAsync(WebSocket socket, Func<JsonObject, bool> match)
    {
        while (true)
        {
            var received = await ElectronTestHost.ReceiveAsync(socket, TimeSpan.FromSeconds(5));
            Assert.That(received.Message, Is.Not.Null, $"closed {received.CloseCode} {received.CloseReason}");
            var frame = received.Message!.AsObject();
            if (match(frame)) return frame;
        }
    }
}
