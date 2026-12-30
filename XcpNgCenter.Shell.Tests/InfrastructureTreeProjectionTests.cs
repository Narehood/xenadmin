using System.Collections.ObjectModel;
using System.Collections.Specialized;
using XcpNgCenter.Shell.Controls;
using XcpNgCenter.Shell.Services;
using XcpNgCenter.Shell.ViewModels;
using Xunit;

namespace XcpNgCenter.Shell.Tests;

public sealed class InfrastructureTreeProjectionTests
{
    [Fact]
    public void NestedMovesReplacementsResetsAndHiddenMutationsKeepPreorderAndIdentity()
    {
        var a = Node("a", Node("a1", Node("a11")), Node("a2"));
        var b = Node("b", Node("b1"));
        var roots = new ResettableRoots { a, b };
        using var projection = new InfrastructureTreeProjection(roots);
        void Check() => AssertMatchesModel(projection, roots);
        Check();
        a.Children.Move(0, 1); Check();
        roots.Move(0, 1); Check();
        a.Children[0] = Node("replacement", Node("nested")); Check();
        a.IsExpanded = false; Check();
        a.Children.Add(Node("hidden", Node("deep"))); Check();
        a.Children.Move(0, 2); Check();
        a.Children[0].IsExpanded = false; Check();
        a.IsExpanded = true; Check();
        var moved = a.Children[1];
        a.Children.Remove(moved); Check();
        b.Children.Insert(0, moved); Check();
        b.Children.Clear(); Check();
        b.Children.Add(moved); Check();
        // Inserted under its new parent before it leaves the old one: shown once, at the new place.
        a.Children.Add(moved);
        Assert.Same(a, projection.ParentOf(moved));
        Assert.Single(projection.Rows, row => ReferenceEquals(row, moved));
        b.Children.Remove(moved); Check();
        roots[0] = Node("replacement root", Node("new child")); Check();
        roots.ResetTo(roots.Reverse().ToArray()); Check();
        roots.Clear(); Check();
        // Removed nodes must have no remaining subscriptions.
        a.Children.Add(Node("detached"));
        a.IsExpanded = false;
        Assert.Empty(projection.Rows);
        Assert.Equal(0, projection.TrackedNodes);
    }

    [Fact]
    public void ExpansionAndCollapsePublishOneRangeAndDisposeStopsObservation()
    {
        var root = Node("root", Enumerable.Range(0, 5000).Select(i => Node(i.ToString())).ToArray());
        root.IsExpanded = false;
        var roots = new ObservableCollection<InfraTreeNode> { root };
        var projection = new InfrastructureTreeProjection(roots);
        var events = new List<NotifyCollectionChangedEventArgs>();
        projection.Rows.CollectionChanged += (_, e) => events.Add(e);
        root.IsExpanded = true;
        Assert.Single(events);
        Assert.Equal(5000, events[0].NewItems!.Count);
        Assert.Equal(5001, projection.Rows.Count);
        events.Clear();
        root.IsExpanded = false;
        Assert.Single(events);
        Assert.Equal(5000, events[0].OldItems!.Count);
        projection.Dispose();
        events.Clear();
        roots.Add(Node("after disposal"));
        root.IsExpanded = true;
        Assert.Empty(events);
    }

