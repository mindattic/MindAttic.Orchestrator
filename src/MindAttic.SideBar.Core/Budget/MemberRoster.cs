using System.Data.Common;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Budget;

/// <summary>One member of the organization (M.ORCH-T670): a row of the <c>members</c> table, keyed by email.</summary>
public sealed record Member
{
    /// <summary>The member's email, normalized as <see cref="AccountDirs.Normalize"/> does: the key, and how a member is
    /// matched to this machine's sign-ins (<see cref="AccountRow.Email"/>) and per-CLI logins.</summary>
    public string Email { get; init; } = "";
    /// <summary>The name the member goes by; null until one is given (the dashboard falls back to the login's alias).</summary>
    public string? Name { get; init; }
    /// <summary>A short, unique display name for <c>&lt;who&gt;</c> lookups (M.ORCH-T2221): set it when the email's part
    /// before the @ clashes with another member's (two emails can share a local-part; <see cref="Clash"/> only hard-blocks on
    /// the full <see cref="Email"/> or this). Null until one is given.</summary>
    public string? Alias { get; init; }
    /// <summary>What the member is shown as (M.ORCH-T2245): <see cref="Alias"/> when given, else <see cref="Name"/>, which
    /// <see cref="MemberProfileSync"/> keeps in step with claude.ai's profile and so can't hold a name the org chose; null
    /// with neither.</summary>
    public string? DisplayName => Alias ?? Name;
    /// <summary>One of <see cref="MemberRoster.Roles"/>.</summary>
    public string Role { get; init; } = MemberRoster.Roles[^1];
    /// <summary>One of <see cref="MemberRoster.Tiers"/>: the seat the member has.</summary>
    public string Tier { get; init; } = MemberRoster.Tiers[0];
    /// <summary>One of <see cref="MemberRoster.Statuses"/>: active once joined, pending while invited.</summary>
    public string Status { get; init; } = MemberRoster.Statuses[0];
    /// <summary>Whether the member holds one of the Team plan's seats (M.ORCH-T5366): a login on the roster with its own
    /// subscription is not one, and earns no Team API credit (<see cref="Billing.TeamApiCredit"/>). Yes unless said otherwise.</summary>
    public bool Seat { get; init; } = true;
    /// <summary>When the member was added.</summary>
    public DateTime JoinedUtc { get; init; }
    /// <summary>When the member's row last changed.</summary>
    public DateTime UpdatedUtc { get; init; }
}

/// <summary>
/// The organization's members (M.ORCH-T670), in the <c>members</c> table of <c>data/orchestrator.db</c> (or SQL Server once
/// configured), with <c>data/orchestrator.sql</c> rewritten on each change: the one record of who's in the organization, which
/// the dashboard's person tabs come from. Unlike <see cref="AccountRoster"/>, which only knows an account once it's signed in
/// on this machine, a member is entered by hand (<c>orchestrator members add</c>) and kept whether signed in anywhere or not.
/// The allowed values of each column are the lists below: a new role, tier or status is one more entry there.
/// </summary>
public static class MemberRoster
{
    /// <summary>The roles a member can have, highest first.</summary>
    public static readonly string[] Roles = ["primary-owner", "owner", "admin", "member"];

    /// <summary>The seat tiers a member can have.</summary>
    public static readonly string[] Tiers = ["premium", "standard"];

    /// <summary>Whether a member has joined (active) or is still invited (pending).</summary>
    public static readonly string[] Statuses = ["active", "pending"];

    /// <summary>The status Disable (M.ORCH-T1952) used to set, gone since M.ORCH-T2183: a row still holding it is moved to a
    /// lock by <see cref="MigrateDisabled"/>.</summary>
    private const string LegacyDisabled = "disabled";

    /// <summary>Who <see cref="MigrateDisabled"/>'s locks say set them.</summary>
    public const string DisabledLockBy = "the Disable removal (it was disabled)";

