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
            Interlocked.Exchange(ref meshDownSinceTicks, 0);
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
            Interlocked.Exchange(ref meshDownSinceTicks, 0);
        }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException)
        {
            Interlocked.CompareExchange(ref meshDownSinceTicks, DateTime.Now.Ticks, 0);
        }
    }

    // ── Shared database unreachable (M.ORCH-T2566, docs/MESH_ARCHITECTURE.md f) ──
    // The same background read: the first one that fails starts the banner's clock, the next one that lands clears it.

    private long meshDownSinceTicks;
    private DateTime? meshDownSince;

    /// <summary>The menu bar's banner while the shared mesh database can't be reached: since when, and that no ticket is claimed
    /// anywhere meanwhile. Empty while it answers, and outside a mesh.</summary>
    public string MeshDownText => MeshDownLine(meshDownSince);

    internal static string MeshDownLine(DateTime? since) => since is { } s ? $"Shared database unreachable since {s:HH:mm} - no new tickets" : "";

    /// <summary>What the banner's tooltip says: what stops, what carries on, and what happens once it's back.</summary>
    public string MeshDownToolTip => meshDownSince is null ? ""
        : "The mesh's shared database (MindAttic.Mesh and MindAttic.Tickets on the shared server) isn't answering. No machine claims, files or closes a " +
          "ticket until it's back; running CLIs carry on, commits and pushes still work, the tickets CLI reads from its Tickets.db copy, and each login " +
          "is paced on the offline fallback. Once it's back, each machine renews its own claims first and sets recovered_at, so no lapsed claim " +
          "is requeued before the grace after that.";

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
        var downTicks = Interlocked.Read(ref meshDownSinceTicks);
        DateTime? downSince = downTicks == 0 ? null : new DateTime(downTicks, DateTimeKind.Local);
        if (meshDownSince != downSince)
        {
            meshDownSince = downSince;
            Raise(nameof(MeshDownText));
            Raise(nameof(MeshDownToolTip));
        }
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
