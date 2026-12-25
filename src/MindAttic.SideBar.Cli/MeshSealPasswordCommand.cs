using MindAttic.SideBar.Mesh;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// <c>orchestrator mesh seal-password</c> (M.ORCH-T2711), once per machine set up before the password was sealed: moves the mesh
/// SQL login's password out of the mesh and Tickets database.json files into the DPAPI-sealed <c>sql-login.json</c>
/// (<see cref="MeshSqlLogin.Seal"/>). Nothing is stripped unless the sealed copy unseals to the same password; running it again
/// changes nothing, and on a spoke it says it doesn't apply. Exit 0 sealed or nothing to do, 1 refused (nothing changed).
/// </summary>
internal sealed class MeshSealPasswordCommand : Command
{
    public override int Execute(CommandContext context)
    {
        if (MeshHubOptions.From(Ctx.Settings).NotOnSpoke(MeshConfig.Load()?.Machine ?? Environment.MachineName, "The mesh SQL login") is { } spoke) { AnsiConsole.WriteLine(spoke); return 0; }
        var (ok, lines) = MeshSqlLogin.Seal([MeshConfig.FilePath, MeshTls.TicketsFile]);
        foreach (var line in lines) AnsiConsole.MarkupLine(ok ? Markup.Escape(line) : $"[red]{Markup.Escape(line)}[/]");
        return ok ? 0 : 1;
    }
}
