using System.Collections.Concurrent;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Ui.Dashboard.Notices;
using MindAttic.Orchestrator.Ui.Dashboard.Tabs;

namespace MindAttic.Orchestrator.Ui.Dashboard.Sessions;

/// <summary>
/// The open CLIs of a host with no panes (M.ORCH-T4110), UiHost's: each terminal tab of the tabs slice that runs on this machine
/// and has a running TermHost session, which is typed into over the session's pipe (<see cref="TermSendKeys"/>, as
/// <c>orchestrator send</c> does). No CLI is on screen here, so a page names the one it shows; what a run did is a shared toast.
/// <paramref name="sessions"/> lists the TermHost sessions (<see cref="TermSessions.Enumerate()"/> by default) and
/// <paramref name="type"/> types text and Enter into the session an id names.
/// </summary>
public sealed class TermHostOpenClis(DashboardModel model, Func<IReadOnlyList<TermSessionRecord>>? sessions = null,
    Func<string, string, Task<bool>>? type = null) : IOpenClis
{
    private readonly ConcurrentDictionary<string, Cli> clis = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<IOpenCli> Open
    {
        get
        {
            var running = Running();
            var open = new List<IOpenCli>();
            foreach (var tab in model.Tabs.Slice().Logins.SelectMany(l => l.Tabs))
            {
                if (tab.Node is not null || tab.Kind != TabKind.Terminal || !running.TryGetValue(tab.Id, out var session)) continue;
                var cli = clis.GetOrAdd(tab.Id, id => new(this, id));
                cli.Name = tab.Title;
                cli.Directory = session.Cwd?.Trim() ?? "";
                cli.Login = session.Login;
                cli.Request = new(tab.Title, cli.Directory) { Repo = session.Repo, ConfigDir = session.ConfigDir, Email = session.Login };
                open.Add(cli);
            }
            foreach (var gone in clis.Keys.Where(id => !running.ContainsKey(id)).ToList()) clis.TryRemove(gone, out _);
            return open;
        }
    }

    public IOpenCli? Shown => null;

    public void Notify(string title, string text) =>
        model.Notices.Publish(Guid.NewGuid().ToString("N"), new ToastRow(title, text, "working", DateTime.UtcNow));

    private Dictionary<string, TermSessionRecord> Running()
    {
        var running = new Dictionary<string, TermSessionRecord>(StringComparer.OrdinalIgnoreCase);
        foreach (var session in (sessions ?? TermSessions.Enumerate)())
            if (!session.Exited && !session.IsMenu && session.Id.Length > 0) running[session.Id] = session;
        return running;
    }

    private Task<bool> TypeAsync(string id, string text) =>
        type is not null ? type(id, text) : TermHostInput.SendAsync(TermProtocol.PipeName(id), text, submit: true, CancellationToken.None);

    private sealed class Cli(TermHostOpenClis owner, string id) : IOpenCli
    {
        public string Name { get; set; } = "";

        public string Directory { get; set; } = "";

        public PaneRequest Request { get; set; } = new("", "");

        public string? Login { get; set; }

        public string? SessionId => null;

        public string? TermId => id;

        public int? CliPid => TermActivity.Read(DateTime.UtcNow).TryGetValue(id, out var entry) ? entry.CliPid : null;

        public bool Ended => !owner.Running().ContainsKey(id);

        public bool Parked => false;

        public string? HandoffCode { get; set; }

        public Task<bool> TypeAsync(string text) => owner.TypeAsync(id, text);
    }
}
