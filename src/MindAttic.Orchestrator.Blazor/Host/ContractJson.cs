using System.Text.Json;

namespace MindAttic.Orchestrator.Blazor.Host;

/// <summary>
/// The one JSON setting the protocol uses (M.ORCH-T4185), the same as UiHost's: camelCase names, and each contract enum
/// written as its string by the converter the generated type carries. The contract types themselves are
/// <c>MindAttic.Orchestrator.Ui.Contract</c>, compiled here by link from the generator's output.
/// </summary>
public static class ContractJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web);
}
