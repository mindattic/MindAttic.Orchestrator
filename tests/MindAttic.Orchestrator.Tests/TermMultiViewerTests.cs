using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.TermHost;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>Several viewers of one TermHost session (M.ORCH-T930): who owns the size, whose input goes through, and the
/// protocol 2 frames, with protocol 1 viewers still accepted.</summary>
public sealed class TermMultiViewerTests
{
    private static readonly DateTime T0 = new(2026, 10, 26, 12, 0, 0, DateTimeKind.Utc);

    [Test]
    public void The_first_interactive_viewer_owns_the_size_and_a_later_one_letterboxes()
    {
        var policy = new ViewerPolicy();
        Assert.That(policy.Join(1, interactive: true, 120, 30), Is.True);
        Assert.That(policy.Join(2, interactive: true, 80, 24), Is.False);
        Assert.That(policy.Owner, Is.EqualTo(1));
        Assert.That(policy.OwnerSize, Is.EqualTo(((ushort)120, (ushort)30)));
    }

    [Test]
    public void The_first_viewer_to_connect_owns_the_size_even_when_its_Hello_is_read_second()
    {
        // M.ORCH-T2281: ids follow connection order, Hellos are read side by side, so viewer 2 can join before viewer 1.
        var policy = new ViewerPolicy();
        Assert.That(policy.Join(2, interactive: true, 20, 6), Is.True);
        Assert.That(policy.Join(1, interactive: true, 64, 15), Is.True, "the earlier connection takes the size back");
        Assert.That(policy.Owner, Is.EqualTo(1));
        Assert.That(policy.OwnerSize, Is.EqualTo(((ushort)64, (ushort)15)));

        // Once a viewer has used the size (typed or took it), a late-joining earlier connection no longer takes it.
        var used = new ViewerPolicy();
        used.Join(3, true, 20, 6);
        used.TakeSize(3);
        Assert.That(used.Join(1, true, 64, 15), Is.False);
        Assert.That(used.Owner, Is.EqualTo(3));
    }

    [Test]
    public void A_zero_size_hello_never_takes_the_size_nor_inherits_it()
    {
        var policy = new ViewerPolicy();
        Assert.That(policy.Join(1, interactive: true, 0, 0), Is.False, "the gateway's protocol 1 watcher");
        Assert.That(policy.Join(2, interactive: true, 100, 30), Is.True);
        Assert.That(policy.Leave(2), Is.True);
        Assert.That(policy.Owner, Is.Null);
    }

    [Test]
    public void A_read_only_viewer_never_owns_the_size_even_alone()
    {
        var policy = new ViewerPolicy();
        Assert.That(policy.Join(1, interactive: false, 120, 30), Is.False);
        Assert.That(policy.Owner, Is.Null);
        Assert.That(policy.TakeSize(1), Is.False);
        Assert.That(policy.Resize(1, 100, 40), Is.False);
        Assert.That(policy.Owner, Is.Null);
        Assert.That(policy.Join(2, interactive: true, 90, 20), Is.True, "the first interactive viewer takes it");
    }

    [Test]
    public void Only_the_owners_resize_applies_and_the_others_are_kept_for_when_they_take_it()
    {
        var policy = new ViewerPolicy();
        policy.Join(1, true, 120, 30);
        policy.Join(2, true, 80, 24);
        Assert.That(policy.Resize(1, 130, 35), Is.True);
        Assert.That(policy.Resize(2, 100, 28), Is.False);
        Assert.That(policy.OwnerSize, Is.EqualTo(((ushort)130, (ushort)35)));

        Assert.That(policy.TakeSize(2), Is.True);
        Assert.That(policy.Owner, Is.EqualTo(2));
        Assert.That(policy.OwnerSize, Is.EqualTo(((ushort)100, (ushort)28)), "the size it last asked for, not its Hello's");
        Assert.That(policy.TakeSize(2), Is.False, "taking a size it owns changes nothing");
        Assert.That(policy.Resize(2, 0, 28), Is.False, "a zero size is ignored");
        Assert.That(policy.OwnerSize, Is.EqualTo(((ushort)100, (ushort)28)));
    }

