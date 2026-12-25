using MindAttic.SideBar.Billing;
using MindAttic.SideBar.Sessions;

namespace MindAttic.SideBar.Ui.Dashboard.People;

/// <summary>One login's row in Settings &gt; Users (M.ORCH-T2184): its email, its tab's title, whether it's signed in and locked, and
/// the titles of its running project CLIs (a login can't be deleted while any run) and its plan as its sign-in names it.</summary>
public sealed record UserRow(string Email, string Title, bool SignedIn, bool Locked, IReadOnlyList<string> RunningClis, string? Plan = null);

/// <summary>The sign-in open on this machine, or the last one that failed (M.ORCH-T5057): what the person does next or why it ended,
/// never a token or a code, and while it is open its CLI's tab.</summary>
public sealed record UserSignIn(string Email, string Text, bool Waiting, string? CliId);

/// <summary>The users slice (M.ORCH-T3689): every login's row, each roster member's stored email-account credential, and the open or
/// failed sign-in (null once one worked).</summary>
public sealed record UsersSlice(IReadOnlyList<UserRow> Users, IReadOnlyList<UserCredentialRow> Credentials, UserSignIn? SignIn = null)
{
    public static UsersSlice Empty { get; } = new([], []);
}

/// <summary>One roster member's stored email-account credential (M.ORCH-T1898) as the users slice publishes it: whether one is saved
/// and what the last Save or Delete did. The password is never in it; only the modal holding the <see cref="UserCredential"/> shows it.</summary>
public sealed record UserCredentialRow(string Email, string Name, bool HasCredential, string Message);

/// <summary>The orgs slice (M.ORCH-T3689): every org's pill, the default first, and the org shown; with the Team's usage credits
/// line (<see cref="UsageCredits.Face"/>, M.ORCH-T5367) for the Organizations header, null until the first publish.</summary>
public sealed record OrgsSlice(IReadOnlyList<OrgRow> Orgs, string SelectedId, bool HasOrgs, string? UsageCredits = null)
{
    public static OrgsSlice Empty { get; } = new([], Organization.DefaultId, false);
}

/// <summary>The billing slice (M.ORCH-T3689): which billing destination every CLI uses, what the last switch did, and each open
/// CLI's own billing line. Null mode until the daemon's first snapshot.</summary>
public sealed record BillingSlice(string? Mode, bool IsOnApiKey, string Headline, string Detail, IReadOnlyList<string> Clis)
{
    public static BillingSlice Empty { get; } = new(null, false, "", "", []);
}

/// <summary>Adds a login to the roster: a member by email, with an optional display name. With <paramref name="Machine"/>, another
/// mesh machine's gateway name, its sign-in opens on that machine instead (M.ORCH-T4991).</summary>
public sealed record AddLoginCommand(string Email, string? DisplayName, string? Machine = null)
{
    public const string Name = "cmd.users.addLogin";
}

/// <summary>Signs <paramref name="Email"/>'s per-CLI login in (its browser sign-in), or every roster member's with no login yet when
/// <paramref name="Email"/> is null ("Sign in all", M.ORCH-T604). With <paramref name="Machine"/>, another mesh machine's gateway name,
/// <paramref name="Email"/>'s browser sign-in opens on that machine through its gateway, and its credentials never leave it (M.ORCH-T4991).</summary>
public sealed record SignInCommand(string? Email, string? Machine = null)
{
    public const string Name = "cmd.users.signIn";
}

/// <summary>Signs <paramref name="Email"/>'s per-CLI login out.</summary>
public sealed record SignOutCommand(string Email)
{
    public const string Name = "cmd.users.signOut";
}

/// <summary>Renames a login: the display name its tab and rows show.</summary>
public sealed record RenameLoginCommand(string Email, string NewName)
{
    public const string Name = "cmd.users.rename";
}

/// <summary>Locks <paramref name="Email"/>'s login (<paramref name="Locked"/>), or unlocks it: a locked login opens no CLI and takes no
/// dispatched or moved work (<see cref="Budget.LoginLocks"/>).</summary>
public sealed record LockLoginCommand(string Email, bool Locked)
{
    public const string Name = "cmd.users.lock";
}

/// <summary>Deletes <paramref name="Email"/>'s per-CLI login for good: its folder moves to a dated backup and it leaves the roster.</summary>
public sealed record DeleteLoginCommand(string Email)
{
    public const string Name = "cmd.users.delete";
}

/// <summary>Saves <paramref name="Email"/>'s email-account password in MindAttic Vault (<see cref="UserCredential"/>). Its text never
/// names the password.</summary>
public sealed record SaveCredentialCommand(string Email, string Password)
{
    public const string Name = "cmd.users.saveCredential";

    public override string ToString() => $"{nameof(SaveCredentialCommand)} {{ Email = {Email} }}";
}

/// <summary>Deletes <paramref name="Email"/>'s stored email-account password.</summary>
public sealed record DeleteCredentialCommand(string Email)
{
    public const string Name = "cmd.users.deleteCredential";
}

/// <summary>Sets a member's usage cutoffs (<c>/org limit</c>): the weekly and 5-hour percentages, a null one left as it is; both
/// null with <paramref name="Reset"/> goes back to the defaults.</summary>
public sealed record SetOrgLimitCommand(string Email, double? WeeklyPercent, double? FiveHourPercent, bool Reset = false)
{
    public const string Name = "cmd.orgs.limit";
}

/// <summary>Lets a member's login run into the Team's usage credits (<c>/org limit &lt;who&gt; --usage-credits on|off</c>,
/// M.ORCH-T5368), up to <paramref name="StopUsd"/> dollars (0 lifts the stop, null keeps the one it has), or takes that back. Only
/// the owner's own action sends it; never the API key.</summary>
public sealed record SetUsageCreditsCommand(string Email, bool On, double? StopUsd = null)
{
    public const string Name = "cmd.orgs.usageCredits";
}

/// <summary>Lets a member's login past its weekly target (<c>/org allow</c>, M.ORCH-T4091) until <paramref name="Until"/>, an
/// ISO 8601 time, or its weekly reset when null. Only a person's own action sends it; never the API key.</summary>
public sealed record AllowOrgCommand(string Email, string? Until = null)
{
    public const string Name = "cmd.orgs.allow";
}

/// <summary>Takes that allowance back (<c>/org disallow</c>).</summary>
public sealed record DisallowOrgCommand(string Email)
{
    public const string Name = "cmd.orgs.disallow";
}

/// <summary>Shows another org: its person tabs and its own queue claims.</summary>
public sealed record SwitchOrgCommand(string OrgId)
{
    public const string Name = "cmd.orgs.switch";
}

/// <summary>Sets who every CLI bills (<see cref="BillingModes"/>): only ever by an explicit request, since the API key is
/// for emergencies and nothing selects it on its own.</summary>
public sealed record SetBillingCommand(string Mode)
{
    public const string Name = "cmd.billing.set";
}
