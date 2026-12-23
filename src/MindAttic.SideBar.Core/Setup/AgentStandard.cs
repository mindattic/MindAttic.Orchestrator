namespace MindAttic.SideBar.Setup;

/// <summary>
/// Where the shared agent standard is in a workspace (M.ORCH-T5584): the <c>MindAttic.Agency</c> repo, else its older synced copy
/// <c>mindattic-agent-standard</c>, which has the same relative paths.
/// </summary>
public static class AgentStandard
{
    /// <summary>The standard's folders under the workspace root, in the order they're looked in.</summary>
    public static readonly IReadOnlyList<string> Folders = ["MindAttic.Agency", "mindattic-agent-standard"];

    /// <summary>The first of <see cref="Folders"/>' copies of <paramref name="relative"/> (a file or a folder) that exists;
    /// MindAttic.Agency's when none does.</summary>
    public static string PathOf(string workspaceRoot, string relative)
    {
        var paths = Folders.Select(folder => Path.Combine(workspaceRoot, folder, relative)).ToList();
        return paths.FirstOrDefault(Path.Exists) ?? paths[0];
    }
}
