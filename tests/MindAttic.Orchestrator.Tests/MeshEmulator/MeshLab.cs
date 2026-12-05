using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Tests.MeshEmulator;

/// <summary>A clock a simulated machine reads instead of the wall clock, moved only by the test.</summary>
public sealed class FakeClock(DateTime startUtc)
{
    public DateTime UtcNow { get; private set; } = startUtc;
    public void Advance(TimeSpan by) => UtcNow += by;
    public void Skew(TimeSpan by) => UtcNow += by;
}

/// <summary>
/// The mesh emulator (M.ORCH-T2583): N simulated machines in one process, each with its own name, <see cref="MeshConfig"/>, fake
/// clock, settings and gateway folder, all sharing one throwaway database on the server this machine's mesh config names
/// (<c>MindAttic.Mesh.Test.&lt;guid&gt;</c>, made with this machine's mesh login and dropped after; never the live MindAttic.Mesh).
/// The database's own clock drives claims, so <see cref="Advance"/> moves it by shifting every stored time back. Faults: a machine
/// cut off (<see cref="SimMachine.Partitioned"/>), the database unreachable for everyone, protocol skew, a crash mid-claim (a
/// holder that never renews), a stale generation.
/// </summary>
public sealed class MeshLab : IDisposable
{
    /// <summary>A server that refuses at once: a cut-off machine fails fast instead of waiting out a TCP timeout.</summary>
    public const string Unreachable = "Server=tcp:127.0.0.1,1;Connect Timeout=1;Encrypt=False;ConnectRetryCount=0";

    public static readonly DateTime Epoch = new(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);

    private readonly List<string> dirs = [];

    public string Database { get; }
    public MeshConfig Config { get; }

    private MeshLab(MeshConfig config, string database)
    {
        Config = config;
        Database = database;
    }

    /// <summary>A lab on a fresh throwaway database, or null with why (no mesh config here, or the login can't create one).</summary>
    public static MeshLab? Create(out string? why)
    {
        why = null;
        var c = MeshConfig.Load();
        if (c is null) { why = "No mesh config on this machine (" + MeshConfig.FilePath + ")."; return null; }
        var name = "MindAttic.Mesh.Test." + Guid.NewGuid().ToString("N")[..8];
        try
        {
            using var master = new SqlConnection(new SqlConnectionStringBuilder(c.ConnectionString) { InitialCatalog = "master" }.ConnectionString);
            master.Open();
            using var command = master.CreateCommand();
            command.CommandText = $"CREATE DATABASE [{name}];";
            command.ExecuteNonQuery();
        }
        catch (SqlException ex) { why = "Can't create a throwaway mesh test database: " + ex.Message; return null; }
        return new MeshLab(c with { ConnectionString = new SqlConnectionStringBuilder(c.ConnectionString) { InitialCatalog = name }.ConnectionString }, name);
    }

