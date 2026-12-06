using System.Diagnostics;
using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Settings;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The SQL Server store's connect bounds over the WAN (M.ORCH-T3222): an unreachable server fails within the timeout
/// x (1 + retries), logged once per outage by server and database, never by its connection string.</summary>
[NonParallelizable]
public sealed class OrchestratorServerReachTests
{
    // A black-hole address: nothing answers, so each attempt waits out its timeout.
    private const string Unreachable = "tcp:10.255.255.1,1433";

    private Action<string> report = null!;

    [SetUp]
    public void SetUp() => report = OrchestratorServer.Report;

    [TearDown]
    public void TearDown()
    {
        OrchestratorServer.Report = report;
        OrchestratorServer.Apply(new OrchestratorSettings());
    }

    private static string Connection(string database, string password = "") => new SqlConnectionStringBuilder
    {
        DataSource = Unreachable,
        InitialCatalog = database,
        UserID = "mesh_test",
        Password = password,
        Encrypt = false,
        ConnectTimeout = 60,
    }.ConnectionString;

    [Test]
    public void AnUnreachableServerFailsWithinTheTimeoutTimesTheTries()
    {
        OrchestratorServer.Report = _ => { };
        OrchestratorServer.Apply(new OrchestratorSettings { OrchestratorSqlConnectTimeoutSeconds = 1, OrchestratorSqlRetries = 1 });
        var server = new OrchestratorServer(Connection("T3222.Bound." + Guid.NewGuid().ToString("N")));
        Assert.That(new SqlConnectionStringBuilder(server.BoundedConnectionString).ConnectTimeout, Is.EqualTo(1));

        var clock = Stopwatch.StartNew();
        Assert.That(() => server.Open(), Throws.Exception);
        // Two attempts of a second each and the second between them, with room for a slow machine; never the string's own 60.
        Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(1 * 2 + 1 + 10)));
    }

    [Test]
    public void TheOutageIsLoggedOnceByServerAndDatabaseNeverTheConnectionString()
    {
        var lines = new List<string>();
        OrchestratorServer.Report = lines.Add;
        OrchestratorServer.Apply(new OrchestratorSettings { OrchestratorSqlConnectTimeoutSeconds = 1, OrchestratorSqlRetries = 0 });
        var database = "T3222.Log." + Guid.NewGuid().ToString("N");
        const string password = "pw-T3222-never-shown";
        var server = new OrchestratorServer(Connection(database, password));

        Assert.That(() => server.Open(), Throws.Exception);
        Assert.That(() => server.Open(), Throws.Exception);

        Assert.That(lines, Has.Count.EqualTo(1), "one line per outage, not per call");
        Assert.That(lines[0], Does.Contain(Unreachable).And.Contain(database));
        Assert.That(lines[0], Does.Not.Contain(password).And.Not.Contain("Password").And.Not.Contain("User ID").And.Not.Contain("mesh_test"));
    }
}
