using System.Globalization;
using System.Reflection;
using MindAttic.Orchestrator.Settings;
using MindAttic.Vault.Settings.Manifest;

namespace MindAttic.Orchestrator.Ui.Dashboard;

/// <summary>Starts a CLI in <paramref name="Repo"/> (a roster repo's name, or a folder's full path) on <paramref name="Login"/>
/// (an email; the global login's own), on this machine or, given <paramref name="Machine"/>, on that mesh machine with
/// <paramref name="Prompt"/> as its first prompt.</summary>
public sealed record NewCliCommand(string Login, string Repo, string? Machine = null, string? Prompt = null)
{
    public const string Name = "cmd.cli.new";

    /// <summary>A <see cref="Sessions.LauncherProviders"/> key; null is Claude.</summary>
    public string? Provider { get; init; }

    /// <summary>The model it runs; null is the provider's own.</summary>
    public string? Model { get; init; }

    /// <summary>Its page: <see cref="NewCli.Terminal"/> (null) or, for Claude only, <see cref="NewCli.Chat"/>.</summary>
    public string? Kind { get; init; }

    /// <summary>Its host runs elevated.</summary>
    public bool Elevated { get; init; }

    /// <summary>A raw Windows command line run in <see cref="Repo"/> in place of a provider's CLI (M.ORCH-T4304), on no login:
    /// <see cref="Login"/> isn't read. Never with <see cref="Machine"/>, a chat or <see cref="Elevated"/>.</summary>
    public string? CommandLine { get; init; }

    /// <summary><see cref="CommandLine"/>'s tab title; null is the folder's name.</summary>
    public string? Title { get; init; }
}

/// <summary>The New CLI dialog's providers and models (<see cref="NewCli.Providers"/>).</summary>
public sealed record CliProvidersCommand
{
    public const string Name = "cmd.cli.providers";
}

/// <summary>A provider the New CLI dialog offers: its key, name and models, its current one first.</summary>
public sealed record CliProviderChoice(string Key, string Name, IReadOnlyList<string> Models);

/// <summary>Closes CLI tab <paramref name="TabId"/> (its tabs-slice id), asking first as the host's close does.</summary>
public sealed record CloseTabCommand(string TabId)
{
    public const string Name = "cmd.tab.close";
}

/// <summary>Gives CLI tab <paramref name="TabId"/> the name <paramref name="Title"/> (its default name clears its own).</summary>
public sealed record RenameTabCommand(string TabId, string Title)
{
    public const string Name = "cmd.tab.rename";
}

/// <summary>Restarts CLI tab <paramref name="TabId"/>'s session: a restart-resume on the same login and session (M.ORCH-T4045).</summary>
public sealed record RestartTabCommand(string TabId)
{
    public const string Name = "cmd.tab.restart";
}

/// <summary>Moves the CLI in tab <paramref name="TabId"/> to login <paramref name="ToLogin"/> (an email), on mesh machine
/// <paramref name="ToNode"/> (a sidebar node id) when that names another machine than this one (M.ORCH-T4080).</summary>
public sealed record MoveTabCommand(string TabId, string ToLogin, string? ToNode = null)
{
    public const string Name = "cmd.tab.move";
}

/// <summary>Moves CLI tab <paramref name="TabId"/> within its login's tabs to sit after tab <paramref name="After"/>, else before
/// tab <paramref name="Before"/>; neither: last (M.ORCH-T4079).</summary>
public sealed record ReorderTabCommand(string TabId, string? Before = null, string? After = null)
{
    public const string Name = "cmd.tabs.reorder";
}

/// <summary>Moves login <paramref name="Login"/> (an email) within the sidebar logins of machine <paramref name="Machine"/> (a
/// sidebar node id; null: this machine) to sit after login <paramref name="After"/>, else before login <paramref name="Before"/>;
/// neither: last. Writes the mesh's shared login order (M.ORCH-T4081).</summary>
public sealed record ReorderLoginsCommand(string Login, string? Machine = null, string? Before = null, string? After = null)
{
    public const string Name = "cmd.logins.reorder";
}

/// <summary>The tray's Restart Daemon: starts the daemon again when it's down.</summary>
public sealed record RestartDaemonCommand
{
    public const string Name = "cmd.daemon.restart";
}

/// <summary>Opens <paramref name="Repo"/> (null: General Prompt) on <paramref name="Login"/>'s tab with provider
/// <paramref name="Kind"/>.</summary>
public sealed record OpenProjectCommand(string Login, string? Repo, string Kind)
{
    public const string Name = "cmd.project.open";
}

/// <summary>Reads the project roster again, saying so on <see cref="Login"/>'s tab (null: the one shown).</summary>
public sealed record RefreshProjectsCommand
{
    public const string Name = "cmd.projects.refresh";

    public string? Login { get; init; }
}

/// <summary>Starts a commit flow: picking projects to commit and push, or (<see cref="All"/>) every dirty project from
/// <see cref="Login"/>'s tab. The host shows its own commit window, which streams each project's outcome.</summary>
public sealed record StartCommitCommand
{
    public const string Name = "cmd.commit.start";

    public bool All { get; init; }

    public string? Login { get; init; }
}

/// <summary>Gives <paramref name="Login"/> the colour <paramref name="Colour"/> ("#RRGGBB"), or its email's again (null).</summary>
public sealed record SetLoginColourCommand(string Login, string? Colour)
{
    public const string Name = "cmd.login.setColour";
}

/// <summary>Opens MindAttic.Vault.Desktop at the Orchestrator tab, scrolled to <paramref name="Setting"/> (its full name) when given.</summary>
public sealed record OpenVaultCommand(string? Setting = null)
{
    public const string Name = "cmd.settings.openVault";
}

