using XenAdmin.Core;
using XenAdmin.Network;
using XenAPI;
using XcpNgCenter.Shell.Services;
using XcpNgCenter.Shell.ViewModels;
using Xunit;
using Network = XenAPI.Network;

namespace XcpNgCenter.Shell.Tests;

public sealed class NetworkSummaryTests
{
    [Fact]
    public void PoolBindingsDoNotCopyTheWholeInventoryPerRowOrPlanHiddenBonds()
    {
        using var connection = new SummaryConnection();
        const int hosts = 4, networks = 16;
        connection.Add("pool", new Pool { master = new("host-2") });
        for (var h = 0; h < hosts; h++)
        {
            connection.Add($"metrics-{h}", new Host_metrics { live = true });
            connection.Add($"host-{h}", new Host
            {
                enabled = true, metrics = new($"metrics-{h}"), name_label = $"Host {h}",
                PIFs = Enumerable.Range(0, networks).Select(n => new XenRef<PIF>($"p-{h}-{n}")).ToList()
            });
        }
        for (var n = 0; n < networks; n++)
        {
            connection.Add($"net-{n}", new Network
            {
                name_label = $"Network {n}", VIFs = [new($"v-{n}")],
                PIFs = Enumerable.Range(0, hosts).Select(h => new XenRef<PIF>($"p-{h}-{n}")).ToList()
            });
            for (var h = 0; h < hosts; h++)
                connection.Add($"p-{h}-{n}", new PIF
                {
                    host = new($"host-{h}"), network = new($"net-{n}"), device = "eth0",
                    managed = true, management = n == 0, VLAN = n == 0 ? -1 : n
                });
            connection.Add($"vm-{n}", new VM { power_state = vm_power_state.Halted, VIFs = [new($"v-{n}")] });
            connection.Add($"v-{n}", new VIF { VM = new($"vm-{n}"), network = new($"net-{n}") });
        }

        var summary = NetworkSummaryBuilder.Build(connection.Pool);
        Assert.Equal(hosts, summary.Management.Count);
        Assert.StartsWith("Host 2", summary.Management[0].Primary);
        Assert.Equal(networks, summary.Networks.Count);
        foreach (var row in summary.Networks)
        {
            Assert.True(row.CanEdit);
            Assert.Null(row.EditError);
            Assert.False(row.CanRemove);
            Assert.NotNull(row.RemoveError);
            Assert.False(row.CanToggle);
            // Both hidden buttons still bind their visibility, enablement and tooltip.
            for (var button = 0; button < 2; button++)
            {
                Assert.False(row.IsBond);
                Assert.False(row.CanManageBond);
                _ = row.BondError;
            }
        }

        // One pool lookup per host for coordinator ordering, plus a fixed number
        // of inventory accesses for the summary and all its button bindings.
        Assert.InRange(connection.CacheReads, 1, hosts + 6);

        var host = new InfraTreeNode { Kind = InfraNodeKind.Host, OpaqueRef = "host-1", Server = connection.Pool.Server };
        var selected = NetworkSummaryBuilder.Build(host);
        Assert.StartsWith("Host 1", Assert.Single(selected.Management).Primary);
        Assert.Equal(networks, selected.Networks.Count);
    }

