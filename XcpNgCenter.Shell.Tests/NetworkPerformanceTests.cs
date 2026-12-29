using XenAdmin.Core;
using XenAdmin.Network;
using XenAPI;
using XcpNgCenter.Shell.Services.Performance;
using Xunit;

namespace XcpNgCenter.Shell.Tests;

public sealed class NetworkPerformanceTests
{
    [Theory]
    [InlineData(0, "0 bps")]
    [InlineData(999, "999 bps")]
    [InlineData(1_000, "1 Kbps")]
    [InlineData(1_000_000, "1 Mbps")]
    [InlineData(1_000_000_000, "1 Gbps")]
    [InlineData(1_000_000_000_000, "1 Tbps")]
    [InlineData(-1, "—")]
    [InlineData(double.NaN, "—")]
    [InlineData(double.PositiveInfinity, "—")]
    public void FormatsBitRatesWithDecimalPrefixes(double bitsPerSecond, string expected)
    {
        Assert.Equal(expected, PerformanceValueFormatter.Format(bitsPerSecond, "bps"));
    }

    [Theory]
    [InlineData(true, "pif_eth2_tx", "pif_eth2_rx")]
    [InlineData(false, "vif_0_tx", "vif_0_rx")]
    public void DefaultLayoutsSelectTheDeviceRatesEvenWithoutUnitMetadata(bool host, string tx, string rx)
    {
        using var connection = new XenConnection();
        connection.Cache.UpdateFrom(connection, [
            new ObjectChange(typeof(PIF), "pif", new PIF { device = "eth2", host = new("h") }),
            new ObjectChange(typeof(VIF), "vif", new VIF { device = "0", VM = new("v") })
        ]);
        IXenObject target = host
            ? new Host { uuid = "h", Connection = connection, PIFs = [new("pif")] }
            : new VM { uuid = "v", Connection = connection, VIFs = [new("vif")] };
        using var maintainer = new ShellRrdMaintainer(target, action => action());
        var send = maintainer.CreateSeries(target, tx, false);
        var receive = maintainer.CreateSeries(target, rx, false);
        send.AddRawValue("125", 1);
        receive.AddRawValue("125000", 1);
        maintainer.Archives[RrdArchiveInterval.FiveSecond].Merge([send, receive]);

        var graph = Assert.Single(PerformanceGraphBuilder.Build(target, maintainer, RrdArchiveInterval.FiveSecond));

        Assert.Equal("Network", graph.Title);
        Assert.Equal($"{send.FriendlyName}: 1 Kbps · {receive.FriendlyName}: 1 Mbps", graph.LatestSummary);
    }

    [Theory]
    [InlineData(true, "pif_eth0_rx", "B/s")]
    [InlineData(true, "pif_bond0_tx", "bytes/s")]
    [InlineData(true, "pif_aggr_rx", "unknown")]
    [InlineData(false, "vif_0_rx", null)]
    [InlineData(false, "vif_1_tx", "B/s")]
    public void LatestAndHistoricalNetworkReadoutsUseBitsWithoutChangingArchive(bool host, string leaf, string? units)
    {
        using var connection = new XenConnection();
        IXenObject target = host
            ? new Host { uuid = "h", Connection = connection }
            : new VM { uuid = "v", Connection = connection };
        using var maintainer = new ShellRrdMaintainer(target, action => action());
        var source = maintainer.CreateSeries(target, leaf, false);
        if (units != null)
            source = new RrdSeries(source.Id, leaf, source.FriendlyName, units);
        source.AddRawValue("125000000", 3);
        source.AddRawValue("187.5", 2);
        source.AddRawValue("NaN", 1);
        var archive = maintainer.Archives[RrdArchiveInterval.OneMinute];
        archive.Merge([source]);

        var graph = Assert.Single(PerformanceGraphBuilder.BuildFromLayout(target, maintainer,
            RrdArchiveInterval.OneMinute, [new("Custom layout", [leaf])]));
        var series = Assert.Single(graph.Series);

        Assert.Equal($"{series.Name}: 1 Gbps", graph.LatestSummary);
        Assert.Equal(graph.LatestSummary, series.Readout);
        series.HoverSample = series.Points[1];
        Assert.Equal($"{series.Name}: {1.5} Kbps", series.Readout);
        series.HoverSample = null;
        Assert.Equal(graph.LatestSummary, series.Readout);
        Assert.Equal(-1, series.Points[2].Value);
        Assert.Equal(125_000_000, archive.SeriesById[source.Id].Points[0].Value);
        Assert.Equal(source.Units, archive.SeriesById[source.Id].Units);
    }

    [Fact]
    public void MixedGraphConvertsOnlyNetworkThroughputAndAppliesMiBScalingOnce()
    {
        using var connection = new XenConnection();
        var vm = new VM { uuid = "v", Connection = connection };
        using var maintainer = new ShellRrdMaintainer(vm, action => action());
        RrdSeries Sample(string leaf, string units, string raw)
        {
            var series = new RrdSeries($"vm:v:{leaf}", leaf, leaf, units);
            series.AddRawValue(raw, 1);
            return series;
        }

        RrdSeries[] samples = [
            Sample("vif_0_rx", "MiB/s", "1"),
            Sample("vif_0_tx", "bits/s", "1000"),
            Sample("vbd_xvda_read", "B/s", "125000"),
            Sample("vif_0_rx_errors", "err/s", "1000"),
            Sample("vif_1_tx", "B/s", "125000")
        ];
        maintainer.Archives[RrdArchiveInterval.FiveSecond].Merge(samples);
        var graph = Assert.Single(PerformanceGraphBuilder.BuildFromLayout(vm, maintainer,
            RrdArchiveInterval.FiveSecond, [new("Network", samples.Select(s => s.DataSourceName).ToArray())]));

        Assert.Equal(1_048_576, graph.Series[0].Points[0].Value);
        Assert.Equal(graph.Series[2].Points[0], graph.Series[4].Points[0]);
        Assert.Equal("vif_1_tx: 1 Mbps", graph.Series[4].Readout);
        Assert.Equal($"vif_0_rx: {8.39} Mbps", graph.Series[0].Readout);
        Assert.Equal("vif_0_tx: 1 Kbps", graph.Series[1].Readout);
        Assert.Equal("vbd_xvda_read: 125K", graph.Series[2].Readout);
        Assert.Equal("vif_0_rx_errors: 1K", graph.Series[3].Readout);
    }
}
