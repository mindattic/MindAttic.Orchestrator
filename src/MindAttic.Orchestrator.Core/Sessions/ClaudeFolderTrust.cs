using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.Orchestrator.Billing;

namespace MindAttic.Orchestrator.Sessions;

/// <summary>
/// Claude Code's folder trust, recorded before a CLI starts (M.ORCH-T3534): a checkout inside the MindAttic workspace is
/// marked trusted in the login's <c>.claude.json</c> (<c>projects["D:/path"].hasTrustDialogAccepted</c>), so a CLI started where
/// nobody sees it (a mesh peer's gateway, <c>orchestrator start</c>, the dispatcher) never sits at "Yes, I trust this folder".
/// A folder outside the workspace is left alone and still asks.
/// </summary>
public static class ClaudeFolderTrust
{
    /// <summary>Records trust for <paramref name="spec"/>'s folder when it starts Claude in the setup's workspace, in the
    /// <c>.claude.json</c> of the login it runs on (<see cref="TermLaunchSpec.ClaudeConfigPath"/>, else, for a command line that
    /// runs claude.exe itself, its <c>CLAUDE_CONFIG_DIR</c>'s). Never throws: a file it can't write leaves the CLI to ask, as before.</summary>
    public static void BeforeStart(TermLaunchSpec spec)
    {
        try
        {
            if (spec.Directory is not { Length: > 0 } folder) return;
            var configPath = spec.ClaudeConfigPath ?? (StartsClaude(spec.CommandLine) ? ConfigPathFor(spec) : null);
            if (configPath is null) return;
            Record(configPath, folder, Term.SetupConfig.Current.Workspace);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException) { }
    }

    /// <summary>Records trust for a chat's folder before its claude.exe starts (M.ORCH-T3662), in the <c>.claude.json</c> of the
    /// login <paramref name="launch"/> runs on (its <c>CLAUDE_CONFIG_DIR</c>), as <see cref="BeforeStart(TermLaunchSpec)"/> does for a
    /// pane. Never throws.</summary>
    public static void BeforeStart(ClaudeLaunch launch) => BeforeStart(launch, Term.SetupConfig.Current.Workspace);

