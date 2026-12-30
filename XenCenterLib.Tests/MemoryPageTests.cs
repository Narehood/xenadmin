using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using XenAdmin;
using XenAdmin.Controls.Ballooning;
using XenAdmin.Core;
using XenAdmin.Network;
using XenAdmin.TabPages;
using XenAPI;
using Xunit;
using UiProgram = XenAdmin.Program;

namespace XenCenterLib.Tests;

[CollectionDefinition("WinForms memory page", DisableParallelization = true)]
public sealed class MemoryPageCollection { }

// Runs the production Memory tab page and host-row subscription code (see MemoryPageSurface.cs)
// against cache updates delivered through XenConnection's own update path.
[Collection("WinForms memory page")]
public sealed class MemoryPageTests : IDisposable
{
    private readonly ISynchronizeInvoke previousSynchronizer = InvokeHelper.Synchronizer;
    private readonly BallooningPage page = new();
    private readonly PoolFixture fixture = new("a");

    public MemoryPageTests()
    {
        InvokeHelper.Initialize(new QueuedUiThread());
        UiProgram.MainWindow = new object();
        page.XenObject = fixture.Pool;
        UiProgram.Drain();
    }

    public void Dispose()
    {
        page.Dispose();
        UiProgram.Drain();
        UiProgram.Discard();
        fixture.Dispose();
        InvokeHelper.Synchronizer = previousSynchronizer;
        UiProgram.MainWindow = null;
    }

    [Theory]
    [InlineData("power_state")]
    [InlineData("resident_on")]
    [InlineData("affinity")]
    [InlineData("VBDs")]
    [InlineData("name_label")]
    [InlineData("other_config")]
    [InlineData("memory_dynamic_max")]
    public void PoolVmBatchRebuildsHostRowsOnceWithoutReselecting(string property)
    {
        int generation = page.SelectionGeneration;
        int rebuilds = page.RebuildCount;
        fixture.Deliver(fixture.VMs.Select(vm => fixture.Changed(vm, copy =>
        {
            switch (property)
            {
                case "power_state": copy.power_state = vm_power_state.Paused; break;
                case "resident_on": copy.resident_on = new XenRef<Host>(fixture.HostRef(1)); break;
                case "affinity": copy.affinity = new XenRef<Host>(fixture.HostRef(1)); break;
                case "VBDs": copy.VBDs = new List<XenRef<VBD>> { new("missing-disk") }; break;
                case "name_label": copy.name_label = "Renamed " + copy.name_label; break;
                case "other_config": copy.other_config = new Dictionary<string, string> { ["note"] = "changed" }; break;
                case "memory_dynamic_max": copy.memory_dynamic_max -= 1L << 20; break;
            }
        })).ToArray());

        Assert.Equal(rebuilds, page.RebuildCount); // Nothing happens until the batch has been applied.
        UiProgram.Drain();

        Assert.Equal(rebuilds + 1, page.RebuildCount);
        Assert.Equal(generation, page.SelectionGeneration);
        AssertRowsMatchLiveHosts();
        AssertSubscribedOnce();
    }

    [Fact]
    public void PoolVmAdditionsAndRemovalsInOneBatchRebuildOnce()
    {
        var removed = fixture.VMs[0];
        int generation = page.SelectionGeneration;
        int rebuilds = page.RebuildCount;
        var host = fixture.Host(1);
        var added = Enumerable.Range(0, 50).Select(i => "new-vm-" + i).ToList();
        var changes = new List<ObjectChange> { new(typeof(VM), removed.opaque_ref, null) };
        foreach (var vmRef in added)
        {
            changes.Add(new(typeof(VM_metrics), vmRef + "-metrics", new VM_metrics { memory_actual = 1L << 30 }));
            changes.Add(new(typeof(VM), vmRef, fixture.NewVm(vmRef, 1)));
        }
        changes.Add(fixture.Changed(host, copy => copy.resident_VMs = copy.resident_VMs.Concat(added.Select(r => new XenRef<VM>(r))).ToList()));
        changes.Add(fixture.Changed(fixture.Host(0), copy => copy.resident_VMs = copy.resident_VMs.Where(r => r.opaque_ref != removed.opaque_ref).ToList()));
        fixture.Deliver(changes.ToArray());
        UiProgram.Drain();

        Assert.Equal(rebuilds + 1, page.RebuildCount);
        Assert.Equal(generation, page.SelectionGeneration);
        Assert.Empty(Handlers(removed));
        Assert.Superset(added.ToHashSet(), RowFor(host).WatchedVMs.Select(vm => vm.opaque_ref).ToHashSet());
        AssertRowsMatchLiveHosts();
        AssertSubscribedOnce();
    }

