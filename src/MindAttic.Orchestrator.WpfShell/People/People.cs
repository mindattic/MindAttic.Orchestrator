using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.Shell;

namespace MindAttic.Orchestrator.WpfShell.People;

/// <summary>
/// What the people panels share (M.ORCH-T4514), as Electron's people\people.ts: Core's email check, a credential's state line,
/// the section headings and the <c>cmd.*</c> calls, sent on a pool thread with a warning that says why when one fails.
/// </summary>
public static partial class PeopleView
{
    /// <summary>Core's check for an email (DashboardCommands.Email): something@something, no spaces; null when it is one.</summary>
    public static string? EmailProblem(string email)
    {
        var at = email.IndexOf('@');
        return email.Length > 2 && at > 0 && at < email.Length - 1 && !Whitespace().IsMatch(email) ? null : $"Not an email: \"{email}\".";
    }

    /// <summary>A credential row's state, never the password: "Saved" or "None saved", then what the last Save or Delete said.</summary>
    public static string CredentialState(UserCredentialRow row) =>
        string.Join(" · ", row.Message is { Length: > 0 } message ? [Saved(row), message] : new[] { Saved(row) });

    /// <summary>A muted, spaced capital heading over a part of a panel, as orch-people__section.</summary>
    public static TextBlock Section(string text)
    {
        var block = new TextBlock { Text = text, Margin = new Thickness(0, 12, 0, 4) };
        block.SetResourceReference(FrameworkElement.StyleProperty, "MaSectionLabel");
        return block;
    }

    /// <summary>
    /// Sends <paramref name="method"/> on a pool thread and hands back its answer on the calling thread; when it fails, a warning
    /// titled <paramref name="failed"/> says why and the answer is the default.
    /// </summary>
    public static async Task<T?> CallAsync<T>(string method, object parameters, string failed)
    {
        var client = ((App)Application.Current).Host.Client;
        try
        {
            return await Task.Run(() => client.CallAsync<T>(method, parameters));
        }
        catch (Exception error)
        {
            MaMessageBox.Show(Application.Current.MainWindow, error.Message, failed, MessageBoxButton.OK, MessageBoxImage.Warning);
            return default;
        }
    }

    /// <summary>
    /// Opens the file a call handed back, as Electron's carryOut: only an openFile instruction for a whole path (a drive or a UNC
    /// share); anything else, or a file that won't open, says why.
    /// </summary>
    public static void CarryOut(HostInstruction? instruction)
    {
        if (instruction is null) return;
        string? problem = null;
        if (instruction.Kind is not HostInstructionKind.OpenFile) problem = $"The WPF shell can't carry out {instruction.Kind} yet.";
        else if (!WholePath().IsMatch(instruction.Target)) problem = $"Not a whole path: {instruction.Target}";
        else
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo(Path.GetFullPath(instruction.Target)) { UseShellExecute = true });
            }
            catch (Exception error)
            {
                problem = error.Message;
            }
        }
        if (problem is not null)
            MaMessageBox.Show(Application.Current.MainWindow, problem, "Couldn't open it", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private static string Saved(UserCredentialRow row) => row.HasCredential ? "Saved" : "None saved";

    [GeneratedRegex(@"\s")]
    private static partial Regex Whitespace();

    /// <summary>A whole Windows path, as Electron's isWholePath: a drive or a UNC share.</summary>
    [GeneratedRegex(@"^(?:[A-Za-z]:[\\/]|\\\\[^\\/]+[\\/][^\\/]+)")]
    private static partial Regex WholePath();
}

/// <summary>Registers User Management under its panel name in <see cref="Client.Routing.OrchestratorPanels"/>.</summary>
public sealed class PeopleModule : IShellModule
{
    public void Register(ShellRegistry registry) => registry.Panel("users", () => new UserManagementModal());
}
