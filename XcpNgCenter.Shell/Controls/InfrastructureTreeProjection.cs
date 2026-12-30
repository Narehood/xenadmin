using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using XcpNgCenter.Shell.ViewModels;

namespace XcpNgCenter.Shell.Controls;

/// <summary>
/// Projects a hierarchy of <see cref="InfraTreeNode"/> roots into the pre-order list of rows that are
/// currently visible (every ancestor expanded). The rows are the model nodes themselves, so a selection
/// binding can keep using node identity.
/// </summary>
/// <remarks>
/// The projection follows the model and never writes to it. It splices ranges into <see cref="Rows"/> on
/// <c>Children</c> collection changes (Add, Remove, Replace, Move and Reset), on <c>IsExpanded</c>
/// changes and on root changes. Each splice raises one range notification, so a virtualizing panel only
/// re-measures the viewport. A node never appears twice: a node that is attached somewhere else first
/// leaves its old position.
/// </remarks>
public sealed class InfrastructureTreeProjection : IDisposable
{
    private sealed class NodeInfo(InfraTreeNode? parent, int depth)
    {
        public InfraTreeNode? Parent = parent;
        public int Depth = depth;
    }

    private readonly ObservableCollection<InfraTreeNode> _roots;
    private readonly Dictionary<InfraTreeNode, NodeInfo> _info = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ObservableCollection<InfraTreeNode>, InfraTreeNode> _owners = new(ReferenceEqualityComparer.Instance);
    private bool _disposed;

    public InfrastructureTreeProjection(ObservableCollection<InfraTreeNode> roots)
    {
        _roots = roots;
        foreach (var root in roots)
            Attach(root, null, 0);
        Rows.ResetTo(FlattenAll());
        roots.CollectionChanged += OnRootsChanged;
    }

    /// <summary>Visible rows in pre-order.</summary>
    public VisibleRowList Rows { get; } = new();

    /// <summary>Raised before the projection applies one model notification.</summary>
    public event Action? Changing;

    /// <summary>Raised after one model notification has been applied, including all row splices.</summary>
    public event Action? Changed;

    /// <summary>Number of tracked model nodes, shown or not.</summary>
    public int TrackedNodes => _info.Count;

    public bool Contains(InfraTreeNode node) => _info.ContainsKey(node);

    /// <summary>Zero-based depth of a tracked node (roots are 0), or -1.</summary>
    public int DepthOf(InfraTreeNode node) => _info.TryGetValue(node, out var info) ? info.Depth : -1;

    public InfraTreeNode? ParentOf(InfraTreeNode node) => _info.TryGetValue(node, out var info) ? info.Parent : null;

    /// <summary>The siblings of a tracked node, including the node.</summary>
    public IList<InfraTreeNode> SiblingsOf(InfraTreeNode node)
        => ParentOf(node) is { } parent ? parent.Children : _roots;

    public int IndexOf(InfraTreeNode? node) => node == null ? -1 : Rows.IndexOf(node);

    /// <summary>True when the node is tracked and every ancestor is expanded.</summary>
    public bool IsShown(InfraTreeNode node)
    {
        if (!_info.TryGetValue(node, out var info))
            return false;
        while (info.Parent is { } parent)
        {
            if (!parent.IsExpanded || !_info.TryGetValue(parent, out info))
                return false;
        }
        return true;
    }

    /// <summary>The nearest shown node on the path from <paramref name="node"/> to its root.</summary>
    public InfraTreeNode? NearestShown(InfraTreeNode node)
    {
        InfraTreeNode? candidate = null;
        for (var current = (InfraTreeNode?)node; current != null; current = ParentOf(current))
        {
            if (!Contains(current))
                return null;
            // The highest collapsed ancestor hides everything below it.
            if (candidate == null || !current.IsExpanded)
                candidate = current;
        }
        return candidate != null && IsShown(candidate) ? candidate : null;
    }

    private List<InfraTreeNode> FlattenAll()
    {
        var list = new List<InfraTreeNode>(Math.Max(_roots.Count, Rows.Count));
        foreach (var root in _roots)
            Flatten(root, list);
        return list;
    }

