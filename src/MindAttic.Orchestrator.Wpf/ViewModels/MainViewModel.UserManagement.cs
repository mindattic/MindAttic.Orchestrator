using System.Collections.ObjectModel;
using System.Windows.Input;
using MindAttic.Components.Wpf.Mvvm;
using MindAttic.Orchestrator.Ui.Dashboard.People;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>
/// One roster member's row in the User Management modal (M.ORCH-T1898, renamed from Logins): their name and email, and their
/// stored email-account credential (<see cref="UserCredential"/>, in Core since M.ORCH-T3689), to view, add, edit or delete right on the row. The
/// password shows plainly, no reveal toggle - Ryan asked to review it directly, not hide it behind masking.
/// </summary>
public sealed class UserCredentialRowViewModel(UserCredential credential, Action? changed = null) : ObservableObject
{
    private ICommand? saveCommand, deleteCommand;

    /// <summary>The member's email: the credential store's own key.</summary>
    public string Email => credential.Email;

    /// <summary>The member's display name (their tab's title).</summary>
    public string Name => credential.Name;

    /// <summary>The password as typed or last loaded.</summary>
    public string Password
    {
        get => credential.Password;
        set
        {
            if (credential.Password == (value ?? "")) return;
            credential.Password = value ?? "";
            Raise();
        }
    }

    /// <summary>Whether a credential is already saved for this member (Delete is disabled otherwise).</summary>
    public bool HasCredential => credential.HasCredential;

    /// <summary>What the last Save or Delete on this row did, or why it couldn't.</summary>
    public string Message => credential.Message;

    /// <summary>Re-reads this row's stored credential (the modal's own open, and right after Save/Delete).</summary>
    public void Load() => Run(credential.Load);

    /// <summary>Saves (adds, or edits in place) this member's password.</summary>
    public ICommand SaveCommand => saveCommand ??= new RelayCommand(() => Run(credential.Save));

    /// <summary>Deletes this member's stored credential entirely (not just clears the field).</summary>
    public ICommand DeleteCommand => deleteCommand ??= new RelayCommand(() => Run(credential.Delete), () => HasCredential);

    /// <summary>Runs <paramref name="change"/> on the credential and raises whatever it changed.</summary>
    private void Run(Action change)
    {
        var (password, has, message) = (Password, HasCredential, Message);
        change();
        if (password != Password) Raise(nameof(Password));
        if (has != HasCredential) Raise(nameof(HasCredential));
        if (message != Message) Raise(nameof(Message));
        changed?.Invoke();
    }
}

/// <summary>The User Management modal's credential list (M.ORCH-T1898): one <see cref="UserCredentialRowViewModel"/> per
/// roster member, rebuilt from the roster each time the modal opens.</summary>
public sealed partial class MainViewModel
{
    private ObservableCollection<UserCredentialRowViewModel>? userCredentials;

    /// <summary>One row per roster member, their stored email-account credential to view, add, edit or delete.</summary>
    public ObservableCollection<UserCredentialRowViewModel> UserCredentials => Root.userCredentials ??= [];

    /// <summary>Rebuilds <see cref="UserCredentials"/> from the roster (<see cref="MainViewModel.lastMembers"/>) and each
    /// member's stored credential, read fresh. Called when the modal opens, not kept live while it's shut.</summary>
    private void RebuildUserCredentials()
    {
        var credentials = UserCredential.ForRoster(Root.lastMembers);
        void Publish() => dashboard.Users.SetCredentials(credentials);
        Root.userCredentials = new ObservableCollection<UserCredentialRowViewModel>(credentials.Select(c => new UserCredentialRowViewModel(c, Publish)));
        Publish();
        Raise(nameof(UserCredentials));
    }
}
