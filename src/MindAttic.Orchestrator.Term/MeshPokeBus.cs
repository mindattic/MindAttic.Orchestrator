using System.Text.Json.Serialization;

namespace MindAttic.Orchestrator.Term;

/// <summary>Another mesh machine says something changed there (M.ORCH-T2693): what, and which machine. Never more.</summary>
public sealed record MeshPokeEvent
{
    /// <summary>What changed: <see cref="MeshPokeBus.Members"/>, <see cref="MeshPokeBus.Sessions"/> or <see cref="MeshPokeBus.Stats"/>.</summary>
    [JsonPropertyName("what")] public string What { get; init; } = "";

    /// <summary>The mesh machine that sent it (its peer name at this gateway).</summary>
    [JsonPropertyName("from")] public string? From { get; init; }
}

/// <summary>
/// The <c>mesh-poke</c> kind (M.ORCH-T2693): the gateway takes a poke from a mesh peer at <c>POST /mesh/poke</c> and puts it on the
/// daemon's inbox, which relays it to every dashboard, which reads the shared mesh database and the peer gateways at once instead of
/// at its next timed read. A hint, not the truth: the timed read stays, so a poke that never arrives only costs the wait.
/// </summary>
public static class MeshPokeBus
{
    /// <summary>The bus message kind.</summary>
    public const string Kind = "mesh-poke";
    /// <summary>The payload version of <see cref="MeshPokeEvent"/> on the bus.</summary>
    public const int Version = 1;

    /// <summary>A machine joined or left the mesh.</summary>
    public const string Members = "members";
    /// <summary>A CLI started or ended there, or what it shares changed.</summary>
    public const string Sessions = "sessions";
    /// <summary>Its resources changed.</summary>
    public const string Stats = "stats";

    /// <summary>Whether <paramref name="what"/> is one of the things a poke may say changed.</summary>
    public static bool IsWhat(string? what) => what is Members or Sessions or Stats;

    /// <summary>Sends <paramref name="message"/> to the daemon's inbox (briefly, a miss tried again off this thread); whether the
    /// first try got there.</summary>
    public static bool TrySend(MeshPokeEvent message, string? pipeName = null) =>
        TermBus.TrySendLineRetrying(TermBus.Envelope(Kind, Version, message, DateTime.UtcNow, Environment.ProcessId), Kind, pipeName);
}