    /// <summary>Every member still marked disabled (Disable was removed, M.ORCH-T2183) is locked instead
    /// (<see cref="LoginLocks.Lock"/>, manual, by <see cref="DisabledLockBy"/>) and set active, so none starts taking work; each
    /// is logged once, by the lock. The emails moved; none when there were none. Safe to call on every start.</summary>
    public static IReadOnlyList<string> MigrateDisabled(JsonStore store, DateTime nowUtc)
    {
        var moved = new List<string>();
        foreach (var member in Load(store.Db).Where(m => m.Status == LegacyDisabled))
        {
            LoginLocks.Lock(store, member.Email, member.Name ?? member.Email, LoginLocks.ReasonManual, DisabledLockBy, null, nowUtc);
            if (store.Db.HubWrite(MeshOrgWrites.MemberSet, new() { ["email"] = member.Email, ["status"] = Statuses[0] }) is null)
                store.Db.WriteShared((connection, tx) => Upsert(connection, tx, member with { Status = Statuses[0], UpdatedUtc = nowUtc }));
            moved.Add(member.Email);
        }
        if (moved.Count > 0) StoreChanges.Note(store.Db, StoreChanges.Members);
        return moved;
    }

    /// <summary><paramref name="value"/> as one of <paramref name="allowed"/> ("Primary owner", "primary_owner" and
    /// "PRIMARY-OWNER" are all <c>primary-owner</c>), or null when it isn't one.</summary>
    public static string? Canonical(string? value, IReadOnlyList<string> allowed)
    {
        if (value is null) return null;
        var v = string.Join('-', value.Trim().ToLowerInvariant().Split([' ', '_', '-'], StringSplitOptions.RemoveEmptyEntries));
        return allowed.FirstOrDefault(a => a == v);
    }

    /// <summary>Every member, by email; on a spoke the hub's rows (<see cref="OrchestratorDb.SharedSnapshot"/>, M.ORCH-T5667).</summary>
    public static IReadOnlyList<Member> Load(OrchestratorDb db)
    {
        if (db.SharedSnapshot() is { } snapshot) return [.. snapshot.Members.Select(Row)];
        using var connection = db.OpenShared();
        return Rows(connection, null);
    }

    /// <summary><paramref name="email"/>'s row, or null when it isn't a member.</summary>
    public static Member? Find(OrchestratorDb db, string email)
    {
        var key = AccountDirs.Normalize(email);
        return key is null ? null : Load(db).FirstOrDefault(m => m.Email == key);
    }

    /// <summary>Adds a member, checked first (<see cref="Check"/>); fails when <paramref name="email"/> already is one, or when
    /// its name, initials, email or <paramref name="alias"/> is one another member already answers to (<see cref="Clash"/>,
    /// M.ORCH-T1445).</summary>
    /// <exception cref="ArgumentException">An email, role, tier or status that isn't valid.</exception>
    /// <exception cref="InvalidOperationException">Already a member, or another member already answers to its name, initials, email or alias.</exception>
    public static Member Add(OrchestratorDb db, string email, string? name, string role, string tier, string? status, DateTime nowUtc, string? alias = null)
    {
        var member = Check(email, name, role, tier, status ?? Statuses[0], alias) with { JoinedUtc = nowUtc, UpdatedUtc = nowUtc };
        if (HubWrite(db, MeshOrgWrites.MemberAdd, new()
            {
                ["email"] = member.Email, ["name"] = member.Name, ["alias"] = member.Alias, ["role"] = member.Role, ["tier"] = member.Tier, ["status"] = member.Status,
            }) is { } written)
            member = Saved(written);
        else
            db.WriteShared((connection, tx) =>
            {
                if (AddRow(connection, tx, member) is { } problem) throw new InvalidOperationException(problem);
            });
        StoreChanges.Note(db, StoreChanges.Members);
        return member;
    }

    /// <summary><see cref="OrchestratorDb.HubWrite"/> (M.ORCH-T5652) for <see cref="Add"/> and <see cref="Set"/>, a refused write
    /// thrown as the <see cref="InvalidOperationException"/> they throw for one refused here.</summary>
    private static MeshOrgWrites.Written? HubWrite(OrchestratorDb db, string verb, JsonObject row)
    {
        try { return db.HubWrite(verb, row); }
        catch (MeshStoreException e) when (e.Reason == MeshStoreException.Refused) { throw new InvalidOperationException(e.Message, e); }
    }

    /// <summary>The member the hub saved.</summary>
    private static Member Saved(MeshOrgWrites.Written written) => Row(written.Row ?? throw MeshOrgSnapshot.Unreadable("email"));