    [Fact]
    public void MigratedVmIsWatchedOnlyByItsNewHostRow()
    {
        var vm = fixture.VMs.First(v => v.resident_on.opaque_ref == fixture.HostRef(0));
        var source = fixture.Host(0);
        var target = fixture.Host(1);
        var oldRows = page.Rows.OfType<HostMemoryRow>().ToArray();

        fixture.Deliver(
            fixture.Changed(vm, copy => { copy.resident_on = new XenRef<Host>(target.opaque_ref); copy.affinity = copy.resident_on; }),
            fixture.Changed(source, copy => copy.resident_VMs = copy.resident_VMs.Where(r => r.opaque_ref != vm.opaque_ref).ToList()),
            fixture.Changed(target, copy => copy.resident_VMs = copy.resident_VMs.Append(new XenRef<VM>(vm.opaque_ref)).ToList()));
        UiProgram.Drain();

        Assert.Contains(vm, RowFor(target).WatchedVMs);
        Assert.DoesNotContain(vm, RowFor(source).WatchedVMs);
        Assert.All(oldRows, row => Assert.True(row.IsDisposed));
        Assert.All(oldRows, row => Assert.Empty(row.MemoryControls.WatchedVMs));
        Assert.Single(Handlers(vm), d => d.Target is HostMemoryControls);
        AssertSubscribedOnce();
    }

    [Fact]
    public void HostAdditionAndRemovalKeepRowsAndHandlersCurrent()
    {
        var removed = fixture.Host(1);
        var removedRowControls = RowFor(removed);
        var evacuated = fixture.VMs.Where(v => v.resident_on.opaque_ref == removed.opaque_ref).ToArray();
        var changes = new List<ObjectChange>();
        foreach (var vm in evacuated)
            changes.Add(fixture.Changed(vm, copy => { copy.power_state = vm_power_state.Halted; copy.resident_on = new XenRef<Host>(Helper.NullOpaqueRef); }));
        changes.Add(new(typeof(Host), removed.opaque_ref, null));
        changes.Add(new(typeof(Host_metrics), "added-host-metrics", new Host_metrics { live = true, memory_total = 64L << 30 }));
        changes.Add(new(typeof(Host), "added-host", fixture.NewHost("Added host", "added-host-metrics")));
        fixture.Deliver(changes.ToArray());
        UiProgram.Drain();

        Assert.DoesNotContain(removed, page.DisplayedHosts);
        Assert.Contains(page.DisplayedHosts, h => h.opaque_ref == "added-host");
        Assert.Empty(Handlers(removed));
        Assert.Empty(removedRowControls.WatchedVMs);
        AssertRowsMatchLiveHosts();
        AssertSubscribedOnce();
    }

