using System.Net.Http.Headers;
using System.Text.Json;
using MindAttic.Vault.Credentials;

namespace MindAttic.Orchestrator.Sessions;

/// <summary>Where a roster read got its list (M.ORCH-T3342): GitHub itself, or the cache because of no token or no connection.</summary>
public enum RosterSource { GitHub, NoToken, Unreachable }

/// <summary>A project on the Launcher's roster: its name, folder and GitHub remote.</summary>
public sealed record RosterProject(string Name, string Path, string? RepoUrl)
{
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
/// MindAttic.Launcher.exe per login: the setup owner's repos tagged <see cref="Topic"/> on GitHub
/// (<see cref="LoadTaggedAsync"/>), grouped on '.' the way the Launcher's ProjectTree does. <see cref="Load"/> still reads the
/// Orchestrator's own agent-settings file, for project discovery only.
/// </summary>
public static class ProjectRoster
{
    /// <summary>The GitHub topic a repo carries to be on the roster: the setup's <c>Topic</c> (<see cref="Term.SetupConfig"/>).</summary>
    public static string Topic => Term.SetupConfig.Current.Topic;

    /// <summary>The Orchestrator's own agent-settings file (M.ORCH-T3432; no longer the Launcher's settings.json):
    /// <c>%LOCALAPPDATA%\MindAttic\MindAttic.Orchestrator\agent-settings.json</c>, whose <c>projects</c> the roster is read from and
    /// whose <c>agentProviders</c> <see cref="LauncherProviders"/> and <see cref="BackgroundAgent"/> read.</summary>
    public static string SettingsPath { get { EnsureSeeded(); return NewSettingsPath; } }

    private static string NewSettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MindAttic", "MindAttic.Orchestrator", "agent-settings.json");

    /// <summary>The Launcher's old settings.json (<c>%APPDATA%\MindAttic\MindAttic.Launcher\settings.json</c>), the seed source (M.ORCH-T3441).</summary>
    internal static string LauncherSettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MindAttic", "MindAttic.Launcher", "settings.json");

    private static readonly object SeedLock = new();

    /// <summary>Copies the Launcher's settings.json to <see cref="SettingsPath"/> once, when the latter is missing and the former
    /// exists (M.ORCH-T3441, after T3432 moved the readers); the old file is never changed or deleted. Called by every
    /// <see cref="SettingsPath"/> read. Returns true when it copied.</summary>
    public static bool EnsureSeeded() => EnsureSeeded(LauncherSettingsPath, NewSettingsPath);

