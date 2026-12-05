using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// The organization tables shared through the mesh connection (M.ORCH-T2580, docs/MESH_ARCHITECTURE.md a): <c>members</c>,
/// <c>organizations</c> and <c>org_members</c> live in the shared mesh database once this machine has a mesh config, so they
/// read the same on every machine. The first time a machine opens them there, its own rows the shared tables don't have yet are
/// copied across, once (marked in <c>mesh_state</c> under the machine's name); rows already shared are never overwritten. From
/// schema <see cref="AgentsVersion"/> the <c>agents</c> table (<see cref="Sessions.AgentBook"/>) is shared the same way, its rows
/// copied once under a mark of their own (M.ORCH-T3046); on an older shared database it stays in each machine's own store.
/// </summary>
public static class MeshOrgTables
{
    /// <summary>The tables shared in a mesh, the rest of the orchestrator's store staying on each machine.</summary>
    public static readonly string[] Tables = ["members", "organizations", "org_members", "agents"];

    /// <summary>The mesh schema version that adds the shared <c>agents</c> table (M.ORCH-T3046).</summary>
    public const int AgentsVersion = 11;

    /// <summary>Each organization table's key, which the first-join copy matches rows on.</summary>
    private static readonly (string Table, string[] Keys)[] Keys =
        [("members", ["email"]), ("organizations", ["id"]), ("org_members", ["provider", "login"])];

    /// <summary>The <c>agents</c> table's key, copied in under its own mark once the shared database has it.</summary>
    private static readonly (string Table, string[] Keys)[] AgentKeys = [("agents", ["id"])];

    /// <summary>How long a connection to the shared database waits to connect: the Vault's <c>MeshConnectTimeoutSeconds</c>,
    /// set from the settings each time they're loaded (<see cref="JsonStore.LoadSettings"/>).</summary>
    public static int ConnectTimeoutSeconds { get; set; } = new OrchestratorSettings().MeshConnectTimeoutSeconds;

    private static readonly ConcurrentDictionary<string, bool> Ready = new(StringComparer.Ordinal);

    /// <summary>Notes <paramref name="ready"/> as set up, keeping at most <see cref="CacheBound.Max"/> (M.ORCH-T3188); a
    /// dropped one is just set up again on its next open.</summary>
    internal static void MarkReady(string ready)
    {
        Ready[ready] = true;
        CacheBound.Trim(Ready, ready);
    }

    /// <summary>How many connections are noted as set up.</summary>
    internal static int ReadyCount => Ready.Count;

    /// <summary>An open connection to the shared tables, created (and this machine's rows copied in, once) the first time in each
    /// process. Throws <see cref="SqlException"/> when the shared database can't be reached.</summary>
    public static SqlConnection Open(MeshConfig config, OrchestratorDb local)
    {
        var connection = new SqlConnection(ConnectTimeoutSeconds > 0
            ? new SqlConnectionStringBuilder(config.ConnectionString) { ConnectTimeout = ConnectTimeoutSeconds }.ConnectionString
            : config.ConnectionString);
        try
        {
            connection.Open();
            var ready = config.ConnectionString + "\n" + config.Machine + "\n" + local.Path;
            if (!Ready.ContainsKey(ready))
            {
                MeshSchema.Ensure(connection, config.ConnectionString);
                Seed(connection, SeededName(config.Machine), local, Keys);
                if (SharesAgents(config)) Seed(connection, AgentsSeededName(config.Machine), local, AgentKeys);
                MarkReady(ready);
            }
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Takes the shared tables' one write lock for <paramref name="tx"/>, so two machines changing them at once queue
    /// instead of saving over each other.</summary>
    public static void Lock(DbConnection connection, DbTransaction tx)
    {
        using var command = Sql.Command(connection, tx,
            "DECLARE @r int; EXEC @r = sp_getapplock @Resource = N'MindAttic.Mesh.org.write', @LockMode = N'Exclusive', " +
            "@LockOwner = N'Transaction', @LockTimeout = @timeout; SELECT @r;", ("@timeout", OrchestratorDb.BusyTimeoutMs));
        if (Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) < 0)
            throw new IOException("The mesh's shared organization tables stayed busy past their timeout.");
    }

    /// <summary>The <c>mesh_state</c> row that says <paramref name="machine"/>'s rows were copied in.</summary>
    internal static string SeededName(string machine) => "org_seeded:" + (machine.Length > 53 ? machine[..53] : machine);

    /// <summary>The <c>mesh_state</c> row that says <paramref name="machine"/>'s agents were copied in.</summary>
    internal static string AgentsSeededName(string machine) => "agents_seeded:" + (machine.Length > 50 ? machine[..50] : machine);

    /// <summary>Whether <paramref name="config"/>'s shared database, as <see cref="Open"/> found it, holds the <c>agents</c> table.</summary>
    public static bool SharesAgents(MeshConfig config) => MeshSchema.Has(config.ConnectionString, AgentsVersion);

    /// <summary>Copies <paramref name="local"/>'s rows of <paramref name="tables"/> that the shared database doesn't have
    /// yet, once per machine (the <c>mesh_state</c> row <paramref name="name"/>): a machine joining later adds what only it knew,
    /// and never overwrites what's already shared.</summary>
    private static void Seed(SqlConnection connection, string name, OrchestratorDb local, (string Table, string[] Keys)[] tables)
    {
        if (Sql.Scalar(connection, null, "SELECT COUNT(*) FROM dbo.mesh_state WHERE name = @name;", ("@name", name)) is { } n
            && Convert.ToInt64(n, System.Globalization.CultureInfo.InvariantCulture) > 0) return;
        List<(string Table, string[] Keys, List<(string Column, object? Value)[]> Rows)> rows;
        using (var source = local.OpenData())
            rows = [.. tables.Select(k => (k.Table, k.Keys, Sql.Read(source, null, $"SELECT * FROM {k.Table};",
                r => Enumerable.Range(0, r.FieldCount).Select(i => (r.GetName(i), r.IsDBNull(i) ? null : r.GetValue(i))).ToArray())))];
        using var tx = connection.BeginTransaction();
        Lock(connection, tx);
        if (Convert.ToInt64(Sql.Scalar(connection, tx, "SELECT COUNT(*) FROM dbo.mesh_state WHERE name = @name;", ("@name", name)),
                System.Globalization.CultureInfo.InvariantCulture) > 0) return;
        foreach (var (table, keys, tableRows) in rows)
            foreach (var row in tableRows)
                Sql.InsertIfMissing(connection, tx, table, keys, row);
        Sql.Run(connection, tx, "INSERT INTO dbo.mesh_state (name, value_utc) VALUES (@name, SYSUTCDATETIME());", ("@name", name));
        tx.Commit();
    }
}