    /// <summary>A simulated machine on this lab's database.</summary>
    public SimMachine Machine(string name, int lease = 10, int grace = 30, int staleSeconds = 600)
    {
        var dir = Path.Combine(Path.GetTempPath(), "mesh-emu-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        lock (dirs) dirs.Add(dir);
        return new SimMachine(this, name, lease, grace, staleSeconds, dir);
    }

    /// <summary>Machines <c>prefix-00</c> .. <c>prefix-NN</c>.</summary>
    public IReadOnlyList<SimMachine> Machines(int count, string prefix = "emu", int lease = 10, int grace = 30) =>
        [.. Enumerable.Range(0, count).Select(i => Machine($"{prefix}-{i:00}", lease, grace))];

    /// <summary>Moves the database's clock forward by <paramref name="by"/>: every stored time goes back by as much, so a lease
    /// granted now reads as granted that long ago.</summary>
    public void Advance(TimeSpan by)
    {
        var seconds = (int)by.TotalSeconds;
        Exec($"""
            IF OBJECT_ID(N'dbo.mesh_claims') IS NOT NULL
                UPDATE dbo.mesh_claims SET granted = DATEADD(SECOND, -{seconds}, granted), renewed = DATEADD(SECOND, -{seconds}, renewed),
                    expires = DATEADD(SECOND, -{seconds}, expires);
            IF OBJECT_ID(N'dbo.mesh_state') IS NOT NULL
                UPDATE dbo.mesh_state SET value_utc = DATEADD(SECOND, -{seconds}, value_utc);
            IF OBJECT_ID(N'dbo.mesh_members') IS NOT NULL
                UPDATE dbo.mesh_members SET last_seen = DATEADD(SECOND, -{seconds}, last_seen), joined = DATEADD(SECOND, -{seconds}, joined);
            IF COL_LENGTH(N'dbo.mesh_members', N'join_nonce_at') IS NOT NULL
                EXEC(N'UPDATE dbo.mesh_members SET join_nonce_at = DATEADD(SECOND, -{seconds}, join_nonce_at);');
            """);
    }

    /// <summary>Forgets any recovery mark, so a timeline starts with only leases and grace.</summary>
    public void ClearRecovered() => Exec("IF OBJECT_ID(N'dbo.mesh_state') IS NOT NULL DELETE dbo.mesh_state;");

    /// <summary>A member row speaking <paramref name="protocol"/>, seen now (protocol skew), until the returned handle is disposed.</summary>
    public IDisposable Skew(string machine, int protocol)
    {
        Machine(machine).Claims.Heartbeat("skew");
        Exec($"UPDATE dbo.mesh_members SET protocol = {protocol} WHERE machine = N'{machine}';");
        return new Undo(() => Exec($"DELETE dbo.mesh_members WHERE machine = N'{machine}';"));
    }

    public int Exec(string sql)
    {
        using var connection = new SqlConnection(Config.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteNonQuery();
    }

    public object? Scalar(string sql, string ticket)
    {
        using var connection = new SqlConnection(Config.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("@t", ticket.ToUpperInvariant());
        return command.ExecuteScalar();
    }

    /// <summary>A ticket id no other test uses, in the real shape (<c>E.MESH&lt;TAG&gt;-T&lt;digits&gt;</c>) so pins and claims
    /// read it as a ticket, not a repo name (M.ORCH-T2685).</summary>
    public static string Ticket(string tag = "") =>
        "E.MESH" + tag.ToUpperInvariant() + "-T" + Random.Shared.NextInt64(100_000_000_000, 999_999_999_999);

    public void Dispose()
    {
        lock (dirs)
            foreach (var d in dirs)
                try { Directory.Delete(d, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        SqlConnection.ClearAllPools();
        using var master = new SqlConnection(new SqlConnectionStringBuilder(Config.ConnectionString) { InitialCatalog = "master" }.ConnectionString);
        master.Open();
        using var command = master.CreateCommand();
        command.CommandText = $"ALTER DATABASE [{Database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{Database}];";
        command.ExecuteNonQuery();
    }

    private sealed class Undo(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }
}

/// <summary>One simulated machine of the mesh.</summary>
public sealed class SimMachine(MeshLab lab, string name, int lease, int grace, int staleSeconds, string gatewayDirectory)
{
    public string Name { get; } = name;
    public FakeClock Clock { get; } = new(MeshLab.Epoch);
    public string GatewayDirectory { get; } = gatewayDirectory;
    public OrchestratorSettings Settings { get; } = new()
    {
        ClaimLeaseMinutes = lease, ClaimOrphanGraceMinutes = grace, MeshPeerStaleSeconds = staleSeconds, MeshConnectTimeoutSeconds = 1,
    };

    /// <summary>Cut off from the shared database: every call on <see cref="Mesh"/> fails to connect.</summary>
    public bool Partitioned { get; set; }

    public MeshConfig Config => Partitioned ? new MeshConfig(MeshLab.Unreachable, Name) : lab.Config with { Machine = Name };

    /// <summary>This machine's claims as it reaches them now (through the partition when cut off).</summary>
    public MeshClaims Mesh => new(Config, lease, grace, Partitioned ? 1 : 0, staleSeconds);

    /// <summary>This machine's claims on the shared database, ignoring any partition.</summary>
    public MeshClaims Claims => new(lab.Config with { Machine = Name }, lease, grace, 0, staleSeconds) { IsCliAlive = _ => true };

    public MeshMembers Members => new(Config, Partitioned ? 1 : 0);

    public override string ToString() => Name;
}