    [Fact]
    public void HiddenPageDropsQueuedWorkAndDetachesEverythingUntilShownAgain()
    {
        fixture.Deliver(fixture.Changed(fixture.VMs[0], copy => copy.power_state = vm_power_state.Halted));
        page.XenObject = fixture.Pool; // queues another initial rebuild
        int rebuilds = page.RebuildCount;

        page.PageHidden();
        UiProgram.Drain();
        fixture.Deliver(fixture.Changed(fixture.VMs[1], copy => copy.power_state = vm_power_state.Halted),
            new ObjectChange(typeof(VM), "late-vm", fixture.NewVm("late-vm", 0)));
        UiProgram.Drain();

        Assert.Equal(rebuilds, page.RebuildCount);
        Assert.Equal(0, fixture.PageHandlerCount(page));

        page.XenObject = fixture.Pool;
        UiProgram.Drain();
        Assert.Equal(rebuilds + 1, page.RebuildCount);
        AssertRowsMatchLiveHosts();
        AssertSubscribedOnce();
    }

    [Fact]
    public void ConnectionLossWhileDirtyLeavesNoRowsOrHandlersOnTheDroppedRecords()
    {
        var oldObjects = fixture.AllObjects().ToArray();
        fixture.Deliver(fixture.Changed(fixture.VMs[0], copy => copy.power_state = vm_power_state.Halted));
        // The batch's XenObjectsUpdated is still queued when the connection drops.
        fixture.Connection.EndConnect(clearCache: true);
        UiProgram.Drain();

        Assert.Empty(page.DisplayedHosts);
        Assert.Empty(page.Rows);
        Assert.All(oldObjects, o => Assert.Empty(PageHandlers(o)));

        fixture.Populate();
        page.XenObject = fixture.Pool;
        UiProgram.Drain();
        Assert.All(oldObjects, o => Assert.Empty(PageHandlers(o)));
        AssertRowsMatchLiveHosts();
        AssertSubscribedOnce();
    }

    [Fact]
    public void TwentyPoolSwitchAndDisconnectCyclesKeepHandlerCountsFlat()
    {
        using var other = new PoolFixture("b");
        int expected = fixture.PageHandlerCount(page);
        var firstGeneration = fixture.AllObjects().ToArray();

        for (int cycle = 0; cycle < 20; cycle++)
        {
            page.XenObject = other.Pool;
            UiProgram.Drain();
            other.Deliver(other.VMs.Select(vm => other.Changed(vm, copy => copy.power_state = cycle % 2 == 0 ? vm_power_state.Halted : vm_power_state.Running)).ToArray());
            UiProgram.Drain();
            Assert.Equal(0, fixture.PageHandlerCount(page));

            page.XenObject = fixture.Pool;
            UiProgram.Drain();
            fixture.Deliver(fixture.VMs.Select(vm => fixture.Changed(vm, copy => copy.name_label = "Cycle " + cycle)).ToArray());
            UiProgram.Drain();
            Assert.Equal(0, other.PageHandlerCount(page));
            Assert.Equal(expected, fixture.PageHandlerCount(page));

            fixture.Connection.EndConnect(clearCache: true);
            UiProgram.Drain();
            fixture.Populate();
            page.XenObject = fixture.Pool;
            UiProgram.Drain();
        }

        Assert.Equal(expected, fixture.PageHandlerCount(page));
        Assert.Equal(0, other.PageHandlerCount(page));
        Assert.All(firstGeneration, o => Assert.Empty(PageHandlers(o)));
        AssertRowsMatchLiveHosts();
        AssertSubscribedOnce();
    }

    [Fact]
    public void LateCallbacksFromThePreviousConnectionAreIgnored()
    {
        using var other = new PoolFixture("b");
        // Queued, not yet delivered to the UI thread, when the selection changes.
        fixture.Deliver(new ObjectChange(typeof(VM), "late-vm", fixture.NewVm("late-vm", 0)),
            new ObjectChange(typeof(Host), fixture.HostRef(1), null));
        page.XenObject = other.Pool;
        int generation = page.SelectionGeneration;
        UiProgram.Drain();

        Assert.Equal(generation, page.SelectionGeneration);
        Assert.Equal(other.Connection.Cache.Hosts.OrderBy(h => h), page.DisplayedHosts);
        Assert.Equal(0, fixture.PageHandlerCount(page));
        Assert.All(other.Hosts, h => Assert.Single(Handlers(h), d => ReferenceEquals(d.Target, page)));
    }

