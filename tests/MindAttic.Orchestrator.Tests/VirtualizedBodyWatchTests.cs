using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using MindAttic.Orchestrator.Wpf;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The virtualized body lets go of nested sources that left the page (M.ORCH-T3195).</summary>
[TestFixture]
public sealed class VirtualizedBodyWatchTests
{
    private sealed class GroupVm : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Raise() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Shown"));
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static (WeakReference Group, WeakReference Tiles) Watch(HashSet<INotifyCollectionChanged> watched, NotifyCollectionChangedEventHandler handler)
    {
        var group = new GroupVm();
        var tiles = new ObservableCollection<int>();
        VirtualizedBody.Retarget(watched, [new VirtualizedBody.GroupWatch(group), tiles], handler);
        return (new WeakReference(group), new WeakReference(tiles));
    }

    [Test]
    public void A_group_and_tile_list_that_left_the_page_are_released()
    {
        var watched = new HashSet<INotifyCollectionChanged>();
        var rebuilds = 0;
        NotifyCollectionChangedEventHandler handler = (_, _) => rebuilds++;
        var (group, tiles) = Watch(watched, handler);
        Assert.That(watched, Has.Count.EqualTo(2));

        VirtualizedBody.Retarget(watched, [], handler);
        Assert.That(watched, Is.Empty);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.That(group.IsAlive, Is.False, "the group view model is no longer held by the body");
        Assert.That(tiles.IsAlive, Is.False, "the tile list is no longer held by the body");
    }

    [Test]
    public void A_group_still_on_the_page_keeps_rebuilding_once_and_a_dropped_one_stops()
    {
        var watched = new HashSet<INotifyCollectionChanged>();
        var rebuilds = 0;
        NotifyCollectionChangedEventHandler handler = (_, _) => rebuilds++;
        var group = new GroupVm();
        VirtualizedBody.Retarget(watched, [new VirtualizedBody.GroupWatch(group)], handler);
        VirtualizedBody.Retarget(watched, [new VirtualizedBody.GroupWatch(group)], handler);
        group.Raise();
        Assert.That(rebuilds, Is.EqualTo(1));

        VirtualizedBody.Retarget(watched, [], handler);
        group.Raise();
        Assert.That(rebuilds, Is.EqualTo(1));
    }
}
