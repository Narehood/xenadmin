using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using XcpNgCenter.Shell.Tests;
using XenAdmin;
using XenAdmin.Actions;
using XenAdmin.Core;
using XenAdmin.Model;
using XenAdmin.Network;
using XenAPI;
using Xunit;

namespace XenCenterLib.Tests
{
    // The registry is shared across all connections, including the synthetic ones used here.
    [Collection("Action session ownership")]
    public sealed class FolderMoveTests : IDisposable
    {
        private readonly JsonRpcTransportTests.RpcServer server = new();
        private readonly List<XenConnection> connections = new();
        private readonly XenConnection connection;
        private readonly Pool pool;
        private readonly Folder source;
        private readonly Folder target;
        private int before, after;

        public FolderMoveTests()
        {
            connection = AddConnection();
            pool = connection.Cache.Pools.Single();
            source = AddFolder(connection, "/Source");
            target = AddFolder(connection, "/Target");
            connection.BeforeMajorChange += (_, _) => before++;
            connection.AfterMajorChange += (_, _) => after++;
            server.ResultForRequest = ApplyChange;
        }

        [Fact]
        public void BatchMovesInOrderAndUpdatesEmptyFoldersAfterTheLastChild()
        {
            pool.other_config = new Dictionary<string, string> { [Folders.EMPTY_FOLDERS] = "/Keep;/Target" };
            var first = Guest("first");
            var last = Guest("last");

            new MoveToFolderAction(new List<IXenObject> { last, first }, target).RunSync(connection.Session);

            Assert.Equal(new[]
            {
                "VM.remove_from_other_config last folder",
                "VM.add_to_other_config last folder /Target",
                "VM.remove_from_other_config first folder",
                "VM.add_to_other_config first folder /Target",
                "pool.remove_from_other_config synthetic-pool EMPTY_FOLDERS",
                "pool.add_to_other_config synthetic-pool EMPTY_FOLDERS /Keep;/Target;/Source",
                "pool.remove_from_other_config synthetic-pool EMPTY_FOLDERS",
                "pool.add_to_other_config synthetic-pool EMPTY_FOLDERS /Keep;/Source"
            }, Requests());
            Assert.Empty(source.XenObjects);
            Assert.Equal(new IXenObject[] { last, first }, target.XenObjects);
            Assert.Equal("/Keep;/Source", pool.other_config[Folders.EMPTY_FOLDERS]);
            Assert.Equal((1, 1), (before, after));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void MoveCountsDistinctRefsAcrossPoolsAndStopsAtTwo(bool anotherChild)
        {
            var guest = Guest("vm");
            var peer = AddFolder(AddConnection(), source.opaque_ref);
            peer.AddObject(new VM { opaque_ref = "vm" });
            int reads = 0;
            if (anotherChild)
            {
                peer.AddObject(new VM { opaque_ref = "VM" });
                var tail = new ObservedVm { opaque_ref = "tail" };
                peer.AddObject(tail);
                tail.OnRead = () => reads++;
            }

            Folders.Move(connection.Session, guest, target);

            Assert.Equal(0, reads);
            Assert.Equal(anotherChild ? 2 : 4, server.Requests.Count);
            if (!anotherChild)
                Assert.Equal("/Source", pool.other_config[Folders.EMPTY_FOLDERS]);
        }

        [Fact]
        public void MoveUsesOneDestinationSnapshotAndRefreshesItOnTheNextCall()
        {
            var guest = Guest("vm");
            Guest("staying");
            var earlier = new ObservedVm { opaque_ref = "earlier" };
            var sameRef = new VM { opaque_ref = "vm" };
            target.AddObject(earlier);
            target.AddObject(sameRef);
            // Simulate a cache removal while checking the first child. The last match must not be skipped.
            earlier.OnRead = () => target.RemoveObject(new VM { opaque_ref = "earlier" });

            Folders.Move(connection.Session, guest, target);
            Assert.Empty(server.Requests);
            Assert.Same(sameRef, Assert.Single(target.XenObjects));

            target.RemoveObject(sameRef);
            Folders.Move(connection.Session, guest, target);
            Assert.Same(guest, Assert.Single(target.XenObjects));
            Assert.Equal(2, server.Requests.Count);
        }

        [Fact]
        public void MissingSourceChildDoesNotCreateAnEmptyFolder()
        {
            var guest = Guest("stale");
            source.RemoveObject(guest);

            Folders.Move(connection.Session, guest, target);

            Assert.Equal(2, server.Requests.Count);
            Assert.Same(guest, Assert.Single(target.XenObjects));
        }

        [Fact]
        public void FailedFinalAddEndsMajorChangeWithoutPublishingPendingFolderUpdates()
        {
            var first = Guest("first");
            var last = Guest("last");
            server.ResultForRequest = request =>
            {
                if ((string)request["method"] == "VM.add_to_other_config" && (string)request["params"][1] == "last")
                {
                    server.Failure = true;
                    return JValue.CreateNull();
                }
                return ApplyChange(request);
            };
            var action = new MoveToFolderAction(new List<IXenObject> { first, last }, target);

            Assert.Throws<Failure>(() => action.RunSync(connection.Session));

            Assert.Equal(new[]
            {
                "VM.remove_from_other_config first folder",
                "VM.add_to_other_config first folder /Target",
                "VM.remove_from_other_config last folder",
                "VM.add_to_other_config last folder /Target"
            }, Requests());
            Assert.Same(first, Assert.Single(target.XenObjects));
            Assert.Equal((1, 1), (before, after));
        }

        private IEnumerable<string> Requests() => server.Requests.Select(r =>
            (string)r["method"] + " " + string.Join(" ", r["params"].Values<string>().Skip(1)));

        // Deliver the loopback server's successful changes before the action waits for its cache update.
        private JToken ApplyChange(JObject request)
        {
            var args = (JArray)request["params"];
            var key = (string)args[2];
            var value = args.Count == 4 ? (string)args[3] : null;
            if (key == Folders.EMPTY_FOLDERS)
                pool.other_config = Pool.SetDictionaryKey(pool.other_config, key, value);
            else
            {
                var vm = connection.Resolve(new XenRef<VM>((string)args[1]));
                vm.other_config = VM.SetDictionaryKey(vm.other_config, key, value);
                vm.Path = value ?? "";
                if (value == null) source.RemoveObject(vm);
                else target.AddObject(vm);
            }
            return JValue.CreateNull();
        }

        private VM Guest(string id)
        {
            connection.Cache.UpdateFrom(connection, new[] { new ObjectChange(typeof(VM), id, new VM
            {
                name_label = id, other_config = new Dictionary<string, string> { [Folders.FOLDER] = source.opaque_ref }
            }) });
            var guest = connection.Resolve(new XenRef<VM>(id));
            guest.Path = source.opaque_ref;
            source.AddObject(guest);
            return guest;
        }

        private static Folder AddFolder(XenConnection owner, string path)
        {
            var folder = new Folder(Folders._root, path.TrimStart('/')) { opaque_ref = path, Path = "/", Connection = owner };
            owner.Cache.AddFolder(new XenRef<Folder>(path), folder);
            return folder;
        }

        private XenConnection AddConnection()
        {
            var owner = HeartbeatLifecycleTests.Connection(server);
            owner.Session.Connection = owner;
            connections.Add(owner);
            lock (ConnectionsManager.ConnectionsLock)
                ConnectionsManager.XenConnections.Add(owner);
            return owner;
        }

        public void Dispose()
        {
            foreach (var owner in connections)
            {
                lock (ConnectionsManager.ConnectionsLock)
                    ConnectionsManager.XenConnections.Remove(owner);
                owner.Session.JsonRpcClient.Dispose();
                owner.Dispose();
            }
            server.Dispose();
        }

        private sealed class ObservedVm : VM, IXenObject
        {
            public Action OnRead;
            string IXenObject.opaque_ref
            {
                get { OnRead?.Invoke(); return opaque_ref; }
                set => opaque_ref = value;
            }
        }
    }
}
