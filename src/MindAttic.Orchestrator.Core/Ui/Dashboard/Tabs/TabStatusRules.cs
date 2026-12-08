using MindAttic.Orchestrator.Budget;

namespace MindAttic.Orchestrator.Ui.Dashboard.Tabs;

/// <summary>What a tab's status light says (M.ORCH-T630): the theme's colour for it, and always a word as well.</summary>
public enum TabLight
{
    /// <summary>Signed in and usable: MaGood.</summary>
    Good,

    /// <summary>Signed out: MaBad.</summary>
    Bad,

    /// <summary>Any other state (at its weekly stop line, 5-hour limit hit, signing in, signed in as someone else): MaOther.</summary>
    Other,

    /// <summary>The 'API key' tab: MaWarn, so billing the key is never left on unnoticed.</summary>
    Warning,
}

/// <summary>What a person tab's status badge shows (M.ORCH-T757, boxed M.ORCH-T1173): idle (a gray "zzz" box), busy (a green
/// box holding its open CLI count, M.ORCH-T1261, that blinks once for every N tokens its login spends) or disabled (a gray icon:
/// past its 5-hour or weekly cutoff, or signed out; on the 'API key' tab, API billing off).</summary>
public enum TabActivity
{
    /// <summary>Usable, with nothing working or spending: a gray "zzz" box.</summary>
    Idle,
    /// <summary>A CLI is working or the login is spending: a green box with the open CLI count, blinking as tokens are
    /// spent.</summary>
    Busy,
    /// <summary>Past the 5-hour or weekly cutoff, or signed out (on the API key's tab, API billing off): a gray
    /// icon.</summary>
    Disabled,
}

/// <summary>
/// The rules a tab's light, badge and lock wording follow (M.ORCH-T3680, moved from the WPF MainViewModel.TabStatus partial):
/// pure functions of what the dashboard read, so every host shows a login's tab alike.
/// </summary>
public static class TabStatusRules
{
    /// <summary>The API key's person's light (M.ORCH-T906): red with no key in the Vault, purple once its credit is spent, else green.</summary>
    public static (TabLight Light, string Word) ApiStatusOf(bool hasKey, bool outOfCredit) =>
        !hasKey ? (TabLight.Bad, "No Claude key in the MindAttic Vault")
        : outOfCredit ? (TabLight.Other, "Its API credit is spent")
        : (TabLight.Good, "Ready: its CLIs bill API credits");

    /// <summary>A person's light and its word: red signed out, purple while signing in, signed in as someone else, at its weekly
    /// stop line (its own weekly cutoff, M.ORCH-T707) or at its 5-hour cutoff, else green. Purple too, saying what to run, while
    /// its meter can't be read until the person signs in again (<paramref name="signInAgain"/>, M.ORCH-T1119).</summary>
    public static (TabLight Light, string Word) StatusOf(bool signedIn, bool signingIn, string? signedInAs, double? weekUsed,
        int stopPercent, double? fiveHourUsed, int fiveHourStopPercent = 100, string? signInAgain = null)
    {
        if (signingIn) return (TabLight.Other, "Signing in");
        if (!signedIn) return (TabLight.Bad, "Signed out");
        if (signedInAs is not null) return (TabLight.Other, $"Login mismatch: signed in as {signedInAs}");
        if (signInAgain is not null) return (TabLight.Other, $"Claude's meter can't be read: {signInAgain}");
        if (weekUsed >= stopPercent) return (TabLight.Other, $"At its weekly stop line ({stopPercent}%)");
        if (fiveHourUsed >= fiveHourStopPercent)
            return (TabLight.Other, fiveHourStopPercent >= 100 ? "5-hour limit hit" : $"At its 5-hour cutoff ({fiveHourStopPercent}%)");
        return (TabLight.Good, "Signed in and usable");
    }

    /// <summary>Disabled when the login can't take work (signed out, or the 'API key' tab with API billing off) or is past its
    /// cutoff; busy while one of its CLIs is alive or it just spent tokens; else idle.</summary>
    public static TabActivity ActivityOf(bool usable, bool pastCutoff, bool working, bool spending) =>
        !usable || pastCutoff ? TabActivity.Disabled : working || spending ? TabActivity.Busy : TabActivity.Idle;

    /// <summary>Whether a login is at or past its weekly or its 5-hour cutoff (M.ORCH-T707/T742); never read is not past.</summary>
    public static bool PastCutoffOf(double? weekUsed, int weeklyCutoff, double? fiveHourUsed, int fiveHourCutoff) =>
        weekUsed >= weeklyCutoff || fiveHourUsed >= fiveHourCutoff;

    /// <summary>"Locked (by you)"/"Locked at its weekly cutoff" (M.ORCH-T2119); null unlocked.</summary>
    public static string? LockedWordOf(LoginLock? ownLock) => ownLock switch
    {
        null => null,
        { Reason: LoginLocks.ReasonManual } => "Locked (by you)",
        _ => "Locked at its weekly cutoff",
    };

    /// <summary>Why and since when a login is locked, for the tooltip (M.ORCH-T2119): " Locked: by you since Mon 11/23 2:00 PM."
    /// or " Locked: at its weekly cutoff since ..."; empty unlocked.</summary>
    public static string LockLineOf(LoginLock? ownLock) => ownLock is null ? ""
        : $" Locked: {(ownLock.Reason == LoginLocks.ReasonManual ? "by you" : "at its weekly cutoff")} since {ownLock.SinceUtc.ToLocalTime():ddd M/d h:mm tt}.";

    /// <summary>The disabled icon's glyph (M.ORCH-T1254): a small lock while signed in but past a cutoff, the "blocked" glyph
    /// while actually unusable.</summary>
    public static string DisabledGlyphOf(bool signedIn) => signedIn ? "\uE72E" : "\uE733";

    /// <summary>The one status a tab publishes in the tabs slice: locked wins, then a CLI asking the person something, then a
    /// goal met, then the badge's own activity (disabled, busy or idle).</summary>
    public static TabState StateOf(TabActivity activity, bool locked = false, bool asking = false, bool goal = false) =>
        locked ? TabState.Locked
        : asking ? TabState.Asking
        : goal ? TabState.Goal
        : activity switch
        {
            TabActivity.Busy => TabState.Busy,
            TabActivity.Disabled => TabState.Disabled,
            _ => TabState.Idle,
        };
}
