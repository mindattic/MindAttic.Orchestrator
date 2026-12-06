using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Setup;
using Spectre.Console.Cli;

/// <summary><c>orchestrator mesh store-cutover &lt;machine&gt;</c> (M.ORCH-T3299): that peer's gateway runs <c>orchestrator db cutover
/// --yes</c> there, on this machine's peer key, so its store moves to mindattic-01 with nobody at it; prints the peer's report and
/// exits with its exit code (2 when the peer couldn't be asked).</summary>
internal sealed class MeshStoreCutoverCommand : AsyncCommand<MeshStoreCutoverCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<MACHINE>")]
        [System.ComponentModel.Description("The mesh peer whose store moves, by machine name.")]
        public string Machine { get; init; } = "";
    }

    public override Task<int> ExecuteAsync(CommandContext context, Settings settings) =>
        MeshStoreStatusCommand.AskAsync(settings.Machine, cutover: true);
}

/// <summary><c>orchestrator mesh store-status &lt;machine&gt;</c> (M.ORCH-T3299): bare <c>orchestrator db</c> on that peer through its
/// gateway, where its data is and each table's rows; read-only.</summary>
internal sealed class MeshStoreStatusCommand : AsyncCommand<MeshStoreStatusCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<MACHINE>")]
        [System.ComponentModel.Description("The mesh peer to read, by machine name.")]
        public string Machine { get; init; } = "";
    }

    public override Task<int> ExecuteAsync(CommandContext context, Settings settings) => AskAsync(settings.Machine, cutover: false);

    internal static async Task<int> AskAsync(string machine, bool cutover)
    {
        var store = Ctx.Store();
        var s = store.LoadSettings();
        if (MeshCompareCommand.ResolvePeer(s, machine, cutover ? "cut over" : "read") is not { } remote) return 2;
        using var client = new GatewayClient(remote, () => GatewayRemotes.Find(store.LoadSettings().Gateway, remote.Name), () => MeshJoin.NoteRefused(store, remote.Name));
        // The peer's gateway lets the cutover run MeshStoreCutoverTimeoutSeconds; allow for the trip as well.
        var timeout = TimeSpan.FromSeconds(cutover ? s.MeshStoreCutoverTimeoutSeconds : s.MeshCaptureTimeoutSeconds) + TimeSpan.FromSeconds(30);
        var (exit, output, error) = await client.StoreAsync(cutover ? s.MeshStoreCutoverTimeoutSeconds : null, timeout, CancellationToken.None);
        if (exit is not { } code)
        {
            Console.Error.WriteLine($"{remote.Name} couldn't be asked: {error}.");
            return 2;
        }
        Console.Write(output.EndsWith('\n') ? output : output + Environment.NewLine);
        return code;
    }
}
