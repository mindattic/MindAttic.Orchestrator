using System.Collections.Concurrent;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Ui.Dashboard.Sidebar;

namespace MindAttic.Orchestrator.Ui.Dashboard.Tabs;

/// <summary>
/// The other mesh machines' CLIs opened as tabs here (M.ORCH-T4077), by tab id (<see cref="TeamWall.KeyOf"/>: "gateway/session"),
/// each with the login it runs on there. <see cref="TabsFeed"/> lists them after this machine's own on every pass, so the mirror
/// of this machine's sessions doesn't close them.
/// </summary>
public sealed class PeerTabSet
{
    private readonly ConcurrentDictionary<string, (string Login, TabEntry Tab)> open = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> closed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Keeps <paramref name="tab"/> (its <see cref="TabEntry.Node"/> the gateway it runs behind) under <paramref name="login"/>.</summary>
    public void Open(string login, TabEntry tab)
    {
        closed.TryRemove(tab.Id, out _);
        open[tab.Id] = (login, tab);
    }

    /// <summary>Forgets tab <paramref name="tabId"/>, closed here by the person, so the mirror of the peers' CLIs leaves it closed
    /// (<see cref="WasClosed"/>); false when it wasn't one.</summary>
    public bool Close(string tabId)
    {
        if (!open.TryRemove(tabId, out var was)) return false;
        closed[was.Tab.Id] = was.Tab.Node ?? "";
        return true;
    }

    /// <summary>Whether tab <paramref name="tabId"/> was closed here and not opened since (M.ORCH-T4181).</summary>
    public bool WasClosed(string tabId) => closed.ContainsKey(tabId);

    /// <summary>Lets the tabs closed here open again where <paramref name="gone"/> (tab id, gateway) holds: the CLI is gone from
    /// its machine, so one with its id is another.</summary>
    public void Reopen(Func<string, string, bool> gone)
    {
        foreach (var (id, gateway) in closed)
            if (gone(id, gateway)) closed.TryRemove(id, out _);
    }

    /// <summary>The tabs still to show, by login in the order opened ids sort: one stays while its gateway in
    /// <paramref name="sources"/> still lists its CLI or can't be reached (<see cref="SidebarRules.KeepReattaching"/>), and is
    /// forgotten once the gateway answers without it. No read yet (null) keeps them all.</summary>
    public IReadOnlyList<LoginTabs> Alive(IReadOnlyList<WallSource>? sources)
    {
        if (sources is not null)
            foreach (var (id, (_, tab)) in open)
            {
                var source = sources.FirstOrDefault(s => string.Equals(s.Gateway, tab.Node, StringComparison.OrdinalIgnoreCase));
                if (!SidebarRules.KeepReattaching(source is not null, source?.Online == true,
                        source?.Sessions.Any(x => string.Equals(x.Key, id, StringComparison.OrdinalIgnoreCase)) == true))
                    open.TryRemove(id, out _);
            }
        return [.. open.Values.OrderBy(o => o.Tab.Id, StringComparer.OrdinalIgnoreCase)
            .GroupBy(o => o.Login, StringComparer.OrdinalIgnoreCase)
            .Select(g => new LoginTabs(g.Key, [.. g.Select(o => o.Tab)]))];
    }
}