    [Fact]
    public void HostAndVmSelectionsStillRefreshTheirMembership()
    {
        var host = fixture.Host(0);
        page.XenObject = host;
        UiProgram.Drain();
        var resident = fixture.VMs.Where(v => v.resident_on.opaque_ref == host.opaque_ref).OrderBy(v => v).ToArray();
        Assert.Equal(resident, page.DisplayedVMs.OrderBy(v => v));

        var moved = resident[0];
        fixture.Deliver(fixture.Changed(moved, copy => { copy.resident_on = new XenRef<Host>(fixture.HostRef(1)); copy.affinity = copy.resident_on; }));
        UiProgram.Drain();
        Assert.DoesNotContain(moved, page.DisplayedVMs);

        page.XenObject = moved;
        UiProgram.Drain();
        Assert.Equal(new[] { moved }, page.DisplayedVMs);
        int rebuilds = page.RebuildCount;
        fixture.Deliver(fixture.Changed(moved, copy => copy.memory_dynamic_min += 1L << 20));
        UiProgram.Drain();
        Assert.Equal(rebuilds + 1, page.RebuildCount);
    }

    [Fact]
    public void HostSelectionRebuildDetachesTheRowsItReplaces()
    {
        var host = fixture.Host(0);
        page.XenObject = host;
        UiProgram.Drain();
        var oldRows = page.Rows;
        var vm = page.DisplayedVMs[0];

        fixture.Deliver(fixture.Changed(vm, copy => copy.memory_dynamic_min += 1L << 20));
        UiProgram.Drain();

        Assert.All(oldRows, row => Assert.True(row.IsDisposed));
        Assert.All(oldRows.OfType<VMMemoryRow>(), row => Assert.Equal(1, row.Unregistrations));
        Assert.All(oldRows.OfType<HostMemoryRow>(), row => Assert.Empty(row.MemoryControls.WatchedVMs));
        Assert.Single(Handlers(vm), d => d.Target is HostMemoryControls);
        Assert.All(page.Rows, row => Assert.False(row.IsDisposed));
    }

    [Fact]
    public void DisposeDetachesThePageAndItsRows()
    {
        fixture.Deliver(fixture.Changed(fixture.VMs[0], copy => copy.power_state = vm_power_state.Halted));
        page.Dispose();
        UiProgram.Drain();

        Assert.Equal(0, fixture.PageHandlerCount(page));
    }

    [Fact]
    public void SelectedVmGuestMetricsReplacementDetachesThePreviousRecord()
    {
        var vm = fixture.VMs[0];
        fixture.Deliver(new ObjectChange(typeof(VM_guest_metrics), "guest-old", new VM_guest_metrics { other = new() }),
            new ObjectChange(typeof(VM_guest_metrics), "guest-new", new VM_guest_metrics { other = new() }),
            fixture.Changed(vm, copy => copy.guest_metrics = new XenRef<VM_guest_metrics>("guest-old")));
        page.XenObject = vm;
        UiProgram.Drain();
        var oldMetrics = fixture.Connection.Resolve(vm.guest_metrics);
        Assert.Single(Handlers(oldMetrics));

        fixture.Deliver(fixture.Changed(vm, copy => copy.guest_metrics = new XenRef<VM_guest_metrics>("guest-new")));
        UiProgram.Drain();
        var newMetrics = fixture.Connection.Resolve(vm.guest_metrics);
        Assert.Empty(Handlers(oldMetrics));
        Assert.Single(Handlers(newMetrics));

        page.PageHidden();
        Assert.Empty(Handlers(newMetrics));
    }

    private HostMemoryControls RowFor(Host host) =>
        page.Rows.OfType<HostMemoryRow>().Select(r => r.MemoryControls).Single(c => ReferenceEquals(c.Host, host));

