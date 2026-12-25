namespace MindAttic.SideBar.Ui.Dashboard.People;

/// <summary>
/// The users slice (M.ORCH-T3772): every login's Users row and each roster member's credential state, each part set by whoever
/// reads it (WPF's root tab: the rows with each tabs apply, the credentials when the User Management modal reads or changes them).
/// No password is ever in it.
/// </summary>
public sealed class UsersModel
{
    // The rows, the credentials and a sign-in are set from different threads, each keeping the others' part.
    private readonly Lock setting = new();

    /// <summary>The users slice as last set.</summary>
    public UiSliceValue<UsersSlice> Source { get; } = new(Contract.OrchestratorStatePaths.Users, UsersSlice.Empty);

    /// <summary>Sets every login's row, the credentials kept.</summary>
    public void SetUsers(IReadOnlyList<UserRow> users) { lock (setting) Source.Set(Source.Value with { Users = users }); }

    /// <summary>Sets each roster member's credential state, the rows kept.</summary>
    public void SetCredentials(IEnumerable<UserCredential> credentials) => SetCredentials(credentials.Select(c => c.Row));

    /// <summary>Sets each roster member's credential state from its slice rows, the rows kept.</summary>
    public void SetCredentials(IEnumerable<UserCredentialRow> credentials)
    {
        IReadOnlyList<UserCredentialRow> rows = [.. credentials];
        lock (setting) Source.Set(Source.Value with { Credentials = rows });
    }

    /// <summary>Sets the open or failed sign-in (M.ORCH-T5057), null for none; the rows kept.</summary>
    public void SetSignIn(UserSignIn? signIn) { lock (setting) Source.Set(Source.Value with { SignIn = signIn }); }
}
