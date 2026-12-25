using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Ui.Dashboard.Logins;

namespace MindAttic.SideBar.Ui.Dashboard.People;

/// <summary>What one pass of the users and orgs slices reads beside the login cards' read (M.ORCH-T4025): the orgs, and each roster
/// member's credential state when a read of it was due (null otherwise, the last kept). Never a password.</summary>
public sealed record PeopleRead(OrgDirectory Orgs, IReadOnlyList<UserCredentialRow>? Credentials);

/// <summary>
/// The users and orgs slices worked out in Core (M.ORCH-T4025), so UiHost publishes them with no WPF: after each pass of
/// <see cref="DashboardModel.LoginsFeed"/>, every login's Users row from its tab, lock and CLI tabs, each roster member's credential
/// state every <see cref="OrchestratorSettings.UsersCredentialReadSeconds"/>, and every org's pill with the org shown, by the rules
/// WPF's root tab uses. UiHost runs one over its model.
/// </summary>
public sealed class PeopleFeed(DashboardModel model, Func<LoginCardsRead, DateTime, PeopleRead?> read) : IDisposable
{
    private int started;

    /// <summary>Works the slices out after every login cards pass from now on.</summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref started, 1) == 1) return;
        model.LoginsFeed.Passed += Pass;
    }

    /// <summary>One pass over <paramref name="cards"/>: reads the rest and sets the two slices. Never throws.</summary>
    public void Pass(LoginCardsRead cards, DateTime nowUtc)
    {
        try
        {
            if (read(cards, nowUtc) is { } people)
            {
                var options = model.Aggregator.Options;
                Apply(model, cards, people, options.WorkingWindow, options.WaitingWindow);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "The users and orgs couldn't be worked out");
        }
    }

    /// <summary>Stops following the login cards' passes.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref started, 2) != 1) return;
        model.LoginsFeed.Passed -= Pass;
    }

    /// <summary>A reader of <paramref name="model"/>'s stores: the orgs every pass, the credential state once its interval has passed
    /// since the last read.</summary>
    public static Func<LoginCardsRead, DateTime, PeopleRead?> Reader(DashboardModel model)
    {
        var credentialsReadUtc = DateTime.MinValue;
        return (cards, nowUtc) =>
        {
            var orgs = model.Aggregator.Db.TryLoadOrgs();
            IReadOnlyList<UserCredentialRow>? credentials = null;
            if (nowUtc - credentialsReadUtc >= OrchestratorSettings.SecondsSpan(cards.Settings.UsersCredentialReadSeconds, 5))
            {
                credentialsReadUtc = nowUtc;
                try { credentials = [.. UserCredential.ForRoster(MemberRoster.Load(model.Aggregator.Db)).Select(c => c.Row)]; }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    OrchestratorLog.For("Dashboard").Warning(ex, "The roster's credentials couldn't be read");
                }
            }
            return new(orgs, credentials);
        };
    }

    /// <summary>Sets <paramref name="model"/>'s users and orgs slices from <paramref name="cards"/>' logins and <paramref name="read"/>:
    /// each login but the API key's with its title, sign-in, lock and running project CLIs (its tabs with a repo); each org's pill
    /// with its logins and how many of their repos wait, cut with the working and waiting windows.</summary>
    public static void Apply(DashboardModel model, LoginCardsRead cards, PeopleRead read, TimeSpan workingWindow, TimeSpan waitingWindow)
    {
        var snapshot = cards.Snapshot;
        var tabs = model.Tabs.Slice();
        var users = new List<UserRow>();
        foreach (var tab in cards.Tabs)
        {
            if (tab.IsApiKey || AccountDirs.Normalize(tab.Email ?? snapshot.GlobalEmail) is not { } email) continue;
            var running = tabs.Logins.FirstOrDefault(l => l.Login.Equals(email, StringComparison.OrdinalIgnoreCase))?.Tabs
                .Where(t => !string.IsNullOrEmpty(t.Repo)).Select(t => t.Title).ToList() ?? [];
            users.Add(new(email, tab.Title, tab.SignedIn, LoginLocks.For(cards.Locks, email) is not null, running,
                tab.SignedIn ? cards.Plans.GetValueOrDefault(email) ?? cards.Rows.FirstOrDefault(r => email.Equals(AccountDirs.Normalize(r.Email), StringComparison.Ordinal))?.Plan : null));
        }
        model.Users.SetUsers(users);
        if (read.Credentials is { } credentials) model.Users.SetCredentials(credentials);

        var orgs = model.Orgs;
        orgs.Apply(read.Orgs);
        var pills = read.Orgs.Orgs.ToDictionary(o => o.Id, o =>
        {
            var inOrg = cards.Tabs.Where(t => read.Orgs.InOrg(o.Id, t)).ToList();
            return (OrgScope.Summary(read.Orgs, o.Id, inOrg.Count),
                inOrg.Sum(t => LoginScope.For(snapshot, t.Email, workingWindow, waitingWindow).Waiting));
        }, StringComparer.Ordinal);
        orgs.Publish(o => pills.TryGetValue(o.Id, out var pill) ? pill : ("", 0), Billing.UsageCredits.Of(cards.Settings, cards.Credits).Face);
    }
}
