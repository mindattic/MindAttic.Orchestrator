using Microsoft.Extensions.DependencyInjection;
using MindAttic.Components.Electron.Host;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.Ui.Dashboard;
using NUnit.Framework;
using OrgsSlice = MindAttic.Orchestrator.Ui.Contract.OrgsSlice;
using PeopleRead = MindAttic.Orchestrator.Ui.Dashboard.People.PeopleRead;
using UserCredentialRow = MindAttic.Orchestrator.Ui.Dashboard.People.UserCredentialRow;
using UsersSlice = MindAttic.Orchestrator.Ui.Contract.UsersSlice;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// Core works out the users and orgs slices itself (M.ORCH-T4025): UiHost, with no WPF, publishes every login's Users row, the
/// roster's credential state (never a password) and the orgs' pills from the login cards' read and a fixture of the rest.
/// </summary>
public sealed class UiHostPeopleTests
{
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    [Test]
    public async Task UiHost_publishes_the_users_and_orgs_from_Core_inputs()
    {
        var dir = temps.New();
        var cards = UiHostLoginCardsTests.Fixture(DateTime.UtcNow);
        var people = new PeopleRead(OrgDirectory.Single, [new UserCredentialRow("bob@example.com", "Bob", true, "")]);
        await using var host = await UiHostTestHost.StartAsync(builder => builder.Services.AddSingleton(
            new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir })
                { ReadMesh = static _ => null, FollowStatus = static (_, _) => Task.CompletedTask, ReadTabs = static (_, _) => null, ReadHostStatus = static (_, _) => null, ReadNotices = static (_, _) => null, ReadInbox = static (_, _) => null, ReadConsents = static _ => [], ReadPresence = static _ => null, ReadLoginCards = _ => cards, ReadPeople = (_, _) => people }));
        var state = host.Service<IElectronState>();

        var users = await UiHostLoginCardsTests.Published<UsersSlice>(state, OrchestratorStatePaths.Users, s => s.Users.Count == 2 && s.Credentials.Count == 1);
        var orgs = await UiHostLoginCardsTests.Published<OrgsSlice>(state, OrchestratorStatePaths.Orgs, s => s.Orgs.Count == 1);

        Assert.Multiple(() =>
        {
            Assert.That(users.Users.Select(u => (u.Email, u.Title, u.Locked)),
                Is.EqualTo(new[] { ("ann@example.com", "Ann", false), ("bob@example.com", "Bob", true) }));
            Assert.That(users.Credentials.Single().HasCredential, Is.True);
            Assert.That((orgs.SelectedId, orgs.HasOrgs, orgs.Orgs[0].Id), Is.EqualTo((Organization.DefaultId, false, Organization.DefaultId)));
        });
    }
}
