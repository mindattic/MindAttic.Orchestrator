using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Wpf.ViewModels;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3190: a sidebar row or node view model that left the tree is released, and the long-lived expansion
/// service it read keeps no handler pointing at it.</summary>
[TestFixture]
public sealed class SidebarRowReleaseTests
{
    private static int Handlers<T>(MeshNodeExpansion expansion, string eventName)
    {
        var field = typeof(MeshNodeExpansion).GetField(eventName, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        return (field?.GetValue(expansion) as Delegate)?.GetInvocationList().Length ?? 0;
    }

    // Not inlined: the locals must be dead once this returns, or the JIT keeps the rows reachable from the test's frame.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference[] BuildAndDrop(MeshNodeExpansion expansion)
    {
        var cli = new MeshSidebarCli(new WallSession { Key = "k", Gateway = "g", Person = "p", Id = "i", Title = "t", Login = "amy@x.com" }, null);
        var login = new MeshSidebarLogin("amy@x.com", null, [cli], Machine: "snowcrash", Expansion: expansion);
        var family = login.Families;
        var machine = new MeshSidebarMachine("snowcrash", "SnowCrash", null, null, [login], Expansion: expansion);
        _ = login.IsExpanded;
        login.IsExpanded = false;
        machine.IsExpanded = false;
        foreach (var f in family) _ = f.IsExpanded;
        login.RefreshExpanded();
        return [new WeakReference(machine), new WeakReference(login), new WeakReference(family[0]), new WeakReference(cli)];
    }

    [Test, Apartment(ApartmentState.STA)]
    public void Removed_rows_and_nodes_are_collected_while_the_expansion_lives()
    {
        var expansion = new MeshNodeExpansion(new MeshUiReplica(null));
        var weak = BuildAndDrop(expansion);
        for (var i = 0; i < 5 && weak.Any(w => w.IsAlive); i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Assert.That(weak.Select(w => w.IsAlive), Is.All.False, "the shared expansion must not keep a removed row reachable");
        GC.KeepAlive(expansion);
    }

    [Test, Apartment(ApartmentState.STA)]
    public void Rows_leave_no_subscription_on_the_expansion()
    {
        var expansion = new MeshNodeExpansion(new MeshUiReplica(null));
        BuildAndDrop(expansion);
        Assert.Multiple(() =>
        {
            Assert.That(Handlers<object>(expansion, nameof(MeshNodeExpansion.Changed)), Is.Zero);
            Assert.That(Handlers<object>(expansion, nameof(MeshNodeExpansion.FamilyChanged)), Is.Zero);
            Assert.That(Handlers<object>(expansion, nameof(MeshNodeExpansion.LoginOrderChanged)), Is.Zero);
        });
    }
}
