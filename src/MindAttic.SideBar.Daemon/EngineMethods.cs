using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using MindAttic.SideBar.Engine;
using MindAttic.SideBar.Engine.Contract;

namespace MindAttic.SideBar.Engine;

/// <summary>The Engine API's methods (docs/SERVICES.md, "Engine API"), run in the daemon.</summary>
internal sealed class EngineMethods(EngineCliOwner owner, EngineSignIns signIns) : IEngineMethods
{
    private static readonly DateTime Started = Process.GetCurrentProcess().StartTime.ToUniversalTime();

    public Task<EnginePing> PingAsync(EnginePingParams parameters, CancellationToken cancellationToken) =>
        Task.FromResult(new EnginePing(EngineEndpoint.ApiVersion,
            Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0",
            Environment.ProcessId, Started.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture), Environment.MachineName));

    public Task<EngineLogins> LoginsListAsync(EngineLoginsListParams parameters, CancellationToken cancellationToken) =>
        Task.Run(() => EngineCatalog.Logins(), cancellationToken);

    public Task<EngineSignInStarted> LoginsSignInAsync(EngineLoginsSignInParams parameters, CancellationToken cancellationToken) =>
        Task.Run(() => signIns.Start(parameters.Email), cancellationToken);

    public Task<EngineSignInState> LoginsSignInStateAsync(EngineLoginsSignInStateParams parameters, CancellationToken cancellationToken) =>
        Task.Run(() => signIns.State(parameters.Id), cancellationToken);

    public Task<EngineProjects> ProjectsListAsync(EngineProjectsListParams parameters, CancellationToken cancellationToken) =>
        Task.Run(EngineCatalog.Projects, cancellationToken);

    public Task<EngineCliStarted> CliStartAsync(EngineCliStartParams parameters, CancellationToken cancellationToken) =>
        owner.StartAsync(parameters, cancellationToken);

    public Task<EngineCliStopped> CliStopAsync(EngineCliStopParams parameters, CancellationToken cancellationToken) =>
        Task.Run(() => EngineCliOwner.Stop(parameters.Id), cancellationToken);

    public Task<EngineClis> CliListAsync(EngineCliListParams parameters, CancellationToken cancellationToken) =>
        Task.Run(EngineCliOwner.List, cancellationToken);
}
