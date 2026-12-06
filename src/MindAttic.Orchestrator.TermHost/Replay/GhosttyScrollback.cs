using System.Reflection;
using Ghostty.Vt;
using Ghostty.Vt.Raw;

namespace MindAttic.Orchestrator.Term.Vt;

/// <summary>
/// The raw-ABI pieces the libghostty-vt bindings (DeBlasis.GhosttyVt 1.4.1) don't expose, shared by the host's
/// <c>HeadlessScreen</c> and the dashboard's <c>TermScreen</c> (M.ORCH-T3456) as one linked source file.
/// </summary>
internal static class GhosttyScrollback
{
    /// <summary>The scrollback kept by default, in lines.</summary>
    public const int DefaultLines = 10_000;

    /// <summary>
    /// libghostty-vt caps scrollback in bytes as well as lines, and its byte default (a couple of pages, a few hundred
    /// lines at 120 columns) is far under the line cap; the bindings' <c>TerminalOptions.MaxScrollbackLines</c> doesn't
    /// lift it either. So both are set through the raw ABI: this ceiling in bytes, then the line cap, which is what binds.
    /// </summary>
    private const ulong ByteCeiling = 64UL << 20;

    /// <summary>Sets the byte ceiling and the line cap on <paramref name="terminal"/> (whose native pointer is
    /// <paramref name="handle"/>) and returns the line cap in force: <paramref name="lines"/>, or libghostty-vt's default
    /// (1,000) when it couldn't be set. Rows are dropped a page at a time, so a little under the cap is kept.</summary>
    public static unsafe int SetCaps(Terminal terminal, IntPtr handle, int lines)
    {
        if (handle != IntPtr.Zero && lines > 0)
        {
            var bytes = (nuint)ByteCeiling;
            GhosttyVtNative.ghostty_terminal_set(handle, GhosttyTerminalOption.GHOSTTY_TERMINAL_OPT_SCROLLBACK_MAX_BYTES, &bytes);
            var value = (nuint)lines;
            GhosttyVtNative.ghostty_terminal_set(handle, GhosttyTerminalOption.GHOSTTY_TERMINAL_OPT_SCROLLBACK_MAX_LINES, &value);
        }
        return (int)(terminal.MaxScrollbackLines ?? 0);
    }

    /// <summary>The bindings keep the native pointer of a <see cref="Terminal"/> or a <see cref="RenderState"/> internal
    /// (1.4.1); the raw ABI needs it. Zero when a later version hides it.</summary>
    public static IntPtr NativeHandle(object binding) =>
        binding.GetType().GetProperty("NativeHandle", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(binding)
            is IntPtr pointer ? pointer : IntPtr.Zero;
}
