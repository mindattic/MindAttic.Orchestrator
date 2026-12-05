using System.Text.Json;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// <c>orchestrator mesh mirror-check &lt;node&gt; [--json]</c> (M.ORCH-T3105): proves two viewers of one CLI on a mesh peer see the same
/// terminal, by running <see cref="MirrorCheck"/> over the peer's gateway on this machine's peer key (<see cref="GatewayMirrorTransport"/>):
/// a probe session there, two viewers from here, a nonce typed through one seen live in the other, in a fresh attach's replay, the
/// Typing frame naming this machine, and the typist's own echo within <c>MirrorEchoMaxMs</c>; each step gets
/// <c>MirrorCheckTimeoutSeconds</c>. Prints each step (<c>--json</c>, the result). Exit 2 naming the first failing step; 1 when the
/// node can't be resolved.
/// </summary>
internal sealed class MeshMirrorCheckCommand : AsyncCommand<MeshMirrorCheckCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[NODE]")]
        [System.ComponentModel.Description("The mesh peer to check, by machine name; the one paired peer when left out.")]
        public string? Node { get; init; }

        [CommandOption("--json")]
        [System.ComponentModel.Description("Print the result (every step, the nonce, the echo time) as JSON.")]
        public bool Json { get; init; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings)
    {
        var store = Ctx.Store();
        var s = store.LoadSettings();
        if (MeshCompareCommand.ResolvePeer(s, settings.Node, "check") is not { } remote) return 1;
        using var client = new GatewayClient(remote, () => GatewayRemotes.Find(store.LoadSettings().Gateway, remote.Name), () => MeshJoin.NoteRefused(store, remote.Name));
        var result = await MirrorCheck.RunAsync(new GatewayMirrorTransport(client), TimeSpan.FromSeconds(s.MirrorCheckTimeoutSeconds), s.MirrorEchoMaxMs);
        return Report(remote.Name, result, settings.Json, Console.Out);
    }

    /// <summary>Writes <paramref name="result"/> for <paramref name="node"/> to <paramref name="output"/> (each step, or JSON) and returns
    /// the exit code: 0 when every step passed, 2 when one failed (the last line names it).</summary>
    internal static int Report(string node, MirrorCheck.Result result, bool json, TextWriter output)
    {
        if (json)
        {
            output.WriteLine(JsonSerializer.Serialize(new
            {
                Node = node,
                result.Ok,
                result.Nonce,
                result.EchoMs,
                Failure = MirrorCheck.Failure(result),
                Steps = result.Steps.Select(st => new { st.Name, st.Ok, st.Detail }),
            }, UiCli.Indented));
            return result.Ok ? 0 : 2;
        }
        foreach (var step in result.Steps) output.WriteLine($"{(step.Ok ? "ok  " : "FAIL")}  {step.Name}: {step.Detail}");
        output.WriteLine(MirrorCheck.Failure(result) is { } failure
            ? $"Mirror check on {node} failed at {failure}"
            : $"Mirror check on {node} passed: both viewers saw the same terminal.");
        return result.Ok ? 0 : 2;
    }
}
