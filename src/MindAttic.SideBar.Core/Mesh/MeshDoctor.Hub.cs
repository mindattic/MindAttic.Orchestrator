using System.Diagnostics;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Mesh;

/// <summary>The doctor on a spoke (M.ORCH-T5172, docs/contracts/HUB_STORE.md): it opens no SQL, so the <c>db</c> and
/// <c>same instance</c> checks give way to <c>hub</c> (reached over the link or the fallback URL, and how fast) and
/// <c>hub schema</c>.</summary>
public static partial class MeshDoctor
{
    /// <summary>The way a spoke's calls go to the hub: its open link's path ("lan", "relay"), else the fallback URL, else neither.</summary>
    public sealed record HubRoute(string? LinkPath, string? Url)
    {
        /// <summary>The link's path or the URL; null when there is neither.</summary>
        public string? Path => LinkPath ?? Url;

        public string Label => LinkPath is not null ? $"over the mesh link ({LinkPath})"
            : Url is not null ? $"over its fallback URL {Url} (no mesh link is up)" : "no mesh link is up and no fallback URL applies";
    }

    /// <summary>The route to <paramref name="hub"/>, link first, as <see cref="HubUrlFallback"/> takes it.</summary>
    public static HubRoute RouteToHub(OrchestratorSettings settings, string? hub, IReadOnlyList<MeshPaths.Link>? links) => hub is null ? new(null, null)
        : new(links?.FirstOrDefault(l => l.Open && string.Equals(l.Machine, hub, StringComparison.OrdinalIgnoreCase))?.Path, HubUrlFallback.UrlFor(settings, hub));

    /// <summary>The <c>hub</c> check and, once the hub answered, <c>hub schema</c>. <paramref name="schema"/> asks the hub its schema
    /// version, which is also the round trip measured.</summary>
    public static IReadOnlyList<Check> Hub(MeshHubOptions options, HubRoute route, Func<int> schema, int slowMilliseconds)
    {
        const string name = "hub";
        object Figures(double? ms) => new { access = options.Access, hub = options.HubMachine, path = route.Path, latencyMs = ms is { } v ? Math.Round(v, 1) : (double?)null };
        if (options.HubMachine is not { } hub)
            return [new(name, Verdict.Fail, "MeshStoreAccess is hub but no hub is named.", "Set MeshHubMachine to the hub's machine name.", Figures(null))];

        int version;
        var watch = Stopwatch.StartNew();
        try { version = schema(); }
        catch (MeshStoreException ex) when (ex.Reason == MeshStoreException.Unavailable)
        {
            return [new(name, Verdict.Fail, $"Hub unreachable: {hub}, {route.Label}: {OneLine(ex)}. MeshStoreAccess is {options.Access}.",
                $"Check {hub} is on and its gateway runs (orchestrator gateway on there), and this machine's gateway too; see the path and rendezvous checks.", Figures(null))];
        }
        catch (MeshStoreException ex)
        {
            return [new(name, Verdict.Fail, $"The hub {hub} answered {route.Label} but not the question ({ex.Reason}): {OneLine(ex)}. MeshStoreAccess is {options.Access}.",
                $"See {hub}'s gateway log; refused means its roster doesn't admit this machine.", Figures(watch.Elapsed.TotalMilliseconds))];
        }
        catch (MeshSchemaException ex)
        {
            return [new(name, Verdict.Fail, $"{hub} answered {route.Label}, but its schema can't serve this build: {OneLine(ex)}. MeshStoreAccess is {options.Access}.",
                SchemaFix, Figures(watch.Elapsed.TotalMilliseconds))];
        }
        var ms = watch.Elapsed.TotalMilliseconds;
        var detail = $"{hub} answered {route.Label} in {ms:0} ms; MeshStoreAccess is {options.Access}.";
        return
        [
            ms > slowMilliseconds
                ? new(name, Verdict.Warn, detail + $" Slow (over {slowMilliseconds} ms).", "A relayed path or a busy hub; see the path checks.", Figures(ms))
                : new(name, Verdict.Ok, detail, null, Figures(ms)),
            HubSchema(version),
        ];
    }

    private const string SchemaFix = "On the hub: orchestrator mesh schema --apply.";

    /// <summary>The hub's schema <paramref name="version"/> against this build's: fail under what it requires, warn while only newer
    /// features are missing.</summary>
    public static Check HubSchema(int version)
    {
        var figures = new { version, needs = MeshSchema.Version };
        return version >= MeshSchema.Version ? new("hub schema", Verdict.Ok, $"The hub's schema is version {version}; this build's is {MeshSchema.Version}.", null, figures)
            : new("hub schema", version < MeshSchema.Required ? Verdict.Fail : Verdict.Warn, $"The hub's schema is version {version}, behind this build's {MeshSchema.Version}.",
                SchemaFix, figures);
    }
}
