using CommunityToolkit.Mvvm.ComponentModel;
using XenAdmin;
using XenAdmin.Core;
using XenAdmin.Network;
using XenAPI;
using XcpNgCenter.Shell.Services;

namespace XcpNgCenter.Shell.ViewModels;

public enum InventoryMode { Search, Health, Bulk }

public sealed partial class InventoryRow : ObservableObject
{
    public required InfraTreeNode Node { get; init; }
    internal IXenConnection? Connection { get; init; }
    internal string? Uuid { get; init; }
    internal string? NetworkRef { get; init; }
    internal string? FavoriteKey => NetworkRef == null && Node.Kind is InfraNodeKind.Host or InfraNodeKind.Vm
        && !string.IsNullOrWhiteSpace(Uuid) ? $"{Node.Kind}:{Uuid}" : null;

    public required string Title { get; init; }
    public required string Scope { get; init; }
    public string Kind => NetworkRef != null ? "Network" : Node.KindLabel;
    public string Summary { get; init; } = "";
    public bool NeedsAttention { get; init; }
    public double? Utilization { get; init; }
    public double Usage => Utilization ?? 0;
    public bool HasUsage => Utilization.HasValue;
    public bool Bulk { get; init; }
    public bool CanFavorite => FavoriteKey != null && !Bulk;

    [ObservableProperty] private bool _selected;
    [ObservableProperty] private string _outcome = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Star))] private bool _favorite;
    public string Star => Favorite ? "★" : "☆";

    internal bool Matches(string text) =>
        Title.Contains(text, StringComparison.OrdinalIgnoreCase) || Kind.Contains(text, StringComparison.OrdinalIgnoreCase)
        || Scope.Contains(text, StringComparison.OrdinalIgnoreCase) || Summary.Contains(text, StringComparison.OrdinalIgnoreCase);

    internal VM? CurrentVm()
    {
        if (Node.Kind != InfraNodeKind.Vm || Node.OpaqueRef == null || Connection is not { IsConnected: true }
            || !ReferenceEquals(Node.Server?.Connection, Connection) || string.IsNullOrWhiteSpace(Uuid)) return null;
        var vm = Connection.Resolve(new XenRef<VM>(Node.OpaqueRef));
        return vm?.uuid == Uuid && vm.IsRealVm() && IdentifierPrivacy.VmName(Helpers.GetName(vm)) == Title ? vm : null;
    }

    internal static double? Percent(long used, long total) =>
        total <= 0 || used < 0 ? null : Math.Clamp(100d * used / total, 0, 100);

    internal static IEnumerable<InventoryRow> Read(IEnumerable<InfraTreeNode> roots, InventoryMode mode)
    {
        foreach (var root in roots)
        {
            var conn = root.Server?.Connection;
            if (conn is not { IsConnected: true })
            {
                if (mode != InventoryMode.Bulk)
                    yield return new InventoryRow
                    {
                        Node = root, Connection = conn, Title = IdentifierPrivacy.ServerName(root.Server?.Name),
                        Scope = IdentifierPrivacy.Address(root.Server?.Address), Summary = root.Server?.IsConnecting == true
                            ? "Connecting…" : "Disconnected", NeedsAttention = true
                    };
                continue;
            }

            foreach (var node in Flatten(root))
            {
                if (node.Kind == InfraNodeKind.Group || node.OpaqueRef == null) continue;
                if (mode == InventoryMode.Bulk && node.Kind != InfraNodeKind.Vm) continue;
                if (mode == InventoryMode.Health && node.Kind is not (InfraNodeKind.Host or InfraNodeKind.Storage)) continue;
                var reference = node.OpaqueRef;
                var host = node.Kind == InfraNodeKind.Host ? conn.Resolve(new XenRef<Host>(reference)) : null;
                var vm = node.Kind == InfraNodeKind.Vm ? conn.Resolve(new XenRef<VM>(reference)) : null;
                var sr = node.Kind == InfraNodeKind.Storage ? conn.Resolve(new XenRef<SR>(reference)) : null;
                var description = node.Detail;
                var attention = false;
                double? utilization = null;
                if (mode == InventoryMode.Health)
                {
                    if (host != null)
                    {
                        var metrics = conn.Resolve(host.metrics);
                        if (metrics is { live: true, memory_total: > 0, memory_free: >= 0 })
                            utilization = Percent(metrics.memory_total - metrics.memory_free, metrics.memory_total);
                        attention = !host.enabled || metrics?.live != true || node.StatusTooltip != "Connected";
                        description = node.StatusTooltip + (utilization.HasValue
                            ? $" · {utilization:F0}% memory used" : " · Memory unavailable");
                    }
                    else if (sr != null)
                    {
                        utilization = Percent(sr.physical_utilisation, sr.physical_size);
                        attention = sr.IsDetached() || sr.IsBroken() || !sr.MultipathAOK();
                        description = node.StatusTooltip + (utilization.HasValue
                            ? $" · {utilization:F0}% used · {Util.DiskSizeString(sr.FreeSpace(), 1)} free"
                            : " · Capacity unavailable");
                    }
                    else { description = "Metrics unavailable"; attention = true; }
                    attention |= utilization == null || utilization >= 90;
                }
                yield return new InventoryRow
                {
                    Node = node, Connection = conn, Uuid = vm?.uuid ?? host?.uuid ?? sr?.uuid,
                    Title = node.Title, Scope = root.Title, Summary = description, NeedsAttention = attention,
                    Utilization = utilization, Bulk = mode == InventoryMode.Bulk
                };
            }

            if (mode == InventoryMode.Search)
                foreach (var network in conn.Cache.Networks.Where(n => n.Show(false)))
                    yield return new InventoryRow
                    {
                        Node = root, Connection = conn, Title = Helpers.GetName(network), Scope = root.Title,
                        NetworkRef = network.opaque_ref, Summary = "Open the Network tab", Uuid = network.uuid
                    };
        }
    }

    private static IEnumerable<InfraTreeNode> Flatten(InfraTreeNode node)
    {
        yield return node;
        foreach (var child in node.Children)
            foreach (var descendant in Flatten(child)) yield return descendant;
    }
}
