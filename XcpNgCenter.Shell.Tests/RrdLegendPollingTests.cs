using System.Reflection;
using System.Text;
using XcpNgCenter.Shell.Services.Performance;
using XenAdmin.Core;
using XenAdmin.Network;
using XenAPI;
using Xunit;
using Network = XenAPI.Network;
using Task = System.Threading.Tasks.Task;

namespace XcpNgCenter.Shell.Tests;

public sealed class RrdLegendPollingTests
{
    [Fact]
    public async Task MixedResponseReadsEachInventoryOnceAndKeepsOneSlotPerColumn()
    {
        using var connection = Pool("Local");
        var host = connection.Cache.Hosts.Single();
        string[] columns =
        [
            "host:H:cpu0", "vm:A:vif_0_rx", "vm:B:vif_0_tx", "vm:a:cpu0", "bad", "sr:A:cpu0",
            "vm:A:vif_0_tx", "host:h:cpu0", "vm:B:vif_0_rx", "host:H:cpu1"
        ];
        using var poller = Reader(host, Update(columns));
        var sets = await Read(poller);
        Assert.Equal((1, 1, 1), connection.Snapshots);
        Assert.Equal(columns.Length, sets.Count);
        Assert.Equal(Enumerable.Range(1, columns.Length).Select(i => (double)i),
            sets.Select(set => Assert.Single(set.Points).Value));
        Assert.Equal(new[] { "host:H:cpu0", "host:H:cpu1" }, sets.Where(s => !s.Hide).Select(s => s.Id));
        Assert.Contains("Local", sets[1].FriendlyName);
        Assert.Equal("vif_0_tx", sets[2].FriendlyName);
        foreach (var i in new[] { 3, 4, 5, 7 })
            Assert.Equal("AVERAGE:" + columns[i], sets[i].Id);

        await Read(poller);
        Assert.Equal((2, 2, 2), connection.Snapshots);
    }

    [Fact]
    public async Task VmPollUsesFreshOwnersAndAttachmentsAfterChangesAndDisconnect()
    {
        using var connection = Pool("First");
        using var other = Pool("Other pool");
        var xml = Update(["vm:A:vif_0_rx", "vm:A:vif_0_tx"]);
        using var poller = Reader(connection.Resolve(new XenRef<VM>("a")), xml);
        using var otherPoller = Reader(other.Resolve(new XenRef<VM>("a")), xml);
        Assert.Contains("First", (await Read(poller))[0].FriendlyName);
        Assert.Equal((0, 1, 1), connection.Snapshots);
        Assert.Contains("Other pool", (await Read(otherPoller))[0].FriendlyName);

        connection.Cache.UpdateFrom(connection, [Link("b")]);
        var missing = (await Read(poller))[0];
        Assert.False(missing.Hide);
        Assert.Equal("vif_0_rx", missing.FriendlyName);
        connection.Cache.UpdateFrom(connection, [Link("a"), NetworkName("Renamed")]);
        Assert.Contains("Renamed", (await Read(poller))[0].FriendlyName);

        connection.EndConnect(clearCache: true);
        Assert.All(await Read(poller), s => Assert.True(s.Hide));
        connection.Cache.UpdateFrom(connection, [new ObjectChange(typeof(VM), "a", new VM { uuid = "different" })]);
        Assert.All(await Read(poller), s => Assert.True(s.Hide));
        connection.Cache.UpdateFrom(connection, [
            new ObjectChange(typeof(VM), "a", new VM { uuid = "A" }), Link("a"), NetworkName("New")
        ]);
        Assert.Contains("New", (await Read(poller))[0].FriendlyName);
        Assert.Contains("Other pool", (await Read(otherPoller))[0].FriendlyName);
    }

    [Fact]
    public void LaterPollRepairsAnUnresolvedDeviceWithoutLosingHistoryOrRecopyingInventory()
    {
        using var connection = Pool("Local");
        var vm = connection.Resolve(new XenRef<VM>("a"));
        using var poller = Reader(vm, "");
        var archive = new RrdArchive(10);
        var first = new RrdLegend(vm);
        poller.CreateSeries(vm, "vif_0_tx", false, first);
        connection.Cache.UpdateFrom(connection, [new ObjectChange(typeof(VIF), "new-vif",
            new VIF { VM = new("a"), device = "1", network = new("net") })]);

        void Merge(RrdLegend legend, long tick)
        {
            var sample = poller.CreateSeries(vm, "vif_1_rx", false, legend);
            sample.AddRawValue("10", tick);
            archive.Merge([sample]);
        }

        Merge(first, 1);
        var series = Assert.Single(archive.SeriesById.Values);
        Assert.Equal("vif_1_rx", series.FriendlyName);
        Assert.Equal((0, 0, 1), connection.Snapshots);
        Merge(new RrdLegend(vm), 2);
        Assert.Contains("Local", series.FriendlyName);
        Assert.Equal((0, 0, 2), connection.Snapshots);
        Merge(first, 3);
        Assert.Contains("Local", series.FriendlyName);
        Assert.Equal(new long[] { 3, 2, 1 }, series.Points.Select(point => point.Ticks));
    }