    [Fact]
    public void UpdaterMigrationNewGroupAndRemovalNeverShowANodeTwice()
    {
        var server = new ServerNode();
        InfraTreeNode Infra(InfraNodeKind kind, string? reference, string title, params InfraTreeNode[] children)
        {
            var node = new InfraTreeNode { Kind = kind, OpaqueRef = reference, Title = title, Server = server };
            foreach (var child in children) node.Children.Add(child);
            return node;
        }
        // vm0 moves between hosts; vm1 moves between host 0 and a group that is new in the refresh.
        InfraTreeNode Incoming(string vm0Host, bool withGroup)
        {
            var h0 = Infra(InfraNodeKind.Host, "h0", "Host 0");
            var h1 = Infra(InfraNodeKind.Host, "h1", "Host 1");
            (vm0Host == "h0" ? h0 : h1).Children.Add(Infra(InfraNodeKind.Vm, "vm0", "VM 0"));
            var vm1 = Infra(InfraNodeKind.Vm, "vm1", "VM 1");
            if (!withGroup) h0.Children.Add(vm1);
            return Infra(InfraNodeKind.Pool, "pool", "Pool", h0, h1, withGroup
                ? Infra(InfraNodeKind.Group, null, "Other VMs", vm1)
                : Infra(InfraNodeKind.Storage, "sr", "Storage"));
        }

        var root = InfrastructureTreeUpdater.Apply(Infra(InfraNodeKind.Pool, "pool", "Pool"), Incoming("h0", false));
        var roots = new ObservableCollection<InfraTreeNode> { root };
        using var projection = new InfrastructureTreeProjection(roots);
        var vm0 = root.Children[0].Children[0];
        var duplicates = 0;
        projection.Rows.CollectionChanged += (_, _) =>
            duplicates += projection.Rows.Count - projection.Rows.Distinct().Count();

        // Moves remove from the old host before the insert; the new group is filled before it is attached.
        Assert.Same(root, InfrastructureTreeUpdater.Apply(root, Incoming("h1", withGroup: true)));
        AssertMatchesModel(projection, roots);
        Assert.Same(vm0, root.Children[1].Children[0]);
        Assert.Same(root.Children[1], projection.ParentOf(vm0));
        root.Children[1].IsExpanded = false;
        Assert.Same(root, InfrastructureTreeUpdater.Apply(root, Incoming("h0", withGroup: false)));
        AssertMatchesModel(projection, roots);
        Assert.Same(vm0, root.Children[0].Children[0]);
        Assert.Equal(0, duplicates);
    }

    internal static InfraTreeNode Node(string title, params InfraTreeNode[] children)
    {
        var node = new InfraTreeNode { Title = title, Subtitle = "Details", Kind = InfraNodeKind.Group };
        foreach (var child in children) node.Children.Add(child);
        return node;
    }

    private static void AssertMatchesModel(InfrastructureTreeProjection projection, IEnumerable<InfraTreeNode> roots)
    {
        var expected = Walk(roots).ToArray();
        Assert.Equal(expected, projection.Rows.ToArray());
        Assert.Equal(expected.Length, projection.Rows.Distinct().Count());
        Assert.Equal(All(roots).Count(), projection.TrackedNodes);
        foreach (var (node, parent, depth) in Hierarchy(roots, null, 0))
        {
            Assert.Same(parent, projection.ParentOf(node));
            Assert.Equal(depth, projection.DepthOf(node));
        }
    }

    private static IEnumerable<InfraTreeNode> Walk(IEnumerable<InfraTreeNode> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            if (node.IsExpanded)
                foreach (var child in Walk(node.Children)) yield return child;
        }
    }

    private static IEnumerable<InfraTreeNode> All(IEnumerable<InfraTreeNode> nodes)
        => Hierarchy(nodes, null, 0).Select(n => n.Node);

    private static IEnumerable<(InfraTreeNode Node, InfraTreeNode? Parent, int Depth)> Hierarchy(
        IEnumerable<InfraTreeNode> nodes, InfraTreeNode? parent, int depth)
    {
        foreach (var node in nodes)
        {
            yield return (node, parent, depth);
            foreach (var child in Hierarchy(node.Children, node, depth + 1)) yield return child;
        }
    }

    private sealed class ResettableRoots : ObservableCollection<InfraTreeNode>
    {
        public void ResetTo(InfraTreeNode[] roots)
        {
            Items.Clear();
            foreach (var root in roots) Items.Add(root);
            OnCollectionChanged(new(NotifyCollectionChangedAction.Reset));
        }
    }
}