    internal static bool EnsureSeeded(string oldPath, string newPath)
    {
        lock (SeedLock)
        {
            try
            {
                if (File.Exists(newPath) || !File.Exists(oldPath)) return false;
                Directory.CreateDirectory(Path.GetDirectoryName(newPath)!);
                File.Copy(oldPath, newPath, overwrite: false);
                Console.Error.WriteLine($"ProjectRoster: seeded {newPath} from {oldPath} (M.ORCH-T3441)");
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    /// <summary>The registered projects, deduplicated and sorted by name; empty when its settings can't be read.</summary>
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
                        projects.Add(new RosterProject(name, path, Property(p, "repoUrl")?.GetString()));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        return Sorted(projects);
    }

    /// <summary>
    /// The roster (M.ORCH-T3341), read from GitHub and never from a settings file: the setup owner's unarchived repos
    /// carrying <see cref="Topic"/>, listed with the token in Vault's GitHub bucket and cached on this machine for offline use
    /// (<see cref="CachePath"/>). With no token, or GitHub unreachable, the last cached list is used; none cached is empty.
    /// Each repo is at <c>{workspace}\{name}</c>, <see cref="RosterProject.NotCloned"/> when that folder is absent.
    /// </summary>
    public static async Task<IReadOnlyList<RosterProject>> LoadTaggedAsync(CancellationToken ct = default)
    {
        var (owner, workspace) = ReadSetup();
        IReadOnlyCollection<string>? tagged = null;
        var token = TokenStore.ForBucket("GitHub").Get("github");
        var source = RosterSource.NoToken;
        if (!string.IsNullOrWhiteSpace(token))
        {
            source = RosterSource.Unreachable;
            try
            {
                tagged = await FetchTaggedAsync(token, Http.Value, ct).ConfigureAwait(false);
                WriteCache(CachePath, tagged);
                source = RosterSource.GitHub;
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TaskCanceledException or JsonException) { }
        }
        tagged ??= ReadCache(CachePath);
        LastSource = source;
        return FromTagged(tagged, owner, workspace, Directory.Exists);
    }

    /// <summary>Where the last <see cref="LoadTaggedAsync"/> got its list (M.ORCH-T3342), for the empty state's reason.</summary>
    public static RosterSource LastSource { get; private set; } = RosterSource.GitHub;

    /// <summary>Why the roster is empty, in the picker's words: no GitHub token in Vault, or GitHub unreachable with no cache;
    /// otherwise (the list is simply empty) that no repo carries the topic.</summary>
    public static string EmptyReason() => LastSource switch
    {
        RosterSource.NoToken => "No GitHub token in Vault (GitHub bucket, key \"github\") and nothing cached, so the roster is empty.",
        RosterSource.Unreachable => "GitHub could not be reached and no roster is cached, so the roster is empty. Refresh to retry.",
        _ => $"No repo on GitHub carries the \"{Topic}\" topic.",
    };

    /// <summary>Where the last fetched roster is kept for offline use: <c>%LOCALAPPDATA%\MindAttic\MindAttic.Orchestrator\roster-cache.json</c>.</summary>
    public static string CachePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MindAttic", "MindAttic.Orchestrator", "roster-cache.json");

    internal static void WriteCache(string path, IEnumerable<string> tagged)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(tagged.Order(StringComparer.OrdinalIgnoreCase)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The cached owner/repo names; empty when there is no readable cache.</summary>
    internal static IReadOnlyCollection<string> ReadCache(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<List<string>>(File.ReadAllText(path)) ?? [] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    /// <summary>
    /// <paramref name="owner"/>'s repos in <paramref name="tagged"/> (owner/repo names) as roster projects at
    /// <c>{workspace}\{name}</c>, each <see cref="RosterProject.NotCloned"/> when <paramref name="folderExists"/> says its folder is absent.
    /// </summary>
    internal static IReadOnlyList<RosterProject> FromTagged(IEnumerable<string> tagged, string owner, string workspace, Func<string, bool> folderExists) =>
        Sorted(tagged
            .Where(full => full.Split('/') is [var o, { Length: > 0 }] && o.Equals(owner, StringComparison.OrdinalIgnoreCase))
            .Select(full => (Full: full, Name: full[(full.IndexOf('/') + 1)..]))
            .Select(r =>
            {
                var path = Path.Combine(workspace, r.Name);
                return new RosterProject(r.Name, path, $"https://github.com/{r.Full}") { NotCloned = !folderExists(path) };
            }));

    /// <summary>How the picker marks a repo not on this machine yet; the Launcher's own words (MissingRepoClone.NotClonedNote).</summary>
    public const string NotClonedNote = "not on this machine yet";

    /// <summary>The machine's setup (M.ORCH-T2612): <c>%LOCALAPPDATA%\MindAttic\Setup\setup.json</c>, read by <see cref="Term.SetupConfig"/>.</summary>
    public static string SetupPath => Term.SetupConfig.DefaultPath;

    /// <summary>The setup's GitHub owner and workspace from <paramref name="path"/> (default <see cref="SetupPath"/>); a missing
    /// field, or an unreadable file, falls back the way <see cref="Term.SetupConfig.Load"/> does.</summary>
    internal static (string Owner, string Workspace) ReadSetup(string? path = null, Func<string, string?>? environment = null)
    {
        var setup = Term.SetupConfig.Load(path, environment);
        return (setup.GitHubOwner, setup.Workspace);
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
