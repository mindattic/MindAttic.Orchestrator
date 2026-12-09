using MindAttic.Orchestrator.Client.Routing;

namespace MindAttic.Orchestrator.WpfShell.Shell;

/// <summary>
/// Where the window is (M.ORCH-T4372): the current <see cref="OrchestratorRoute"/> (null is Home, the Code area's first
/// page), its history for back and forward, and the page a modal panel was opened over, as Electron's routes.ts closePanel.
/// It belongs to the UI thread: every member is called there and <see cref="Changed"/> is raised there.
/// </summary>
public sealed class Navigator
{
    private readonly List<OrchestratorRoute?> _history = [];
    private readonly Dictionary<OrchestratorArea, OrchestratorRoute?> _lastInArea = [];
    private int _index;
    private OrchestratorRoute? _behindModal;

    /// <summary>Starts on <paramref name="start"/>; null starts on Home.</summary>
    public Navigator(OrchestratorRoute? start = null)
    {
        _history.Add(start);
        Remember();
    }

    /// <summary>The current route; null is Home.</summary>
    public OrchestratorRoute? Current => _history[_index];

    /// <summary>
    /// The route whose page shows: <see cref="Current"/>, or for a modal panel the page it was opened over (Home when the
    /// app started on the panel).
    /// </summary>
    public OrchestratorRoute? Shown => IsModal(Current) ? _behindModal : Current;

    /// <summary>The area whose tab is selected: the one of the page that shows.</summary>
    public OrchestratorArea Area => AreaOf(Shown);

    public bool CanGoBack => _index > 0;

    public bool CanGoForward => _index < _history.Count - 1;

    /// <summary>The current route changed.</summary>
    public event Action? Changed;

    /// <summary>The area <paramref name="route"/> opens; Home is the Code area's.</summary>
    public static OrchestratorArea AreaOf(OrchestratorRoute? route) => route?.Area ?? OrchestratorArea.Code;

    /// <summary>Whether <paramref name="route"/> is a panel that opens as a modal over the page that was shown.</summary>
    public static bool IsModal(OrchestratorRoute? route) => route is OrchestratorRoute.Panel panel && OrchestratorPanels.IsModal(panel.Name);

    /// <summary>
    /// Goes to <paramref name="route"/> (null is Home), dropping what forward led to; with <paramref name="replace"/> it
    /// takes the current entry's place in the history. Going to the route already shown does nothing.
    /// </summary>
    public void Navigate(OrchestratorRoute? route, bool replace = false)
    {
        if (Equals(route, Current)) return;
        if (replace)
        {
            _history[_index] = route;
        }
        else
        {
            _history.RemoveRange(_index + 1, _history.Count - _index - 1);
            _history.Add(route);
            _index++;
        }
        Remember();
        Changed?.Invoke();
    }

    /// <summary>Goes to the area's page as it was last shown: Home, the Tickets area or the Flow area when it never was.</summary>
    public void GoToArea(OrchestratorArea area)
    {
        if (area == Area) return;
        Navigate(_lastInArea.TryGetValue(area, out var last) ? last : First(area));
    }

    public void Back() => Step(-1);

    public void Forward() => Step(1);

    /// <summary>Closes a modal panel: back to the page it was opened over, or Home when the app started on the panel.</summary>
    public void ClosePanel()
    {
        if (IsModal(Current)) Navigate(_behindModal);
    }

    private static OrchestratorRoute? First(OrchestratorArea area) => area switch
    {
        OrchestratorArea.Tickets => new OrchestratorRoute.Tickets(),
        OrchestratorArea.Flow => new OrchestratorRoute.Flow(),
        _ => null,
    };

    private void Step(int by)
    {
        var index = _index + by;
        if (index < 0 || index >= _history.Count) return;
        _index = index;
        Remember();
        Changed?.Invoke();
    }

    /// <summary>Keeps the current route as its area's last one and as the page a modal panel opens over, unless it is such a panel.</summary>
    private void Remember()
    {
        if (IsModal(Current)) return;
        _behindModal = Current;
        _lastInArea[AreaOf(Current)] = Current;
    }
}
