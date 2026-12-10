using System.ComponentModel;
using System.Text.Json;
using MindAttic.Orchestrator;
using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Billing;
using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Flow;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.Ui.Dashboard.Flow;
using Spectre.Console.Cli;
using MemoryLevel = MindAttic.Orchestrator.Activity.MemoryLevel;

/// <summary><c>orchestrator flow</c> (M.ORCH-T4701): <see cref="FlowHealth.Render"/> of what this process can read on its own:
/// this machine's processes, its Gateway's mesh links, the peers' summaries, the memory guard's level judged without acting, and
/// each login's use against its cutoffs. UiHost's own edges, the daemon's (they answer on the app bus) and ChatHost's running
/// turns are UiHost-only, so they are left out and the output says so. Reads only.</summary>
internal sealed class FlowCommand : Command<FlowCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--json")]
        [Description("Write the report as the flow.health slice.")]
        public bool Json { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var store = Ctx.Store();
        var s = store.TryLoadSettings(out var loaded) ? loaded : new OrchestratorSettings();
        var report = FlowHealth.Grade(Inputs(store, s, DateTimeOffset.UtcNow), FlowHealthLimits.Of(s));
        if (settings.Json)
        {
            Console.WriteLine(JsonSerializer.Serialize(FlowHealthModel.Of(report), new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
            return 0;
        }
        Console.Write(FlowHealth.Render(report));
        Console.WriteLine("  (not graded here: UiHost's own edges, the daemon's edges and ChatHost's running turns, which only UiHost holds)");
        return 0;
    }

    private static FlowHealthInputs Inputs(JsonStore store, OrchestratorSettings s, DateTimeOffset now)
    {
        var node = NodeId();
        var gateway = GatewayFlow.Process;
        gateway.Read(TimeSpan.FromSeconds(3));
        var peers = FlowBook.Default.Peers();
        var topology = FlowPeers.Topology(FlowTopologyModel.Build([], node, FlowProcesses.Local(node), gateway.Rows), peers);
        var metrics = FlowPeers.Metrics(new(now.UtcDateTime.ToString("O"),
            gateway.Rows.ToDictionary(r => r.Id.Value, r => r.Metrics, StringComparer.Ordinal)), peers, now.UtcDateTime);

        var memory = new Dictionary<string, MemoryLevel>(StringComparer.Ordinal);
        if (s.MemoryGuard && NodeAdmission.ReadMachine() is { } reading)
            memory[$"m:{node}"] = MemoryGuard.Judge(reading, s, margin: false).Level;

        return new FlowHealthInputs(topology, metrics,
            [new FlowExpectedHost($"p:{node}:uihost", Started(FlowProcesses.DiscoveryPid("uihost.json"))),
             new FlowExpectedHost($"p:{node}:chathost", Started(FlowProcesses.DiscoveryPid("chathost.json")))],
            memory, Logins(store, s, now.UtcDateTime), TurnsRunning: null, now, FlowPeers.Stale(peers, now.UtcDateTime));
    }

    /// <summary>Each signed-in login but the API key, its used percent against its cutoffs as the unattended slice works them out.</summary>
    private static List<FlowLoginUse> Logins(JsonStore store, OrchestratorSettings s, DateTime nowUtc)
    {
        IReadOnlyList<AccountRow> rows = [];
        try { rows = AccountRoster.Load(store.Db); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Data.Common.DbException) { }
        var cutoffs = UsageCutoffs.Load(store);
        var allowances = WeeklyAllowances.Active(store, nowUtc);
        return [.. new AccountDirs().All().Where(d => d.SignedIn)
            .Select(d => AccountDirs.Normalize(d.Email) ?? d.Email)
            .Where(e => !ApiKeyPerson.Is(e))
            .Distinct(StringComparer.Ordinal)
            .Select(email =>
            {
                var row = rows.FirstOrDefault(r => string.Equals(AccountDirs.Normalize(r.Email), email, StringComparison.Ordinal));
                var weeklyCutoff = WeeklyAllowances.For(allowances, email, nowUtc) is not null ? 100 : UsageCutoffs.WeeklyFor(cutoffs, email, s.WeeklyStopPercent);
                return new FlowLoginUse(email, row?.FiveHourUsedAt(nowUtc) ?? 0, UsageCutoffs.FiveHourFor(cutoffs, email, (int)s.PaceTargetPercent),
                    row?.WeekUsedAt(nowUtc) ?? 0, weeklyCutoff);
            })];
    }

    /// <summary>This node's id as the Flow slices name it: the mesh's, else the machine name.</summary>
    private static string NodeId()
    {
        try
        {
            using var key = NodeKeys.Load(NodeKeys.NodeKeyFile);
            if (key is not null) return NodeKeys.NodeId(key);
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException)
        {
        }
        return Environment.MachineName;
    }

    /// <summary>When process <paramref name="pid"/> started; null when there is no pid or it no longer runs.</summary>
    private static DateTimeOffset? Started(int? pid)
    {
        if (pid is not { } id) return null;
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(id);
            return process.HasExited ? null : new DateTimeOffset(process.StartTime);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}
