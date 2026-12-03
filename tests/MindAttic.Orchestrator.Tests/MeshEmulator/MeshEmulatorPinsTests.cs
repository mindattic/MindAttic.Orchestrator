using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests.MeshEmulator;

/// <summary>M.ORCH-T2624: mesh pins against a real shared database (a throwaway one, ignored on a machine with no mesh config): a
/// pinned ticket is granted only to its machine and login, a ticket's pin overrides its repo's, and any machine sets or clears any
/// pin.</summary>
[Category("Mesh")]
[NonParallelizable]
public sealed class MeshEmulatorPinsTests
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

    private MeshPins PinsOf(SimMachine m) => new(lab.Config with { Machine = m.Name });

    private static string Repo() => "Emu.Repo." + Guid.NewGuid().ToString("N")[..8];

    [Test]
    public void A_ticket_pinned_to_a_machine_is_granted_only_there()
    {
        var (alpha, beta) = (lab.Machine("emu-pin-alpha"), lab.Machine("emu-pin-beta"));
        var ticket = MeshLab.Ticket("PIN");
        PinsOf(beta).Set(ticket, alpha.Name, null);

        var refused = beta.Claims.Claim(ticket, Repo(), 1, "s1", "ryan@x.com");
        Assert.That(refused.Granted, Is.False);
        Assert.That(refused.Refused, Does.Contain("pinned to machine " + alpha.Name));
        Assert.That(alpha.Claims.Claim(ticket, Repo(), 2, "s2", "ryan@x.com").Granted, Is.True);
    }

    [Test]
    public void A_repo_pinned_to_a_login_refuses_other_logins_on_every_machine()
    {
        var (alpha, beta) = (lab.Machine("emu-pin-l1"), lab.Machine("emu-pin-l2"));
        var repo = Repo();
        PinsOf(alpha).Set(repo, null, "ryan@x.com");

        Assert.That(alpha.Claims.Claim(MeshLab.Ticket("L"), repo, 1, "s1", "amy@x.com").Granted, Is.False);
        Assert.That(beta.Claims.Claim(MeshLab.Ticket("L"), repo, 2, "s2", "RYAN@x.com").Granted, Is.True);
    }

    [Test]
    public void A_tickets_pin_overrides_its_repos()
    {
        var (alpha, beta) = (lab.Machine("emu-pin-o1"), lab.Machine("emu-pin-o2"));
        var repo = Repo();
        var ticket = MeshLab.Ticket("O");
        PinsOf(alpha).Set(repo, alpha.Name, null);
        PinsOf(alpha).Set(ticket, beta.Name, null);

        Assert.That(alpha.Claims.Claim(ticket, repo, 1, "s1", null).Granted, Is.False);
        Assert.That(beta.Claims.Claim(ticket, repo, 2, "s2", null).Granted, Is.True);
        Assert.That(beta.Claims.Claim(MeshLab.Ticket("O"), repo, 2, "s2", null).Granted, Is.False, "the repo's other tickets stay on alpha");
    }

    [Test]
    public void Any_machine_sets_and_clears_any_pin_and_the_list_says_who()
    {
        var (alpha, beta) = (lab.Machine("emu-pin-c1"), lab.Machine("emu-pin-c2"));
        var ticket = MeshLab.Ticket("C");
        var set = PinsOf(alpha).Set(ticket.ToLowerInvariant(), alpha.Name, null);
        Assert.That(set.Target, Is.EqualTo(ticket));

        var listed = PinsOf(beta).All().Single(p => p.Target == ticket);
        Assert.That((listed.Kind, listed.Machine, listed.SetBy), Is.EqualTo(("ticket", alpha.Name, alpha.Name)));

        Assert.That(PinsOf(beta).Clear(ticket), Is.True, "no owner trigger: a pin to an absent machine stays clearable");
        Assert.That(PinsOf(beta).Clear(ticket), Is.False);
        Assert.That(beta.Claims.Claim(ticket, Repo(), 3, "s3", null).Granted, Is.True);
    }

    [Test]
    public void Setting_a_pin_again_replaces_it()
    {
        var alpha = lab.Machine("emu-pin-r1");
        var repo = Repo();
        PinsOf(alpha).Set(repo, "elsewhere", null);
        PinsOf(alpha).Set(repo, alpha.Name, "ryan@x.com");
        var pin = PinsOf(alpha).All().Single(p => p.Target == repo);
        Assert.That((pin.Machine, pin.Login), Is.EqualTo((alpha.Name, "ryan@x.com")));
    }
}