/// <summary>Gives CLI tab <paramref name="TabId"/> the colour <paramref name="Colour"/> ("#RRGGBB"), or its login's again (null).</summary>
public sealed record SetTabColourCommand(string TabId, string? Colour)
{
    public const string Name = "cmd.tab.setColour";
}

/// <summary>Writes <paramref name="Key"/> (Enter, Escape, an arrow, Tab or c, with <paramref name="Shift"/> or
/// <paramref name="Ctrl"/> held) into CLI <paramref name="SessionId"/>'s terminal as the keystroke itself.</summary>
public sealed record TermKeyCommand(string SessionId, string Key, bool Shift = false, bool Ctrl = false)
{
    public const string Name = "cmd.term.key";
}

/// <summary>Sets one of the Orchestrator's own settings, <paramref name="Setting"/> (its Vault property name), to
/// <paramref name="Value"/> as text (blank or null clears one that can be empty), inside the setting's own range.</summary>
public sealed record SetSettingCommand(string Setting, string? Value)
{
    public const string Name = "cmd.settings.set";
}

/// <summary>The settings <see cref="SetSettingCommand"/> can set (M.ORCH-T3783): every scalar Vault setting of
/// <see cref="OrchestratorVaultSettings"/> but the two resolved against Vault Global, checked against its own
/// <see cref="SettingRangeAttribute"/> and <see cref="SettingChoicesAttribute"/>.</summary>
public static class SettingChange
{
    private static readonly HashSet<string> GlobalResolved = new(StringComparer.OrdinalIgnoreCase)
    {
        nameof(OrchestratorVaultSettings.WorkspaceRoot), nameof(OrchestratorVaultSettings.PsstAlertTo),
    };

    private static readonly Type[] Scalars = [typeof(int), typeof(long), typeof(double), typeof(bool), typeof(string)];

    /// <summary>The settable property named <paramref name="name"/> (ignoring case), or null.</summary>
    public static PropertyInfo? Find(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || GlobalResolved.Contains(name)) return null;
        var property = typeof(OrchestratorVaultSettings).GetProperty(name.Trim(), BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
        return property is { CanWrite: true } && property.GetCustomAttribute<SettingAttribute>() is not null
            && property.GetCustomAttribute<SettingIgnoreAttribute>() is null
            && Scalars.Contains(Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType) ? property : null;
    }

    /// <summary>What's wrong with <paramref name="change"/>: an unknown setting, a value of the wrong kind, outside the setting's
    /// range or not one of its choices.</summary>
    public static IEnumerable<string> Check(SetSettingCommand change)
    {
        if (Find(change.Setting) is not { } property) return [$"There is no setting \"{change.Setting}\" to set here."];
        Parse(property, change.Value, out var problem);
        return problem is null ? [] : [problem];
    }

    /// <summary>Saves <paramref name="change"/> into <paramref name="store"/>'s settings, keeping every other one as it reads now, and
    /// shares it through the mesh when it is a mesh setting (<see cref="MeshSettings.Save"/>, as WPF's own switches save the theme);
    /// false when the check refuses it.</summary>
    public static bool Apply(JsonStore store, SetSettingCommand change)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (Find(change.Setting) is not { } property) return false;
        var value = Parse(property, change.Value, out var problem);
        if (problem is not null) return false;
        MeshSettings.Save(store, s =>
        {
            var values = OrchestratorVaultSettings.From(s);
            property.SetValue(values, value);
            return values.ApplyTo(s) with
            {
                WorkspaceRoot = s.WorkspaceRoot, WorkspaceRootOverride = s.WorkspaceRootOverride,
                PsstAlertTo = s.PsstAlertTo, PsstAlertToOverride = s.PsstAlertToOverride,
            };
        });
        return true;
    }

    private static object? Parse(PropertyInfo property, string? text, out string? problem)
    {
        problem = null;
        var underlying = Nullable.GetUnderlyingType(property.PropertyType);
        var type = underlying ?? property.PropertyType;
        var name = property.Name;
        if (string.IsNullOrWhiteSpace(text))
        {
            if (underlying is not null) return null;
            if (type == typeof(string)) return Choices(property) is { } empty && !empty.Contains("") ? Fail($"{name} is one of {string.Join(", ", empty)}.", out problem) : "";
            return Fail($"{name} can't be empty.", out problem);
        }
        text = text.Trim();
        if (type == typeof(string))
            return Choices(property) is { } choices && !choices.Contains(text, StringComparer.Ordinal) ? Fail($"{name} is one of {string.Join(", ", choices)}.", out problem) : text;
        if (type == typeof(bool))
            return bool.TryParse(text, out var flag) ? flag : Fail($"{name} is true or false, not \"{text}\".", out problem);
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
            return Fail($"{name} is a number, not \"{text}\".", out problem);
        if (type != typeof(double) && number != Math.Floor(number)) return Fail($"{name} is a whole number, not {text}.", out problem);
        if (property.GetCustomAttribute<SettingRangeAttribute>() is { } range && (number < range.Min || number > range.Max))
            return Fail($"{name} is {range.Min.ToString(CultureInfo.InvariantCulture)} to {range.Max.ToString(CultureInfo.InvariantCulture)}, not {text}.", out problem);
        if (type == typeof(int)) return number is >= int.MinValue and <= int.MaxValue ? (int)number : Fail($"{name} is too large: {text}.", out problem);
        if (type == typeof(long)) return number is >= long.MinValue and <= long.MaxValue ? (long)number : Fail($"{name} is too large: {text}.", out problem);
        return number;
    }

    private static IReadOnlyList<string>? Choices(PropertyInfo property) => property.GetCustomAttribute<SettingChoicesAttribute>()?.Choices;

    private static object? Fail(string why, out string? problem)
    {
        problem = why;
        return null;
    }
}
