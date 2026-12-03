using System.Net.Http.Headers;
using System.Text.Json;
using MindAttic.Vault.Credentials;

namespace MindAttic.Orchestrator.Sessions;

/// <summary>A project on the Launcher's roster: its name, folder and GitHub remote.</summary>
public sealed record RosterProject(string Name, string Path, string? RepoUrl)
{
    /// <summary>The project's SQLite database files from the Launcher's settings (its <c>sqliteDatabases</c>), absolute or relative
    /// to <see cref="Path"/>: where a backup's SQLite dumps go back to (M.ORCH-T2052). Empty when none are listed.</summary>
    public IReadOnlyList<string> SqliteDatabases { get; init; } = [];

    /// <summary>A roster repo tagged on GitHub with no folder on this machine yet (M.ORCH-T2617): opening it starts its CLI
    /// through the Launcher's <c>host --path</c>, which clones it there first (M.LNCH-T235).</summary>
    public bool NotCloned { get; init; }

    /// <summary>How the picker names it: its name, with <see cref="ProjectRoster.NotClonedNote"/> when <see cref="NotCloned"/>.</summary>
    public string Label => NotCloned ? $"{Name} ({ProjectRoster.NotClonedNote})" : Name;
}

/// <summary>A row of the project tree menu: a branch of dot-named projects sharing a segment, or a project.</summary>
public abstract record ProjectNode(string Label);

/// <summary>A project in the tree menu, under its last name segment.</summary>
public sealed record ProjectLeaf(string Label, RosterProject Project) : ProjectNode(Label);

/// <summary>A segment several projects' dotted names share, with the nodes under it.</summary>
public sealed record ProjectBranch(string Label, IReadOnlyList<ProjectNode> Children) : ProjectNode(Label);

/// <summary>
/// The Launcher's "Open Project Tab" roster, read in-process (M.ORCH-T1585) so the dashboard can list it without a
/// MindAttic.Launcher.exe per login: the projects in the Launcher's settings.json, kept to the repos tagged
/// <see cref="Topic"/> on GitHub the way the Launcher's own ProjectRoster/TopicRepoSync do, grouped on '.' the way its
/// ProjectTree does. With no GitHub token, or GitHub unreachable, the roster is shown unfiltered rather than emptied.
/// </summary>
public static class ProjectRoster
{
    /// <summary>The GitHub topic a repo carries to be on the roster.</summary>
    public const string Topic = "wip";

    /// <summary>The Launcher's settings.json, whose <c>projects</c> the roster is read from.</summary>
    public static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MindAttic", "MindAttic.Launcher", "settings.json");

