using MindAttic.Orchestrator.Setup;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary><c>orchestrator db local-check</c> (M.ORCH-T3230): a clean machine finds nothing; a dirty one names every session,
/// variable, Vault entry and database.json that still opens a local database, never a value.</summary>
public sealed class LocalSqlCheckTests
{
    private sealed class FakeLocalDb(string list, Dictionary<string, string> infos) : IProcessRunner
    {
        public ProcessResult Run(string file, IReadOnlyList<string> args, TimeSpan timeout) =>
            args.Count == 1 ? new(0, list, "", false) : new(0, infos[args[1]], "", false);
    }

    private static readonly IReadOnlyDictionary<string, string> NoVariables = new Dictionary<string, string>();

    private static LocalSqlCheck Make(
        Func<string, IReadOnlyList<LocalSqlCheck.Session>>? sessions = null, IProcessRunner? runner = null,
        IReadOnlyDictionary<string, string>? user = null, IReadOnlyDictionary<string, string>? machine = null,
        IReadOnlyList<(string, string)>? vault = null, string? server = null) => new()
    {
        Sessions = sessions ?? (_ => []),
        Runner = runner ?? new FakeLocalDb("", []),
        UserVariables = () => user ?? NoVariables,
        MachineVariables = () => machine ?? NoVariables,
        VaultEntries = () => vault ?? [],
        OrchestratorServer = () => server,
    };

    [Test]
    public void ACleanMachineFindsNothing() =>
        Assert.That(Make(
            user: new Dictionary<string, string> { ["ConnectionStrings__Prose"] = "Server=tcp:mindattic-01,1433;Database=Prose;Password=hunter2" },
            vault: [("Prose", "mindattic-01")], server: "mindattic-01",
            runner: new FakeLocalDb("Stopped1\n", new() { ["Stopped1"] = "State: Stopped" })).Run(), Is.Empty);

    [Test]
    public void ADirtyMachineNamesEverythingAndNoValues()
    {
        var runner = new FakeLocalDb("MSSQLLocalDB\nOld\n", new() { ["MSSQLLocalDB"] = "Name: x\nState:  Running", ["Old"] = "State: Stopped" });
        var queried = new List<string>();
        var found = Make(
            sessions: s =>
            {
                queried.Add(s);
                return [new LocalSqlCheck.Session("Ssms", "SNOWCRASH", @"MA\ryan", "Prose")];
            },
            runner: runner,
            user: new Dictionary<string, string> { ["ConnectionStrings__Local"] = @"Server=(localdb)\MSSQLLocalDB;Database=A;Password=hunter2", ["PATH"] = "." },
            machine: new Dictionary<string, string> { ["ConnectionStrings__Mach"] = "Data Source=127.0.0.1,1433;Initial Catalog=B" },
            vault: [("Prose", "localhost"), ("Far", "mindattic-01")],
            server: ".").Run();

        Assert.That(queried, Is.EqualTo(new[] { ".", @"(localdb)\MSSQLLocalDB" }));
        Assert.That(found.Select(f => (f.Source, f.Detail)), Is.EqualTo(new[]
        {
            ("MSSQLSERVER session", @"Ssms from SNOWCRASH as MA\ryan on Prose"),
            ("LocalDB MSSQLLocalDB session", @"Ssms from SNOWCRASH as MA\ryan on Prose"),
            ("user variable", "ConnectionStrings__Local"),
            ("machine variable", "ConnectionStrings__Mach"),
            ("Vault Databases", "Prose"),
            ("database.json", "SqlServer"),
        }));
        Assert.That(string.Join(' ', found.Select(f => f.Detail)), Does.Not.Contain("hunter2"));
    }

    [TestCase(".", true)]
    [TestCase("(local)", true)]
    [TestCase(@"(localdb)\MSSQLLocalDB", true)]
    [TestCase("tcp:localhost,1433", true)]
    [TestCase(@"LOCALHOST\SQLEXPRESS", true)]
    [TestCase("127.0.0.1", true)]
    [TestCase("mindattic-01", false)]
    [TestCase("tcp:100.64.0.1,1433", false)]
    public void IsLocalTellsThisMachineFromAnother(string server, bool local) => Assert.That(LocalSqlCheck.IsLocal(server), Is.EqualTo(local));
}
