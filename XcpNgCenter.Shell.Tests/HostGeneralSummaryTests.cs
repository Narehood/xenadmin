using XenAdmin.Core;
using XenAPI;
using XcpNgCenter.Shell.Services;
using XcpNgCenter.Shell.ViewModels;
using Xunit;

namespace XcpNgCenter.Shell.Tests;

public sealed class HostGeneralSummaryTests
{
    [Fact]
    public void ShowsReportedHardwareAndSoftwareAndAccountsForSimultaneousMultithreading()
    {
        var rows = Build(new Host
        {
            cpu_info = new()
            {
                ["modelname"] = "  AMD EPYC 7543 32-Core Processor  ", ["vendor"] = "AuthenticAMD",
                ["speed"] = "2800.500", ["cpu_count"] = "128", ["socket_count"] = "2",
                ["threads_per_core"] = "2", ["nr_nodes"] = "4"
            },
            bios_strings = new()
            {
                ["system-manufacturer"] = "Dell Inc.", ["system-product-name"] = "PowerEdge R7525",
                ["bios-vendor"] = "Dell Inc.", ["bios-version"] = "2.17.1",
                ["system-serial-number"] = "private"
            },
            software_version = new()
            {
                ["product_brand"] = "XCP-ng", ["product_version"] = "8.3.0", ["build_number"] = "release-1",
                ["xen"] = "4.17.5", ["linux"] = "4.19.0+1", ["xapi_build"] = "24.2.1", ["xapi"] = "1.0"
            }
        });

        Assert.Equal("AMD EPYC 7543 32-Core Processor", rows["CPU model"]);
        Assert.Equal("AuthenticAMD", rows["CPU vendor"]);
        Assert.Equal($"{2800.5m} MHz", rows["CPU speed"]);
        Assert.Equal("128", rows["Logical CPUs"]);
        Assert.Equal("2", rows["CPU sockets"]);
        Assert.Equal("32", rows["Cores per socket"]);
        Assert.Equal("2", rows["Threads per core"]);
        Assert.Equal("4", rows["NUMA nodes"]);
        Assert.Equal("Dell Inc.", rows["Manufacturer"]);
        Assert.Equal("PowerEdge R7525", rows["Server model"]);
        Assert.Equal("Dell Inc.", rows["BIOS vendor"]);
        Assert.Equal("2.17.1", rows["BIOS version"]);
        Assert.DoesNotContain("private", rows.Values);
        Assert.Equal("XCP-ng 8.3.0", rows["Product"]);
        Assert.Equal("release-1", rows["Build number"]);
        Assert.Equal("4.17.5", rows["Xen version"]);
        Assert.Equal("4.19.0+1", rows["Linux kernel"]);
        Assert.Equal("24.2.1", rows["XAPI version"]);
    }

    [Fact]
    public void FillsGapsFromSelectedHostsCachedCpusAndConfiguration()
    {
        var rows = Build(new Host
        {
            cpu_info = new() { ["modelname"] = " ", ["vendor"] = "GenuineIntel", ["speed"] = "invalid" },
            host_CPUs = [new("pending"), new("cpu")],
            cpu_configuration = new() { ["cores_per_socket"] = "1", ["threads_per_core"] = "2" },
            bios_strings = new()
            {
                ["system-manufacturer"] = "To Be Filled By O.E.M.", ["system-product-name"] = "System Product Name"
            },
            software_version = new()
            {
                ["oem_manufacturer"] = "OEM", ["oem_model"] = "R7", ["xapi_build"] = "  ", ["xapi"] = "23.0"
            }
        },
        new ObjectChange(typeof(Host_cpu), "other", new Host_cpu { modelname = "Unrelated CPU", speed = 999 }),
        new ObjectChange(typeof(Host_cpu), "cpu", new Host_cpu { modelname = "Intel Xeon", speed = 2400 }));

        Assert.Equal("Intel Xeon", rows["CPU model"]);
        Assert.Equal("GenuineIntel", rows["CPU vendor"]);
        Assert.Equal("2400 MHz", rows["CPU speed"]);
        Assert.Equal("2", rows["Logical CPUs"]);
        Assert.Equal("1", rows["Cores per socket"]);
        Assert.Equal("2", rows["Threads per core"]);
        Assert.Equal("OEM", rows["Manufacturer"]);
        Assert.Equal("R7", rows["Server model"]);
        Assert.Equal("23.0", rows["XAPI version"]);
    }

    [Theory]
    [InlineData("32", "")]
    [InlineData("32", "0")]
    [InlineData("30", "2")]
    public void DoesNotGuessPhysicalCoresWhenThreadCountIsMissingOrInconsistent(string count, string threads)
    {
        var rows = Build(new Host
        {
            cpu_info = new() { ["cpu_count"] = count, ["socket_count"] = "2", ["threads_per_core"] = threads }
        });

        Assert.Equal(count, rows["Logical CPUs"]);
        Assert.DoesNotContain("Cores per socket", rows.Keys);
    }

    [Fact]
    public void HandlesMissingMapsOnOlderHosts()
    {
        var rows = Build(new Host
        {
            name_description = "Default install", cpu_info = null, software_version = null,
            host_CPUs = [new("cpu")]
        }, new ObjectChange(typeof(Host_cpu), "cpu", new Host_cpu { modelname = "Intel Xeon", vendor = "GenuineIntel" }));

        Assert.Equal("Intel Xeon", rows["CPU model"]);
        Assert.Equal("GenuineIntel", rows["CPU vendor"]);
        Assert.DoesNotContain("CPU speed", rows.Keys);
        Assert.Equal("Default install", rows["Description"]);
    }

    [Fact]
    public void OmitsUnavailableOrInvalidDetails()
    {
        var rows = Build(new Host
        {
            cpu_info = new() { ["cpu_count"] = "-1", ["socket_count"] = "?", ["speed"] = "0", ["model"] = "143" },
            host_CPUs = null, cpu_configuration = null, bios_strings = null,
            software_version = new() { ["xen"] = "(unknown)", ["linux"] = "  " }
        });

        Assert.DoesNotContain(rows.Keys, key => key.Contains("CPU") || key.Contains("BIOS"));
        Assert.DoesNotContain("Xen version", rows.Keys);
        Assert.DoesNotContain("Linux kernel", rows.Keys);
        Assert.Equal("—", rows["Product"]);
    }

    private static Dictionary<string, string> Build(Host host, params ObjectChange[] cpus)
    {
        using var server = new JsonRpcTransportTests.RpcServer();
        using var connection = HeartbeatLifecycleTests.Connection(server);
        connection.Cache.UpdateFrom(connection, [new ObjectChange(typeof(Host), "synthetic-host", host), .. cpus]);
        var node = new InfraTreeNode
        {
            Kind = InfraNodeKind.Host, OpaqueRef = "synthetic-host",
            Server = new ServerNode { Connection = connection }
        };
        var rows = GeneralSummaryBuilder.Build(node).ToDictionary(row => row.Label, row => row.Value);
        Assert.Empty(server.Requests);
        return rows;
    }
}
