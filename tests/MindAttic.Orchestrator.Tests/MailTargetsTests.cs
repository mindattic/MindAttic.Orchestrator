using MindAttic.Orchestrator.Sessions;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

public sealed class MailTargetsTests
{
    private static readonly DateTime At = new(2026, 12, 4, 7, 0, 0, DateTimeKind.Utc);

    private static readonly IReadOnlyList<LiveCli> Live =
    [
        new(26468, "agt-45230caddf8f4def", "d45f0455-e6d3-4aa4-aa47-d6841957fc85", "ryandebraal@gmail.com", @"D:\Projects\MindAttic", true, At),
        new(70128, "agt-05f4f5c4fd4b4796", "348115ca-b8c0-4341-985f-1178924aabe4", "ryandebraal@mindattic.com", @"D:\Projects\MindAttic\MindAttic.Orchestrator\", false, At),
        new(1234, "agt-aaaaaaaaaaaaaaaa", "11111111-2222-3333-4444-555555555555", null, @"D:\Projects\MindAttic\MindAttic.Tickets", true, At),
    ];

    private static string? Resolve(string target, out string? error) => MailTargets.Resolve(target, Live, out error);

    [TestCase("26468", "agt-45230caddf8f4def")]
    [TestCase("ryandebraal@gmail.com", "agt-45230caddf8f4def")]
    [TestCase("RYANDEBRAAL@MINDATTIC.COM", "agt-05f4f5c4fd4b4796")]
    [TestCase("d45f0455", "agt-45230caddf8f4def")]
    [TestCase("d45f0455-e6d3-4aa4-aa47-d6841957fc85", "agt-45230caddf8f4def")]
    [TestCase("MindAttic.Orchestrator", "agt-05f4f5c4fd4b4796")]
    [TestCase("mindattic", "agt-45230caddf8f4def")]
    [TestCase("mindattic.tickets", "agt-aaaaaaaaaaaaaaaa")]
    public void A_running_CLI_is_found_by_whatever_names_it(string target, string agent)
    {
        Assert.That(Resolve(target, out var error), Is.EqualTo(agent), error);
    }

    [Test]
    public void An_agent_id_is_taken_as_is_running_or_not()
    {
        Assert.That(Resolve(" AGT-0123456789abcdef ", out _), Is.EqualTo("agt-0123456789abcdef"));
        Assert.That(Resolve("agt-bad id", out var error), Is.Null);
        Assert.That(error, Does.Contain("isn't an agent id"));
    }

    [Test]
    public void A_name_two_CLIs_share_is_refused_with_their_process_ids()
    {
        Assert.That(Resolve("ryandebraal", out var error), Is.Null);
        Assert.That(error, Does.Contain("26468").And.Contain("70128"));
    }

    [Test]
    public void A_number_no_process_has_still_names_a_session_or_folder()
    {
        IReadOnlyList<LiveCli> live =
        [
            new(4321, "agt-1111111111111111", "12345678-aaaa-bbbb-cccc-dddddddddddd", null, @"D:\W\2048", true, At),
        ];
        Assert.That(MailTargets.Resolve("12345678", live, out var error), Is.EqualTo("agt-1111111111111111"), error);
        Assert.That(MailTargets.Resolve("2048", live, out error), Is.EqualTo("agt-1111111111111111"), error);
    }

    [Test]
    public void CLIs_running_as_one_agent_are_one_recipient()
    {
        IReadOnlyList<LiveCli> live =
        [
            new(100, "agt-2222222222222222", "aaaaaaaa-0000-0000-0000-000000000001", "x@y.com", @"D:\W\A", true, At),
            new(200, "AGT-2222222222222222", "aaaaaaaa-0000-0000-0000-000000000002", "x@y.com", @"D:\W\A", false, At),
        ];
        Assert.That(MailTargets.Resolve("x", live, out var error), Is.EqualTo("agt-2222222222222222"), error);
    }

    [TestCase("99999")]
    [TestCase("someone@else.com")]
    [TestCase("d45f")]
    [TestCase("Nowhere")]
    [TestCase("  ")]
    public void A_name_no_running_CLI_has_is_refused(string target)
    {
        Assert.That(Resolve(target, out var error), Is.Null);
        Assert.That(error, Is.Not.Null.And.Not.Empty);
    }
}
