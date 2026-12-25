using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Budget;

/// <summary>A per-login folder a sign-in left signed in as another account: what to tell the owner (alert and Psst text).</summary>
public sealed record BorrowedLogin(string Email, string SignedInAs, string Text);

/// <summary>What the database keeps (<see cref="BorrowedLoginAlerts.StateName"/>): per login, the other account last alerted.</summary>
public sealed class BorrowedLoginBook
{
    /// <summary>Per login email, the account its folder was signed in as when it was last alerted.</summary>
    public Dictionary<string, string> Alerted { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Says at once when a <c>/login</c> leaves a per-login folder signed in as another account (M.ORCH-T5535): the pacer stops
/// such a login (<see cref="AccountPacer.Borrowed"/>), but nobody heard of it until a CLI on it was next refused, days later.
/// Said once per account landed; again only once the folder was itself again, or holds yet another account. Kept in the
/// database, so a restart doesn't say it twice.
/// </summary>
public sealed class BorrowedLoginAlerts(JsonStore? store)
{
    /// <summary>The <c>state</c> row the <see cref="BorrowedLoginBook"/> is kept in: this machine's own, as the folders are.</summary>
    public const string StateName = "borrowed-login-alerts";

    /// <summary>The organization's members, which say whether a login is the owner's own; the store's unless set.</summary>
    internal Func<IReadOnlyList<Member>>? Members { get; init; } = store is null ? null : () => MemberRoster.Load(store!.Db);

    private BorrowedLoginBook? book;
    private readonly Dictionary<string, (DateTime WrittenUtc, long Length, string? Email)> read = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The logins the daemon last saw signed in as another account, and which, for the owner inbox; none when the
    /// record can't be read.</summary>
    public static IReadOnlyDictionary<string, string> Standing(JsonStore store)
    {
        try { return store.Load<BorrowedLoginBook>(StateName).Alerted; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return new Dictionary<string, string>(); }
    }

    /// <summary>The logins of <paramref name="dirs"/> newly signed in as another account; each is recorded as reported.
    /// Throws when the record can't be read or saved, so the caller tries again rather than losing or repeating an alert.</summary>
    public IReadOnlyList<BorrowedLogin> Check(IEnumerable<AccountDir> dirs)
    {
        var known = book ??= store?.Load<BorrowedLoginBook>(StateName) ?? new();
        var found = new List<BorrowedLogin>();
        foreach (var dir in dirs)
        {
            // Signed out or unreadable just now: says nothing about whose it is, so what was reported stands.
            if (SignedInAs(dir) is not { } other) continue;
            // The owner's own login on the API key's folder is their choice, not a mix-up (M.ORCH-T5720).
            if (other.Equals(dir.Email, StringComparison.OrdinalIgnoreCase)
                || Billing.ApiKeyPerson.Is(dir.Email) && Billing.ApiKeyPerson.OwnerSignedIn(dir.Email, other, Members?.Invoke() ?? []))
            {
                if (known.Alerted.ContainsKey(dir.Email)) Save(b => b.Alerted.Remove(dir.Email));
                continue;
            }
            if (known.Alerted.TryGetValue(dir.Email, out var last) && last.Equals(other, StringComparison.OrdinalIgnoreCase)) continue;
            Save(b => b.Alerted[dir.Email] = other);
            found.Add(new(dir.Email, other,
                $"{dir.Email}'s login was just signed in as {other}, so its CLIs are refused rather than spend {other}'s allowance. " +
                $"Put it back with: orchestrator login --account {dir.Email}"));
        }
        return found;
    }

    /// <summary>The email signed in to <paramref name="dir"/>, read again only when its .claude.json changed: it can run to megabytes.</summary>
    private string? SignedInAs(AccountDir dir)
    {
        var file = new FileInfo(dir.ConfigPath);
        if (!file.Exists) return null;
        if (read.TryGetValue(dir.Email, out var last) && last.WrittenUtc == file.LastWriteTimeUtc && last.Length == file.Length) return last.Email;
        var email = dir.SignedIn ? dir.SignedInEmail : null;
        // Null may be a half-written file: not remembered, so the next look reads it again.
        if (email is not null) read[dir.Email] = (file.LastWriteTimeUtc, file.Length, email);
        return email;
    }

    private void Save(Action<BorrowedLoginBook> change)
    {
        store?.Update(StateName, change);
        change(book!);
    }
}