    [Test]
    public void A_huge_size_is_capped_so_the_conpty_coord_never_wraps()
    {
        // bughunt 2026-10-27: 40000x40000 wrapped negative in the short COORD and asked the emulator for 1.6G cells.
        var policy = new ViewerPolicy();
        Assert.That(policy.Join(1, true, 40000, 40000), Is.True);
        Assert.That(policy.OwnerSize, Is.EqualTo((ViewerPolicy.MaxCols, ViewerPolicy.MaxRows)));
        Assert.That(policy.Resize(1, ushort.MaxValue, 50), Is.True);
        Assert.That(policy.OwnerSize, Is.EqualTo((ViewerPolicy.MaxCols, (ushort)50)));
        Assert.That(policy.Resize(1, 200, 60), Is.True);
        Assert.That(policy.OwnerSize, Is.EqualTo(((ushort)200, (ushort)60)), "a sane size is kept as asked");
    }

    [Test]
    public void The_viewer_that_last_typed_owns_the_size()
    {
        var policy = new ViewerPolicy();
        policy.Join(1, true, 120, 30);
        policy.Join(2, true, 80, 24);

        var first = policy.Input(2, T0);
        Assert.That(first.Accept, Is.True);
        Assert.That(first.OwnerChanged, Is.True);
        Assert.That(policy.Owner, Is.EqualTo(2));

        var again = policy.Input(2, T0.AddSeconds(1));
        Assert.That(again.OwnerChanged, Is.False);

        var back = policy.Input(1, T0.AddSeconds(10));
        Assert.That(back.OwnerChanged, Is.True);
        Assert.That(policy.Owner, Is.EqualTo(1));
    }

    [Test]
    public void Input_from_a_read_only_viewer_is_dropped_and_takes_nothing()
    {
        var policy = new ViewerPolicy();
        policy.Join(1, true, 120, 30);
        policy.Join(2, false, 80, 24);
        var verdict = policy.Input(2, T0);
        Assert.That(verdict.Accept, Is.False);
        Assert.That(verdict.OwnerChanged, Is.False);
        Assert.That(policy.Owner, Is.EqualTo(1));
        Assert.That(policy.Input(99, T0).Accept, Is.False, "an unknown viewer's input is dropped too");
    }

    [Test]
    public void Keys_from_a_viewer_that_doesnt_hold_the_keyboard_are_dropped_within_the_handoff()
    {
        var policy = new ViewerPolicy();
        policy.Join(1, true, 120, 30, "RIG");
        policy.Join(2, true, 80, 24, "LAPTOP");
        var handoff = TimeSpan.FromSeconds(2);

        Assert.That(policy.Input(1, T0, handoff).Accept, Is.True);
        var held = policy.Input(2, T0.AddSeconds(1), handoff);
        Assert.That(held.Accept, Is.False, "viewer 1 typed a second ago: it still holds the keyboard");
        Assert.That(held.Held, Is.True);
        Assert.That(policy.Owner, Is.EqualTo(1), "a dropped key moves nothing");
        Assert.That(policy.HolderLabel, Is.EqualTo("RIG"));
        Assert.That(policy.Input(1, T0.AddSeconds(1.5), handoff).Accept, Is.True, "the holder keeps typing");
    }

    [Test]
    public void The_keyboard_passes_to_the_next_typist_once_the_holder_is_idle_for_the_handoff()
    {
        var policy = new ViewerPolicy();
        policy.Join(1, true, 120, 30, "RIG");
        policy.Join(2, true, 80, 24, "LAPTOP");
        var handoff = TimeSpan.FromSeconds(2);

        policy.Input(1, T0, handoff);
        var taken = policy.Input(2, T0.AddSeconds(2), handoff);
        Assert.That(taken.Accept, Is.True);
        Assert.That(taken.OwnerChanged, Is.True, "the size follows the keyboard");
        Assert.That(policy.HolderLabel, Is.EqualTo("LAPTOP"));
        Assert.That(policy.Input(1, T0.AddSeconds(3), handoff).Held, Is.True, "now the rig waits its turn");
    }

    [Test]
    public void The_handoff_is_a_setting()
    {
        var policy = new ViewerPolicy();
        policy.Join(1, true, 120, 30);
        policy.Join(2, true, 80, 24);
        policy.Input(1, T0, TimeSpan.FromSeconds(10));
        Assert.That(policy.Input(2, T0.AddSeconds(5), TimeSpan.FromSeconds(10)).Accept, Is.False);
        Assert.That(policy.Input(2, T0.AddSeconds(5), TimeSpan.FromSeconds(3)).Accept, Is.True);
    }

