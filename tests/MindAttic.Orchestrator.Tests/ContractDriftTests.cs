using System.Diagnostics;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// The generated C# and JSON Schema match contract.ts (M.ORCH-T3719): the kit's <c>mindattic-contract</c> is run on
/// src/MindAttic.Orchestrator.Contract/src/contract.ts into a temp folder and each output compared with the checked-in file.
/// Changing contract.ts without <c>npm run build</c> in that package fails it. Needs node and that package's node_modules.
/// </summary>
public sealed class ContractDriftTests
{
    private readonly TempDirs temps = new();

    [Test]
    public void Generated_contract_files_match_contract_ts()
    {
        var src = Path.Combine(RepoRoot(), "src");
        var package = Path.Combine(src, "MindAttic.Orchestrator.Contract");
        var generator = Path.Combine(package, "node_modules", "@mindattic", "electron-bridge", "bin", "mindattic-contract.mjs");
        Assert.That(File.Exists(generator), Is.True, $"{generator} is missing: run npm ci in {package}.");

        var output = temps.New();
        var psi = new ProcessStartInfo("node") { WorkingDirectory = package, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in new[] { generator, Path.Combine(package, "src", "contract.ts"), "--out", output }) psi.ArgumentList.Add(arg);
        using var node = Process.Start(psi)!;
        var stdout = node.StandardOutput.ReadToEndAsync();
        var stderr = node.StandardError.ReadToEnd();
        node.WaitForExit();
        _ = stdout.Result;
        Assert.That(node.ExitCode, Is.Zero, stderr);

        var checkedIn = new Dictionary<string, string>
        {
            ["Orchestrator.Contract.g.cs"] = Path.Combine(src, "MindAttic.Orchestrator.Core", "Ui", "Contract"),
            ["contract.schema.json"] = Path.Combine(src, "MindAttic.Orchestrator.Core", "Ui", "Contract"),
            ["Orchestrator.Methods.g.cs"] = Path.Combine(src, "MindAttic.Orchestrator.UiHost", "Contract"),
        };
        Assert.Multiple(() =>
        {
            foreach (var (file, dir) in checkedIn)
                Assert.That(File.ReadAllText(Path.Combine(dir, file)), Is.EqualTo(File.ReadAllText(Path.Combine(output, file))),
                    $"{file} is stale: run npm run build in src/MindAttic.Orchestrator.Contract and commit the result.");
        });
    }

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MindAttic.Orchestrator.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("MindAttic.Orchestrator.slnx not found above the test output folder.");
    }
}
