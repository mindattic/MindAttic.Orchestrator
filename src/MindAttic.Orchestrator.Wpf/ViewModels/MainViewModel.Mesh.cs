using System.Windows.Input;
using MindAttic.Components.Wpf.Mvvm;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>One cell of the machine x login grid (M.ORCH-T2593): signed in, or "Sign in" (a button on this machine, guidance on
/// another, since a login is only ever signed in by hand on its own machine).</summary>
public sealed record MeshLoginCell(string Machine, string Login, bool SignedIn, bool Here, ICommand? SignIn)
{
    public string Text => SignedIn ? "Signed in" : "Sign in";
    public bool ShowButton => !SignedIn && Here;
    public string ToolTip => SignedIn ? $"{Login} is signed in on {Machine.ToUpperInvariant()}."
        : Here ? $"{Login} isn't signed in on this machine: sign it in here (orchestrator login --account {Login})."
        : $"{Login} isn't signed in on {Machine.ToUpperInvariant()}: on that machine, run orchestrator login --account {Login} (or Sign in on its dashboard).";
}

/// <summary>One login's row of the grid: its cells in the machines' order.</summary>
public sealed record MeshLoginRow(string Login, IReadOnlyList<MeshLoginCell> Cells);

public sealed partial class MainViewModel
{
    // ── The mesh's machine x login grid (M.ORCH-T2593) ──────────────────────
    // Read every MeshDashboardReadSeconds (Vault) on a background task started from the refresh, so neither the refresh nor the
    // UI thread ever waits on the shared database; applied with the host stats. Nothing without a mesh config.

    private Task? meshReadTask;
    private DateTime meshReadUtc = DateTime.MinValue;
    private volatile MeshLogins.Grid? meshGridRead;
    private string? meshMachineRead;

    /// <summary>Starts a read of the shared mesh database when one is due and none is running. Never waits on it.</summary>
    internal void MeshTick(OrchestratorSettings? settings)
    {
        if (settings is null || MeshConfig.Load() is not { } config)
        {
            meshGridRead = null;
            return;
        }
        if ((meshReadTask is not null && !meshReadTask.IsCompleted) ||
            DateTime.UtcNow - meshReadUtc < TimeSpan.FromSeconds(Math.Max(1, settings.MeshDashboardReadSeconds))) return;
        meshReadUtc = DateTime.UtcNow;
        meshReadTask = Task.Run(() => ReadMesh(config, settings.MeshConnectTimeoutSeconds));
    }

    private void ReadMesh(MeshConfig config, int timeoutSeconds)
    {
        try
        {
            var rows = new MeshLogins(config, timeoutSeconds).Read();
            var members = new MeshMembers(config, timeoutSeconds).List().Select(m => m.Machine);
            meshMachineRead = config.Machine;
            meshGridRead = MeshLogins.Grid.From(rows, members);
        }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException) { }
    }

    private IReadOnlyList<string> meshMachines = [];
    private IReadOnlyList<MeshLoginRow> meshLoginRows = [];

    /// <summary>The grid's column heads: every mesh machine, upper case.</summary>
    public IReadOnlyList<string> MeshMachines => meshMachines;

    /// <summary>The grid's rows: one per login any machine has, each machine's cell in <see cref="MeshMachines"/>' order.</summary>
    public IReadOnlyList<MeshLoginRow> MeshLoginRows => meshLoginRows;

    /// <summary>Whether the grid shows: this machine is in a mesh and the shared database has been read.</summary>
    public bool HasMeshLogins => meshLoginRows.Count > 0;

    internal static IReadOnlyList<MeshLoginRow> MeshRows(MeshLogins.Grid grid, string? here, Func<string, ICommand?> signIn) =>
        [.. grid.Logins.Select(login => new MeshLoginRow(login, [.. grid.Machines.Select(machine =>
        {
            var isHere = here is not null && machine.Equals(here, StringComparison.OrdinalIgnoreCase);
            var signedIn = grid.IsSignedIn(machine, login);
            return new MeshLoginCell(machine, login, signedIn, isHere, isHere && !signedIn ? signIn(login) : null);
        })]))];

    private void ApplyMesh()
    {
        var grid = meshGridRead;
        var machines = grid?.Machines.Select(m => m.ToUpperInvariant()).ToList() ?? [];
        var rows = grid is null ? [] : MeshRows(grid, meshMachineRead, login => new RelayCommand(async () => await SignInOwnAsync(login)));
        if (machines.SequenceEqual(meshMachines) && rows.Select(r => (r.Login, string.Join(",", r.Cells.Select(c => c.SignedIn))))
                .SequenceEqual(meshLoginRows.Select(r => (r.Login, string.Join(",", r.Cells.Select(c => c.SignedIn)))))) return;
        meshMachines = machines;
        meshLoginRows = rows;
        Raise(nameof(MeshMachines));
        Raise(nameof(MeshLoginRows));
        Raise(nameof(HasMeshLogins));
    }
}
