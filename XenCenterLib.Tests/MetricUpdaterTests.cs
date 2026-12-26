using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using XenAdmin;
using XenAdmin.Actions;
using XenAdmin.Core;
using XenAdmin.Network;
using XenAdmin.XenSearch;
using XenAPI;
using Xunit;

namespace XenCenterLib.Tests;

[CollectionDefinition("Search metrics", DisableParallelization = true)]
public sealed class SearchMetricsCollection { }

[Collection("Search metrics")]
public sealed class MetricUpdaterTests : IDisposable
{
    private readonly IXenAdminConfigProvider previous = XenAdminConfigManager.Provider;
    private readonly MetricUpdater updater = new();
    private readonly TestConnection connection = new();

    public MetricUpdaterTests() => XenAdminConfigManager.Provider = new TestConfig();

    public void Dispose()
    {
        updater.Stop();
        connection.Dispose();
        XenAdminConfigManager.Provider = previous;
    }

    [Fact]
    public void NarrowEmptyAndExpandPollOnlyCurrentHostsAndKeepRetainedValues()
    {
        var first = connection.Host("a");
        var second = connection.Host("b");
        var one = connection.Guest("one");
        var two = connection.Guest("two");
        updater.SetXenObjects([first, second, one, two]);
        updater.UpdateMetricsOnce();
        Assert.Equal(new[] { first.address, second.address }, connection.TakeRequests());
        Assert.Equal(1, updater.GetValue(second, "cpu0"));
        Assert.Equal(1, updater.GetValue(two, "cpu0"));

        // Keep the implicit host, even when the same VM appears in multiple groups.
        updater.SetXenObjects([one, one]);
        Assert.Equal(1, updater.GetValue(first, "cpu0"));
        Assert.Equal(1, updater.GetValue(one, "cpu0"));
        Assert.Equal(0, updater.GetValue(second, "cpu0"));
        Assert.Equal(0, updater.GetValue(two, "cpu0"));
        connection.Sample = () => 2;
        updater.UpdateMetricsOnce();
        Assert.Equal(new[] { first.address }, connection.TakeRequests());
        Assert.Equal(2, updater.GetValue(one, "cpu0"));
        Assert.Equal(0, updater.GetValue(two, "cpu0"));

        updater.SetXenObjects([]);
        updater.UpdateMetricsOnce();
        Assert.Empty(connection.TakeRequests());
        Assert.Equal(0, updater.GetValue(one, "cpu0"));
        updater.SetXenObjects([two, second]);
        updater.UpdateMetricsOnce();
        Assert.Equal(new[] { first.address, second.address }, connection.TakeRequests());
        Assert.Equal(2, updater.GetValue(two, "cpu0"));
    }

    [Fact]
    public void SameSizeChangesAndDuplicatesDoNotResetUnchangedHostOrVm()
    {
        var host = connection.Host("a");
        var one = connection.Guest("one");
        var two = connection.Guest("two");
        updater.SetXenObjects([host, one, two]);
        updater.UpdateMetricsOnce();
        updater.SetXenObjects([two, one, host, one, host]);
        Assert.Equal(1, updater.GetValue(one, "cpu0"));
        Assert.Equal(1, updater.GetValue(two, "cpu0"));

        updater.SetXenObjects([host, one, one]);
        Assert.Equal(0, updater.GetValue(two, "cpu0"));
        updater.SetXenObjects([host, one, two]);
        Assert.Equal(0, updater.GetValue(two, "cpu0"));
        Assert.Equal(1, updater.GetValue(one, "cpu0"));
        Assert.Equal(1, updater.GetValue(host, "cpu0"));
        updater.UpdateMetricsOnce();
        Assert.Equal(1, updater.GetValue(two, "cpu0"));

        updater.SetXenObjects([host, two]);
        updater.SetXenObjects([host, one]);
        Assert.Equal(0, updater.GetValue(two, "cpu0"));
        Assert.Equal(1, updater.GetValue(host, "cpu0"));
    }

    [Fact]
    public void ConnectionAndHostInstanceReplacementsUseTheCurrentEndpoint()
    {
        using var other = new TestConnection { Sample = () => 4 };
        var one = connection.Guest("one");
        var duplicate = other.Guest("one");
        updater.SetXenObjects([one]);
        updater.UpdateMetricsOnce();
        updater.SetXenObjects([duplicate]);
        Assert.Equal(0, updater.GetValue(duplicate, "cpu0"));
        updater.UpdateMetricsOnce();
        Assert.Equal(4, updater.GetValue(duplicate, "cpu0"));
        Assert.Equal(0, updater.GetValue(one, "cpu0"));

        updater.SetXenObjects([one, duplicate]);
        updater.UpdateMetricsOnce();
        Assert.Equal(1, updater.GetValue(one, "cpu0"));
        Assert.Equal(4, updater.GetValue(duplicate, "cpu0"));

        connection.TakeRequests();
        var replacement = (Host)connection.Host("a").Clone();
        replacement.address = "127.0.0.3";
        updater.SetXenObjects([replacement]);
        updater.UpdateMetricsOnce();
        Assert.Equal(new[] { replacement.address }, connection.TakeRequests());
    }

