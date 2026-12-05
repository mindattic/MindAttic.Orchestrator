using System.Text.Json.Serialization;

namespace MindAttic.Orchestrator.Term;

/// <summary>Another mesh machine says something changed there (M.ORCH-T2693): what, and which machine. Never more.</summary>
public sealed record MeshPokeEvent
{
    /// <summary>What changed: <see cref="MeshPokeBus.Members"/>, <see cref="MeshPokeBus.Sessions"/>, <see cref="MeshPokeBus.Stats"/>
    /// or <see cref="MeshPokeBus.Ui"/>.</summary>
    [JsonPropertyName("what")] public string What { get; init; } = "";

    /// <summary>The mesh machine that sent it (its peer name at this gateway).</summary>
    [JsonPropertyName("from")] public string? From { get; init; }

    /// <summary>For <see cref="MeshPokeBus.Ui"/>: the shared UI state's revision the sender wrote (M.ORCH-T3021); null otherwise.</summary>
    [JsonPropertyName("rev")] public long? Rev { get; init; }

    /// <summary>For <see cref="MeshPokeBus.Ui"/>: the store's restore epoch that revision belongs to; null otherwise.</summary>
    [JsonPropertyName("epoch")] public long? Epoch { get; init; }
}

/// <summary>
/// The <c>mesh-poke</c> kind (M.ORCH-T2693): the gateway takes a poke from a mesh peer at <c>POST /mesh/poke</c> and puts it on the
/// daemon's inbox, which relays it to every dashboard, which reads the shared mesh database and the peer gateways at once instead of
/// at its next timed read. A hint, not the truth: the timed read stays, so a poke that never arrives only costs the wait.
/// A <see cref="Ui"/> poke goes on the bus as <see cref="UiKind"/> instead (M.ORCH-T3021), with the revision and epoch it names.
/// </summary>
public static class MeshPokeBus
{
    /// <summary>The bus message kind.</summary>
    public const string Kind = "mesh-poke";
    /// <summary>The bus message kind of a <see cref="Ui"/> poke: the shared UI state moved on a peer (M.ORCH-T3021).</summary>
    public const string UiKind = "mesh-ui";
    /// <summary>The payload version of <see cref="MeshPokeEvent"/> on the bus.</summary>
    public const int Version = 1;

    /// <summary>A machine joined or left the mesh.</summary>
    public const string Members = "members";
    /// <summary>A CLI started or ended there, or what it shares changed.</summary>
    public const string Sessions = "sessions";
    /// <summary>Its resources changed.</summary>
    public const string Stats = "stats";
    /// <summary>It wrote the shared UI state (M.ORCH-T3021); the poke carries the revision and epoch.</summary>
    public const string Ui = "ui";

    /// <summary>Whether <paramref name="what"/> is one of the things a poke may say changed.</summary>
    public static bool IsWhat(string? what) => what is Members or Sessions or Stats or Ui;

    /// <summary>The event a <c>POST /mesh/poke</c> body names, from peer <paramref name="from"/>; null when it isn't a valid poke.
    /// A <see cref="Ui"/> poke needs a revision of at least 1 and an epoch of at least 0; any other drops both.</summary>
    public static MeshPokeEvent? Parse(string? what, long? rev, long? epoch, string? from)
    {
        if (!IsWhat(what)) return null;
        if (what != Ui) return new() { What = what!, From = from };
        if (rev is not >= 1 || epoch is not >= 0) return null;
        return new() { What = Ui, From = from, Rev = rev, Epoch = epoch };
    }

    /// <summary>The bus kind <paramref name="message"/> travels as: <see cref="UiKind"/> for a <see cref="Ui"/> poke, else <see cref="Kind"/>.</summary>
    public static string KindOf(MeshPokeEvent message) => message.What == Ui ? UiKind : Kind;

    /// <summary>Sends <paramref name="message"/> to the daemon's inbox (briefly, a miss tried again off this thread); whether the
    /// first try got there.</summary>
    public static bool TrySend(MeshPokeEvent message, string? pipeName = null) =>
        TermBus.TrySendLineRetrying(TermBus.Envelope(KindOf(message), Version, message, DateTime.UtcNow, Environment.ProcessId), KindOf(message), pipeName);
}