    private static void Flatten(InfraTreeNode node, List<InfraTreeNode> into)
    {
        // Iterative pre-order walk: deep trees must not grow the stack.
        var stack = new Stack<(InfraTreeNode Node, int Next)>();
        into.Add(node);
        if (node.IsExpanded && node.Children.Count > 0)
            stack.Push((node, 0));
        while (stack.Count > 0)
        {
            var (parent, next) = stack.Pop();
            if (next >= parent.Children.Count)
                continue;
            stack.Push((parent, next + 1));
            var child = parent.Children[next];
            into.Add(child);
            if (child.IsExpanded && child.Children.Count > 0)
                stack.Push((child, 0));
        }
    }

    private void Attach(InfraTreeNode node, InfraTreeNode? parent, int depth)
    {
        if (_info.TryGetValue(node, out var existing))
        {
            // Same node re-attached (for example after a Reset): refresh its position only.
            existing.Parent = parent;
            existing.Depth = depth;
        }
        else
        {
            _info[node] = new NodeInfo(parent, depth);
            _owners[node.Children] = node;
            node.PropertyChanged += OnNodePropertyChanged;
            node.Children.CollectionChanged += OnChildrenChanged;
        }
        foreach (var child in node.Children)
            Attach(child, node, depth + 1);
    }

    private void Detach(InfraTreeNode node)
    {
        if (!_info.Remove(node))
            return;
        _owners.Remove(node.Children);
        node.PropertyChanged -= OnNodePropertyChanged;
        node.Children.CollectionChanged -= OnChildrenChanged;
        foreach (var child in node.Children)
        {
            // Only detach children that still belong to this node.
            if (_info.TryGetValue(child, out var info) && ReferenceEquals(info.Parent, node))
                Detach(child);
        }
    }

    /// <summary>Index just past the shown subtree that starts at <paramref name="start"/>.</summary>
    private int SubtreeEnd(int start)
    {
        var depth = DepthOf(Rows[start]);
        var end = start + 1;
        while (end < Rows.Count && DepthOf(Rows[end]) > depth)
            end++;
        return end;
    }

    private void RemoveRows(int start, int count)
    {
        if (count <= 0)
            return;
        Rows.RemoveRange(start, count);
    }

    private void InsertRows(int index, List<InfraTreeNode> rows)
    {
        if (rows.Count == 0)
            return;
        Rows.InsertRange(index, rows);
    }

    private void ResetRows(List<InfraTreeNode> rows)
    {
        Rows.ResetTo(rows);
    }

    /// <summary>Removes the shown rows of a node and its subtree, wherever they currently are.</summary>
    private void RemoveShownSubtree(InfraTreeNode node)
    {
        var at = Rows.IndexOf(node);
        if (at >= 0)
            RemoveRows(at, SubtreeEnd(at) - at);
    }