    /// <summary><see cref="Add"/>'s checks and write in the caller's transaction, here or on the hub for a spoke
    /// (<see cref="MeshOrgWrites"/>, M.ORCH-T5651): null once added, else why it can't be.</summary>
    internal static string? AddRow(DbConnection connection, DbTransaction tx, Member member)
    {
        var rows = Rows(connection, tx);
        if (rows.Any(m => m.Email == member.Email)) return $"{member.Email} is already a member (orchestrator members set changes it).";
        if (Clash(rows, member) is { } clash) return clash;
        Upsert(connection, tx, member);
        return null;
    }

    /// <summary>Makes sure the Vault's API key (<see cref="Billing.ApiKeyPerson"/>, M.ORCH-T906) is a real member (M.ORCH-T956): a
    /// <c>members</c> row like anyone's (named for the key, a standard-tier member, active) and a login in the default org, the one
    /// the API key's tab is always in, so <c>org members</c>, <c>org usage</c> and their <c>--json</c> list it under that org only
    /// (<see cref="OrgDirectory.OrgOfClaude"/>). Nothing about its credentials or sign-in is touched. A row it already has, or a
    /// login already placed in an org, is left as it is, so it's safe to call on every read. Null when another member already
    /// answers to its name or initials (<see cref="Clash"/>, M.ORCH-T1445): then it's left out rather than renaming anyone.</summary>
    public static Member? EnsureApiKey(OrchestratorDb db, DateTime nowUtc)
    {
        var email = Billing.ApiKeyPerson.Email;
        Member? member;
        try { member = Find(db, email) ?? Add(db, email, Billing.ApiKeyPerson.Name, Roles[^1], Tiers[^1], null, nowUtc); }
        catch (InvalidOperationException) { return Find(db, email); }
        if (!db.LoadOrgs().Members.Any(m => m.IsClaude && m.Login == email))
            try { db.SetMember(new OrgMember(Organization.DefaultId, Billing.ApiKeyPerson.Name, email)); }
            // A node the hub takes no organization change from still lists its members.
            catch (MeshStoreException e) when (e.Reason == MeshStoreException.Refused) { }
        return member;
    }

    /// <summary>Changes what's given of a member (null leaves it; an empty <paramref name="name"/> or <paramref name="alias"/>
    /// clears it); fails when <paramref name="email"/> isn't one. Written only when something changed. With <paramref
    /// name="unique"/> (<c>orchestrator members set</c>, M.ORCH-T1445), a new name or alias another member already answers to
    /// is refused (<see cref="Clash"/>); keeping its own name or alias, or changing only its role, tier or status, never is.</summary>
    /// <exception cref="ArgumentException">An email, role, tier or status that isn't valid.</exception>
    /// <exception cref="InvalidOperationException">Not a member, or (with <paramref name="unique"/>) a name or alias another member answers to.</exception>
    public static Member Set(OrchestratorDb db, string email, string? name, string? role, string? tier, string? status, DateTime nowUtc, bool unique = false, string? alias = null, bool? seat = null)
    {
        var key = Key(email);
        Member? result = null;
        var changed = false;
        if (HubWrite(db, MeshOrgWrites.MemberSet, new()
            {
                ["email"] = key, ["name"] = name, ["alias"] = alias, ["role"] = role, ["tier"] = tier, ["status"] = status, ["seat"] = seat, ["unique"] = unique,
            }) is { } written)
            (result, changed) = (Saved(written), written.Changed);
        else
            db.WriteSharedIf((connection, tx) =>
            {
                (result, changed, var problem) = SetRow(connection, tx, key, name, role, tier, status, nowUtc, unique, alias, seat);
                return problem is null ? changed : throw new InvalidOperationException(problem);
            });
        if (changed) StoreChanges.Note(db, StoreChanges.Members);
        return result!;
    }

