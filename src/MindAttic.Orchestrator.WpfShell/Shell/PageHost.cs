using System.Windows;
using System.Windows.Controls;
using MindAttic.Orchestrator.Client.Routing;
using MindAttic.Orchestrator.WpfShell.Code;
using MindAttic.Orchestrator.WpfShell.KitGaps;

namespace MindAttic.Orchestrator.WpfShell.Shell;

/// <summary>
/// Shows the page a module registered for the route the <see cref="Navigator"/> shows (M.ORCH-T4372); Home, which is no
/// route, is <see cref="HomePage"/>, and a route no module has a page for shows its path. The Code area's page stays in the
/// tree, collapsed, while the Tickets or Flow area shows, so what it holds (a terminal, a slice) stays attached; the other
/// areas' pages are dropped when left. A page that is <see cref="IDisposable"/> is disposed when it is replaced.
/// </summary>
public sealed class PageHost : Grid
{
    private readonly App _app = (App)Application.Current;
    private FrameworkElement? _codePage;
    private OrchestratorRoute? _codeRoute;
    private FrameworkElement? _otherPage;
    private OrchestratorRoute? _otherRoute;

    public PageHost()
    {
        Loaded += (_, _) =>
        {
            _app.Navigator.Changed -= Show;
            _app.Navigator.Changed += Show;
            Show();
        };
        Unloaded += (_, _) => _app.Navigator.Changed -= Show;
    }

    private void Show()
    {
        var route = _app.Navigator.Shown;
        if (Navigator.AreaOf(route) == OrchestratorArea.Code)
        {
            Replace(ref _otherPage, null);
            _otherRoute = null;
            if (_codePage is null || !Equals(route, _codeRoute)) Replace(ref _codePage, Create(route));
            _codeRoute = route;
            _codePage!.Visibility = Visibility.Visible;
            return;
        }
        if (_codePage is not null) _codePage.Visibility = Visibility.Collapsed;
        if (_otherPage is null || !Equals(route, _otherRoute)) Replace(ref _otherPage, Create(route));
        _otherRoute = route;
    }

    private FrameworkElement Create(OrchestratorRoute? route)
    {
        if (route is null) return new HomePage();
        return _app.Modules.CreatePage(route) ?? new EmptyState { Title = route.Path() };
    }

    private void Replace(ref FrameworkElement? page, FrameworkElement? with)
    {
        // A module that keeps one page for many routes (the CLI page) hands back the page shown: it stays where it is.
        if (ReferenceEquals(page, with)) return;
        if (page is not null)
        {
            Children.Remove(page);
            (page as IDisposable)?.Dispose();
        }
        page = with;
        if (with is not null) Children.Add(with);
    }
}
