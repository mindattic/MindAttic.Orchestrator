using System.ComponentModel;
using System.Text.Json;
using MindAttic.SideBar;
using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>The settings of the members branch: Spectre only parses a branch's default command's options when the branch
/// has them too, so <c>members --json</c> printed the table until every members command shared this (M.ORCH-T697). Its
/// <c>--org</c> picks the org they work on (M.ORCH-T755, <see cref="OrgChoice"/>).</summary>
public class MembersBranchSettings : OrgSettings
{
    [CommandOption("--json")]
    [Description("Write the members as a JSON array.")]
    public bool Json { get; init; }
}

/// <summary><c>orchestrator members</c> (M.ORCH-T670): the organization's members, from the members table in the repo's
/// <c>data/orchestrator.db</c>, each with whether it has signed in on this machine (the accounts table, joined by email); with
/// more than one org, only the chosen org's (M.ORCH-T755).</summary>
internal sealed class MembersCommand : Command<MembersCommand.Settings>
{
    public sealed class Settings : MembersBranchSettings
    {
    }

    internal static OrchestratorDb Db() => new(OrchestratorDb.LivePath);

    /// <summary>What <paramref name="read"/> reads of the organization's tables. On a spoke whose hub doesn't answer (M.ORCH-T5667)
    /// it throws <see cref="InvalidDataException"/>, which Program says in one line with exit code 1, not as a crash.</summary>
    internal static T Read<T>(Func<T> read)
    {
        try { return read(); }
        catch (MindAttic.SideBar.Mesh.MeshStoreException ex)
        {
            throw new InvalidDataException($"The organization's tables couldn't be read from the mesh's hub: {ex.Message}", ex);
        }
    }

