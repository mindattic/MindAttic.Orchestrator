using MindAttic.Orchestrator.Term.Wpf;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The line a viewer types while its CLI is busy (M.ORCH-T3164).</summary>
public sealed class BusyLineCaptureTests
{
    // A win32-input-mode key-down then key-up, as the renderer sends a typed key: ESC[Vk;Sc;Uc;Kd;Cs;Rc_.
    private static string Key(int vk, char uc, int state = 0) =>
        $"\u001b[{vk};0;{(int)uc};1;{state};1_\u001b[{vk};0;{(int)uc};0;{state};1_";

    [Test]
    public void Typed_text_is_captured()
    {
        var capture = new BusyLineCapture();
        foreach (var c in "hello") Assert.That(capture.Feed(c.ToString()), Is.EqualTo(new BusyLineResult(null, false)));
        capture.Feed(" world");
        Assert.That(capture.Text, Is.EqualTo("hello world"));
    }

    [TestCase("\u007f")]
    [TestCase("\b")]
    public void Backspace_deletes_the_last_character(string backspace)
    {
        var capture = new BusyLineCapture();
        capture.Feed("abc");
        capture.Feed(backspace);
        Assert.That(capture.Text, Is.EqualTo("ab"));
        capture.Feed(backspace);
        capture.Feed(backspace);
        capture.Feed(backspace);
        Assert.That(capture.Text, Is.EqualTo(""));
    }

    [Test]
    public void A_bracketed_paste_is_kept_without_its_markers_and_with_newlines()
    {
        var capture = new BusyLineCapture();
        capture.Feed("see: ");
        var result = capture.Feed("\u001b[200~line one\rline two\r\nthree\u001b[201~");
        Assert.That(result, Is.EqualTo(new BusyLineResult(null, false)));
        Assert.That(capture.Text, Is.EqualTo("see: line one\nline two\nthree"));
    }

    [Test]
    public void An_unbracketed_paste_is_kept_as_text()
    {
        var capture = new BusyLineCapture();
        capture.Feed("pasted words");
        Assert.That(capture.Text, Is.EqualTo("pasted words"));
    }

    [Test]
    public void Esc_clears_the_line()
    {
        var capture = new BusyLineCapture();
        capture.Feed("throw this away");
        Assert.That(capture.Feed("\u001b").PassThrough, Is.False);
        Assert.That(capture.Text, Is.Empty);
        capture.Feed("kept");
        Assert.That(capture.Text, Is.EqualTo("kept"));
    }

    [Test]
    public void Enter_yields_the_line_and_resets()
    {
        var capture = new BusyLineCapture();
        capture.Feed("do the thing");
        Assert.That(capture.Feed("\r"), Is.EqualTo(new BusyLineResult("do the thing", false)));
        Assert.That(capture.Text, Is.Empty);
        capture.Feed("next");
        Assert.That(capture.Feed("\r").Submitted, Is.EqualTo("next"));
    }

    [Test]
    public void An_empty_Enter_yields_an_empty_line()
    {
        var capture = new BusyLineCapture();
        Assert.That(capture.Feed("\r"), Is.EqualTo(new BusyLineResult("", false)));
    }

    [Test]
    public void A_CR_inside_a_paste_is_not_a_submit()
    {
        var capture = new BusyLineCapture();
        Assert.That(capture.Feed("\u001b[200~a\rb\u001b[201~").Submitted, Is.Null);
        Assert.That(capture.Text, Is.EqualTo("a\nb"));
    }

    [Test]
    public void Ctrl_C_passes_through_and_keeps_the_line()
    {
        var capture = new BusyLineCapture();
        capture.Feed("abc");
        Assert.That(capture.Feed("\u0003"), Is.EqualTo(new BusyLineResult(null, true)));
        Assert.That(capture.Text, Is.EqualTo("abc"));
    }

    [TestCase("\u0004")]
    [TestCase("\t")]
    [TestCase("\u001bx")]
    public void Other_control_chords_pass_through(string data)
    {
        var capture = new BusyLineCapture();
        Assert.That(capture.Feed(data).PassThrough, Is.True);
        Assert.That(capture.Text, Is.Empty);
    }

    [Test]
    public void Win32_key_records_type_delete_and_clear()
    {
        var capture = new BusyLineCapture();
        capture.Feed(Key(16, '\0', 16));      // Shift alone: ignored.
        capture.Feed(Key(72, 'H', 16));
        capture.Feed(Key(73, 'i'));
        capture.Feed(Key(88, 'x'));
        Assert.That(capture.Text, Is.EqualTo("Hix"));
        capture.Feed(Key(8, '\b'));
        Assert.That(capture.Text, Is.EqualTo("Hi"));
        capture.Feed(Key(27, '\u001b'));
        Assert.That(capture.Text, Is.Empty);
    }

    [Test]
    public void A_win32_Enter_submits_and_a_win32_Ctrl_C_passes_through()
    {
        var capture = new BusyLineCapture();
        capture.Feed(Key(79, 'o'));
        capture.Feed(Key(75, 'k'));
        Assert.That(RelayInput.IsSubmit(Key(13, '\r')), Is.True);
        Assert.That(capture.Feed(Key(13, '\r')), Is.EqualTo(new BusyLineResult("ok", false)));

        capture.Feed("more");
        Assert.That(capture.Feed(Key(67, '\u0003', 8)), Is.EqualTo(new BusyLineResult(null, true)));
        Assert.That(capture.Text, Is.EqualTo("more"));
    }

    [Test]
    public void A_modified_win32_Enter_is_not_a_submit()
    {
        var capture = new BusyLineCapture();
        capture.Feed("x");
        var result = capture.Feed(Key(13, '\r', 16));
        Assert.That(result.Submitted, Is.Null);
        Assert.That(capture.Text, Is.EqualTo("x"));
    }

    [Test]
    public void Navigation_keys_are_ignored()
    {
        var capture = new BusyLineCapture();
        capture.Feed("abc");
        Assert.That(capture.Feed(RelayInput.Win32Key(37, 75, false)), Is.EqualTo(new BusyLineResult(null, false)));
        Assert.That(capture.Feed(RelayInput.Win32Key(36, 71, true)), Is.EqualTo(new BusyLineResult(null, false)));
        Assert.That(capture.Feed("\u001b[A"), Is.EqualTo(new BusyLineResult(null, false)));
        Assert.That(capture.Feed("\u001bOH"), Is.EqualTo(new BusyLineResult(null, false)));
        Assert.That(capture.Text, Is.EqualTo("abc"));
    }

    [Test]
    public void AltGr_characters_are_typed()
    {
        var capture = new BusyLineCapture();
        capture.Feed(Key(69, '€', 8 | 1));
        Assert.That(capture.Text, Is.EqualTo("€"));
    }
}