    private void OnNodePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(InfraTreeNode.IsExpanded))
            return;
        Changing?.Invoke();
        try { ApplyNodePropertyChanged(sender, e); }
        finally { Changed?.Invoke(); }
    }

    private void ApplyNodePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not InfraTreeNode node || !IsShown(node))
            return;
        var at = Rows.IndexOf(node);
        if (at < 0)
        {
            Resync();
            return;
        }
        var depth = DepthOf(node);
        var hasShownChildren = at + 1 < Rows.Count && DepthOf(Rows[at + 1]) > depth;
        if (node.IsExpanded)
        {
            if (hasShownChildren)
                return;
            var list = new List<InfraTreeNode>();
            foreach (var child in node.Children)
                Flatten(child, list);
            InsertRows(at + 1, list);
        }
        else if (hasShownChildren)
        {
            RemoveRows(at + 1, SubtreeEnd(at) - at - 1);
        }
    }

    /// <summary>Row index at which child <paramref name="index"/> of a shown, expanded parent starts.</summary>
    private int InsertionPoint(InfraTreeNode? parent, IList<InfraTreeNode> siblings, int index)
    {
        if (index > 0)
        {
            // Appending after a leaf or collapsed last row (saved servers at startup) needs no scan.
            if (Rows.Count > 0 && ReferenceEquals(Rows[^1], siblings[index - 1]))
                return Rows.Count;
            var previous = Rows.IndexOf(siblings[index - 1]);
            return previous < 0 ? -1 : SubtreeEnd(previous);
        }
        if (parent == null)
            return 0;
        var at = Rows.IndexOf(parent);
        return at < 0 ? -1 : at + 1;
    }

    private void OnChildrenChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        Changing?.Invoke();
        try { ApplyChildrenChanged(sender, e); }
        finally { Changed?.Invoke(); }
    }

    private void ApplyChildrenChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (sender is not ObservableCollection<InfraTreeNode> children || !_owners.TryGetValue(children, out var parent))
            return;
        ApplyChange(parent, children, DepthOf(parent) + 1, parent.IsExpanded && IsShown(parent), e);
    }

    private void OnRootsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        Changing?.Invoke();
        try { ApplyRootsChanged(sender, e); }
        finally { Changed?.Invoke(); }
    }

    private void ApplyRootsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            var current = new HashSet<InfraTreeNode>(_roots, ReferenceEqualityComparer.Instance);
            foreach (var stale in _info.Where(pair => pair.Value.Parent == null && !current.Contains(pair.Key))
                         .Select(pair => pair.Key).ToList())
                Detach(stale);
            foreach (var root in _roots)
                Attach(root, null, 0);
            ResetRows(FlattenAll());
            return;
        }
        ApplyChange(null, _roots, 0, visible: true, e);
    }

    private void ApplyChange(InfraTreeNode? parent, IList<InfraTreeNode> siblings, int depth, bool visible,
        NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Move:
                if (!visible || e.OldItems == null)
                    return;
                foreach (InfraTreeNode moved in e.OldItems)
                    RemoveShownSubtree(moved);
                InsertNew(parent, siblings, e.NewStartingIndex, e.OldItems, visible, attach: false, depth);
                return;
            case NotifyCollectionChangedAction.Add:
            case NotifyCollectionChangedAction.Remove:
            case NotifyCollectionChangedAction.Replace:
                if (e.OldItems != null)
                {
                    foreach (InfraTreeNode old in e.OldItems)
                    {
                        // A node removed here may already be attached elsewhere by a move.
                        if (!_info.TryGetValue(old, out var info) || !ReferenceEquals(info.Parent, parent))
                            continue;
                        if (visible)
                            RemoveShownSubtree(old);
                        Detach(old);
                    }
                }
                if (e.NewItems != null)
                    InsertNew(parent, siblings, e.NewStartingIndex, e.NewItems, visible, attach: true, depth);
                return;
            case NotifyCollectionChangedAction.Reset:
                ResetChildren(parent!, depth, visible);
                return;
        }
    }

    private void InsertNew(InfraTreeNode? parent, IList<InfraTreeNode> siblings, int index, IList items, bool visible,
        bool attach, int depth)
    {
        if (index < 0)
        {
            Resync();
            return;
        }
        foreach (InfraTreeNode node in items)
        {
            if (attach)
            {
                if (_info.TryGetValue(node, out var info) && !ReferenceEquals(info.Parent, parent))
                {
                    // Still attached under another parent: leave that position first, so the node is
                    // never shown twice.
                    RemoveShownSubtree(node);
                    Detach(node);
                }
                Attach(node, parent, depth);
            }
            if (visible)
            {
                var at = InsertionPoint(parent, siblings, index);
                if (at < 0)
                {
                    Resync();
                    return;
                }
                var list = new List<InfraTreeNode>();
                Flatten(node, list);
                InsertRows(at, list);
            }
            index++;
        }
    }

    private void ResetChildren(InfraTreeNode parent, int depth, bool visible)
    {
        if (visible)
        {
            var at = Rows.IndexOf(parent);
            if (at >= 0)
                RemoveRows(at + 1, SubtreeEnd(at) - at - 1);
        }
        var current = new HashSet<InfraTreeNode>(parent.Children, ReferenceEqualityComparer.Instance);
        foreach (var stale in _info.Where(pair => ReferenceEquals(pair.Value.Parent, parent) && !current.Contains(pair.Key))
                     .Select(pair => pair.Key).ToList())
            Detach(stale);
        foreach (var child in parent.Children)
        {
            if (_info.TryGetValue(child, out var info) && !ReferenceEquals(info.Parent, parent))
            {
                RemoveShownSubtree(child);
                Detach(child);
            }
            Attach(child, parent, depth);
        }
        if (visible)
        {
            var at = Rows.IndexOf(parent);
            if (at < 0)
            {
                Resync();
                return;
            }
            var list = new List<InfraTreeNode>();
            foreach (var child in parent.Children)
                Flatten(child, list);
            InsertRows(at + 1, list);
        }
    }

    /// <summary>Last-resort recovery if the model ever reports a change the projection cannot place.</summary>
    private void Resync()
    {
        foreach (var node in _info.Keys.ToList())
        {
            node.PropertyChanged -= OnNodePropertyChanged;
            node.Children.CollectionChanged -= OnChildrenChanged;
        }
        _info.Clear();
        _owners.Clear();
        foreach (var root in _roots)
            Attach(root, null, 0);
        ResetRows(FlattenAll());
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _roots.CollectionChanged -= OnRootsChanged;
        foreach (var node in _info.Keys)
        {
            node.PropertyChanged -= OnNodePropertyChanged;
            node.Children.CollectionChanged -= OnChildrenChanged;
        }
        _info.Clear();
        _owners.Clear();
    }
}

