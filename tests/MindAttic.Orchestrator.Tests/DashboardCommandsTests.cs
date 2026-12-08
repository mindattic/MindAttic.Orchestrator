using System.Text.Json;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.People;
using MindAttic.Orchestrator.Ui.Dashboard.Plans;
using MindAttic.Orchestrator.Ui.Dashboard.Presence;
using MindAttic.Orchestrator.Ui.Dashboard.Prompts;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>Core's dashboard commands (M.ORCH-T3691): one named, typed command per action, params checked before anything runs,
/// typed or JSON params, host instructions for what only the window can do, and the commands Core runs acting on the model.</summary>
[TestFixture]
public sealed class DashboardCommandsTests
{
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private DashboardModel NewModel()
    {
        var dir = temps.New();
        return new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir });
    }

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    [Test]
    public void Every_command_is_named_cmd_area_verb_once_and_made_once_per_model()
    {
        var model = NewModel();
        var all = model.Commands.All;

        Assert.That(model.Commands, Is.SameAs(model.Commands));
        Assert.That(all.Select(c => c.Name), Is.Unique);
        Assert.That(all.Select(c => c.Name), Has.All.Match(@"^cmd\.[A-Za-z]+\.[A-Za-z]+$"));
        Assert.That(all.Select(c => c.Origin), Has.None.Empty);
        Assert.That(all.Select(c => c.Name), Is.SupersetOf(new[]
        {
            OpenTicketCommand.Name, OpenPlanCommand.Name, SetExpandedCommand.Name, "cmd.prompts.reorder", SetBillingCommand.Name,
            Ui.Dashboard.Sessions.SessionsQuickSaveAllCommand.Name,
        }));
    }

    [Test]
    public void Declaring_a_bad_or_repeated_name_or_handling_with_other_types_throws()
    {
        var commands = new DashboardCommands();
        commands.Declare<OpenTicketCommand, HostInstruction>("cmd.tickets.open", "test");

        Assert.Throws<ArgumentException>(() => commands.Declare<OpenTicketCommand, HostInstruction>("cmd.tickets.open", "test"));
        Assert.Throws<ArgumentException>(() => commands.Declare<OpenTicketCommand, HostInstruction>("tickets.open", "test"));
        Assert.Throws<ArgumentException>(() => commands.Declare<OpenTicketCommand, HostInstruction>("cmd.tickets open", "test"));
        Assert.Throws<ArgumentException>(() => commands.Handle<OpenTicketCommand, bool>("cmd.tickets.open", _ => true));
        Assert.Throws<ArgumentException>(() => commands.Handle<OpenTicketCommand, HostInstruction>("cmd.nope.none", _ => new("x", "")));
    }

    [Test]
    public async Task An_unknown_name_and_params_of_another_shape_are_refused()
    {
        var commands = NewModel().Commands;

        var unknown = await commands.InvokeAsync("cmd.nope.none");
        var wrongType = await commands.InvokeAsync(OpenTicketCommand.Name, new OpenPlanCommand(@"C:\a.md"));
        var missing = await commands.InvokeAsync(OpenTicketCommand.Name);
        var badJson = await commands.InvokeAsync(OpenTicketCommand.Name, Json("[1, 2]"));

        Assert.That(unknown.Ok, Is.False);
        Assert.That(unknown.Problems.Single(), Does.Contain("no command"));
        foreach (var outcome in new[] { wrongType, missing, badJson })
        {
            Assert.That(outcome.Ok, Is.False);
            Assert.That(outcome.Result, Is.Null);
            Assert.That(outcome.Problems.Single(), Does.Contain(nameof(OpenTicketCommand)));
        }
    }

    [Test]
    public async Task A_ticket_id_opens_as_an_instruction_and_anything_else_is_refused()
    {
        var commands = NewModel().Commands;

        var opened = await commands.InvokeAsync(OpenTicketCommand.Name, new OpenTicketCommand("m.orch-t3691"));
        var fromJson = await commands.InvokeAsync(OpenTicketCommand.Name, Json("""{ "id": "M.ORCH-T1" }"""));
        var refused = await commands.InvokeAsync(OpenTicketCommand.Name, new OpenTicketCommand("not a ticket"));

        Assert.That(opened.ResultAs<HostInstruction>(), Is.EqualTo(new HostInstruction(HostInstruction.OpenTicket, "M.ORCH-T3691")));
        Assert.That(fromJson.ResultAs<HostInstruction>()?.Target, Is.EqualTo("M.ORCH-T1"));
        Assert.That(refused.Ok, Is.False);
        Assert.That(refused.Problems.Single(), Does.Contain("Not a ticket id"));
    }

    [Test]
    public async Task A_command_with_no_params_runs_with_none_and_hands_back_its_instruction()
    {
        var commands = NewModel().Commands;

        var app = await commands.InvokeAsync(OpenTicketsAppCommand.Name);
        var roadmap = await commands.InvokeAsync(ShowRoadmapCommand.Name, Json("null"));

        Assert.That(app.ResultAs<HostInstruction>()?.Kind, Is.EqualTo(HostInstruction.OpenTicketsApp));
        Assert.That(roadmap.ResultAs<HostInstruction>()?.Kind, Is.EqualTo(HostInstruction.OpenRoadmap));
    }

    [Test]
    public async Task A_plan_opens_or_shows_only_by_its_full_path()
    {
        var commands = NewModel().Commands;
        var path = Path.Combine(temps.New(), "plan.md");

        var open = await commands.InvokeAsync(OpenPlanCommand.Name, new OpenPlanCommand(path));
        var reveal = await commands.InvokeAsync(RevealPlanCommand.Name, new RevealPlanCommand(path));
        var relative = await commands.InvokeAsync(OpenPlanCommand.Name, new OpenPlanCommand(@"docs\plans\plan.md"));
        var blank = await commands.InvokeAsync(RevealPlanCommand.Name, new RevealPlanCommand(" "));

        Assert.That(open.ResultAs<HostInstruction>(), Is.EqualTo(new HostInstruction(HostInstruction.OpenFile, path)));
        Assert.That(reveal.ResultAs<HostInstruction>(), Is.EqualTo(new HostInstruction(HostInstruction.RevealFile, path)));
        Assert.That(relative.Ok, Is.False);
        Assert.That(blank.Ok, Is.False);
    }

    [Test]
    public async Task Declared_commands_the_host_hasnt_handled_are_refused_until_it_does()
    {
        var commands = NewModel().Commands;
        Assume.That(commands.Find(TogglePlansCommand.Name)?.Handled, Is.False);

        var before = await commands.InvokeAsync(TogglePlansCommand.Name);
        var open = false;
        commands.Handle<TogglePlansCommand, bool>(TogglePlansCommand.Name, _ => open = !open);
        var after = await commands.InvokeAsync(TogglePlansCommand.Name);

        Assert.That(before.Problems.Single(), Does.Contain("isn't run by this host"));
        Assert.That(after.ResultAs<bool>(), Is.True);
        Assert.That(open, Is.True);
        Assert.That(commands.Find(TogglePlansCommand.Name)?.Handled, Is.True);
    }

    [Test]
    public async Task Setting_a_sidebar_node_expanded_writes_its_shared_row()
    {
        var model = NewModel();

        var blank = await model.Commands.InvokeAsync(SetExpandedCommand.Name, new SetExpandedCommand(" ", null, true));
        var set = await model.Commands.InvokeAsync(SetExpandedCommand.Name, Json("""{ "machine": "RIG", "login": "a@b.com", "expanded": false }"""));

        Assert.That(blank.Ok, Is.False);
        Assert.That(set.Ok, Is.True, string.Join(" ", set.Problems));
        Assert.That(model.Expansion.Nodes.Shared("RIG", "a@b.com", null), Is.False);
    }

    [Test]
    public async Task Prompt_queue_commands_check_their_ids_and_move_or_remove_the_item()
    {
        var model = NewModel();
        var replica = model.MeshUi.Replica;
        var a = PromptQueue.Add(replica, "s1", "a", "rig");
        var b = PromptQueue.Add(replica, "s1", "b", "rig");

        var badIndex = await model.Commands.InvokeAsync("cmd.prompts.reorder", new PromptReorder("s1", b.Id, -1));
        var noItem = await model.Commands.InvokeAsync("cmd.prompts.remove", new PromptRemove("s1", ""));
        var next = await model.Commands.InvokeAsync("cmd.prompts.deliverNow", new PromptDeliverNow("s1", b.Id));
        var removed = await model.Commands.InvokeAsync("cmd.prompts.remove", new PromptRemove("s1", a.Id));

        Assert.That(badIndex.Problems.Single(), Does.Contain("below 0"));
        Assert.That(noItem.Problems.Single(), Does.Contain("queued prompt"));
        Assert.That(next.ResultAs<bool>(), Is.True);
        Assert.That(removed.ResultAs<bool>(), Is.True);
        Assert.That(PromptQueue.Items(replica, "s1").Select(p => p.Text), Is.EqualTo(new[] { "b" }));
    }

    [Test]
    public async Task Billing_takes_only_a_mode_a_person_named_and_people_commands_need_an_email()
    {
        var commands = NewModel().Commands;

        var noMode = await commands.InvokeAsync(SetBillingCommand.Name, new SetBillingCommand(""));
        var unknown = await commands.InvokeAsync(SetBillingCommand.Name, Json("""{ "mode": "cheapest" }"""));
        var api = await commands.InvokeAsync(SetBillingCommand.Name, new SetBillingCommand("api key"));
        var badEmail = await commands.InvokeAsync(SignOutCommand.Name, new SignOutCommand("nobody"));
        var limits = await commands.InvokeAsync(SetOrgLimitCommand.Name, new SetOrgLimitCommand("a@b.com", 120, null));
        var resetWithPercent = await commands.InvokeAsync(SetOrgLimitCommand.Name, new SetOrgLimitCommand("a@b.com", 90, null, Reset: true));

        Assert.That(noMode.Problems.Single(), Does.Contain("Not a billing mode"));
        Assert.That(unknown.Problems.Single(), Does.Contain("cheapest"));
        Assert.That(api.Problems.Single(), Does.Contain("isn't run by this host"), "a valid mode passes the check; Core never switches billing itself");
        Assert.That(badEmail.Problems.Single(), Does.Contain("Not an email"));
        Assert.That(limits.Problems.Single(), Does.Contain("0 to 100"));
        Assert.That(resetWithPercent.Problems.Single(), Does.Contain("no percentages"));
    }

    [Test]
    public async Task Allowing_past_the_weekly_target_takes_a_login_a_time_and_never_the_api_key()
    {
        var commands = NewModel().Commands;

        var badEmail = await commands.InvokeAsync(AllowOrgCommand.Name, new AllowOrgCommand("nobody"));
        var badTime = await commands.InvokeAsync(AllowOrgCommand.Name, new AllowOrgCommand("a@b.com", "Tuesday-ish"));
        var apiKey = await commands.InvokeAsync(AllowOrgCommand.Name, new AllowOrgCommand(MindAttic.Orchestrator.Billing.ApiKeyPerson.Email));
        var apiKeyBack = await commands.InvokeAsync(DisallowOrgCommand.Name, new DisallowOrgCommand(MindAttic.Orchestrator.Billing.ApiKeyPerson.Email));

        Assert.That(badEmail.Problems.Single(), Does.Contain("Not an email"));
        Assert.That(badTime.Problems.Single(), Does.Contain("Not an ISO 8601 time"));
        Assert.That(apiKey.Problems.Single(), Does.Contain("never allowed or chosen"));
        Assert.That(apiKeyBack.Problems.Single(), Does.Contain("never allowed or chosen"));
    }
}
