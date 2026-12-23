using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Term;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5551: a prompt a machine queued is typed only into an empty, untouched input box, and one held never holds up a
/// person's.</summary>
public sealed class MachinePromptsTests
{
    private static readonly DateTime Now = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(3), Quiet = TimeSpan.FromSeconds(120);
    private static readonly string Rule = new('─', 40);

    private static TermScreenText Screen(string box, string footer = "  auto mode on", bool asking = false) => new(asking, 40, 10, ["said", Rule, box, Rule, footer]);
    private static readonly TermScreenText Permission = new(false, 40, 10, ["╌╌╌╌╌╌", " Do you want to proceed?", " ❯ 1. Yes", "   2. No"]);

    private static string? Why(string by, TermTyped? typed, TermScreenText? screen, bool busy = false, bool asking = false, bool noSession = false, bool noTurn = false) =>
        MachinePrompts.WhyWait(by, new(typed, screen, noSession || noTurn ? null : (busy, asking), noSession), Quiet, Now);

    [Test]
    public void The_foremans_goes_only_into_an_idle_cli_with_an_untouched_box()
    {
        var clean = new TermTyped(Now.AddMinutes(-10), false);
        Assert.Multiple(() =>
        {
            Assert.That(Why("foreman", clean, Screen("❯\u00a0Try \"fix typecheck errors\"")), Is.Null, "its grey hint isn't typing");
            Assert.That(Why("foreman", clean with { Unsent = true }, Screen("❯")), Is.Not.Null);
            Assert.That(Why("foreman", clean with { AtUtc = Now.AddSeconds(-119) }, Screen("❯")), Is.Not.Null);
            Assert.That(Why("foreman", clean, Screen("❯"), busy: true), Is.Not.Null);
            Assert.That(Why("foreman", clean, Screen("❯"), asking: true), Is.Not.Null);
            Assert.That(Why("foreman", clean, Screen("❯"), noTurn: true), Is.Not.Null, "its state can't be read");
            Assert.That(Why("foreman", clean, Permission), Is.Not.Null, "no input box");
            Assert.That(Why("foreman", clean, null), Is.Not.Null);
            Assert.That(Why("foreman", clean, Screen("❯", "  auto mode on · esc to interrupt")), Is.Not.Null);
            Assert.That(Why("foreman", clean, Screen("❯ Press up to edit queued messages")), Is.Not.Null);
        });
    }

    [Test]
    public void A_cli_with_no_session_yet_takes_the_foremans_only_while_nobody_has_typed_in_it()
    {
        Assert.That(Why("foreman", new(null, false), Screen("❯"), noSession: true), Is.Null);
        Assert.That(Why("foreman", new(Now.AddHours(-1), false), Screen("❯"), noSession: true), Is.Not.Null);
        Assert.That(Why("foreman", null, Screen("❯"), noSession: true), Is.Not.Null);
    }

    [Test]
    public void An_older_host_needs_a_plainly_empty_box()
    {
        Assert.That(Why("orchestrator", null, Screen("❯\u00a0")), Is.Null);
        Assert.That(Why("orchestrator", null, Screen("❯ half a thought")), Is.Not.Null);
        Assert.That(Why("orchestrator", null, null), Is.Not.Null);
        Assert.That(Why("orchestrator", new(null, false), null), Is.Null, "a newer host's word is enough");
    }

    [Test]
    public void The_box_is_read_with_all_its_lines_and_from_the_bottom()
    {
        var screen = new TermScreenText(false, 40, 10, [Rule, "❯ old", Rule, "text", Rule, "❯ one", "  two", Rule, "footer"]);
        Assert.That(TermInputBox.Read(screen), Is.EqualTo(new TermInputBox("one\n  two", false)));
        Assert.That(TermInputBox.Read(Permission), Is.Null);
    }

    private static PromptQueueDelivery Delivery(MeshUiReplica replica, Func<DateTime> clock, TermActivityEntry? badge, List<string> sent, Func<string?> why) =>
        new(replica, "rig", () => Settle, () => { }, clock, _ => badge is null ? new Dictionary<string, TermActivityEntry>() : new() { ["s1"] = badge }, () => ["s1"],
            (_, text) => { sent.Add(text); return Task.CompletedTask; }) { WhyWait = (_, _, _) => Task.FromResult(why()) };

    [Test]
    public async Task A_held_one_waits_with_its_reason_and_lets_a_persons_past()
    {
        var replica = new MeshUiReplica(null);
        PromptQueue.Add(replica, "s1", "machine", "foreman");
        PromptQueue.Add(replica, "s1", "person", "rig");
        var (now, sent, why) = (Now, new List<string>(), (string?)"draft");
        var delivery = Delivery(replica, () => now, new(TermActivity.Idle, 0), sent, () => why);
        await delivery.TickAsync();
        now += Settle;
        await delivery.TickAsync();
        Assert.That(sent, Is.EqualTo(new[] { "person" }));
        Assert.That(delivery.Waiting["s1"], Is.EqualTo("draft"));

        why = null;
        now += Settle;
        await delivery.TickAsync();
        Assert.That(sent, Is.EqualTo(new[] { "person", "machine" }));
        Assert.That(delivery.Waiting, Is.Empty);
    }

    [Test]
    public async Task Typing_that_starts_as_it_is_taken_puts_it_back()
    {
        var replica = new MeshUiReplica(null);
        PromptQueue.Add(replica, "s1", "machine", "foreman");
        var (now, sent, asked) = (Now, new List<string>(), 0);
        var delivery = Delivery(replica, () => now, new(TermActivity.Idle, 0), sent, () => ++asked == 2 ? "draft" : null);
        await delivery.TickAsync();
        now += Settle;
        await delivery.TickAsync();
        Assert.That(sent, Is.Empty);
        Assert.That(PromptQueue.Items(replica, "s1").Single(), Has.Property("State").EqualTo(PromptQueue.Queued).And.Property("Node").Null);
    }

    [TestCase(true, false)]
    [TestCase(false, false, Description = "really working")]
    [TestCase(false, true, Description = "no badge")]
    public async Task Only_the_foremans_reaches_a_cli_held_by_a_claim_or_with_no_badge(bool claimOnly, bool noBadge)
    {
        var replica = new MeshUiReplica(null);
        PromptQueue.Add(replica, "s1", "person", "rig");
        PromptQueue.Add(replica, "s1", "machine", "foreman");
        var (now, sent) = (Now, new List<string>());
        var delivery = Delivery(replica, () => now, noBadge ? null : new(TermActivity.Busy, 0) { ClaimOnly = claimOnly }, sent, () => null);
        for (var i = 0; i < 3; i++) { await delivery.TickAsync(); now += Settle; }
        Assert.That(sent, Is.EqualTo(claimOnly || noBadge ? new[] { "machine" } : []));
    }
}
