using System.Linq;
using XenAdmin.Core;
using XenAdmin.Network;
using XenAPI;
using Xunit;
using Network = XenAPI.Network;

namespace XenCenterLib.Tests;

public class RrdLegendTests
{
    [Fact]
    public void ResolvesFirstExactUuidWithinTypeEvenAfterAnotherGuestIsRequested()
    {
        using var connection = new XenConnection();
        connection.Cache.UpdateFrom(connection, [
            new ObjectChange(typeof(Host), "host", new Host { uuid = "Shared" }),
            new ObjectChange(typeof(Host), "other-host", new Host { uuid = "Shared" }),
            new ObjectChange(typeof(VM), "first", new VM { uuid = "Shared" }),
            new ObjectChange(typeof(VM), "second", new VM { uuid = "Shared" }),
            new ObjectChange(typeof(VM), "lower", new VM { uuid = "shared" }),
            new ObjectChange(typeof(VM), "empty", new VM { uuid = "" })
        ]);
        var first = connection.Cache.VMs.First(vm => vm.uuid == "Shared");
        var legend = new RrdLegend(first);
        Assert.Same(first, legend.Resolve("vm", "Shared", out var hide));
        Assert.False(hide);
        Assert.Same(connection.Cache.Hosts.First(), legend.Resolve("host", "Shared", out hide));
        Assert.True(hide);
        Assert.Equal("lower", legend.Resolve("vm", "shared", out hide).opaque_ref);
        Assert.True(hide);
        Assert.Equal("empty", legend.Resolve("vm", "", out _).opaque_ref);
        Assert.Null(legend.Resolve("vm", "SHARED", out _));
        Assert.Null(legend.Resolve("VM", "Shared", out _));
        Assert.Null(legend.Resolve("host", "shared", out _));
        Assert.Same(first, legend.Resolve("vm", "Shared", out _));

        var afterMiss = new RrdLegend(first);
        Assert.Null(afterMiss.Resolve("vm", "missing", out _));
        Assert.Same(first, afterMiss.Resolve("vm", "Shared", out _));
    }

    [Fact]
    public void LabelsUseFirstResolvableDeviceInCacheOrderAcrossResidentsAndWithinOneVm()
    {
        using var connection = new XenConnection();
        ObjectChange Vif(string key, string owner, string device, string network) =>
            new(typeof(VIF), key, new VIF { VM = new(owner), device = device, network = new(network) });

        connection.Cache.UpdateFrom(connection, [
            new ObjectChange(typeof(Host), "host", new Host { resident_VMs = [new("b"), new("a")] }),
            new ObjectChange(typeof(VM), "a", new VM { uuid = "guest-a" }),
            new ObjectChange(typeof(VM), "b", new VM { uuid = "guest-b" }),
            new ObjectChange(typeof(Network), "one", new Network { name_label = "Alpha" }),
            new ObjectChange(typeof(Network), "two", new Network { name_label = "Beta" }),
            Vif("foreign", "off-host", "0", "two"),
            Vif("missing", "a", "0", "absent"),
            Vif("match", "a", "0", "one"),
            Vif("duplicate", "a", "0", "two"),
            Vif("other-vm", "b", "0", "two"),
            Vif("padded", "a", "00", "two"),
            Vif("unresolved", "a", "1", "absent")
        ]);

        var host = connection.Cache.Hosts.Single();
        var a = connection.Resolve(new XenRef<VM>("a"));
        var b = connection.Resolve(new XenRef<VM>("b"));
        foreach (var legend in new[] { new RrdLegend(host), new RrdLegend(a) })
        {
            string Label(IXenObject owner, string name) => Helpers.GetFriendlyDataSourceName(name, owner, legend);
            Assert.Contains("Alpha", Label(host, "vif_0_tx"));
            // Exercise the duplicate device through both the single-VM filter and the grouped lookup.
            if (legend.Target is VM)
                Assert.Contains("Beta", Label(b, "vif_0_tx"));
            Assert.Contains("Alpha", Label(a, "vif_0_rx_errors"));
            Assert.Contains("Beta", Label(b, "vif_0_rx"));
            Assert.Contains("Beta", Label(a, "vif_00_tx"));
            Assert.Equal("vif_1_rx", Label(a, "vif_1_rx"));
            Assert.Equal("vif_2_rx", Label(host, "vif_2_rx"));
        }

        host.resident_VMs.Remove(new XenRef<VM>("a"));
        var afterMigration = new RrdLegend(host);
        Assert.Contains("Beta", Helpers.GetFriendlyDataSourceName("vif_0_rx", host, afterMigration));
        Assert.Contains("Alpha", Helpers.GetFriendlyDataSourceName("vif_0_rx", a, afterMigration));
    }
}