    [Fact]
    public void RefreshUsesForwardLinksEvenWhenReverseListsAreMissingOrDuplicated()
    {
        using var connection = new SummaryConnection();
        var network = connection.Add("net", new Network { name_label = "VLAN 10", PIFs = [new("p")] });
        connection.Add("p", new PIF { device = "eth0", network = new("net"), managed = true, VLAN = 10 });
        var node = connection.Pool;
        NetworkItemRow Refresh()
        {
            var row = Assert.Single(NetworkSummaryBuilder.Build(node).Networks);
            Assert.Same(network, row.Target);
            Assert.Equal(NetworkManagement.EditNetworkError(network), row.EditError);
            Assert.Equal(NetworkManagement.RemoveNetworkError(network), row.RemoveError);
            return row;
        }

        Assert.True(Refresh().CanRemove);
        var cluster = connection.Add("cluster", new Cluster_host { PIF = new("p") });
        Assert.Contains("cluster", Refresh().RemoveError);
        cluster.PIF = new("elsewhere");
        var stopped = connection.Add("vif", new VIF { network = new("net") });
        Assert.Contains("stopped VMs", Refresh().RemoveError);
        stopped.currently_attached = true;
        Assert.Contains("Disconnect", Refresh().RemoveError);
        stopped.network = new("elsewhere");
        network.VIFs = [new("unresolved")];
        Assert.Contains("stopped VMs", Refresh().RemoveError);
        network.VIFs = [];
        var hidden = connection.Add("other", new PIF
        {
            network = new("net"), managed = false, VLAN = 10, management = true, bond_master_of = [new("missing")]
        });
        Assert.Contains("incomplete", Refresh().RemoveError);
        network.PIFs = [new("p"), new("p")];
        var partial = Refresh();
        Assert.Contains("Management", partial.RemoveError);
        Assert.True(partial.IsBond);
        Assert.False(partial.CanManageBond);
        Assert.Equal(BondManagement.ExistingError(network), partial.BondError);
        network.PIFs = [new("p"), new("other")];
        Assert.Empty(NetworkSummaryBuilder.Build(node).Networks);
        hidden.managed = true;
        hidden.other_config = new() { ["HideFromXenCenter"] = "true" };
        Assert.Empty(NetworkSummaryBuilder.Build(node).Networks);
    }

    [Fact]
    public void UnresolvedSriovNetworkShowsTheSpecializedRemovalReason()
    {
        using var connection = new SummaryConnection();
        var network = connection.Add("net", new Network { name_label = "SR-IOV", PIFs = [new("logical")] });
        connection.Add("logical", new PIF
        {
            network = new("net"), managed = true, VLAN = -1, sriov_logical_PIF_of = [new("missing")]
        });
        var row = Assert.Single(NetworkSummaryBuilder.Build(connection.Pool).Networks);
        Assert.False(row.CanRemove);
        Assert.Equal(SriovNetworkManagement.RemovalError(network), row.RemoveError);
        Assert.NotEqual(NetworkManagement.RemoveNetworkError(network), row.RemoveError);
    }

    [Fact]
    public void DisconnectAndReattachDoNotReuseActionStateForTheSameReference()
    {
        using var first = new SummaryConnection();
        var network = first.Add("net", new Network { name_label = "Private", MTU = 1500 });
        var node = first.Pool;
        var row = Assert.Single(NetworkSummaryBuilder.Build(node).Networks);
        Assert.True(row.CanRemove);
        var worker = ShellNetworkAction.SaveNetwork(first, new("net", "Renamed", "", "", true, "1500", false, null, ""));
        network.Locked = true;
        using var server = new JsonRpcTransportTests.RpcServer();
        var session = new Session(server.Url);
        using var client = session.JsonRpcClient;
        var rejection = Assert.Throws<InvalidOperationException>(() => worker.RunSync(session));
        Assert.Equal(NetworkManagement.EditNetworkError(network), rejection.Message);
        Assert.Empty(server.Requests);
        Assert.False(Assert.Single(NetworkSummaryBuilder.Build(node).Networks).CanEdit);
        first.Connected = false;
        Assert.Empty(NetworkSummaryBuilder.Build(node).Networks);

        using var second = new SummaryConnection();
        var replacement = second.Add("net", new Network { name_label = "Other", VIFs = [new("missing")] });
        node.Server!.Connection = second;
        var current = Assert.Single(NetworkSummaryBuilder.Build(node).Networks);
        Assert.Same(network, row.Target);
        Assert.Same(replacement, current.Target);
        Assert.True(current.CanEdit);
        Assert.False(current.CanRemove);
    }

    private sealed class SummaryConnection : XenConnection, IXenConnection
    {
        public InfraTreeNode Pool => new() { Kind = InfraNodeKind.Pool, Server = new() { Connection = this } };
        public bool Connected { get; set; } = true;
        public int CacheReads { get; private set; }
        bool IXenConnection.IsConnected => Connected;
        // Count inventory accesses through IXenConnection, leaving indexed Resolve calls alone.
        ICache IXenConnection.Cache { get { CacheReads++; return Cache; } }

        public T Add<T>(string reference, T value) where T : XenObject<T>
        {
            Cache.UpdateFrom(this, [new ObjectChange(typeof(T), reference, value)]);
            return Resolve(new XenRef<T>(reference));
        }
    }
}