    [Test]
    public void Take_keyboard_takes_it_at_once_and_holds_it_through_the_handoff()
    {
        var policy = new ViewerPolicy();
        policy.Join(1, true, 120, 30, "RIG");
        policy.Join(2, true, 80, 24, "LAPTOP");
        var handoff = TimeSpan.FromSeconds(2);

        policy.Input(1, T0, handoff);
        Assert.That(policy.TakeSize(2, T0.AddSeconds(0.5)), Is.True, "taken while the rig was mid-typing");
        Assert.That(policy.HolderLabel, Is.EqualTo("LAPTOP"));
        Assert.That(policy.Input(1, T0.AddSeconds(1), handoff).Held, Is.True, "the previous holder's keys now wait");
        Assert.That(policy.TakeSize(3, T0), Is.False, "an unknown viewer takes nothing");
    }

    [Test]
    public void The_first_keystroke_on_the_other_machine_takes_the_keyboard_and_goes_through()
    {
        // M.ORCH-T2793: a viewer that doesn't own the size sends TakeSize ahead of its keys, so the host takes them at once.
        var policy = new ViewerPolicy();
        policy.Join(1, true, 120, 30, "SNOWCRASH");
        policy.Join(2, true, 80, 24, "OMNI");
        var handoff = TimeSpan.FromSeconds(2);

        policy.Input(1, T0, handoff);
        Assert.That(policy.TakeSize(2, T0.AddSeconds(0.2)), Is.True);
        Assert.That(policy.Input(2, T0.AddSeconds(0.2), handoff).Accept, Is.True, "typed mid-way through the other machine's typing");
        Assert.That(policy.HolderLabel, Is.EqualTo("OMNI"));
        Assert.That(policy.OwnerSize, Is.EqualTo(((ushort)80, (ushort)24)), "the holder's size wins");

        Assert.That(policy.TakeSize(1, T0.AddSeconds(0.4)), Is.True, "and back again on the first machine's next key");
        Assert.That(policy.Input(1, T0.AddSeconds(0.4), handoff).Accept, Is.True);
    }

    [Test]
    public void Two_owner_viewers_alternating_within_the_handoff_deliver_every_key()
    {
        // M.ORCH-T2806: between the owner's own machines the keyboard passes on the first keystroke, with no TakeSize first.
        var policy = new ViewerPolicy();
        policy.Join(1, true, 120, 30, "SNOWCRASH", owner: true);
        policy.Join(2, true, 80, 24, "OMNI", owner: true);
        var handoff = TimeSpan.FromSeconds(2);

        for (var i = 0; i < 6; i++)
        {
            var typist = i % 2 == 0 ? 1L : 2L;
            var verdict = policy.Input(typist, T0.AddSeconds(i * 0.3), handoff);
            Assert.That(verdict.Accept, Is.True, $"key {i} from viewer {typist} goes through");
            Assert.That(verdict.Held, Is.False);
            Assert.That(verdict.OwnerChanged, Is.EqualTo(i > 0), "the holder switches with each machine's key");
            Assert.That(policy.HolderLabel, Is.EqualTo(typist == 1 ? "SNOWCRASH" : "OMNI"), "every viewer is told who is typing");
        }
    }

    [Test]
    public void A_members_keys_inside_the_handoff_still_drop_and_a_member_holder_keeps_it_from_the_owner()
    {
        var policy = new ViewerPolicy();
        policy.Join(1, true, 120, 30, "SNOWCRASH", owner: true);
        policy.Join(2, true, 80, 24, "ERIN-PC");
        var handoff = TimeSpan.FromSeconds(2);

        policy.Input(1, T0, handoff);
        Assert.That(policy.Input(2, T0.AddSeconds(1), handoff).Held, Is.True, "the member waits out the owner's typing");
        Assert.That(policy.Input(2, T0.AddSeconds(2), handoff).Accept, Is.True, "and takes it once the owner is idle");
        Assert.That(policy.Input(1, T0.AddSeconds(2.5), handoff).Held, Is.True, "the gap guards the member's typing too");
    }

