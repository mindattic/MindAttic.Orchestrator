using System.Diagnostics;
using MindAttic.Orchestrator.Mesh.Transport;

namespace MindAttic.Orchestrator.Gateway;

/// <summary>
/// The file-transfer and deploy channels on this node's mesh links (M.ORCH-T3703): files any member sends land in
/// <c>mesh-inbox\&lt;peer&gt;</c> under the Gateway's data folder; builds only issuers send are staged under <c>mesh-deploy</c>, checked
/// file by file against their manifest and then handed to this node's existing update path, <c>orchestrator node update --app
/// --commit</c> here (update-node-app.ps1, whose run.ps1 -Redeploy keeps the busy gate and the TermHosts alive).
/// </summary>
internal static class GatewayDeployChannel
{
    public static void Register(ChannelRegistry channels, string dataDir, Action<string> log)
    {
        var roster = new RosterStore(RosterStore.DefaultFile);
        var deploy = DeployOptions.Default;
        FileTransfer.Register(channels, Path.Combine(dataDir, "mesh-inbox"), deploy.Files, log);
        DeployChannel.Register(channels, DeployChannel.FromIssuers(() => roster.Roster), Path.Combine(dataDir, "mesh-deploy"), deploy,
            (manifest, _, cancel) => UpdateAsync(manifest, deploy.ApplyTimeout, log, cancel), log);
    }

    private static async Task<int> UpdateAsync(DeployManifest manifest, TimeSpan timeout, Action<string> log, CancellationToken cancel)
    {
        var exe = TicketsRunner.OrchestratorExe() ?? throw new FileNotFoundException("no orchestrator CLI here to run node update");
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true };
        foreach (var a in new[] { "node", "update", "--app", manifest.App, "--commit", manifest.Commit }) psi.ArgumentList.Add(a);
        psi.Environment["NO_COLOR"] = "1";
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("node update didn't start");
        process.StandardInput.Close();
        log($"deploy: node update --app {manifest.App} --commit {manifest.Commit} (v{manifest.Version}) started");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(timeout);
        try { await process.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            log($"deploy: node update ran past {timeout.TotalMinutes:0} minutes; its log is in the Setup temp folder");
            return -1;
        }
        return process.ExitCode;
    }
}