    /// <summary><see cref="Set"/>'s checks and write in the caller's transaction, <paramref name="key"/> a normalized email, here or on
    /// the hub for a spoke (<see cref="MeshOrgWrites"/>, M.ORCH-T5651): the member as it is now and whether that changed, or why not.</summary>
    internal static (Member? Member, bool Changed, string? Problem) SetRow(DbConnection connection, DbTransaction tx, string key, string? name, string? role,
        string? tier, string? status, DateTime nowUtc, bool unique, string? alias, bool? seat)
    {
        var rows = Rows(connection, tx);
        if (rows.FirstOrDefault(m => m.Email == key) is not { } was) return (null, false, $"{key} isn't a member (orchestrator members add adds one).");
        var next = Check(key, name is null ? was.Name : name, role ?? was.Role, tier ?? was.Tier, status ?? was.Status, alias is null ? was.Alias : alias)
            with { Seat = seat ?? was.Seat, JoinedUtc = was.JoinedUtc, UpdatedUtc = was.UpdatedUtc };
        if (next == was) return (was, false, null);
        if (unique && (!string.Equals(next.Name, was.Name, StringComparison.OrdinalIgnoreCase) || !string.Equals(next.Alias, was.Alias, StringComparison.OrdinalIgnoreCase))
            && Clash(rows, next, nameOnly: true) is { } clash)
            return (null, false, clash);
        next = next with { UpdatedUtc = nowUtc };
        Upsert(connection, tx, next);
        return (next, true, null);
    }

    /// <summary>Writes claude.ai's <paramref name="profile"/> over its member's row (M.ORCH-T701): its name and role, when
    /// claude.ai gave them, and active, since the member has signed in. Whether anything changed; false when the login isn't a
    /// member (members are still added by hand). A row still marked disabled is left for <see cref="MigrateDisabled"/> to lock.
    /// A spoke asks the hub only for a change its snapshot shows is due (M.ORCH-T5652): the hub refuses one to a member that isn't
    /// there or is still disabled.</summary>
    /// <exception cref="ArgumentException">Not an email address.</exception>
    public static bool Sync(OrchestratorDb db, ClaudeProfile profile, DateTime nowUtc)
    {
        var key = Key(profile.Email);
        var changed = false;
        if (db.SharedSnapshot() is { } snapshot)
        {
            if (snapshot.Members.Select(Row).FirstOrDefault(m => m.Email == key) is not { } was || was.Status == LegacyDisabled) return false;
            var next = Synced(was, profile);
            changed = next != was && db.HubWrite(MeshOrgWrites.MemberSet,
                new() { ["email"] = key, ["name"] = next.Name, ["role"] = next.Role, ["status"] = next.Status }) is { Changed: true };
        }
        else
            db.WriteSharedIf((connection, tx) =>
            {
                if (Rows(connection, tx).FirstOrDefault(m => m.Email == key) is not { } was) return false;
                var next = Synced(was, profile);
                if (next == was) return false;
                Upsert(connection, tx, next with { UpdatedUtc = nowUtc });
                return changed = true;
            });
        if (changed) StoreChanges.Note(db, StoreChanges.Members);
        return changed;
    }

    /// <summary><paramref name="was"/> with what claude.ai's <paramref name="profile"/> says of it.</summary>
    private static Member Synced(Member was, ClaudeProfile profile) => was with
    {
        Name = string.IsNullOrWhiteSpace(profile.Name) ? was.Name : profile.Name.Trim(),
        Role = Canonical(profile.Role, Roles) ?? was.Role,
        // Signed in is joined, but a legacy disabled waits for MigrateDisabled to become a lock (M.ORCH-T2183).
        Status = was.Status == LegacyDisabled ? was.Status : Statuses[0],
    };

    /// <summary>Removes a member; false when <paramref name="email"/> wasn't one.</summary>
    /// <exception cref="ArgumentException">Not an email address.</exception>
    public static bool Remove(OrchestratorDb db, string email)
    {
        var key = Key(email);
        var removed = false;
        if (db.HubWrite(MeshOrgWrites.MemberRemove, new() { ["email"] = key }) is { } written) removed = written.Changed;
        else db.WriteSharedIf((connection, tx) => removed = RemoveRow(connection, tx, key));
        if (removed) StoreChanges.Note(db, StoreChanges.Members);
        return removed;
    }

    /// <summary><see cref="Remove"/>'s write in the caller's transaction, <paramref name="key"/> a normalized email.</summary>
    internal static bool RemoveRow(DbConnection connection, DbTransaction tx, string key) =>
        Sql.Run(connection, tx, "DELETE FROM members WHERE email = @email;", ("@email", key)) > 0;