    [Fact]
    public void MigrationAndCoordinatorFallbackFollowTheResolvedHost()
    {
        var vm = connection.Guest("one");
        updater.SetXenObjects([vm]);
        updater.UpdateMetricsOnce();
        Assert.Equal(new[] { connection.Host("a").address }, connection.TakeRequests());
        vm.resident_on = new XenRef<Host>("b");
        updater.SetXenObjects([vm]);
        connection.Sample = () => 2;
        updater.UpdateMetricsOnce();
        Assert.Equal(new[] { connection.Host("b").address }, connection.TakeRequests());
        Assert.Equal(2, updater.GetValue(vm, "cpu0"));
        vm.resident_on = null;
        updater.SetXenObjects([vm]);
        updater.UpdateMetricsOnce();
        Assert.Equal(new[] { connection.Host("a").address }, connection.TakeRequests());
    }

    [Fact]
    public void RecreatingTheDisconnectedServerRowDoesNotRebuildTheVmList()
    {
        using var offline = new TestConnection { Online = false };
        Host Placeholder() => new() { Connection = offline, opaque_ref = "offline.example.invalid:443" };
        IXenObject[] rows = [Placeholder(), .. Enumerable.Range(0, 256).Select(i => connection.Guest($"guest-{i}"))];
        updater.SetXenObjects(rows);
        updater.SetXenObjects(rows);
        long same = AllocatedBytes();
        rows[0] = Placeholder();
        long recreated = AllocatedBytes();
        Assert.True(recreated <= same + 4096, $"Recreating one placeholder increased allocation from {same} to {recreated} bytes.");

        long AllocatedBytes()
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            updater.SetXenObjects(rows);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    [Fact]
    public void RestartAfterShutdownPollsAgain()
    {
        using var completed = new AutoResetEvent(false);
        Thread worker = null;
        updater.MetricsUpdated += (_, _) =>
        {
            worker = Thread.CurrentThread;
            updater.Stop();
            completed.Set();
        };

        var vm = connection.Guest("one");
        updater.SetXenObjects([vm]);
        foreach (int sample in new[] { 1, 2 })
        {
            connection.Sample = () => sample;
            updater.Start();
            Assert.True(completed.WaitOne(TimeSpan.FromSeconds(5)));
            Assert.True(worker.Join(TimeSpan.FromSeconds(5)));
            Assert.Equal(sample, updater.GetValue(vm, "cpu0"));
        }
    }

    [Fact]
    public async System.Threading.Tasks.Task MigrationKeepsTheLastSampleWhenTheNewHostDropsTheRequest()
    {
        var vm = connection.Guest("one");
        updater.SetXenObjects([vm]);
        updater.UpdateMetricsOnce();
        Assert.Equal(1, updater.GetValue(vm, "cpu0"));

        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        connection.Sample = () =>
        {
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(10)))
                throw new TimeoutException();
            return 2;
        };
        var pending = System.Threading.Tasks.Task.Run(updater.UpdateMetricsOnce, TestContext.Current.CancellationToken);
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            vm.resident_on = new XenRef<Host>("b");
            updater.SetXenObjects([vm]);
        }
        finally
        {
            release.Set();
            await pending;
        }

        // Even a successful late response from the old host must stay detached.
        connection.Sample = () => throw new IOException("Synthetic disconnect");
        updater.UpdateMetricsOnce();
        Assert.Equal(1, updater.GetValue(vm, "cpu0"));
        connection.Sample = () => 3;
        updater.UpdateMetricsOnce();
        Assert.Equal(3, updater.GetValue(vm, "cpu0"));
    }

    [Fact]
    public void DisconnectedOrDroppedRequestKeepsLastGoodValuesAndRecovers()
    {
        var vm = connection.Guest("one");
        updater.SetXenObjects([vm]);
        updater.UpdateMetricsOnce();
        connection.TakeRequests();
        connection.Online = false;
        updater.UpdateMetricsOnce();
        Assert.Empty(connection.TakeRequests());
        connection.Online = true;
        connection.Sample = () => throw new IOException("Synthetic disconnect");
        updater.UpdateMetricsOnce();
        Assert.Equal(1, updater.GetValue(vm, "cpu0"));
        connection.Sample = () => 3;
        updater.UpdateMetricsOnce();
        Assert.Equal(3, updater.GetValue(vm, "cpu0"));
    }

    [Fact]
    public void ScopeChangeDuringRequestKeepsRetainedSamplesAndSchedulesNewMembers()
    {
        var one = connection.Guest("one");
        var two = connection.Guest("two");
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var completed = new ManualResetEventSlim();
        Thread worker = null;
        int pulses = 0;
        double firstSample = 0, removedSample = 0;
        connection.Sample = () =>
        {
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(10)))
                throw new TimeoutException();
            return 1;
        };
        updater.MetricsUpdated += (_, _) =>
        {
            worker = Thread.CurrentThread;
            if (++pulses == 1)
            {
                firstSample = updater.GetValue(one, "cpu0");
                removedSample = updater.GetValue(two, "cpu0");
            }
            else
            {
                updater.Stop();
                completed.Set();
            }
        };
        updater.SetXenObjects([one, two]);
        updater.Start();
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            updater.SetXenObjects([one]);
            updater.SetXenObjects([one, two]);
            connection.Sample = () => 2;
            release.Set();
            Assert.True(completed.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            Assert.True(worker.Join(TimeSpan.FromSeconds(5)));
            Assert.Equal(1, firstSample);
            Assert.Equal(0, removedSample);
            Assert.Equal(2, updater.GetValue(two, "cpu0"));
            Assert.Equal(2, pulses);
        }
        finally
        {
            updater.Stop();
            release.Set();
            worker?.Join(TimeSpan.FromSeconds(5));
        }
    }

    private sealed class TestConnection : XenConnection, IXenConnection, IMockWebProxy
    {
        private readonly Session session = new("http://127.0.0.1:1/") { opaque_ref = "synthetic" };
        private readonly ConcurrentQueue<string> requests = new();
        public Func<int> Sample = () => 1;
        public bool Online = true;
        bool IXenConnection.IsConnected => Online;
        Session IXenConnection.Session => session;

        public TestConnection()
        {
            Cache.UpdateFrom(this, new[]
            {
                new ObjectChange(typeof(Host), "a", new Host { uuid = "a", address = "127.0.0.1" }),
                new ObjectChange(typeof(Host), "b", new Host { uuid = "b", address = "127.0.0.2" }),
                new ObjectChange(typeof(Pool), "pool", new Pool { master = new XenRef<Host>("a") })
            });
        }

        public Host Host(string id) => Resolve(new XenRef<Host>(id));
        public VM Guest(string id) => new() { Connection = this, uuid = id, opaque_ref = id, resident_on = new XenRef<Host>("a") };

        public string[] TakeRequests()
        {
            var addresses = new List<string>();
            while (requests.TryDequeue(out var address))
                addresses.Add(address);
            return addresses.OrderBy(address => address).ToArray();
        }

        public Stream GetStream(Uri uri)
        {
            requests.Enqueue(uri.Host);
            int n = Sample();
            return new Response("HTTP/1.0 200 OK\r\n\r\n<xport><legend><entry>AVERAGE:host:a:cpu0</entry>" +
                "<entry>AVERAGE:vm:one:cpu0</entry><entry>AVERAGE:vm:two:cpu0</entry></legend>" +
                $"<row><v>{n}</v><v>{n}</v><v>{n}</v></row></xport>");
        }

        public ICredentials Credentials { get; set; }
        public Uri GetProxy(Uri destination) => destination;
        public bool IsBypassed(Uri host) => false;

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                session.JsonRpcClient.Dispose();
            base.Dispose(disposing);
        }

        private sealed class Response(string content) : MemoryStream(Encoding.ASCII.GetBytes(content))
        {
            public override void Write(byte[] buffer, int offset, int count) { }
        }
    }

    private sealed class TestConfig : IXenAdminConfigProvider
    {
        public IWebProxy GetProxyFromSettings(IXenConnection connection, bool isForXenServer) => (IMockWebProxy)connection;
        public IWebProxy GetProxyFromSettings(IXenConnection connection) => (IMockWebProxy)connection;
        public int GetProxyTimeout(bool timeout) => 5000;
        public bool DontSudo => false;
        public int ConnectionTimeout => 5000;
        public bool Exiting => false;
        public bool ForcedExiting => false;
        public bool ShowHiddenVMs => false;
        public string XenCenterUUID => "synthetic";
        public string FileServiceUsername => "";
        public string FileServiceClientId => "";
        public Func<List<Role>, IXenConnection, string, AsyncAction.SudoElevationResult> ElevatedSessionDelegate => null;
        public Session CreateActionSession(Session session, IXenConnection connection) => throw new NotSupportedException();
        public void ShowObject(string opaqueRef) { }
        public void HideObject(string opaqueRef) { }
        public bool ObjectIsHidden(string opaqueRef) => false;
        public string GetLogFile() => "";
        public void UpdateServerHistory(string hostnameWithPort) { }
        public void SaveSettingsIfRequired() { }
        public string GetXenCenterMetadata() => "{}";
        public string GetCustomClientUpdatesXmlLocation() => "";
        public string GetCustomCfuLocation() => "";
        public string GetClientUpdatesQueryParam() => "";
        public string GetCustomFileServicePrefix() => "";
        public string GetCustomTokenUrl() => "";
    }
}