    /// <summary><see cref="BeforeStart(ClaudeLaunch)"/> against <paramref name="workspaceRoot"/>; true when the file changed.</summary>
    internal static bool BeforeStart(ClaudeLaunch launch, string workspaceRoot)
    {
        try
        {
            if (launch.Cwd is not { Length: > 0 } folder) return false;
            launch.Env.TryGetValue(AccountDirs.EnvVar, out var configDir);
            return Record(ConfigPathFor(configDir), folder, workspaceRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>The <c>.claude.json</c> a CLI on <paramref name="configDir"/> reads: that folder's, else the caller's
    /// <c>CLAUDE_CONFIG_DIR</c>'s (which the CLI inherits), else <c>~/.claude.json</c>.</summary>
    internal static string ConfigPathFor(string? configDir)
    {
        var dir = configDir is { Length: > 0 } ? configDir : Environment.GetEnvironmentVariable(AccountDirs.EnvVar);
        return dir is { Length: > 0 } ? Path.Combine(dir, ".claude.json") : ClaudeKeyChoice.DefaultConfigPath;
    }

    /// <summary>The <c>.claude.json</c> a <see cref="PaneRequest.DirectClaude"/> pane's CLI reads (its login's folder, or the API
    /// key person's, as <see cref="PaneRequest.ProcessCommandLine"/> sets it); null for any other pane.</summary>
    internal static string? ConfigPathFor(PaneRequest request)
    {
        if (!request.DirectClaude) return null;
        if (request.ConfigDir is not { Length: > 0 } && Billing.ApiKeyPerson.Is(request.Login))
            return Billing.ApiKeyPerson.Dir(new AccountDirs()).ConfigPath;
        return ConfigPathFor(request.ConfigDir);
    }

    /// <summary>Whether <paramref name="commandLine"/>'s program is Claude Code (<c>claude</c>, <c>claude.exe</c>, a full path to one).</summary>
    internal static bool StartsClaude(string commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return false;
        var args = HostSessionScanner.SplitCommandLine(commandLine);
        return args.Count > 0 && Path.GetFileNameWithoutExtension(args[0]).Equals("claude", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The <c>.claude.json</c> the CLI <paramref name="spec"/> starts will read.</summary>
    internal static string ConfigPathFor(TermLaunchSpec spec) =>
        spec.Environment.TryGetValue(AccountDirs.EnvVar, out var set)
            ? set is { Length: > 0 } dir ? Path.Combine(dir, ".claude.json") : ClaudeKeyChoice.DefaultConfigPath
            : ConfigPathFor((string?)null);

    /// <summary>Claude Code's key for <paramref name="folder"/> in <c>projects</c>: its full path with forward slashes.</summary>
    internal static string ProjectKey(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)).Replace('\\', '/');

    /// <summary>Whether <paramref name="folder"/> is <paramref name="workspaceRoot"/> or inside it.</summary>
    internal static bool InWorkspace(string folder, string workspaceRoot)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot)) return false;
        var path = ProjectKey(folder);
        var root = ProjectKey(workspaceRoot);
        return path.Equals(root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Marks <paramref name="folder"/> trusted in <paramref name="configPath"/> when it's inside <paramref name="workspaceRoot"/>;
    /// true when the file changed. Every other key is kept. A missing or empty file is left as it is (M.ORCH-T3550): one made
    /// here would hold no <c>oauthAccount</c> or <c>customApiKeyResponses</c>, so the CLI asks about its folder instead. Written
    /// through a temp file moved over it, starting over when Claude Code writes it meanwhile. A file that isn't a JSON object is
    /// left as it is and throws <see cref="InvalidDataException"/>.
    /// </summary>
    public static bool Record(string configPath, string folder, string workspaceRoot)
    {
        if (!InWorkspace(folder, workspaceRoot)) return false;
        var key = ProjectKey(folder);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (!File.Exists(configPath)) return false;
            var raw = ClaudeKeyChoice.ReadBytes(configPath);
            var bom = raw.AsSpan().StartsWith(Utf8Bom);
            var text = Encoding.UTF8.GetString(raw, bom ? 3 : 0, raw.Length - (bom ? 3 : 0));
            if (string.IsNullOrWhiteSpace(text) || Trusted(text, key) is not { } next) return false;
            var tmp = $"{configPath}.{Environment.ProcessId}.trust.tmp";
            try
            {
                var body = Encoding.UTF8.GetBytes(next);
                File.WriteAllBytes(tmp, bom ? [.. Utf8Bom, .. body] : body);
                if (!File.Exists(configPath) || !ClaudeKeyChoice.ReadBytes(configPath).AsSpan().SequenceEqual(raw)) continue;
                try { File.Move(tmp, configPath, overwrite: true); return true; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(50); }
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        throw new IOException($"{configPath} kept changing while folder trust was being saved; it's left as Claude Code last wrote it.");
    }

    private static ReadOnlySpan<byte> Utf8Bom => [0xEF, 0xBB, 0xBF];

    /// <summary><paramref name="text"/> with <c>projects[key].hasTrustDialogAccepted</c> true; null when it already was (under
    /// that key or the same path written with backslashes, as older Claude Codes wrote it).</summary>
    internal static string? Trusted(string text, string key)
    {
        JsonObject root;
        try
        {
            root = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip }) as JsonObject
                   ?? throw new InvalidDataException(".claude.json isn't a JSON object.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(".claude.json isn't JSON it can read: " + ex.Message, ex);
        }
        if (root["projects"] is not JsonObject projects)
        {
            if (root["projects"] is not null) throw new InvalidDataException("projects in .claude.json isn't an object; it's left as it is.");
            root["projects"] = projects = [];
        }
        foreach (var (name, value) in projects)
            if (name.Replace('\\', '/').TrimEnd('/').Equals(key, StringComparison.OrdinalIgnoreCase) &&
                value is JsonObject p && p["hasTrustDialogAccepted"] is JsonValue v && v.TryGetValue<bool>(out var yes) && yes)
                return null;
        if (projects[key] is JsonObject project) project["hasTrustDialogAccepted"] = true;
        else projects[key] = new JsonObject { ["hasTrustDialogAccepted"] = true };
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        return root.ToJsonString(new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            WriteIndented = true,
            IndentSize = 2,
            NewLine = newline,
        });
    }
}
