using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using XcpNgCenter.Shell.Tests;
using XenAdmin;
using XenAdmin.Core;
using XenAdmin.Model;
using XenAdmin.Network;
using XenAPI;
using Xunit;

namespace XenCenterLib.Tests
{
    [Collection("Action session ownership")]
    public sealed class TagRenameTests
    {
        [Fact]
        public void RenameScansEachConnectionOnceAndWaitsForEachChangeOnItsOwner()
        {
            var trace = new ConcurrentQueue<string>();
            using var first = new TagConnection("first", trace);
            using var second = new TagConnection("second", trace);
            var duplicate = first.AddVm("vm", "old", "old", "OLD", "keep");
            var other = first.AddVm("other", "OLD");
            var existing = second.AddVm("vm", "old", "Old");

            Tags.RenameTagGlobally("old", "Old");

            Assert.Equal(1, first.Inventory.Scans);
            Assert.Equal(1, second.Inventory.Scans);
            Assert.Equal(new[] { "OLD", "keep", "Old" }, duplicate.tags);
            Assert.Equal(new[] { "OLD" }, other.tags);
            Assert.Equal(new[] { "Old" }, existing.tags);
            Assert.Equal(new[]
            {
                "first before True",
                "first VM.remove_tags first vm old", "first wait",
                "first VM.add_tags first vm Old", "first wait",
                "second VM.remove_tags second vm old", "second wait", "second wait",
                "first after True"
            }, trace.ToArray());
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void StaleMatchDoesNotAcquireTheReplacementEvenIfAnotherResourceStillHasTheTag(bool unknown)
        {
            var trace = new ConcurrentQueue<string>();
            using var first = new TagConnection("first", trace);
            using var second = new TagConnection("second", trace);
            var stale = first.AddVm("stale", "old");
            var current = second.AddVm("current", "old");
            // Session selection happens after matching the cached tag but before the mutation.
            first.OnSessionRead = () => stale.tags = unknown ? null : new[] { "OLD" };

            Tags.RenameTagGlobally("old", "new");

            Assert.Empty(first.Server.Requests);
            Assert.Equal(unknown ? null : new[] { "OLD" }, stale.tags);
            Assert.Equal(new[] { "new" }, current.tags);
            Assert.Equal(new[]
            {
                "first before True",
                "second VM.remove_tags second current old", "second wait",
                "second VM.add_tags second current new", "second wait",
                "first after True"
            }, trace.ToArray());
        }

        [Theory]
        [InlineData("VM.remove_tags")]
        [InlineData("VM.add_tags")]
        public void MutationFailureStopsTheRenameAndEndsTheMajorChange(string failingMethod)
        {
            var trace = new ConcurrentQueue<string>();
            using var first = new TagConnection("first", trace) { FailOn = failingMethod };
            using var second = new TagConnection("second", trace);
            var partial = first.AddVm("vm", "old");
            var untouched = second.AddVm("vm", "old");

            var failure = Assert.Throws<Failure>(() => Tags.RenameTagGlobally("old", "new"));

            Assert.Equal("PERMISSION_DENIED", failure.ErrorDescription[0]);
            Assert.Equal(new[] { "old" }, untouched.tags);
            Assert.Empty(second.Server.Requests);
            Assert.Equal(failingMethod == "VM.remove_tags" ? new[] { "old" } : Array.Empty<string>(), partial.tags);
            Assert.Equal(failingMethod == "VM.remove_tags"
                ? new[] { "first before True", "first VM.remove_tags first vm old", "first after True" }
                : new[] { "first before True", "first VM.remove_tags first vm old", "first wait",
                    "first VM.add_tags first vm new", "first after True" }, trace.ToArray());
        }

        [Fact]
        public void StandaloneRemovalStillAcceptsUnknownTagsButSkipsAKnownMismatch()
        {
            var trace = new ConcurrentQueue<string>();
            using var connection = new TagConnection("test", trace);
            var vm = connection.AddVm("vm", "Other");
            var session = ((IXenConnection)connection).Session;
            Tags.RemoveTag(session, vm, "old");
            Assert.Empty(connection.Server.Requests);
            vm.tags = null;
            Tags.RemoveTag(session, vm, "old");
            Assert.Equal(new[] { "test VM.remove_tags test vm old" }, trace.ToArray());
        }

        private sealed class CountingCache(ICache source) : Cache, ICache
        {
            public int Scans { get; private set; }

            IEnumerable<IXenObject> ICache.XenSearchableObjects
            {
                get
                {
                    Scans++;
                    foreach (var item in source.XenSearchableObjects)
                        yield return item;
                }
            }
        }

        // Use the generated SDK and a real loopback transport. Deliver each synthetic cache
        // update only inside WaitFor so an omitted, reversed or premature wait is observable.
        private sealed class TagConnection : XenConnection, IXenConnection
        {
            public readonly JsonRpcTransportTests.RpcServer Server = new();
            private readonly Session session;
            private readonly ConcurrentQueue<string> trace;
            private int applied;
            public string FailOn;
            public Action OnSessionRead;
            public readonly CountingCache Inventory;

            public TagConnection(string name, ConcurrentQueue<string> trace)
            {
                this.trace = trace;
                Inventory = new CountingCache(Cache);
                session = new Session(Server.Url) { opaque_ref = name, Timeout = 5000 };
                BeforeMajorChange += (_, background) => trace.Enqueue($"{name} before {background}");
                AfterMajorChange += (_, background) => trace.Enqueue($"{name} after {background}");
                Server.ResultForRequest = request =>
                {
                    var method = (string)request["method"];
                    trace.Enqueue($"{name} {method} {string.Join(" ", request["params"].Values<string>())}");
                    Server.Failure = method == FailOn;
                    return JValue.CreateNull();
                };
                lock (ConnectionsManager.ConnectionsLock)
                    ConnectionsManager.XenConnections.Add(this);
            }

            public VM AddVm(string id, params string[] tags)
            {
                Cache.UpdateFrom(this, new[] { new ObjectChange(typeof(VM), id, new VM { tags = tags }) });
                return Cache.Resolve(new XenRef<VM>(id));
            }

            ICache IXenConnection.Cache => Inventory;

            Session IXenConnection.Session
            {
                get { OnSessionRead?.Invoke(); return session; }
            }

            void IXenConnection.WaitFor(Func<bool> predicate, Func<bool> cancelling)
            {
                trace.Enqueue($"{session.opaque_ref} wait");
                Assert.Null(cancelling);
                if (Server.Requests.Count > applied)
                {
                    Assert.Equal(applied + 1, Server.Requests.Count);
                    Assert.False(predicate());
                    var request = Server.Requests.ElementAt(applied++);
                    var args = request["params"];
                    var vm = Cache.Resolve(new XenRef<VM>((string)args[1]));
                    var tag = (string)args[2];
                    vm.tags = (string)request["method"] == "VM.remove_tags"
                        ? vm.tags.Where(t => t != tag).ToArray()
                        : vm.tags.Concat(new[] { tag }).ToArray();
                }
                Assert.True(predicate());
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    lock (ConnectionsManager.ConnectionsLock)
                        ConnectionsManager.XenConnections.Remove(this);
                    session.JsonRpcClient.Dispose();
                    Server.Dispose();
                }
                base.Dispose(disposing);
            }
        }
    }
}
