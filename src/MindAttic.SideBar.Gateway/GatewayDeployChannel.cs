using System.Diagnostics;
using System.Text.Json;
using MindAttic.SideBar.Mesh.Transport;

namespace MindAttic.SideBar.Gateway;

/// <summary>
/// The file-transfer and deploy channels on this node's mesh links (M.ORCH-T3703): files any member sends land in
/// <c>mesh-inbox\&lt;peer&gt;</c> under the Gateway's data folder; builds only issuers send are staged under
/// <c>mesh-deploy\&lt;app&gt;-&lt;commit&gt;</c>, checked file by file against their manifest and then installed from there by
/// <c>orchestrator node update --app --commit --staged</c> (update-node-app.ps1 -Staged, whose run.ps1 -Staged checks the build
/// against <c>&lt;folder&gt;.manifest.json</c> again and installs it without building, keeping the busy gate and the CliHosts alive,
/// M.ORCH-T3799, M.ORCH-T3815).
/// </summary>
internal static class GatewayDeployChannel
{
    public static void Register(ChannelRegistry channels, string dataDir, DeployOptions deploy, Action<string> log)
    {
        var roster = new RosterStore(RosterStore.DefaultFile);
        FileTransfer.Register(channels, Path.Combine(dataDir, FileTransfer.InboxFolder), deploy.Files, log);
        DeployChannel.Register(channels, DeployChannel.FromIssuers(() => roster.Roster), Path.Combine(dataDir, "mesh-deploy"), deploy,
            (manifest, folder, cancel) => InstallStagedAsync(manifest, folder, (args, c) => RunAsync(args, deploy.ApplyTimeout, log, c), log, cancel), log);
    }

    /// <summary>The CLI arguments that install the build staged in <paramref name="folder"/> rather than building its commit.</summary>
    internal static string[] StagedInstallArgs(DeployManifest manifest, string folder) =>
        ["node", "update", "--app", manifest.App, "--commit", manifest.Commit, "--staged", folder];

    /// <summary>Writes <paramref name="manifest"/> beside <paramref name="folder"/> as run.ps1 -Staged reads it, drops the empty
    /// partial-file folder the transfers left (run.ps1 refuses a file the manifest doesn't name), and runs the staged install.</summary>
    internal static async Task<int> InstallStagedAsync(DeployManifest manifest, string folder,
        Func<string[], CancellationToken, Task<int>> run, Action<string> log, CancellationToken cancel)
    {
        var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
        await File.WriteAllBytesAsync(root + ".manifest.json", JsonSerializer.SerializeToUtf8Bytes(manifest, ChannelFraming.Json), cancel);
        var partials = Path.Combine(root, FileTransfer.PartialFolder);
        if (Directory.Exists(partials) && !Directory.EnumerateFileSystemEntries(partials).Any()) Directory.Delete(partials);
        var args = StagedInstallArgs(manifest, root);
        log($"deploy: {string.Join(' ', args)} (v{manifest.Version}) started");
        return await run(args, cancel);
    }

    private static async Task<int> RunAsync(string[] args, TimeSpan timeout, Action<string> log, CancellationToken cancel)
    {
        var exe = TicketsRunner.OrchestratorExe() ?? throw new FileNotFoundException("no orchestrator CLI here to run node update");
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["NO_COLOR"] = "1";
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("node update didn't start");
        process.StandardInput.Close();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(timeout);
        try { await process.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException)
        {
            // Timed out or the deploy was cancelled (its link dropped): the install is ended here (M.ORCH-T5467, owner's call), or
            // the sender's retry or ssh fallback would run a second one beside it.
            try { process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            if (cancel.IsCancellationRequested)
            {
                log("deploy: cancelled; node update was ended");
                throw;
            }
            log($"deploy: node update ran past {timeout.TotalMinutes:0} minutes and was ended; its log is in the Setup temp folder");
            return -1;
        }
        return process.ExitCode;
    }
}
