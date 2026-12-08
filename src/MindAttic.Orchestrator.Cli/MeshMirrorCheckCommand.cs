using System.Text.Json;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Setup;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// <c>orchestrator mesh mirror-check &lt;node&gt; [--json]</c> (M.ORCH-T3105): proves two viewers of one CLI on a mesh peer see the same
/// terminal, by running <see cref="MirrorCheck"/> over the peer's gateway on this machine's peer key (<see cref="GatewayMirrorTransport"/>):
/// a probe session there, two viewers from here, a nonce typed through one seen live in the other, in a fresh attach's replay, the
/// Typing frame naming this machine, and the typist's own echo within <c>MirrorEchoMaxMs</c>; each step gets
/// <c>MirrorCheckTimeoutSeconds</c>. Prints each step (<c>--json</c>, the result). Exit 2 naming the first failing step; 1 when the
/// node can't be resolved. <c>--both</c> (M.ORCH-T3106) also has the node run the same check back against this machine
/// (<see cref="GatewayClient.MirrorCheckAsync"/>) and folds its result in, each step named with its side.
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

        [CommandOption("--both")]
        [System.ComponentModel.Description("Also have the node run the same check back against this machine (its POST /mesh/mirror-check), each step named with its side.")]
        public bool Both { get; init; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings)
    {
        var store = Ctx.Store();
        var s = store.LoadSettings();
        if (MeshCompareCommand.ResolvePeer(s, settings.Node, "check") is not { } remote) return 1;
        using var client = new GatewayClient(remote, () => GatewayRemotes.Find(store.LoadSettings().Gateway, remote.Name), () => MeshJoin.NoteRefused(store, remote.Name));
        var timeout = TimeSpan.FromSeconds(s.MirrorCheckTimeoutSeconds);
        var result = await MirrorCheck.RunAsync(new GatewayMirrorTransport(client, s.Gateway.MeshTransport), timeout, s.MirrorEchoMaxMs);
        if (!settings.Both) return Report(remote.Name, result, settings.Json, Console.Out);

        // The node runs its own check with its own settings; allow every step its time, and the trip.
        var (json, error) = await client.MirrorCheckAsync(timeout * MirrorCheck.StepNames.Count + TimeSpan.FromSeconds(30), CancellationToken.None);
        var back = json is null ? null : ParseResult(json);
        var here = MeshConfig.Load()?.Machine ?? Environment.MachineName;
        return ReportBoth(remote.Name,
            [($"{here}->{remote.Name}", result), ($"{remote.Name}->{here}", back ?? Unrun(error ?? "its answer wasn't a mirror check result"))],
            settings.Json, Console.Out);
    }

    /// <summary>The step that stands for a side's check that couldn't run at all.</summary>
    internal const string RunStep = "run";

    internal static MirrorCheck.Result Unrun(string why) => new([new MirrorCheck.Step(RunStep, false, why)], "", null);

    /// <summary>A result as <see cref="Report"/>'s <c>--json</c> prints it (the node's, from <c>POST /mesh/mirror-check</c>); null when it isn't one.</summary>
    internal static MirrorCheck.Result? ParseResult(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("steps", out var steps) || steps.ValueKind != JsonValueKind.Array) return null;
            static string Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            var list = steps.EnumerateArray().Where(st => st.ValueKind == JsonValueKind.Object)
                .Select(st => new MirrorCheck.Step(Text(st, "name"), st.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True, Text(st, "detail")))
                .ToList();
            double? echo = root.TryGetProperty("echoMs", out var e) && e.ValueKind == JsonValueKind.Number ? e.GetDouble() : null;
            return new(list, Text(root, "nonce"), echo);
        }
        catch (JsonException) { return null; }
    }

    /// <summary><see cref="Report"/> for both sides of <c>--both</c>: each step's line names its side, the last line names the first
    /// failing side and step. Exit 0 when both passed, 2 otherwise.</summary>
    internal static int ReportBoth(string node, IReadOnlyList<(string Side, MirrorCheck.Result Result)> sides, bool json, TextWriter output)
    {
        var failed = sides.FirstOrDefault(s => !s.Result.Ok);
        var failure = failed.Result is null ? null : $"{failed.Side} {MirrorCheck.Failure(failed.Result) ?? "no steps ran"}";
        var ok = failed.Result is null;
        if (json)
        {
            output.WriteLine(JsonSerializer.Serialize(new
            {
                Node = node,
                Ok = ok,
                Failure = failure,
                Sides = sides.Select(s => new
                {
                    s.Side,
                    s.Result.Ok,
                    s.Result.Nonce,
                    s.Result.EchoMs,
                    Failure = MirrorCheck.Failure(s.Result),
                    Steps = s.Result.Steps.Select(st => new { st.Name, st.Ok, st.Detail }),
                }),
            }, UiCli.Indented));
            return ok ? 0 : 2;
        }
        foreach (var (side, result) in sides)
            foreach (var step in result.Steps) output.WriteLine($"{(step.Ok ? "ok  " : "FAIL")}  {side} {step.Name}: {step.Detail}");
        output.WriteLine(failure is not null
            ? $"Mirror check with {node} failed at {failure}"
            : $"Mirror check with {node} passed both ways: every viewer saw the same terminal.");
        return ok ? 0 : 2;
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
