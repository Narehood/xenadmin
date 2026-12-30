using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using XenAdmin;
using XenAdmin.Core;
using XenAdmin.Model;
using XenAdmin.Network;
using XenAPI;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace XenCenterLib.Tests
{
    // Folder.AddObject indexes large folders. Every case runs the same operations on a
    // plain List<IXenObject> (the previous Contains/Remove implementation) and requires
    // identical members, order and return values after each step.
    [Collection("Action session ownership")]
    public sealed class FolderMembershipTests
    {
        [Fact]
        public void DuplicateAndEqualObjectsAreSuppressedAcrossTypesAndConnections()
        {
            using var first = new XenConnection();
            using var second = new XenConnection();
            var vms = CacheVms(first, 100);
            var membership = Fill(vms);

            foreach (var vm in vms)
                membership.Add(vm);
            // XenObject equality compares opaque_ref only: type and connection are ignored.
            membership.Add(new VM { opaque_ref = "vm-1" });
            membership.Add(new Host { opaque_ref = "vm-2" });
            membership.Add(CacheVms(second, 4)[3]);
            Assert.Equal(100, membership.Folder.XenObjectsCount);

            // References are compared ordinally.
            var upper = new VM { opaque_ref = "VM-1" };
            membership.Add(upper);
            Assert.Same(upper, membership.Folder.XenObjects.Last());
        }

        [Fact]
        public void ChangedMemberReferencesKeepListSemantics()
        {
            using var first = new XenConnection();
            using var second = new XenConnection();
            var vms = CacheVms(first, 102);
            var membership = Fill(vms.Take(100));

            // A member renamed to another object's reference now equals that object.
            vms[0].opaque_ref = vms[100].opaque_ref;
            membership.Add(vms[100]);
            Assert.Equal(100, membership.Folder.XenObjectsCount);

            // Its old reference is free: an object from another connection can join.
            vms[0].opaque_ref = "renamed";
            var otherVm0 = CacheVms(second, 1)[0];
            membership.Add(otherVm0);
            Assert.Same(otherVm0, membership.Folder.XenObjects.Last());

            // Removal and re-entry after the rename.
            membership.Remove(new VM { opaque_ref = "renamed" });
            membership.Add(vms[0]);
            Assert.Same(vms[0], membership.Folder.XenObjects.Last());

            // A member whose null reference is assigned later.
            var pending = new VM();
            membership.Add(pending);
            pending.opaque_ref = vms[101].opaque_ref;
            membership.Add(vms[101]);
            Assert.Equal(102, membership.Folder.XenObjectsCount);
        }

        [Fact]
        public void ReferenceChangesOnAnotherThreadAreSeenByTheNextAdd()
        {
            using var connection = new XenConnection();
            var vms = CacheVms(connection, 101);
            var membership = Fill(vms.Take(100));

            Task.Run(() => vms[3].opaque_ref = vms[100].opaque_ref).Wait();
            membership.Add(vms[100]);
            Assert.Equal(100, membership.Folder.XenObjectsCount);

            Task.Run(() => vms[3].opaque_ref = "vm-3").Wait();
            membership.Add(vms[100]);
            Assert.Equal(101, membership.Folder.XenObjectsCount);
        }

        [Fact]
        public void ReferenceChangedAfterTheIndexedProbeFallsBackToTheList()
        {
            using var first = new XenConnection();
            using var second = new XenConnection();
            var vms = CacheVms(first, 102);
            var membership = Fill(vms.Take(100));

            // Inside AddObject, after the index answered "absent", another thread renames a
            // member to the added object's reference. The list now finds it equal.
            SetHook(membership.Folder, "indexedProbeHook", () => Task.Run(() => vms[0].opaque_ref = vms[100].opaque_ref).Wait());
            membership.Add(vms[100]);
            SetHook(membership.Folder, "indexedProbeHook", null);
            Assert.Equal(100, membership.Folder.XenObjectsCount);

            // After the index answered "present", the matching member is renamed away.
            for (int i = 0; i < 20; i++)
                membership.Add(vms[i + 1]); // let the index rebuild after the rename
            var otherVm1 = CacheVms(second, 2)[1];
            SetHook(membership.Folder, "indexedProbeHook", () => Task.Run(() => vms[1].opaque_ref = "renamed").Wait());
            membership.Add(otherVm1);
            Assert.Same(otherVm1, membership.Folder.XenObjects.Last());

            SetHook(membership.Folder, "indexedProbeHook", null);
            membership.Add(vms[101]);
            membership.Add(new VM { opaque_ref = "renamed" });
            Assert.Equal(102, membership.Folder.XenObjectsCount);
        }

        [Fact]
        public void ReferenceChangedWhileTheIndexIsBuiltIsNotTrusted()
        {
            using var connection = new XenConnection();
            var vms = CacheVms(connection, 100);
            var membership = new Membership();
            IXenObject adding = null;
            bool renamed = false;
            // On the first build, rename an existing member to the reference being added.
            SetHook(membership.Folder, "indexBuiltHook", () =>
            {
                if (renamed)
                    return;
                renamed = true;
                Task.Run(() => vms[0].opaque_ref = adding.opaque_ref).Wait();
            });

            foreach (var vm in vms)
            {
                adding = vm;
                membership.Add(vm);
            }
            Assert.True(renamed);
            Assert.Equal(99, membership.Folder.XenObjectsCount);
        }

        private static void SetHook(Folder folder, string name, Action hook)
        {
            var field = typeof(Folder).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field);
            field.SetValue(folder, hook);
        }

        [Fact]
        public void RemovalUsesTheFirstMatchAndReaddAppends()
        {
            using var connection = new XenConnection();
            var vms = CacheVms(connection, 100);
            var membership = Fill(vms);

            membership.Remove(vms[50]);
            membership.Add(vms[50]);
            membership.Add(vms[0]);
            Assert.Same(vms[50], membership.Folder.XenObjects.Last());
            // An equal object of another type removes the member.
            membership.Remove(new Host { opaque_ref = "vm-7" });
            membership.Remove(new VM { opaque_ref = "missing" });
            membership.Add(vms[7]);

            // Shrink below and grow back above the indexing threshold.
            foreach (var vm in vms.Skip(10))
                membership.Remove(vm);
            foreach (var vm in Enumerable.Reverse(vms))
                membership.Add(vm);
            Assert.Equal(100, membership.Folder.XenObjectsCount);
        }

        [Fact]
        public void ChildFoldersKeepPathEqualityInBothDirections()
        {
            using var connection = new XenConnection();
            var membership = Fill(CacheVms(connection, 100));

            // VM.Equals accepts a folder with the same reference.
            membership.Add(new Folder(null, "ignored") { opaque_ref = "vm-2" });
            Assert.Equal(100, membership.Folder.XenObjectsCount);

            var child = new Folder(membership.Folder, "child") { Path = "/a", opaque_ref = "/a/child" };
            child.AddObject(new VM { opaque_ref = "inner" });
            membership.Add(child);
            // Folder.Equals only accepts folders, and compares paths rather than references.
            membership.Add(new VM { opaque_ref = "/a/child" });
            membership.Add(new Folder(null, "child") { Path = "/a", opaque_ref = "different" });
            Assert.Equal(102, membership.Folder.XenObjectsCount);
            Assert.Equal("inner", membership.Folder.RecursiveXenObjects[100].opaque_ref);

            child.Path = "/b";
            membership.Add(new Folder(null, "child") { Path = "/b" });
            membership.Add(new Folder(null, "child") { Path = "/a" });
            Assert.Equal(103, membership.Folder.XenObjectsCount);
            membership.Remove(new Folder(null, "child") { Path = "/b" });
            // The VM with the same reference now suppresses the moved folder.
            membership.Add(child);
            Assert.DoesNotContain(membership.Folder.XenObjects, o => ReferenceEquals(o, child));
        }

        [Fact]
        public void NullsNullReferencesAndCustomEqualityUseTheList()
        {
            using var connection = new XenConnection();
            var membership = Fill(CacheVms(connection, 100));

            membership.Add(null);
            membership.Add(null);
            membership.Add(new VM());
            membership.Add(new VM());
            membership.Add(new Host());
            Assert.Equal(102, membership.Folder.XenObjectsCount);
            membership.Remove(null);
            membership.Remove(new SR());
            membership.Add(new VM { opaque_ref = "late" });

            var named = new NameVm { opaque_ref = "n1", name_label = "same" };
            membership.Add(named);
            membership.Add(new VM { opaque_ref = "n2", name_label = "same" });
            membership.Remove(new VM { opaque_ref = "n3", name_label = "same" });
            membership.Add(new VM { opaque_ref = "n4", name_label = "other" });
            Assert.DoesNotContain(membership.Folder.XenObjects, o => ReferenceEquals(o, named));
        }

        [Fact]
        public void EventThreadUpdatesKeepMembershipWhileOtherThreadsRead()
        {
            // As in the client: cache batches are applied on the event thread, the folder
            // listener runs as queued callbacks there, and other threads take snapshots.
            using var ui = new EventThread();
            using var events = new FolderEvents(ui);
            using var connection = new XenConnection { Hostname = "synthetic.invalid" };
            events.Add(connection);
            ui.Drain();

            void Apply(IEnumerable<ObjectChange> changes)
            {
                var all = changes.ToArray();
                for (int i = 0; i < all.Length; i += 100)
                {
                    var batch = all.Skip(i).Take(100).ToArray();
                    InvokeHelper.Invoke(() => connection.Cache.UpdateFrom(connection, batch));
                }
            }

            var adds = Enumerable.Range(0, 1000).Select(i => Change("vm-" + i, "/Group/Leaf")).ToArray();
            Apply(adds.Take(100));
            ui.Drain();
            Folder root = null;
            InvokeHelper.Invoke(() => root = connection.Resolve(new XenRef<Folder>("/")));
            Assert.NotNull(root);

            // Readers walk Folder snapshots only. (Cache.Folders is not used here: AddFolder
            // writes the folder dictionary without its lock.)
            void Walk(Folder folder)
            {
                var members = folder.XenObjects;
                Assert.Equal(members.Length, members.Select(m => m.opaque_ref).Distinct().Count());
                _ = folder.XenObjectsCount;
                foreach (var child in members.OfType<Folder>())
                    Walk(child);
            }

            using var stop = new CancellationTokenSource();
            var readers = Enumerable.Range(0, 2).Select(reader => Task.Run(() =>
            {
                while (!stop.IsCancellationRequested)
                {
                    Walk(root);
                    _ = root.RecursiveXenObjects;
                }
            })).ToArray();

            Apply(adds.Skip(100));
            Apply(Enumerable.Range(0, 1000).Select(i => Change("vm-" + i, "/Group/Leaf", refresh: true)));
            Apply(Enumerable.Range(0, 200).Select(i => Change("vm-" + i, "/Other/Target")));
            Apply(Enumerable.Range(900, 100).Select(i => new ObjectChange(typeof(VM), "vm-" + i, null)));
            Apply(Enumerable.Range(0, 50).Select(i => Change("vm-" + i, "/Group/Leaf")));
            ui.Drain();
            stop.Cancel();
            Task.WaitAll(readers);
            ui.AssertNoFaults();

            var leaf = connection.Resolve(new XenRef<Folder>("/Group/Leaf"));
            var expected = Enumerable.Range(200, 700).Concat(Enumerable.Range(0, 50)).Select(i => "vm-" + i);
            Assert.Equal(expected, leaf.XenObjects.Select(o => o.opaque_ref));
            Assert.All(leaf.XenObjects, o => Assert.Same(o, connection.Resolve(new XenRef<VM>(o.opaque_ref))));
            var target = connection.Resolve(new XenRef<Folder>("/Other/Target"));
            Assert.Equal(Enumerable.Range(50, 150).Select(i => "vm-" + i), target.XenObjects.Select(o => o.opaque_ref));
        }

        [Fact]
        public void ListenerInitializesMovesRefreshesAndRebuildsAfterDisconnect()
        {
            using var connection = new XenConnection { Hostname = "synthetic.invalid" };
            using var events = new FolderEvents(new InlineEvents());
            var vms = CacheVms(connection, 100, "/Parent/Leaf");
            events.Add(connection); // Folders.InitFolders' existing-cache path.
            var leaf = connection.Resolve(new XenRef<Folder>("/Parent/Leaf"));
            Assert.Equal(100, leaf.XenObjectsCount);
            Assert.Equal(new[] { "/Parent/Leaf", "/Parent" }, Folders.GetAncestorFolders(vms[0]).Select(f => f.opaque_ref));

            connection.Cache.UpdateFrom(connection, new[] { Change("vm-100", "/Parent/Leaf") });
            Assert.Equal(101, leaf.XenObjectsCount);
            connection.Cache.UpdateFrom(connection, new[] { Change("vm-100", "/Parent/Leaf", refresh: true) });
            Assert.Equal(101, leaf.XenObjectsCount);
            var moved = connection.Resolve(new XenRef<VM>("vm-100"));
            connection.Cache.UpdateFrom(connection, new[] { Change("vm-100", "/Other/Target") });
            Assert.Equal(100, leaf.XenObjectsCount);
            Assert.Same(moved, Assert.Single(connection.Resolve(new XenRef<Folder>("/Other/Target")).XenObjects));
            connection.Cache.UpdateFrom(connection, new[] { new ObjectChange(typeof(VM), "vm-100", null) });
            Assert.Null(connection.Resolve(new XenRef<Folder>("/Other")));

            // Cache.Clear drops folders before VMs, so the detached leaf keeps its old
            // members (as before this change); the reconnect must build new folders.
            connection.EndConnect(clearCache: true);
            Assert.Empty(connection.Cache.VMs);
            Assert.Empty(connection.Cache.Folders);
            connection.Cache.UpdateFrom(connection, new[] { Change("vm-0", "/Parent/Leaf") });
            var reconnected = connection.Resolve(new XenRef<VM>("vm-0"));
            var newLeaf = connection.Resolve(new XenRef<Folder>("/Parent/Leaf"));
            Assert.NotSame(vms[0], reconnected);
            Assert.NotSame(leaf, newLeaf);
            Assert.Same(reconnected, Assert.Single(newLeaf.XenObjects));
            events.Remove(connection);
            connection.Cache.UpdateFrom(connection, new[] { Change("detached", "/Parent/Leaf") });
            Assert.Single(newLeaf.XenObjects);
        }

        private static ObjectChange Change(string id, string path, bool refresh = false)
        {
            var otherConfig = new Dictionary<string, string> { [Folders.FOLDER] = path };
            if (refresh)
                otherConfig["refresh"] = "yes";
            return new ObjectChange(typeof(VM), id, new VM { name_label = id, other_config = otherConfig });
        }

        private static VM[] CacheVms(XenConnection connection, int count, string path = "/Leaf")
        {
            connection.Cache.UpdateFrom(connection, Enumerable.Range(0, count).Select(i => Change("vm-" + i, path)).ToArray());
            return Enumerable.Range(0, count).Select(i => connection.Resolve(new XenRef<VM>("vm-" + i))).ToArray();
        }

        private static Membership Fill(IEnumerable<IXenObject> members)
        {
            var membership = new Membership();
            foreach (var member in members)
                membership.Add(member);
            return membership;
        }

        private sealed class Membership
        {
            public readonly Folder Folder = new(null, "test");
            private readonly List<IXenObject> expected = new();

            public void Add(IXenObject member)
            {
                Folder.AddObject(member);
                if (!expected.Contains(member))
                    expected.Add(member);
                AssertSameMembers();
            }

            public void Remove(IXenObject member)
            {
                Assert.Equal(expected.Remove(member), Folder.RemoveObject(member));
                AssertSameMembers();
            }

            private void AssertSameMembers()
            {
                var actual = Folder.XenObjects;
                Assert.Equal(expected.Count, actual.Length);
                for (int i = 0; i < actual.Length; i++)
                    Assert.Same(expected[i], actual[i]);
            }
        }

        private sealed class NameVm : VM
        {
            public override bool Equals(object other) => other is VM vm && vm.name_label == name_label;
            public override int GetHashCode() => 0;
        }

        // Folders is a process-wide listener without a public shutdown method.
        // Restore its private registration so other connection tests stay isolated.
        private sealed class FolderEvents : IDisposable
        {
            private readonly ISynchronizeInvoke previous = InvokeHelper.Synchronizer;
            private readonly List<XenConnection> connections = new();
            private readonly FieldInfo callback = typeof(Folders).GetField("CollectionChangedWithInvoke", BindingFlags.Static | BindingFlags.NonPublic);
            private readonly object previousCallback;

            public FolderEvents(ISynchronizeInvoke synchronizer)
            {
                Assert.Empty(ConnectionsManager.XenConnectionsCopy);
                previousCallback = callback.GetValue(null);
                InvokeHelper.Initialize(synchronizer);
                Folders.InitFolders();
            }

            public void Add(XenConnection connection)
            {
                connections.Add(connection);
                lock (ConnectionsManager.ConnectionsLock)
                    ConnectionsManager.XenConnections.Add(connection);
            }

            public void Remove(XenConnection connection)
            {
                lock (ConnectionsManager.ConnectionsLock)
                    ConnectionsManager.XenConnections.Remove(connection);
                connections.Remove(connection);
            }

            public void Dispose()
            {
                foreach (var connection in connections.ToArray())
                    Remove(connection);
                var method = typeof(Folders).GetMethod("XenConnections_CollectionChanged", BindingFlags.Static | BindingFlags.NonPublic);
                ConnectionsManager.XenConnections.CollectionChanged -=
                    (CollectionChangeEventHandler)Delegate.CreateDelegate(typeof(CollectionChangeEventHandler), method);
                callback.SetValue(null, previousCallback);
                InvokeHelper.Synchronizer = previous;
            }
        }

        private sealed class InlineEvents : ISynchronizeInvoke
        {
            public bool InvokeRequired => false;
            public IAsyncResult BeginInvoke(Delegate method, object[] args) { method.DynamicInvoke(args); return Task.CompletedTask; }
            public object EndInvoke(IAsyncResult result) => null;
            public object Invoke(Delegate method, object[] args) => method.DynamicInvoke(args);
        }

        // A single event thread that runs queued callbacks in order, like the UI thread.
        private sealed class EventThread : ISynchronizeInvoke, IDisposable
        {
            private readonly BlockingCollection<Action> queue = new();
            private readonly ConcurrentQueue<Exception> faults = new();
            private readonly Thread thread;

            public EventThread()
            {
                thread = new Thread(() =>
                {
                    foreach (var callback in queue.GetConsumingEnumerable())
                        callback();
                }) { IsBackground = true, Name = "Folder test event thread" };
                thread.Start();
            }

            public bool InvokeRequired => Thread.CurrentThread != thread;

            public IAsyncResult BeginInvoke(Delegate method, object[] args)
            {
                var done = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
                queue.Add(() =>
                {
                    try
                    {
                        done.SetResult(method.DynamicInvoke(args));
                    }
                    catch (Exception e)
                    {
                        faults.Enqueue(e);
                        done.SetException(e);
                    }
                });
                return done.Task;
            }

            public object EndInvoke(IAsyncResult result) => ((Task<object>)result).GetAwaiter().GetResult();

            public object Invoke(Delegate method, object[] args) => EndInvoke(BeginInvoke(method, args));

            // Callbacks run in order, so this returns after everything queued before it.
            public void Drain() => Invoke(new Action(() => { }), Array.Empty<object>());

            public void AssertNoFaults() => Assert.Empty(faults);

            public void Dispose()
            {
                queue.CompleteAdding();
                thread.Join();
                queue.Dispose();
            }
        }
    }
}
