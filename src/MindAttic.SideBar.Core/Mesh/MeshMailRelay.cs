using System.Data.Common;
using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// The daemon's side of mail between machines (M.ORCH-T2717, docs/plans/mesh-collaboration-plan.md F2): every
/// <c>MeshMailRelaySeconds</c> (Vault) a background task takes this machine's undelivered <c>mesh_mail</c> into the local
/// <see cref="Mailbox"/>, under <see cref="Mailbox.MeshIdOf"/> its row's id, and only then marks the row delivered (conditionally,
/// <see cref="MeshMail.MarkDelivered"/>). A copy already in the mailbox is not made again, so a crash between the copy and the mark
/// delivers once. Once the daemon hands a relayed message to its CLI's turn (<see cref="Mailbox.MarkRead"/>), the next pass sets the
/// row's <c>read_at</c>. The sender reads as <c>machine:agent</c>, so it's never taken for the user and <c>tell</c> replies to it.
/// Bodies are never logged.
/// </summary>
public sealed class MeshMailRelay(Func<Mailbox> box, Func<OrchestratorSettings, MeshMail.IStore?>? storeFor = null,
    Func<IReadOnlyList<LiveCli>>? live = null)
{
    /// <summary>The most messages one pass takes.</summary>
    public const int Batch = 100;

    /// <summary>How far back a pass looks for relayed messages read here, to send their read receipts (a restart sends those again,
    /// which changes nothing).</summary>
    public static readonly TimeSpan ReceiptWindow = TimeSpan.FromDays(1);

    private readonly object gate = new();
    private readonly List<(bool, string)> pending = [];
    private readonly HashSet<string> receipted = new(StringComparer.Ordinal);
    private readonly HashSet<Guid> unplaced = [];
    private Task? pass;
    private DateTime last = DateTime.MinValue;
    private bool waiting;
    private string? refused;

    /// <summary>The one line logged while the shared schema is older than <see cref="MeshAgents.SchemaVersion"/>.</summary>
    public static string WaitNotice => $"mesh: cross-machine mail waits for schema v{MeshAgents.SchemaVersion}; {MeshSchema.UpdateNotice}";

    /// <summary>Who a relayed message reads as from: its machine and its sender there.</summary>
    public static string From(MeshMail.Message m) => $"{m.FromMachine}:{m.FromAgent}";

    /// <summary>The local agent message <paramref name="m"/> is for: its agent, else the CLI running its session, else the one CLI
    /// in its folder; null when none runs here yet.</summary>
    public static string? Recipient(MeshMail.Message m, IReadOnlyList<LiveCli> live)
    {
        if (AgentIds.Normalize(m.ToAgent) is { } agent) return agent.ToLowerInvariant();
        if (m.ToSession is { } s && live.FirstOrDefault(c => c.SessionId.Equals(s, StringComparison.OrdinalIgnoreCase)) is { } cli)
            return cli.Agent.ToLowerInvariant();
        return m.ToFolder is { } f && !f.StartsWith(AgentIds.Prefix, StringComparison.OrdinalIgnoreCase) ? MailTargets.Resolve(f, live, out _) : null;
    }

    /// <summary>Starts a pass when one is due and none is running, and hands back the lines finished ones left. Never waits on the
    /// shared database.</summary>
    public IReadOnlyList<(bool Warn, string Line)> Tick(OrchestratorSettings settings, DateTime nowUtc)
    {
        if ((storeFor ?? (s => MeshMail.For(s)))(settings) is { } store && (pass is null || pass.IsCompleted)
            && nowUtc - last >= TimeSpan.FromSeconds(Math.Max(1, settings.MeshMailRelaySeconds)))
        {
            last = nowUtc;
            pass = Task.Run(() => Pass(store, nowUtc));
        }
        lock (gate)
        {
            var lines = pending.ToList();
            pending.Clear();
            return lines;
        }
    }

    /// <summary>Waits for a running pass (tests and shutdown).</summary>
    public void Wait() => pass?.Wait();

    /// <summary>One pass, run synchronously: relays first, then sends read receipts, so a message copied and read before a crash
    /// is marked delivered before it's marked read.</summary>
    public void Pass(MeshMail.IStore store, DateTime nowUtc)
    {
        try
        {
            if (!store.Ready())
            {
                if (!waiting) Add(true, WaitNotice);
                waiting = true;
                return;
            }
            waiting = false;
            var mailbox = box();
            IReadOnlyList<LiveCli>? clis = null;
            // Past the mail no CLI here can take yet (bughunt M.ORCH-T5465): it stays oldest, so a read of only Batch rows came back
            // as the same stuck messages every pass once Batch of them piled up, and newer mail was never relayed.
            foreach (var m in store.Undelivered(Batch + unplaced.Count))
            {
                var id = Mailbox.MeshIdOf(m.Id);
                var copy = mailbox.Find(id);
                var agent = copy?.To ?? Recipient(m, clis ??= (live ?? (() => MailTargets.Live(new ContextCycler(), new AccountDirs())))());
                if (agent is null)
                {
                    if (unplaced.Add(m.Id))
                        Add(true, $"mail: {id} from {m.FromMachine} is for {m.ToSession ?? m.ToFolder ?? "?"} here, which no running CLI is yet; kept until one is");
                    continue;
                }
                unplaced.Remove(m.Id);
                copy ??= mailbox.Send(agent, From(m), m.Body, nowUtc, m.Unit, id);
                if (store.MarkDelivered(m.Id, agent)) Add(false, $"mail: relayed {id} from {m.FromMachine} to {agent} ({m.Body.Length} characters)");
            }

            var read = mailbox.ReadSince(nowUtc - ReceiptWindow).Where(m => Mailbox.MeshId(m.Id) is not null).ToList();
            receipted.IntersectWith(read.Select(m => m.Id));
            foreach (var m in read.Where(m => !receipted.Contains(m.Id)))
            {
                store.MarkRead(Mailbox.MeshId(m.Id)!.Value);
                receipted.Add(m.Id);
            }
            refused = null;
        }
        catch (SqlException) { }
        // The hub is down or busy: as an unreachable database, the next pass tries again (M.ORCH-T5711).
        catch (MeshStoreException ex) when (ex.Reason is MeshStoreException.Unavailable or MeshStoreException.Busy) { }
        catch (MeshStoreException ex) when (ex.Reason == MeshStoreException.Refused)
        {
            if (refused != ex.Message) Add(true, $"mail: no mail from other machines is taken here: {ex.Message}");
            refused = ex.Message;
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Add(true, $"mail: cross-machine relay pass failed (tried again next pass): {ex.Message}");
        }
    }

    private void Add(bool warn, string line)
    {
        lock (gate) pending.Add((warn, line));
    }
}