    [Fact]
    public async Task RetryAfterTruncatedLegendSeesNewAttachment()
    {
        using var connection = Pool("Local");
        var vm = connection.Resolve(new XenRef<VM>("a"));
        var xml = Update(["vm:A:vif_0_rx"]);
        var response = xml[..xml.IndexOf("</legend>", StringComparison.Ordinal)];
        using var poller = new ShellRrdMaintainer(vm, apply => apply(),
            (_, _) => Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes(response))));

        Assert.False(await poller.GetAsync(_ => Endpoint, poller.RrdUpdateInspect, vm));
        Assert.Equal((0, 1, 1), connection.Snapshots);
        connection.Cache.UpdateFrom(connection, [Link("b")]);
        response = xml;
        Assert.Equal("vif_0_rx", Assert.Single(await Read(poller)).FriendlyName);
        Assert.Equal((0, 2, 2), connection.Snapshots);
    }

    [Fact]
    public async Task HostOnlyAndFullVmResponsesSkipUnneededSnapshots()
    {
        using var connection = Pool("Local");
        using var host = Reader(connection.Cache.Hosts.Single(), Update(["host:H:cpu0", "host:H:cpu1"]));
        await Read(host);
        Assert.Equal((1, 0, 0), connection.Snapshots);

        var vm = connection.Resolve(new XenRef<VM>("a"));
        using var full = Reader(vm, "<rrd><ds><name>vif_0_tx</name></ds><ds><name>vif_0_rx</name></ds></rrd>");
        Assert.True(await full.GetAsync(_ => Endpoint, full.RrdFullInspect, vm));
        Assert.Equal((1, 0, 1), connection.Snapshots);
    }

    private static readonly Uri Endpoint = new("http://synthetic.invalid/rrd");

    private static ShellRrdMaintainer Reader(IXenObject target, string xml) =>
        new(target, apply => apply(), (_, _) => Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes(xml))));

    private static string Update(string[] columns) => "<xport><meta><legend>"
        + string.Concat(columns.Select(s => $"<entry>AVERAGE:{s}</entry>"))
        + "</legend></meta><data><row><t>1000</t>"
        + string.Concat(Enumerable.Range(1, columns.Length).Select(i => $"<v>{i}</v>"))
        + "</row></data></xport>";

    private static async Task<List<RrdSeries>> Read(ShellRrdMaintainer poller)
    {
        Assert.True(await poller.GetAsync(_ => Endpoint, poller.RrdUpdateInspect, poller.XenObject));
        return Assert.IsType<List<RrdSeries>>(typeof(ShellRrdMaintainer)
            .GetField("_setsAdded", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(poller));
    }

    private static ObjectChange NetworkName(string name) => new(typeof(Network), "net", new Network { name_label = name });
    private static ObjectChange Link(string owner) => new(typeof(VIF), "vif",
        new VIF { VM = new(owner), network = new("net"), device = "0" });

    private static CountingConnection Pool(string name)
    {
        var connection = new CountingConnection();
        connection.Cache.UpdateFrom(connection, [
            new ObjectChange(typeof(Host), "host", new Host { uuid = "H" }),
            new ObjectChange(typeof(VM), "a", new VM { uuid = "A" }),
            new ObjectChange(typeof(VM), "b", new VM { uuid = "B" }),
            NetworkName(name), Link("a")
        ]);
        return connection;
    }

    // Observe only production reads through IXenConnection. Fixture setup uses the real cache directly.
    private sealed class CountingConnection : XenConnection, IXenConnection
    {
        private readonly ICache _observed = DispatchProxy.Create<ICache, Counter>();
        public CountingConnection() => ((Counter)_observed).Inner = Cache;
        ICache IXenConnection.Cache => _observed;
        public (int Hosts, int Vms, int Vifs) Snapshots => ((Counter)_observed).Snapshots;
    }

    private class Counter : DispatchProxy
    {
        public ICache Inner { get; set; } = null!;
        public (int Hosts, int Vms, int Vifs) Snapshots;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method!.Name)
            {
                case "get_Hosts": Snapshots.Hosts++; break;
                case "get_VMs": Snapshots.Vms++; break;
                case "get_VIFs": Snapshots.Vifs++; break;
            }
            return method.Invoke(Inner, args);
        }
    }
}