    [Test]
    public void A_viewer_takes_the_size_before_its_keys_only_when_it_could()
    {
        Assert.That(MindAttic.Orchestrator.Term.Wpf.RelayConnection.MayTakeSize(ownsSize: false, interactive: true, TermProtocol.MultiViewer), Is.True);
        Assert.That(MindAttic.Orchestrator.Term.Wpf.RelayConnection.MayTakeSize(ownsSize: true, interactive: true, TermProtocol.MultiViewer), Is.False, "it holds it already");
        Assert.That(MindAttic.Orchestrator.Term.Wpf.RelayConnection.MayTakeSize(ownsSize: false, interactive: false, TermProtocol.MultiViewer), Is.False, "watch only");
        Assert.That(MindAttic.Orchestrator.Term.Wpf.RelayConnection.MayTakeSize(ownsSize: false, interactive: true, 1), Is.False, "a protocol 1 host has one viewer");
    }

    [Test]
    public void A_read_only_viewer_never_holds_the_keyboard()
    {
        var policy = new ViewerPolicy();
        policy.Join(1, false, 80, 24, "PHONE");
        Assert.That(policy.Input(1, T0).Accept, Is.False);
        Assert.That(policy.TakeSize(1, T0), Is.False);
        Assert.That(policy.HolderLabel, Is.Null);
    }

    [Test]
    public void The_holder_payload_names_the_machine_and_whether_it_is_yours()
    {
        Assert.That(TermProtocol.ReadHolder(TermProtocol.Holder(true, "RIG")), Is.EqualTo((true, "RIG")));
        Assert.That(TermProtocol.ReadHolder(TermProtocol.Holder(false, "LAPTOP")), Is.EqualTo((false, "LAPTOP")));
        Assert.That(TermProtocol.ReadHolder([]), Is.Null, "an older host's empty notice");
        Assert.That(TermProtocol.KeyboardText((false, "RIG"), wasHeld: false), Is.EqualTo("Typing: RIG"));
        Assert.That(TermProtocol.KeyboardText((false, "LAPTOP"), wasHeld: true), Is.EqualTo("Keyboard taken by LAPTOP"));
        Assert.That(TermProtocol.KeyboardText((true, "RIG"), wasHeld: false), Is.Empty);
        Assert.That(TermProtocol.KeyboardText(null, wasHeld: false), Is.EqualTo(TermProtocol.OtherTypingText));
    }

    [Test]
    public void A_viewer_id_names_its_machine_before_the_slash()
    {
        Assert.That(TermProtocol.MachineOf("LAPTOP/wall-12", "RIG"), Is.EqualTo("LAPTOP"));
        Assert.That(TermProtocol.MachineOf("dashboard-12", "RIG"), Is.EqualTo("RIG"), "an id without a machine is this host's own");
        Assert.That(TermProtocol.MachineOf(null, "RIG"), Is.EqualTo("RIG"));
        Assert.That(TermProtocol.ViewerIdOn("wall-1"), Is.EqualTo(Environment.MachineName + "/wall-1"));
    }

    [Test]
    public void The_host_takes_the_handoff_as_an_argument_and_keeps_it_when_detaching()
    {
        var options = HostOptions.Parse(["--input-handoff", "7", "--", "cmd"], out var error);
        Assert.That(error, Is.Null);
        Assert.That(options!.InputHandoff, Is.EqualTo(TimeSpan.FromSeconds(7)));
        Assert.That(options.DetachedArguments(), Does.Contain("--input-handoff").And.Contain("7"));
        Assert.That(HostOptions.Parse(["--input-handoff", "-1"], out error), Is.Null);
        Assert.That(HostOptions.Parse([], out _)!.InputHandoff, Is.EqualTo(TimeSpan.FromSeconds(TermProtocol.DefaultInputHandoffSeconds)));
    }

    [Test]
    public void When_the_owner_leaves_the_most_recently_active_interactive_viewer_takes_over()
    {
        var policy = new ViewerPolicy();
        policy.Join(1, true, 120, 30);
        policy.Join(2, true, 80, 24);
        policy.Join(3, true, 100, 40);
        policy.Join(4, false, 90, 20);
        policy.Input(2, T0);
        policy.Input(1, T0.AddSeconds(5));

        Assert.That(policy.Leave(3), Is.False, "a viewer that didn't own it leaves without a handover");
        Assert.That(policy.Leave(1), Is.True);
        Assert.That(policy.Owner, Is.EqualTo(2));
        Assert.That(policy.OwnerSize, Is.EqualTo(((ushort)80, (ushort)24)));

        Assert.That(policy.Leave(2), Is.True);
        Assert.That(policy.Owner, Is.Null, "a read-only viewer is never handed the size");
        Assert.That(policy.Count, Is.EqualTo(1));
    }

