using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests.MeshEmulator;

/// <summary>M.ORCH-T2631, T2637, T2641 against a real shared database (a throwaway one, ignored on a machine with no mesh config):
/// a restore-epoch bump fences every claim made before it until its holder claims it again; a claim retried under its request ID
/// keeps its generation; a soft pin refuses nothing and an expired pin is ignored.</summary>
[Category("Mesh")]
[NonParallelizable]
public sealed class MeshEmulatorEpochTests
{
    private MeshLab lab = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        var made = MeshLab.Create(out var why);
        if (made is null) Assert.Ignore(why!);
        lab = made!;
        lab.Machine("emu-schema").Claims.NewestProtocol();
    }

    [OneTimeTearDown]
    public void OneTimeTearDown() => lab?.Dispose();

    [Test]
    public void Generations_pack_their_epoch_above_the_grant_count()
    {
        Assert.That(MeshClaims.EpochOf(MeshClaims.FloorOf(3) + 7), Is.EqualTo(3));
        Assert.That(MeshClaims.FloorOf(1), Is.GreaterThan(uint.MaxValue - 1L), "any generation of a later epoch is newer than every one before");
    }

    [Test]
    public void A_bump_fences_every_claim_made_before_it_until_its_holder_claims_again()
    {
        var alpha = lab.Machine("emu-epoch-a");
        var ticket = MeshLab.Ticket("EP");
        var before = alpha.Claims.Claim(ticket, null, 1, "s1", null);
        Assert.That(before.Granted, Is.True);

        var epoch = alpha.Claims.BumpEpoch();
        Assert.That(epoch, Is.GreaterThanOrEqualTo(1));
        Assert.That(alpha.Claims.Epoch().Epoch, Is.EqualTo(epoch));

        Assert.That(alpha.Claims.Renew(ticket, before.Generation), Is.False, "a pre-restore token renews nothing");
        Assert.That(alpha.Claims.MayClose(ticket, before.Generation), Is.False, "nor closes");
        Assert.That(alpha.Claims.CloseRefusal(ticket, "s1"), Does.Contain("restore"));
        Assert.That(alpha.Claims.HeldHere().Any(h => h.Ticket == ticket), Is.False, "the daemon claims it again instead of renewing");

        var again = alpha.Claims.Claim(ticket, null, 1, "s1", null);
        Assert.That(again.Granted, Is.True);
        Assert.That(again.Generation, Is.EqualTo(MeshClaims.FloorOf(epoch) + 1));
        Assert.That(again.Epoch, Is.EqualTo(epoch));
        Assert.That(alpha.Claims.Renew(ticket, again.Generation), Is.True);
        Assert.That(alpha.Claims.MayClose(ticket, again.Generation), Is.True);
    }

    [Test]
    public void A_bump_keeps_a_stale_holders_ticket_from_another_machine_until_the_grace_runs()
    {
        var (alpha, beta) = (lab.Machine("emu-epoch-h1"), lab.Machine("emu-epoch-h2"));
        var ticket = MeshLab.Ticket("EH");
        Assert.That(alpha.Claims.Claim(ticket, null, 1, "s1", null).Granted, Is.True);
        alpha.Claims.BumpEpoch();
        Assert.That(beta.Claims.Claim(ticket, null, 2, "s2", null).Granted, Is.False, "the bump sets recovered_at: no requeue before the grace");
        Assert.That(alpha.Claims.Claim(ticket, null, 1, "s1", null).Granted, Is.True, "its own holder claims it again at once");
    }

    [Test]
    public void A_new_ticket_after_a_bump_starts_at_the_epochs_floor()
    {
        var alpha = lab.Machine("emu-epoch-n");
        var epoch = alpha.Claims.BumpEpoch();
        var grant = alpha.Claims.Claim(MeshLab.Ticket("EN"), null, 1, "s1", null);
        Assert.That(grant.Generation, Is.EqualTo(MeshClaims.FloorOf(epoch) + 1));
    }

    [Test]
    public void A_retry_under_the_same_request_id_keeps_the_generation()
    {
        var alpha = lab.Machine("emu-rid");
        var ticket = MeshLab.Ticket("RID");
        var first = alpha.Claims.Claim(ticket, null, null, null, null, "req-1");
        var retry = alpha.Claims.Claim(ticket, null, null, null, null, "req-1");
        Assert.That(retry.Generation, Is.EqualTo(first.Generation), "the database takes the retry as the same holder's claim");
        var other = alpha.Claims.Claim(ticket, null, null, null, null, "req-2");
        Assert.That(other.Generation, Is.EqualTo(first.Generation + 1), "a different request is a new grant");
    }

    [Test]
    public void A_soft_pin_refuses_no_claim()
    {
        var (alpha, beta) = (lab.Machine("emu-soft-a"), lab.Machine("emu-soft-b"));
        var ticket = MeshLab.Ticket("SOFT");
        var pin = new MeshPins(lab.Config with { Machine = alpha.Name }).Set(ticket, alpha.Name, null, hard: false);
        Assert.That(pin.Hard, Is.False);
        Assert.That(beta.Claims.Claim(ticket, null, 1, "s1", null).Granted, Is.True);
    }

    [Test]
    public void An_expired_pin_is_ignored_and_an_unexpired_one_names_its_end()
    {
        var (alpha, beta) = (lab.Machine("emu-exp-a"), lab.Machine("emu-exp-b"));
        var pins = new MeshPins(lab.Config with { Machine = alpha.Name });
        var ticket = MeshLab.Ticket("EXP");
        var pin = pins.Set(ticket, alpha.Name, null, forMinutes: 60);
        Assert.That(pin.Expires, Is.Not.Null);
        Assert.That(beta.Claims.Claim(ticket, null, 1, "s1", null).Granted, Is.False);

        lab.Exec($"UPDATE dbo.mesh_pins SET expires = DATEADD(MINUTE, -1, SYSUTCDATETIME()) WHERE target = N'{ticket}';");
        Assert.That(pins.All().Any(p => p.Target == ticket), Is.False);
        Assert.That(beta.Claims.Claim(ticket, null, 1, "s1", null).Granted, Is.True);
    }

    [Test]
    public void A_hard_pin_to_a_machine_never_seen_shows_blocked()
    {
        var alpha = lab.Machine("emu-blk-a");
        alpha.Claims.Heartbeat("test");
        var pins = new MeshPins(lab.Config with { Machine = alpha.Name });
        var pin = pins.Set(MeshLab.Ticket("BLK"), "emu-nowhere", null);
        var presence = pins.Present();
        Assert.That(presence.Machines, Does.Contain(alpha.Name));
        Assert.That(MeshPins.Blocked(pin, presence), Is.EqualTo("blocked: waiting for machine emu-nowhere"));
    }
}