/// <summary>Read-only list of visible rows that raises one notification per range splice.</summary>
public sealed class VisibleRowList : IList, IReadOnlyList<InfraTreeNode>, INotifyCollectionChanged, INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs CountChanged = new(nameof(Count));
    private static readonly PropertyChangedEventArgs IndexerChanged = new("Item[]");
    private readonly List<InfraTreeNode> _items = new();

    public event NotifyCollectionChangedEventHandler? CollectionChanged;
    public event PropertyChangedEventHandler? PropertyChanged;

    public int Count => _items.Count;

    public InfraTreeNode this[int index] => _items[index];

    public int IndexOf(InfraTreeNode node)
    {
        for (var i = 0; i < _items.Count; i++)
        {
            if (ReferenceEquals(_items[i], node))
                return i;
        }
        return -1;
    }

    internal void InsertRange(int index, List<InfraTreeNode> items)
    {
        _items.InsertRange(index, items);
        CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, items, index));
        Notify();
    }

    internal void RemoveRange(int index, int count)
    {
        var removed = _items.GetRange(index, count);
        _items.RemoveRange(index, count);
        CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, removed, index));
        Notify();
    }

    internal void ResetTo(List<InfraTreeNode> items)
    {
        _items.Clear();
        _items.AddRange(items);
        CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        Notify();
    }

    private void Notify()
    {
        PropertyChanged?.Invoke(this, CountChanged);
        PropertyChanged?.Invoke(this, IndexerChanged);
    }

    public List<InfraTreeNode>.Enumerator GetEnumerator() => _items.GetEnumerator();
    IEnumerator<InfraTreeNode> IEnumerable<InfraTreeNode>.GetEnumerator() => _items.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();

    object? IList.this[int index]
    {
        get => _items[index];
        set => throw new NotSupportedException();
    }

    bool IList.IsFixedSize => false;
    bool IList.IsReadOnly => true;
    bool ICollection.IsSynchronized => false;
    object ICollection.SyncRoot => this;
    int IList.Add(object? value) => throw new NotSupportedException();
    void IList.Clear() => throw new NotSupportedException();
    bool IList.Contains(object? value) => value is InfraTreeNode node && IndexOf(node) >= 0;
    int IList.IndexOf(object? value) => value is InfraTreeNode node ? IndexOf(node) : -1;
    void IList.Insert(int index, object? value) => throw new NotSupportedException();
    void IList.Remove(object? value) => throw new NotSupportedException();
    void IList.RemoveAt(int index) => throw new NotSupportedException();
    void ICollection.CopyTo(Array array, int index) => ((ICollection)_items).CopyTo(array, index);
}
