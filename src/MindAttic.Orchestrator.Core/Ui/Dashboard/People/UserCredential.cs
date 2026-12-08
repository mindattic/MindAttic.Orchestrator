using System.IO;
using MindAttic.Orchestrator.Budget;

namespace MindAttic.Orchestrator.Ui.Dashboard.People;

/// <summary>
/// One roster member's stored email-account credential (<see cref="RosterCredentialStore"/>, M.ORCH-T1898), to view, add, edit or
/// delete: the password as typed or last loaded, whether one is saved, and what the last Save or Delete did.
/// </summary>
public sealed class UserCredential(string email, string name, RosterCredentialStore? store = null)
{
    private readonly RosterCredentialStore store = store ?? RosterCredentialStore.Default;

    /// <summary>The member's email: the credential store's own key.</summary>
    public string Email { get; } = email;

    /// <summary>The member's display name (their tab's title).</summary>
    public string Name { get; } = name;

    /// <summary>The password as typed or last loaded.</summary>
    public string Password { get; set; } = "";

    /// <summary>Whether a credential is already saved for this member.</summary>
    public bool HasCredential { get; private set; }

    /// <summary>What the last Save or Delete did, or why it couldn't.</summary>
    public string Message { get; private set; } = "";

    /// <summary>One credential per roster member, by email, each read fresh from <paramref name="store"/>.</summary>
    public static IReadOnlyList<UserCredential> ForRoster(IEnumerable<Member> members, RosterCredentialStore? store = null)
    {
        var rows = members
            .OrderBy(m => m.Email, StringComparer.OrdinalIgnoreCase)
            .Select(m => new UserCredential(m.Email, MemberRoster.TitleOf(m, null), store))
            .ToList();
        foreach (var row in rows) row.Load();
        return rows;
    }

    /// <summary>Re-reads the stored credential.</summary>
    public void Load()
    {
        var creds = store.Get(Email);
        Password = creds?.Password ?? "";
        HasCredential = creds is not null;
    }

    /// <summary>Saves (adds, or edits in place) the password.</summary>
    public void Save()
    {
        try
        {
            store.Set(Email, Password);
            HasCredential = true;
            Message = "Saved.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Message = $"Couldn't save: {ex.Message}";
        }
    }

    /// <summary>Deletes the stored credential entirely (not just clears the field).</summary>
    public void Delete()
    {
        try
        {
            store.Remove(Email);
            Password = "";
            HasCredential = false;
            Message = "Deleted.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Message = $"Couldn't delete: {ex.Message}";
        }
    }

    /// <summary>This credential as its slice row.</summary>
    public UserCredentialRow Row => new(Email, Name, Password, HasCredential, Message);
}