    /// <summary>The Launcher's projects, deduplicated and sorted by name; empty when its settings can't be read.</summary>
    public static IReadOnlyList<RosterProject> Load(string? settingsPath = null)
    {
        var file = settingsPath ?? SettingsPath;
        var projects = new List<RosterProject>();
        try
        {
            if (!File.Exists(file)) return projects;
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (Property(doc.RootElement, "projects") is { ValueKind: JsonValueKind.Array } list)
                foreach (var p in list.EnumerateArray())
                    if (Property(p, "name")?.GetString() is { Length: > 0 } name && Property(p, "path")?.GetString() is { Length: > 0 } path)
                        projects.Add(new RosterProject(name, path, Property(p, "repoUrl")?.GetString())
                        {
                            SqliteDatabases = Property(p, "sqliteDatabases") is { ValueKind: JsonValueKind.Array } dbs
                                ? [.. dbs.EnumerateArray().Where(d => d.ValueKind == JsonValueKind.String).Select(d => d.GetString()!).Where(d => !string.IsNullOrWhiteSpace(d))]
                                : [],
                        });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        return Sorted(projects);
    }

    /// <summary><paramref name="projects"/> kept to those whose GitHub remote is in <paramref name="tagged"/>; all of them when it's null.</summary>
    public static IReadOnlyList<RosterProject> Filter(IReadOnlyList<RosterProject> projects, IReadOnlySet<string>? tagged) =>
        tagged is null ? projects : projects.Where(p => GitHubFullName(p.RepoUrl) is { } full && tagged.Contains(full)).ToList();

    /// <summary>The roster as the Launcher shows it: <see cref="Load"/> filtered by the repos tagged <see cref="Topic"/>, then
    /// the setup owner's tagged repos not on this machine yet (<see cref="WithNotCloned"/>), the way its Open Project offers them.</summary>
    public static async Task<IReadOnlyList<RosterProject>> LoadTaggedAsync(CancellationToken ct = default)
    {
        var projects = Load();
        var token = TokenStore.ForBucket("GitHub").Get("github");
        if (string.IsNullOrWhiteSpace(token)) return projects;
        try
        {
            var tagged = await FetchTaggedAsync(token, Http.Value, ct).ConfigureAwait(false);
            var (owner, workspace) = ReadSetup();
            return WithNotCloned(Filter(projects, tagged), projects, tagged, owner, workspace, Directory.Exists);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TaskCanceledException or JsonException) { return projects; }
    }

    /// <summary>How the picker marks a repo not on this machine yet; the Launcher's own words (MissingRepoClone.NotClonedNote).</summary>
    public const string NotClonedNote = "not on this machine yet";

    /// <summary>The machine's setup (M.ORCH-T2612): <c>%LOCALAPPDATA%\MindAttic\Setup\setup.json</c>, <c>{GitHubOwner, Topic, Workspace}</c>,
    /// the Launcher's SetupConfig.</summary>
    public static string SetupPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MindAttic", "Setup", "setup.json");

    /// <summary>The setup's GitHub owner and workspace from <paramref name="path"/> (default <see cref="SetupPath"/>); a missing
    /// field, or an unreadable file, falls back to mindattic and the workspace root, as the Launcher's own SetupConfig does.</summary>
    internal static (string Owner, string Workspace) ReadSetup(string? path = null)
    {
        string? owner = null, workspace = null;
        try
        {
            var file = path ?? SetupPath;
            if (File.Exists(file))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                owner = Property(doc.RootElement, "gitHubOwner") is { ValueKind: JsonValueKind.String } o ? o.GetString() : null;
                workspace = Property(doc.RootElement, "workspace") is { ValueKind: JsonValueKind.String } w ? w.GetString() : null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return (string.IsNullOrWhiteSpace(owner) ? "mindattic" : owner.Trim(),
            (string.IsNullOrWhiteSpace(workspace) ? MindAttic.Tickets.Workspace.DefaultRoot : workspace.Trim()).TrimEnd('\\', '/'));
    }

    /// <summary>
    /// <paramref name="roster"/> plus <paramref name="owner"/>'s repos in <paramref name="tagged"/> that <paramref name="registered"/>
    /// (the Launcher's settings, unfiltered) doesn't hold and that have no folder at <c>{workspace}\{name}</c>, each marked
    /// <see cref="RosterProject.NotCloned"/> (M.ORCH-T2617): the same placeholders the Launcher's MissingRepoClone.NotCloned
    /// makes, so the path the Orchestrator passes to <c>host --path</c> is the one the Launcher clones into.
    /// </summary>
    internal static IReadOnlyList<RosterProject> WithNotCloned(IReadOnlyList<RosterProject> roster, IReadOnlyList<RosterProject> registered,
        IReadOnlySet<string> tagged, string owner, string workspace, Func<string, bool> folderExists)
    {
        var known = registered.Select(p => GitHubFullName(p.RepoUrl)).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = tagged
            .Where(full => full.Split('/') is [var o, { Length: > 0 }] && o.Equals(owner, StringComparison.OrdinalIgnoreCase))
            .Where(full => !known.Contains(full))
            .Select(full => (Full: full, Name: full[(full.IndexOf('/') + 1)..]))
            .Select(r => new RosterProject(r.Name, Path.Combine(workspace, r.Name), $"https://github.com/{r.Full}") { NotCloned = true })
            .Where(p => !folderExists(p.Path));
        return Sorted(roster.Concat(missing));
    }

    private static readonly Lazy<HttpClient> Http = new(() =>
    {
        var client = new HttpClient { BaseAddress = new Uri("https://api.github.com/"), Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MindAttic.Orchestrator");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    });

    /// <summary>The owner/repo of every unarchived repo the token sees that carries <see cref="Topic"/>, in GitHub's own casing
    /// (a not-yet-cloned repo's folder is named from it), in a case-insensitive set.</summary>
    internal static async Task<IReadOnlySet<string>> FetchTaggedAsync(string token, HttpClient http, CancellationToken ct)
    {
        const int pageSize = 100;
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var page = 1; ; page++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"user/repos?per_page={pageSize}&page={page}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"GitHub returned {(int)response.StatusCode} listing repos.");
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            var count = 0;
            foreach (var repo in doc.RootElement.EnumerateArray())
            {
                count++;
                if (repo.TryGetProperty("archived", out var archived) && archived.ValueKind == JsonValueKind.True) continue;
                if (!repo.TryGetProperty("full_name", out var full) || full.GetString() is not { } name) continue;
                if (repo.TryGetProperty("topics", out var topics) && topics.ValueKind == JsonValueKind.Array
                    && topics.EnumerateArray().Any(t => string.Equals(t.GetString(), Topic, StringComparison.OrdinalIgnoreCase)))
                    result.Add(name);
            }
            if (count < pageSize) return result;
        }
    }

    /// <summary>The lower-cased owner/repo of a github.com remote (https or ssh), else null.</summary>
    public static string? GitHubFullName(string? remoteUrl)
    {
        if (string.IsNullOrWhiteSpace(remoteUrl)) return null;
        var s = remoteUrl.Trim();
        if (s.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        string? path = null;
        if (s.StartsWith("git@github.com:", StringComparison.OrdinalIgnoreCase)) path = s["git@github.com:".Length..];
        else if (Uri.TryCreate(s, UriKind.Absolute, out var uri) && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)) path = uri.AbsolutePath;
        var parts = path?.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts is { Length: 2 } ? $"{parts[0]}/{parts[1]}".ToLowerInvariant() : null;
    }

    /// <summary>
    /// The tree of <paramref name="projects"/> split on '.': a segment more than one project shares is a branch, a segment one
    /// project has is a leaf labelled with the rest of its name, and a project named exactly a branch's path is a leaf beside
    /// that branch's children (the Launcher's ProjectTree, every level at once).
    /// </summary>
    public static IReadOnlyList<ProjectNode> Tree(IReadOnlyList<RosterProject> projects) => Level(projects.Select(p => (p, p.Name.Split('.'))).ToList(), []);

    /// <summary><paramref name="tree"/> without its <see cref="RosterProject.NotCloned"/> leaves: only repos with a folder here,
    /// for what reads or commits a project's working tree (M.ORCH-T2617).</summary>
    public static IReadOnlyList<ProjectNode> OnThisMachine(IReadOnlyList<ProjectNode> tree)
    {
        static IEnumerable<RosterProject> Leaves(IEnumerable<ProjectNode> nodes) =>
            nodes.SelectMany<ProjectNode, RosterProject>(n => n switch { ProjectLeaf l => [l.Project], ProjectBranch b => Leaves(b.Children), _ => [] });
        return Tree(Leaves(tree).Where(p => !p.NotCloned).ToList());
    }

    private static List<ProjectNode> Level(List<(RosterProject Project, string[] Segments)> under, List<string> path)
    {
        var depth = path.Count;
        var nodes = new List<ProjectNode>();
        foreach (var group in under.GroupBy(m => depth < m.Segments.Length ? m.Segments[depth] : null, StringComparer.OrdinalIgnoreCase))
        {
            if (group.Key is null)
            {
                nodes.AddRange(group.Select(m => new ProjectLeaf(depth > 0 ? path[^1] : m.Project.Name, m.Project)));
                continue;
            }
            var items = group.ToList();
            nodes.Add(items.Count == 1
                ? new ProjectLeaf(string.Join('.', items[0].Segments.Skip(depth)), items[0].Project)
                : new ProjectBranch(group.Key, Level(items, [.. path, group.Key])));
        }
        return nodes.OrderBy(n => n.Label, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static IReadOnlyList<RosterProject> Sorted(IEnumerable<RosterProject> projects) =>
        projects.DistinctBy(p => (p.Name.ToUpperInvariant(), p.Path.ToUpperInvariant()))
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();

    private static JsonElement? Property(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        foreach (var p in element.EnumerateObject())
            if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return p.Value;
        return null;
    }
}