    private void AssertRowsMatchLiveHosts()
    {
        var live = fixture.Connection.Cache.Hosts.OrderBy(h => h).ToArray();
        Assert.Equal(live, page.DisplayedHosts);
        Assert.Equal(live, page.Rows.OfType<HostMemoryRow>().Select(r => r.MemoryControls.Host).ToArray());
        Assert.All(page.Rows, row => Assert.False(row.IsDisposed));
    }

    // Every current record is watched exactly once by the page, and each resident VM and its
    // metrics exactly once by its host's row.
    private void AssertSubscribedOnce()
    {
        foreach (var host in fixture.Hosts)
        {
            Assert.Single(Handlers(host), d => ReferenceEquals(d.Target, page));
            Assert.Single(Handlers(host), d => d.Target is HostMemoryControls);
            var row = RowFor(host);
            Assert.Equal(fixture.Connection.ResolveAll(host.resident_VMs).OrderBy(v => v), row.WatchedVMs.OrderBy(v => v));
        }
        foreach (var vm in fixture.VMs)
        {
            Assert.Single(Handlers(vm), d => ReferenceEquals(d.Target, page));
            bool resident = fixture.Hosts.Any(h => h.resident_VMs.Any(r => r.opaque_ref == vm.opaque_ref));
            Assert.Equal(resident ? 1 : 0, Handlers(vm).Count(d => d.Target is HostMemoryControls));
            var metrics = fixture.Connection.Resolve(vm.metrics);
            if (metrics != null)
                Assert.Equal(resident ? 1 : 0, Handlers(metrics).Count(d => d.Target is HostMemoryControls));
        }
    }

    private static Delegate[] Handlers(IXenObject value)
    {
        for (var type = value.GetType(); type != null; type = type.BaseType)
        {
            var field = type.GetField("PropertyChanged", BindingFlags.Instance | BindingFlags.NonPublic);
            if (field != null)
                return ((Delegate)field.GetValue(value))?.GetInvocationList() ?? Array.Empty<Delegate>();
        }
        throw new InvalidOperationException("PropertyChanged backing field not found on " + value.GetType());
    }

    private Delegate[] PageHandlers(IXenObject value) =>
        Handlers(value).Where(d => ReferenceEquals(d.Target, page) || d.Target is HostMemoryControls).ToArray();

    // Like the WinForms message loop: work posted with BeginInvoke runs later, in order.
    private sealed class QueuedUiThread : ISynchronizeInvoke
    {
        public bool InvokeRequired => false;
        public IAsyncResult BeginInvoke(Delegate method, object[] args)
        {
            UiProgram.BeginInvoke(null, () => method.DynamicInvoke(args));
            return System.Threading.Tasks.Task.CompletedTask;
        }
        public object EndInvoke(IAsyncResult result) => null;
        public object Invoke(Delegate method, object[] args) => method.DynamicInvoke(args);
    }

    // A pool with two live hosts and five running VMs, updated through XenConnection's event queue
    // and cache updater, which applies a batch and then posts XenObjectsUpdated.
    private sealed class PoolFixture : IDisposable
    {
        private readonly string prefix;
        private readonly object queue;
        private readonly MethodInfo enqueue;
        private readonly Action applyQueuedChanges;

        public PoolFixture(string prefix)
        {
            this.prefix = prefix;
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            queue = typeof(XenConnection).GetField("eventQueue", flags)?.GetValue(Connection)
                ?? throw new InvalidOperationException("XenConnection.eventQueue not found");
            enqueue = queue.GetType().GetMethod("Enqueue") ?? throw new InvalidOperationException("Enqueue not found");
            applyQueuedChanges = (Action)Delegate.CreateDelegate(typeof(Action), Connection,
                typeof(XenConnection).GetMethod("cacheUpdater_", flags) ?? throw new InvalidOperationException("XenConnection.cacheUpdater_ not found"));
            Populate();
        }

