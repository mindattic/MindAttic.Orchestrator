using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2624: which pin governs a ticket and whom it refuses, without a database.</summary>
public sealed class MeshPinsTests
{
    private static MeshPins.Pin Pin(string kind, string target, string? machine, string? login) =>
        new(kind, target, machine, login, "setter", new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc));

    [TestCase("M.ORCH-T2624", "ticket", "M.ORCH-T2624")]
    [TestCase("mat-t5", "ticket", "MAT-T5")]
    [TestCase("MindAttic.Orchestrator", "repo", "MindAttic.Orchestrator")]
    [TestCase("  GTFO.Game ", "repo", "GTFO.Game")]
    public void A_ticket_id_is_a_ticket_pin_anything_else_a_repo_pin(string given, string kind, string target) =>
        Assert.That(MeshPins.TargetOf(given), Is.EqualTo((kind, target)));

    [Test]
    public void A_tickets_own_pin_overrides_its_repos()
    {
        var pins = new[] { Pin("repo", "MindAttic.Orchestrator", "alpha", null), Pin("ticket", "M.ORCH-T1", "beta", null) };
        Assert.That(MeshPins.Governing(pins, "m.orch-t1", "MindAttic.Orchestrator")!.Machine, Is.EqualTo("beta"));
        Assert.That(MeshPins.Governing(pins, "M.ORCH-T2", "mindattic.orchestrator")!.Machine, Is.EqualTo("alpha"));
        Assert.That(MeshPins.Governing(pins, "M.ORCH-T2", "Other.Repo"), Is.Null);
        Assert.That(MeshPins.Governing(pins, "M.ORCH-T2", null), Is.Null, "no repo known: only a ticket pin applies");
    }

    [Test]
    public void A_machine_pin_refuses_every_other_machine_only()
    {
        var pin = Pin("ticket", "M.ORCH-T1", "Alpha", null);
        Assert.That(MeshPins.Refusal(pin, "M.ORCH-T1", "alpha", "anyone@x.com"), Is.Null);
        Assert.That(MeshPins.Refusal(pin, "M.ORCH-T1", "beta", "anyone@x.com"), Does.Contain("pinned to machine Alpha"));
    }

    [Test]
    public void A_login_pin_refuses_every_other_login_and_an_unknown_one()
    {
        var pin = Pin("repo", "MindAttic.Orchestrator", null, "ryan@x.com");
        Assert.That(MeshPins.Refusal(pin, "M.ORCH-T1", "any", "RYAN@x.com"), Is.Null);
        Assert.That(MeshPins.Refusal(pin, "M.ORCH-T1", "any", "amy@x.com"), Does.Contain("repo MindAttic.Orchestrator"));
        Assert.That(MeshPins.Refusal(pin, "M.ORCH-T1", "any", null), Is.Not.Null);
    }

    [Test]
    public void A_remote_start_is_refused_only_where_its_repos_pin_forbids_it()
    {
        MeshPins.Pin[] pins = [Pin("repo", "MindAttic.Orchestrator", "Alpha", "ryan@x.com"), Pin("ticket", "M.ORCH-T1", "Beta", null)];
        Assert.That(MeshPins.StartRefusal(pins, "mindattic.orchestrator", "alpha", "RYAN@x.com"), Is.Null);
        Assert.That(MeshPins.StartRefusal(pins, "MindAttic.Orchestrator", "beta", "ryan@x.com"), Does.Contain("pinned to machine Alpha"));
        Assert.That(MeshPins.StartRefusal(pins, "MindAttic.Orchestrator", "alpha", "amy@x.com"), Is.Not.Null);
        Assert.That(MeshPins.StartRefusal(pins, "MindAttic.Tickets", "beta", "amy@x.com"), Is.Null, "a ticket's pin never blocks a CLI start");
    }

    [Test]
    public void A_machine_and_login_pin_needs_both()
    {
        var pin = Pin("ticket", "M.ORCH-T1", "alpha", "ryan@x.com");
        Assert.That(MeshPins.Refusal(pin, "M.ORCH-T1", "alpha", "ryan@x.com"), Is.Null);
        Assert.That(MeshPins.Refusal(pin, "M.ORCH-T1", "alpha", "amy@x.com"), Is.Not.Null);
        Assert.That(MeshPins.Refusal(pin, "M.ORCH-T1", "beta", "ryan@x.com"), Is.Not.Null);
        Assert.That(MeshPins.Describe(pin), Is.EqualTo("machine alpha, login ryan@x.com"));
    }

    [Test]
    public void No_pin_refuses_nothing() => Assert.That(MeshPins.Refusal(null, "M.ORCH-T1", "beta", null), Is.Null);

    private static MeshPins.Presence Present(string[] machines, params (string Machine, string Login)[] signedIn) =>
        new(new HashSet<string>(machines, StringComparer.OrdinalIgnoreCase),
            signedIn.Select(s => MeshLogins.Grid.Key(s.Machine, s.Login)).ToHashSet(StringComparer.Ordinal));

    [Test]
    public void A_soft_pin_refuses_no_claim_and_no_start()
    {
        var pin = Pin("repo", "MindAttic.Orchestrator", "alpha", "ryan@x.com") with { Hard = false };
        Assert.That(MeshPins.Refusal(pin, "M.ORCH-T1", "beta", "amy@x.com"), Is.Null);
        Assert.That(MeshPins.StartRefusal([pin], "MindAttic.Orchestrator", "beta", "amy@x.com"), Is.Null);
        Assert.That(MeshPins.Elsewhere(pin, "beta", "amy@x.com"), Is.True, "the selection still leaves it to alpha while alpha is there");
    }

    [Test]
    public void A_hard_pin_to_an_absent_machine_is_blocked_waiting_for_it()
    {
        var pin = Pin("ticket", "M.ORCH-T1", "alpha", null);
        Assert.That(MeshPins.Blocked(pin, Present(["beta"])), Is.EqualTo("blocked: waiting for machine alpha"));
        Assert.That(MeshPins.Blocked(pin, Present(["ALPHA", "beta"])), Is.Null);
        Assert.That(MeshPins.State(pin, Present(["alpha"])), Is.EqualTo("hard"));
    }

    [Test]
    public void A_hard_login_pin_is_blocked_until_the_login_signs_in_on_a_live_machine()
    {
        var pin = Pin("repo", "MindAttic.Orchestrator", null, "ryan@x.com");
        Assert.That(MeshPins.Blocked(pin, Present(["alpha"], ("alpha", "amy@x.com"))), Does.Contain("waiting for login ryan@x.com"));
        Assert.That(MeshPins.Blocked(pin, Present(["alpha"], ("alpha", "RYAN@x.com"))), Is.Null);
        var both = Pin("repo", "MindAttic.Orchestrator", "alpha", "ryan@x.com");
        Assert.That(MeshPins.Blocked(both, Present(["alpha", "beta"], ("beta", "ryan@x.com"))), Is.EqualTo("blocked: waiting for login ryan@x.com to sign in on alpha"));
    }

    [Test]
    public void A_soft_pin_is_never_blocked_and_says_when_it_is_open_to_any()
    {
        var pin = Pin("ticket", "M.ORCH-T1", "alpha", null) with { Hard = false };
        Assert.That(MeshPins.Blocked(pin, Present(["beta"])), Is.Null);
        Assert.That(MeshPins.State(pin, Present(["beta"])), Is.EqualTo("soft: away, open to any"));
        Assert.That(MeshPins.State(pin, Present(["alpha"])), Is.EqualTo("soft"));
    }

    [Test]
    public void An_expiring_pin_names_its_end()
    {
        var until = new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
        var pin = Pin("ticket", "M.ORCH-T1", "alpha", null) with { Expires = until };
        Assert.That(MeshPins.State(pin, Present(["alpha"])), Is.EqualTo($"hard, until {until.ToLocalTime():yyyy-MM-dd HH:mm}"));
    }

    [Test]
    public void The_schema_adds_hard_and_expires_to_mesh_pins_as_nullable_columns()
    {
        Assert.That(MeshSchema.Version, Is.GreaterThanOrEqualTo(MeshPins.HardSoftVersion));
        Assert.That(MeshSchema.Script, Does.Contain("ADD hard BIT NULL").And.Contain("ADD expires DATETIME2 NULL"));
    }

    [Test]
    public void The_schema_makes_mesh_pins_with_no_owner_trigger()
    {
        Assert.That(MeshSchema.Version, Is.GreaterThanOrEqualTo(MeshPins.SchemaVersion));
        Assert.That(MeshSchema.Script, Does.Contain("dbo.mesh_pins"));
        Assert.That(MeshOwners.Schema, Does.Not.Contain("mesh_pins"), "pins are shared: any machine sets or clears any pin");
    }
}
