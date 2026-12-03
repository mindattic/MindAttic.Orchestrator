using System.Windows.Controls;
using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Wpf;

/// <summary>"Pin to..." (M.ORCH-T2624) on a CLI tab's right-click menu in a mesh: pins the CLI's repo, or the ticket it works, to
/// this machine, to the CLI's login, or to both, or clears the pin; a pin already set is marked with a pin and named in the header.
/// The pins live in the shared mesh database (<see cref="MeshPins"/>), read when the menu opens; none of it shows outside a mesh.</summary>
public partial class MainWindow
{
    private const string PinGlyph = "\U0001F4CC";

    /// <summary>The pins in force for <paramref name="agent"/>'s repo and ticket, read off the UI thread; null outside a mesh or when
    /// the shared database can't be read (the menu then offers no Pin to...).</summary>
    private static (MeshPins Mesh, IReadOnlyList<MeshPins.Pin> Pins)? ReadPins()
    {
        try { return MeshPins.For(new JsonStore().LoadSettings()) is { } mesh ? (mesh, mesh.All()) : null; }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException or System.IO.IOException) { return null; }
    }

    /// <summary>"Pin to..." for <paramref name="agent"/>'s repo and (when it works one) its ticket, or null outside a mesh.</summary>
    private async Task<MenuItem?> PinMenuAsync(AgentBoardRow agent)
    {
        if (await Task.Run(ReadPins) is not { } read) return null;
        var (mesh, pins) = read;
        var root = DropdownItem("", "Pin to...");
        root.ToolTip = "Keep this repo's or ticket's work on one machine and/or login: the scheduler never runs it anywhere else";
        AddPinTargets(root, mesh, pins, agent.Repo, MeshPins.RepoKind, "repo", agent.OwnLogin);
        if (agent.TicketId is { Length: > 0 } ticket)
        {
            root.Items.Add(DropdownSeparator());
            AddPinTargets(root, mesh, pins, ticket.ToUpperInvariant(), MeshPins.TicketKind, "ticket", agent.OwnLogin);
        }
        if (pins.Any(p => Pinned(p, agent.Repo, MeshPins.RepoKind) || (agent.TicketId is { } t && Pinned(p, t, MeshPins.TicketKind))))
            root.Header = $"{PinGlyph} Pinned (change...)";
        return root;
    }

    private static bool Pinned(MeshPins.Pin p, string target, string kind) =>
        p.Kind == kind && string.Equals(p.Target, target, StringComparison.OrdinalIgnoreCase);

    private void AddPinTargets(MenuItem root, MeshPins mesh, IReadOnlyList<MeshPins.Pin> pins, string target, string kind, string noun, string? login)
    {
        var current = pins.FirstOrDefault(p => Pinned(p, target, kind));
        var header = DropdownItem(current is null ? "" : PinGlyph,
            current is null ? $"{target} ({noun}): not pinned" : $"{target} ({noun}): pinned to {MeshPins.Describe(current)}");
        header.IsEnabled = false;
        root.Items.Add(header);
        void Add(string label, string? machine, string? email)
        {
            var item = DropdownItem("", label);
            item.IsChecked = current is not null && string.Equals(current.Machine, machine, StringComparison.OrdinalIgnoreCase)
                && string.Equals(current.Login, email, StringComparison.OrdinalIgnoreCase);
            item.Click += async (_, _) => await ChangePinAsync(() => mesh.Set(target, machine, email), $"Pinned {target} to {label}");
            root.Items.Add(item);
        }
        Add($"this machine ({mesh.Machine})", mesh.Machine, null);
        if (login is { Length: > 0 })
        {
            Add($"login {login}", null, login);
            Add($"this machine and login {login}", mesh.Machine, login);
        }
        if (current is not null)
        {
            var clear = DropdownItem("", $"Unpin {target}");
            clear.Click += async (_, _) => await ChangePinAsync(() => mesh.Clear(target), $"Unpinned {target}");
            root.Items.Add(clear);
        }
    }

    private static async Task ChangePinAsync(Action change, string done)
    {
        try
        {
            await Task.Run(change);
            OrchestratorLog.For("Dashboard").Information("{Done:l}", done);
        }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException)
        {
            OrchestratorLog.For("Dashboard").Warning("Changing a mesh pin failed: {Error:l}", ex.Message);
        }
    }
}