        public XenConnection Connection { get; } = new();
        public Pool Pool => Connection.Cache.Pools.Single();
        public Host[] Hosts => Connection.Cache.Hosts;
        public VM[] VMs => Connection.Cache.VMs.Where(vm => vm.IsRealVm()).ToArray();
        public string HostRef(int i) => $"{prefix}-host-{i}";
        public Host Host(int i) => Connection.Resolve(new XenRef<Host>(HostRef(i)));

        public void Populate()
        {
            var changes = new List<ObjectChange> { new(typeof(Pool), prefix + "-pool", new Pool { name_label = prefix, master = new XenRef<Host>(HostRef(0)), other_config = new() }) };
            for (int h = 0; h < 2; h++)
            {
                changes.Add(new(typeof(Host_metrics), HostRef(h) + "-metrics", new Host_metrics { live = true, memory_total = 64L << 30 }));
                var host = NewHost("Host " + h, HostRef(h) + "-metrics");
                host.resident_VMs = Enumerable.Range(0, 5).Where(v => v % 2 == h).Select(v => new XenRef<VM>(VmRef(v))).ToList();
                changes.Add(new(typeof(Host), HostRef(h), host));
            }
            for (int v = 0; v < 5; v++)
            {
                changes.Add(new(typeof(VM_metrics), VmRef(v) + "-metrics", new VM_metrics { memory_actual = 1L << 30 }));
                changes.Add(new(typeof(VM), VmRef(v), NewVm(VmRef(v), v % 2)));
            }
            Connection.Cache.UpdateFrom(Connection, changes);
        }

        private string VmRef(int v) => $"{prefix}-vm-{v}";

        public Host NewHost(string name, string metricsRef) => new()
        {
            name_label = name, metrics = new XenRef<Host_metrics>(metricsRef), resident_VMs = new(),
            software_version = new(), license_params = new(), other_config = new(), PBDs = new(), PIFs = new()
        };

        public VM NewVm(string vmRef, int host) => new()
        {
            uuid = vmRef, name_label = "Guest " + vmRef, power_state = vm_power_state.Running,
            resident_on = new XenRef<Host>(HostRef(host)), affinity = new XenRef<Host>(HostRef(host)),
            metrics = new XenRef<VM_metrics>(vmRef + "-metrics"), guest_metrics = new XenRef<VM_guest_metrics>(Helper.NullOpaqueRef),
            memory_static_min = 1L << 30, memory_static_max = 2L << 30, memory_dynamic_min = 1L << 30, memory_dynamic_max = 2L << 30,
            VBDs = new(), VIFs = new(), other_config = new(), platform = new()
        };

        public ObjectChange Changed<T>(T value, Action<T> change) where T : XenObject<T>
        {
            var copy = (T)value.Clone();
            change(copy);
            return new ObjectChange(typeof(T), value.opaque_ref, copy);
        }

        /// <summary>Applies one batch the way the event poller does; UI work stays queued.</summary>
        public void Deliver(params ObjectChange[] changes)
        {
            foreach (var change in changes)
                enqueue.Invoke(queue, new object[] { change });
            applyQueuedChanges();
        }

        public IEnumerable<IXenObject> AllObjects() =>
            Connection.Cache.Hosts.Cast<IXenObject>()
                .Concat(Connection.Cache.VMs)
                .Concat(Connection.Cache.VMs.Select(vm => Connection.Resolve(vm.metrics)).Where(m => m != null))
                .Concat(Connection.Cache.VMs.Select(vm => Connection.Resolve(vm.guest_metrics)).Where(m => m != null));

        public int PageHandlerCount(BallooningPage page) =>
            AllObjects().Sum(o => Handlers(o).Count(d => ReferenceEquals(d.Target, page) || d.Target is HostMemoryControls));

        public void Dispose() => Connection.Dispose();
    }
}