    /// <summary>A member made of what was given, each value checked and made canonical.</summary>
    /// <exception cref="ArgumentException">An email, role, tier or status that isn't valid.</exception>
    public static Member Check(string email, string? name, string role, string tier, string status, string? alias = null) => new()
    {
        Email = Key(email),
        Name = string.IsNullOrWhiteSpace(name) ? null : name.Trim(),
        Alias = string.IsNullOrWhiteSpace(alias) ? null : alias.Trim(),
        Role = Canonical(role, Roles) ?? throw new ArgumentException($"\"{role}\" isn't a role: one of {string.Join(", ", Roles)}."),
        Tier = Canonical(tier, Tiers) ?? throw new ArgumentException($"\"{tier}\" isn't a tier: one of {string.Join(", ", Tiers)}."),
        Status = Canonical(status, Statuses) ?? throw new ArgumentException($"\"{status}\" isn't a status: one of {string.Join(", ", Statuses)}."),
    };

    /// <summary>What <paramref name="member"/> answers to (M.ORCH-T1445), each with what it is: the email, the part before the
    /// @, the alias (<see cref="Member.Alias"/>, M.ORCH-T2221, when set), the name, and the name's initials when it has two or
    /// more words: the ways <c>/org &lt;who&gt;</c> (<see cref="OrgPerson.Keys"/>) and the generated <c>/&lt;member&gt;</c>
    /// commands (MindAttic.Agency's shared/member-commands.ps1) name a member.</summary>
    public static IEnumerable<(string Value, string What)> AnswersTo(Member member, bool nameOnly = false)
    {
        if (!nameOnly)
        {
            yield return (member.Email, "email");
            if (LoginLook.DefaultAlias(member.Email) is { } local) yield return (local, "email's part before the @");
        }
        if (Collapse(member.Alias) is { Length: > 0 } alias) yield return (alias, "alias");
        if (Collapse(member.Name) is not { Length: > 0 } name) yield break;
        yield return (name, "name");
        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length >= 2) yield return (string.Concat(words.Select(w => char.ToUpperInvariant(w[0]))), "initials");
    }

    /// <summary>Why <paramref name="candidate"/> can't be added or renamed (M.ORCH-T1445): the first of its name, initials,
    /// alias or email (only its name, initials and alias with <paramref name="nameOnly"/>) that another of <paramref
    /// name="members"/> already answers to, naming that member; null when none clashes. Two values clash when they're equal
    /// ignoring case and spacing, as <see cref="MemberLookup.Match"/> compares them, or when they make the same
    /// <c>/&lt;member&gt;</c> command (their letters and digits, lowercased). The candidate's own row (same email) is never a
    /// clash, and two different full emails sharing only their part before the @ never is either (M.ORCH-T2221): membership is
    /// keyed by the full email, which is always unique, so that alone doesn't clash.</summary>
    public static string? Clash(IEnumerable<Member> members, Member candidate, bool nameOnly = false)
    {
        var mine = AnswersTo(candidate, nameOnly).ToList();
        foreach (var other in members)
        {
            if (string.Equals(other.Email, candidate.Email, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var (theirs, theirWhat) in AnswersTo(other))
                foreach (var (value, what) in mine)
                {
                    if (what == "email's part before the @" && theirWhat == "email's part before the @") continue;
                    if (Same(value, theirs))
                        return $"The {what} \"{value}\" clashes with {other.Name ?? other.Email} ({other.Email}), who already answers to " +
                            $"\"{theirs}\" (their {theirWhat}): /<member> commands and /org <who> need every member's name, initials, alias " +
                            $"and email to be unique, so give {(what.StartsWith("email", StringComparison.Ordinal) ? "another email" : what == "alias" ? "another --alias" : "another --name")}.";
                }
        }
        return null;
    }

    private static bool Same(string a, string b)
    {
        if (string.Equals(Collapse(a), Collapse(b), StringComparison.OrdinalIgnoreCase)) return true;
        var sa = Slug(a);
        return sa.Length > 0 && sa == Slug(b);
    }

    /// <summary>Trimmed, with each run of spaces made one, as <see cref="MemberLookup.Match"/> reads a &lt;who&gt;.</summary>
    private static string? Collapse(string? s) => s is null ? null : string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries));

    /// <summary>The <c>/&lt;member&gt;</c> command a value makes: its ASCII letters and digits, lowercased (member-commands.ps1's Slug).</summary>
    private static string Slug(string s) => string.Concat(s.ToLowerInvariant().Where(c => c is >= 'a' and <= 'z' or >= '0' and <= '9'));

    /// <summary>The email a member's row is keyed by.</summary>
    /// <exception cref="ArgumentException">Not an email address.</exception>
    internal static string Key(string email) =>
        AccountDirs.Normalize(email) ?? throw new ArgumentException($"\"{email}\" isn't an email address.");

    /// <summary>Whether <c>members</c> has its <c>seat</c> column (M.ORCH-T5366): always on SQLite, and on a SQL Server once the
    /// shared schema is at <see cref="Mesh.MeshSchema.Version"/> 18; a database behind that reads every member as a seat.</summary>
    internal static bool HasSeat(DbConnection connection, DbTransaction? tx) =>
        !Sql.IsServer(connection) || Sql.Scalar(connection, tx, "SELECT COL_LENGTH(N'members', N'seat');") is not (null or DBNull);

    private static List<Member> Rows(DbConnection connection, DbTransaction? tx) =>
        Sql.Read(connection, tx, $"SELECT email, name, role, tier, status, joined_at, updated_at, alias, {(HasSeat(connection, tx) ? "seat" : "1")} FROM members ORDER BY email;", r => new Member
        {
            Email = r.GetString(0),
            Name = Sql.OptionalText(r, 1),
            Role = r.GetString(2),
            Tier = r.GetString(3),
            Status = r.GetString(4),
            JoinedUtc = At(Sql.Real(r, 5)),
            UpdatedUtc = At(Sql.Real(r, 6)),
            Alias = Sql.OptionalText(r, 7),
            Seat = Sql.Int(r, 8) != 0,
        });

    /// <summary><see cref="Rows"/>' member from a row the hub answered; one from a database behind <c>seat</c> is a seat.</summary>
    private static Member Row(JsonObject r) => new()
    {
        Email = MeshOrgSnapshot.Text(r, "email"),
        Name = MeshOrgSnapshot.OptionalText(r, "name"),
        Role = MeshOrgSnapshot.Text(r, "role"),
        Tier = MeshOrgSnapshot.Text(r, "tier"),
        Status = MeshOrgSnapshot.Text(r, "status"),
        JoinedUtc = At(MeshOrgSnapshot.Real(r, "joined_at")),
        UpdatedUtc = At(MeshOrgSnapshot.Real(r, "updated_at")),
        Alias = MeshOrgSnapshot.OptionalText(r, "alias"),
        Seat = MeshOrgSnapshot.OptionalReal(r, "seat") is not 0d,
    };

    private static void Upsert(DbConnection connection, DbTransaction tx, Member m)
    {
        (string, object?)[] columns =
        [
            ("email", m.Email), ("name", m.Name), ("role", m.Role), ("tier", m.Tier), ("status", m.Status),
            ("joined_at", Epoch(m.JoinedUtc)), ("updated_at", Epoch(m.UpdatedUtc)), ("alias", m.Alias),
        ];
        if (HasSeat(connection, tx)) columns = [.. columns, ("seat", m.Seat ? 1 : 0)];
        else if (!m.Seat)
            throw new InvalidOperationException($"The shared database is behind this build (no members.seat): {Mesh.MeshSchema.UpdateNotice}, then set {m.Email}'s seat again.");
        Sql.Upsert(connection, tx, "members", ["email"], columns);
    }

    private static double Epoch(DateTime utc) => (utc - DateTime.UnixEpoch).TotalSeconds;

    /// <summary>Back from Unix seconds, to the millisecond, as <see cref="AccountRoster"/> reads its times.</summary>
    private static DateTime At(double seconds) => DateTime.UnixEpoch.AddMilliseconds(Math.Round(seconds * 1000));

    /// <summary>The name a member's tab and list row go by: its name, else <paramref name="alias"/> (its login's), else the
    /// email's part before the @.</summary>
    public static string TitleOf(Member member, string? alias) =>
        member.DisplayName ?? (string.IsNullOrWhiteSpace(alias) ? LoginLook.DefaultAlias(member.Email) ?? member.Email : alias);
}