    /// <summary>What <paramref name="write"/> changes in the organization's tables, a hub that refuses it or doesn't answer said once
    /// as <see cref="Read"/> says one (M.ORCH-T5652).</summary>
    internal static T Write<T>(Func<T> write)
    {
        try { return write(); }
        catch (MindAttic.SideBar.Mesh.MeshStoreException ex)
        {
            throw new InvalidDataException($"The mesh's hub didn't change the organization's tables: {ex.Message}", ex);
        }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (OrgChoice.Resolve(settings.Org) is not { } scope) return 1;
        var db = Db();
        // The API key is a member of its own (M.ORCH-T956), in the default org: a real row, so it shows below and in --json.
        var members = scope.Keep(Read(() =>
        {
            MemberRoster.EnsureApiKey(db, DateTime.UtcNow);
            return MemberRoster.Load(db);
        }), m => m.Email);
        var accounts = AccountRoster.Load(db).Where(a => a.Email is not null)
            .GroupBy(a => AccountDirs.Normalize(a.Email) ?? a.Email!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Max(a => a.SignedInUtc), StringComparer.Ordinal);
        var own = OwnLogins();
        var locked = LockedLogins();
        if (settings.Json)
        {
            Console.WriteLine(JsonSerializer.Serialize(members.Select(m => new
            {
                m.Email, m.Name, m.Alias, m.Role, m.Tier, m.Seat, m.Status, m.JoinedUtc, m.UpdatedUtc,
                SignedInHere = accounts.ContainsKey(m.Email) || own.Contains(m.Email),
                SignedInOwnLogin = own.Contains(m.Email),
                SignedInFallbackLogin = accounts.ContainsKey(m.Email),
                SignedInUtc = accounts.GetValueOrDefault(m.Email),
            }), new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        if (members.Count == 0 && scope.Scoped)
        {
            AnsiConsole.MarkupLine($"[grey]{Markup.Escape(scope.Org.Name)} has no members yet: orchestrator org members add <email> --name \"<name>\" --role <role> --tier <tier> --org {Markup.Escape(scope.Org.Id)} adds one.[/]");
            return 0;
        }
        if (members.Count == 0)
        {
            AnsiConsole.MarkupLine("[grey]No members yet: orchestrator members add <email> --name \"<name>\" --role <role> --tier <tier> adds one.[/]");
            return 0;
        }
        var now = DateTime.UtcNow;
        if (scope.Scoped) AnsiConsole.MarkupLine($"[bold]{Markup.Escape(scope.Org.Name)}[/]");
        var table = new Table().Border(TableBorder.Rounded).AddColumns("Name", "Email", "Alias", "Role", "Tier", "Team seat", "Status", "Signed in here");
        foreach (var m in members)
            table.AddRow(
                m.Name is { } name ? Markup.Escape(name) : "[grey]—[/]",
                Markup.Escape(m.Email),
                m.Alias is { } alias ? Markup.Escape(alias) : "[grey]—[/]",
                Markup.Escape(m.Role),
                Markup.Escape(m.Tier),
                m.Seat ? "yes" : "[grey]no[/]",
                m.Status == "active" ? m.Status : $"[yellow]{Markup.Escape(m.Status)}[/]",
                SignedInCell(own.Contains(m.Email), accounts.TryGetValue(m.Email, out var at), at, now, locked.Contains(m.Email)));
        AnsiConsole.Write(table);
        return 0;
    }

    /// <summary>The emails with a Claude login signed in under their own folder in ~/.claude-accounts (M.ORCH-T671), by the
    /// folder alone: a locked login is still signed in here.</summary>
    internal static HashSet<string> OwnLogins() =>
        (LoginCommand.DirsOverride?.Invoke() ?? new AccountDirs()).All().Where(d => d.SignedIn && d.BorrowedFrom is null)
            .Select(d => AccountDirs.Normalize(d.Email)).OfType<string>().ToHashSet(StringComparer.Ordinal);

    /// <summary>The locked logins' emails (M.ORCH-T2108).</summary>
    internal static IReadOnlySet<string> LockedLogins() => (LoginCommand.DirsOverride?.Invoke() ?? new AccountDirs()).LockedNow();

    /// <summary>The "Signed in here" cell: yes through its own login and/or the fallback (global) login, else no; a locked
    /// login says so.</summary>
    internal static string SignedInCell(bool ownLogin, bool fallbackLogin, DateTime? fallbackAt, DateTime now, bool locked = false)
    {
        if (!ownLogin && !fallbackLogin) return locked ? "[grey]no[/] [yellow](locked)[/]" : "[grey]no[/]";
        var via = new List<string>();
        if (ownLogin) via.Add("own login");
        if (fallbackLogin) via.Add("fallback login" + (fallbackAt is { } t ? $", last {Formatting.Ago(t, now)}" : ""));
        return $"[green]yes[/] [grey]({Markup.Escape(string.Join("; ", via))})[/]" + (locked ? " [yellow](locked)[/]" : "");
    }

    /// <summary>Runs a change, saying an invalid value or a missing/duplicate member in one red line (exit 1).</summary>
    internal static int Change(Func<string> change)
    {
        try
        {
            AnsiConsole.MarkupLine(Write(change));
            return 0;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]");
            return 1;
        }
    }

    internal static string Describe(Member m) =>
        $"[bold]{Markup.Escape(m.DisplayName ?? m.Email)}[/] [grey]{Markup.Escape(m.Email)}[/]: {Markup.Escape(m.Role)}, {Markup.Escape(m.Tier)}, {Markup.Escape(m.Status)}{(m.Seat ? "" : ", not a Team seat")}";

    /// <summary>Refuses (in red) a change to a member whose login is another org's than the one worked on.</summary>
    internal static bool InScope(OrgChoice.Scope scope, string email)
    {
        if (scope.OrgOf(AccountDirs.Normalize(email) ?? email) is not { } other) return true;
        AnsiConsole.MarkupLine($"[red]{Markup.Escape(email.Trim())} is in {Markup.Escape(other.Name)}, not {Markup.Escape(scope.Org.Name)}: add --org {Markup.Escape(other.Id)}.[/]");
        return false;
    }

    internal static string Allowed => $"roles: {string.Join(", ", MemberRoster.Roles)}; tiers: {string.Join(", ", MemberRoster.Tiers)}; statuses: {string.Join(", ", MemberRoster.Statuses)}";
}

/// <summary><c>orchestrator members add &lt;email&gt; --name --role --tier [--status]</c> (M.ORCH-T670).</summary>
internal sealed class MembersAddCommand : Command<MembersAddCommand.Settings>
{
    public sealed class Settings : MembersBranchSettings
    {
        [CommandArgument(0, "<EMAIL>")]
        [Description("The member's email.")]
        public string Email { get; init; } = "";

        [CommandOption("--name <NAME>")]
        [Description("The name they go by (quote one with spaces); their dashboard tab's title.")]
        public string? Name { get; init; }

        [CommandOption("--role <ROLE>")]
        [Description("primary-owner, owner, admin or member.")]
        public string? Role { get; init; }

        [CommandOption("--tier <TIER>")]
        [Description("premium or standard.")]
        public string? Tier { get; init; }

        [CommandOption("--status <STATUS>")]
        [Description("active (the default) or pending.")]
        public string? Status { get; init; }

        [CommandOption("--alias <ALIAS>")]
        [Description("A short display name for <who> lookups, when the email's part before the @ clashes with another member's.")]
        public string? Alias { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (settings.Role is null || settings.Tier is null)
        {
            AnsiConsole.MarkupLine($"[red]Give the new member's --role and --tier ({Markup.Escape(MembersCommand.Allowed)}).[/]");
            return 1;
        }
        if (OrgChoice.Resolve(settings.Org) is not { } scope) return 1;
        return MembersCommand.Change(() =>
        {
            var m = MemberRoster.Add(MembersCommand.Db(), settings.Email, settings.Name, settings.Role, settings.Tier, settings.Status, DateTime.UtcNow, settings.Alias);
            var line = "Added " + MembersCommand.Describe(m) + ".";
            // M.ORCH-T755: their login goes in the org worked on (with one org it's already there: nothing written).
            if (!scope.Has(m.Email))
            {
                Ctx.Store().Db.SetMember(new OrgMember(scope.Org.Id, m.Name ?? LoginLook.DefaultAlias(m.Email) ?? m.Email, m.Email));
                line += $" Their login is in {Markup.Escape(scope.Org.Name)}.";
            }
            return line;
        });
    }
}

/// <summary><c>orchestrator members set &lt;email&gt; [--name] [--role] [--tier] [--status]</c> (M.ORCH-T670).</summary>
internal sealed class MembersSetCommand : Command<MembersSetCommand.Settings>
{
    public sealed class Settings : MembersBranchSettings
    {
        [CommandArgument(0, "<EMAIL>")]
        [Description("The member's email.")]
        public string Email { get; init; } = "";

        [CommandOption("--name <NAME>")]
        [Description("The name they go by; \"\" clears it.")]
        public string? Name { get; init; }

        [CommandOption("--role <ROLE>")]
        [Description("primary-owner, owner, admin or member.")]
        public string? Role { get; init; }

        [CommandOption("--tier <TIER>")]
        [Description("premium or standard.")]
        public string? Tier { get; init; }

        [CommandOption("--status <STATUS>")]
        [Description("active or pending (to keep work off a login, lock it: orchestrator org lock).")]
        public string? Status { get; init; }

        [CommandOption("--alias <ALIAS>")]
        [Description("A short display name for <who> lookups, when the email's part before the @ clashes with another member's; \"\" clears it.")]
        public string? Alias { get; init; }

        [CommandOption("--seat <SEAT>")]
        [Description("yes or no: whether the member holds one of the Team plan's seats, which earn its monthly API credit (no for a login with its own subscription).")]
        public string? Seat { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (settings is { Name: null, Role: null, Tier: null, Status: null, Alias: null, Seat: null })
        {
            AnsiConsole.MarkupLine("[red]Nothing to change: give --name, --role, --tier, --status, --alias or --seat.[/]");
            return 1;
        }
        if (OrgChoice.Resolve(settings.Org) is not { } scope || !MembersCommand.InScope(scope, settings.Email)) return 1;
        bool? seat = null;
        if (settings.Seat is not null)
        {
            seat = settings.Seat.Trim().ToLowerInvariant() switch { "yes" or "true" or "y" or "1" => true, "no" or "false" or "n" or "0" => false, _ => null };
            if (seat is null)
            {
                AnsiConsole.MarkupLine($"[red]\"{Markup.Escape(settings.Seat)}\" isn't a --seat: yes or no.[/]");
                return 1;
            }
        }
        return MembersCommand.Change(() => MembersCommand.Describe(
            MemberRoster.Set(MembersCommand.Db(), settings.Email, settings.Name, settings.Role, settings.Tier, settings.Status, DateTime.UtcNow, unique: true, alias: settings.Alias, seat: seat)) + ".");
    }
}

/// <summary><c>orchestrator members remove &lt;email&gt;</c> (M.ORCH-T670).</summary>
internal sealed class MembersRemoveCommand : Command<MembersRemoveCommand.Settings>
{
    public sealed class Settings : MembersBranchSettings
    {
        [CommandArgument(0, "<EMAIL>")]
        [Description("The member's email.")]
        public string Email { get; init; } = "";
    }

    public override int Execute(CommandContext context, Settings settings) =>
        OrgChoice.Resolve(settings.Org) is not { } scope || !MembersCommand.InScope(scope, settings.Email) ? 1
        : MembersCommand.Change(() => MemberRoster.Remove(MembersCommand.Db(), settings.Email)
            ? $"Removed {Markup.Escape(AccountDirs.Normalize(settings.Email)!)}."
            : throw new InvalidOperationException($"{AccountDirs.Normalize(settings.Email)} isn't a member."));
}