    [Test]
    public void A_protocol_2_hello_carries_the_flags_and_the_viewer_id()
    {
        var hello = TermProtocol.ReadViewerHello(TermProtocol.Hello(2, 120, 30, interactive: false, "pop-out-7"));
        Assert.That(hello, Is.EqualTo(new TermHello(2, 120, 30, false, "pop-out-7")));
        Assert.That(TermProtocol.ReadHello(TermProtocol.Hello(2, 120, 30, true, "x")), Is.EqualTo(((ushort)2, (ushort)120, (ushort)30)));
    }

    [Test]
    public void A_hello_can_mark_the_owners_viewer()
    {
        Assert.That(TermProtocol.ReadViewerHello(TermProtocol.Hello(2, 120, 30, interactive: true, "omni", owner: true)),
            Is.EqualTo(new TermHello(2, 120, 30, true, "omni", Owner: true)));
        Assert.That(TermProtocol.ReadViewerHello(TermProtocol.Hello(2, 120, 30, interactive: true, "omni"))!.Owner, Is.False, "not unless it says so");
        Assert.That(TermProtocol.ReadViewerHello(TermProtocol.Hello(1, 100, 25))!.Owner, Is.False, "a protocol 1 Hello has no flags");
    }

    [Test]
    public void A_protocol_1_hello_is_an_interactive_viewer_and_a_protocol_1_host_gets_the_plain_hello()
    {
        Assert.That(TermProtocol.ReadViewerHello(TermProtocol.Hello(1, 100, 25)), Is.EqualTo(new TermHello(1, 100, 25, true, "")));
        Assert.That(TermProtocol.Hello(1, 100, 25, interactive: false, "ignored"), Is.EqualTo(TermProtocol.Hello(1, 100, 25)));
        Assert.That(TermProtocol.ReadViewerHello(new byte[5]), Is.Null);
    }

    [Test]
    public void The_host_speaks_each_supported_protocol_with_its_viewer()
    {
        Assert.That(TermProtocol.Version, Is.EqualTo(TermProtocol.MultiViewer));
        Assert.That(TermProtocol.Supported, Does.Contain((ushort)1), "protocol 1 hosts may still be running");
        Assert.That(TermProtocol.Negotiate(1), Is.EqualTo((ushort)1));
        Assert.That(TermProtocol.Negotiate(2), Is.EqualTo((ushort)2));
        Assert.That(TermProtocol.Negotiate(3), Is.Null);
        Assert.That(TermProtocol.Check(1).Ok, Is.True);
    }

    [Test]
    public void An_unlisted_host_keeps_the_flag_when_it_relaunches_itself_detached()
    {
        var options = HostOptions.Parse(["--unlisted", "--", "cmd.exe"], out var error);
        Assert.That(error, Is.Null);
        Assert.That(options!.Unlisted, Is.True);
        Assert.That(options.DetachedArguments(), Does.Contain("--unlisted"));
        Assert.That(HostOptions.Parse(["--", "cmd.exe"], out _)!.Unlisted, Is.False);
    }

    [Test]
    public void A_size_frame_says_whether_its_viewer_owns_the_size()
    {
        Assert.That(TermProtocol.ReadSizeOwner(TermProtocol.Size(80, 24, owned: true)), Is.EqualTo(((ushort)80, (ushort)24, (bool?)true)));
        Assert.That(TermProtocol.ReadSizeOwner(TermProtocol.Size(80, 24, owned: false)), Is.EqualTo(((ushort)80, (ushort)24, (bool?)false)));
        Assert.That(TermProtocol.ReadSizeOwner(TermProtocol.Size(80, 24)), Is.EqualTo(((ushort)80, (ushort)24, (bool?)null)));
        Assert.That(TermProtocol.ReadSize(TermProtocol.Size(80, 24, owned: true)), Is.EqualTo(((ushort)80, (ushort)24)), "a protocol 1 reader still reads it");
    }
}
