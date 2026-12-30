using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using XcpNgCenter.Shell.ViewModels;

namespace XcpNgCenter.Shell.Controls;

/// <summary>
/// The infrastructure tree. The model stays hierarchical, but the control shows the visible rows of
/// <see cref="InfrastructureTreeProjection"/> in a virtualizing list, so only rows in the viewport have
/// containers. Expansion is model state (<see cref="InfraTreeNode.IsExpanded"/>).
/// </summary>
/// <remarks>
/// <see cref="SelectedNode"/> is the model pin. Unlike <c>ListBox.SelectedItem</c>, it is kept while the
/// pinned row is hidden by a collapsed ancestor or detached during a move, and the row is selected again
/// when it reappears. The control never writes a hidden node, or null, to <see cref="SelectedNode"/>.
/// </remarks>
public sealed class InfrastructureTree : ListBox
{
    /// <summary>Every row has this height, so offsets map exactly to row indexes.</summary>
    public const double RowHeight = 33;

    /// <summary>Horizontal indent per level, as in the Fluent tree view.</summary>
    public const double IndentWidth = 16;

    public static readonly StyledProperty<ObservableCollection<InfraTreeNode>?> RootsProperty =
        AvaloniaProperty.Register<InfrastructureTree, ObservableCollection<InfraTreeNode>?>(nameof(Roots));

    public static readonly StyledProperty<InfraTreeNode?> SelectedNodeProperty =
        AvaloniaProperty.Register<InfrastructureTree, InfraTreeNode?>(nameof(SelectedNode),
            defaultBindingMode: BindingMode.TwoWay);

    private InfrastructureTreeProjection? _projection;
    private bool _syncing;
    private bool _changing;
    private bool _resyncPosted;
    private bool _restoreFocus;
    private bool _parkingFocus;
    private long _selectionScrollVersion;

    public InfrastructureTree()
    {
        ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel());
        // Scrolling to the pinned node is done here: it must also work when the row reappears.
        AutoScrollToSelectedItem = false;
        SelectionMode = SelectionMode.Single;
        // Before ListBoxItem and ListBox, whose navigation needs realized containers.
        AddHandler(KeyDownEvent, OnTreeKeyDown, RoutingStrategies.Tunnel);
        AddHandler(DoubleTappedEvent, OnRowDoubleTapped);
    }

    protected override Type StyleKeyOverride => typeof(ListBox);

    public ObservableCollection<InfraTreeNode>? Roots
    {
        get => GetValue(RootsProperty);
        set => SetValue(RootsProperty, value);
    }

    /// <summary>The selected model node. It may be hidden by a collapsed ancestor.</summary>
    public InfraTreeNode? SelectedNode
    {
        get => GetValue(SelectedNodeProperty);
        set => SetValue(SelectedNodeProperty, value);
    }

    /// <summary>The visible rows, or null before <see cref="Roots"/> is set or while detached.</summary>
    public InfrastructureTreeProjection? Projection => _projection;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == RootsProperty)
        {
            ResetProjection();
        }
        else if (change.Property == SelectedNodeProperty)
        {
            SyncSelection(scroll: true);
        }
        else if (change.Property == ItemTemplateProperty)
        {
            // Rows keep the content their template built, also in the recycle pool: use new rows.
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel());
        }
        else if (change.Property == SelectedItemProperty && !_syncing && !_changing)
        {
            if (SelectedItem is InfraTreeNode node)
                SetCurrentValue(SelectedNodeProperty, node);
            else if (SelectedNode != null)
                PostResync();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_projection == null)
            ResetProjection();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        // Model nodes outlive the window: drop the projection's subscriptions with it.
        ReleaseProjection();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        SyncSelection(scroll: true);
    }

    private void ReleaseProjection()
    {
        if (_projection == null)
            return;
        _projection.Changing -= OnProjectionChanging;
        _projection.Changed -= OnProjectionChanged;
        _projection.Dispose();
        _projection = null;
        _syncing = true;
        try { ItemsSource = null; }
        finally { _syncing = false; }
    }

    private void ResetProjection()
    {
        ReleaseProjection();
        if (Roots is not { } roots)
            return;
        _projection = new InfrastructureTreeProjection(roots);
        _projection.Changing += OnProjectionChanging;
        _projection.Changed += OnProjectionChanged;
        _syncing = true;
        try { ItemsSource = _projection.Rows; }
        finally { _syncing = false; }
        SyncSelection(scroll: true);
    }

    private void OnProjectionChanging() => _changing = true;

    private void OnProjectionChanged()
    {
        _changing = false;
        foreach (var container in GetRealizedContainers())
        {
            if (container is InfrastructureTreeItem row)
                RefreshRow(row);
        }
        // A collapse or a move can remove the pinned row; ListBox then clears SelectedItem, which is
        // ignored above. When the row is back (expanded again, or the move's insertion), select it.
        if (SelectedNode != null && !ReferenceEquals(SelectedItem, SelectedNode))
            SyncSelection(scroll: true);
    }

    private void PostResync()
    {
        // A user deselection (Ctrl+click). The model keeps its pin, so the row is selected again,
        // as the model's own pinned-selection restore did for the tree view.
        if (_resyncPosted)
            return;
        _resyncPosted = true;
        Dispatcher.UIThread.Post(() =>
        {
            _resyncPosted = false;
            if (SelectedItem == null)
                SyncSelection(scroll: false);
        });
    }

    private void SyncSelection(bool scroll)
    {
        var node = SelectedNode;
        var index = _projection?.IndexOf(node) ?? -1;
        _syncing = true;
        try { SetCurrentValue(SelectedItemProperty, index >= 0 ? node : null); }
        finally { _syncing = false; }
        if (index < 0)
            return;
        if (scroll)
        {
            // A deliberate selection or its reappearance wins over a scroll anchor captured earlier.
            _selectionScrollVersion++;
            ScrollIntoView(index);
        }
        if (_restoreFocus)
        {
            _restoreFocus = false;
            // Only take focus back if it stayed on the tree after the focused row went away.
            if (IsFocused)
                FocusRow(index);
        }
    }

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey)
    {
        var row = new InfrastructureTreeItem(this);
        // Build the row content once per container; it binds to the container's DataContext (the node).
        // ItemsControl clears a recycled container's local Content and ContentTemplate, which would build
        // the template again for every row scrolled into view. Template-priority values survive that and
        // stop ItemsControl from setting them, so recycling a row only rebinds it.
        if (ItemTemplate?.Build(item) is { } content)
        {
            row.SetValue(ContentControl.ContentTemplateProperty, null, BindingPriority.Template);
            row.SetValue(ContentControl.ContentProperty, content, BindingPriority.Template);
        }
        return row;
    }

    protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey)
        => NeedsContainer<InfrastructureTreeItem>(item, out recycleKey);

    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        base.PrepareContainerForItemOverride(container, item, index);
        RefreshRow((InfrastructureTreeItem)container);
    }

    protected override void ClearContainerForItemOverride(Control container)
    {
        // The focused row leaves the list (collapse, move, removal). Keep keyboard focus in the
        // tree and give it back to the selected row when that row is shown.
        if (container.IsKeyboardFocusWithin)
        {
            _restoreFocus = true;
            ParkFocus();
        }
        base.ClearContainerForItemOverride(container);
    }

    /// <summary>
    /// Holds keyboard focus on the list itself while no row can have it. The list is focusable only
    /// for that time, so Tab still moves to and from the rows as before.
    /// </summary>
    private void ParkFocus()
    {
        _parkingFocus = true;
        try
        {
            Focusable = true;
            Focus(NavigationMethod.Directional);
        }
        finally
        {
            _parkingFocus = false;
        }
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        if (!ReferenceEquals(e.Source, this))
            Focusable = false;
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        if (_parkingFocus || IsKeyboardFocusWithin)
            return;
        Focusable = false;
        _restoreFocus = false;
    }

    private void RefreshRow(InfrastructureTreeItem row)
    {
        if (row.Node is not { } node || _projection is not { } projection)
            return;
        var depth = Math.Max(0, projection.DepthOf(node));
        // The 1 px theme border (see MainWindow's ListBoxItem.infrastructure style) completes the row height.
        row.Padding = new Thickness(depth * IndentWidth, 0, 0, 0);
        row.HasChildren = node.Children.Count > 0;
        // Also without a peer: one created later, and the platform bridges, read these properties.
        var siblings = projection.SiblingsOf(node);
        AutomationProperties.SetPositionInSet(row, siblings.IndexOf(node) + 1);
        AutomationProperties.SetSizeOfSet(row, siblings.Count);
        (ControlAutomationPeer.FromElement(row) as InfrastructureTreeItemAutomationPeer)?.Refresh();
    }

    private void OnTreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _projection is not { } projection || projection.Rows.Count == 0)
            return;
        var subtree = e.KeyModifiers == KeyModifiers.Control;
        if (e.KeyModifiers != KeyModifiers.None && !(subtree && e.Key is Key.Left or Key.Right or Key.Enter))
            return;

        var rows = projection.Rows;
        var node = SelectedNode is { } selected ? projection.NearestShown(selected) : null;
        var at = projection.IndexOf(node);
        InfraTreeNode? next = null;
        if (node == null && e.Key is Key.Left or Key.Right or Key.Enter or Key.Add or Key.Subtract or Key.Multiply or Key.Divide)
        {
            // Nothing selected (or the pin is gone): start at the first row, as the tree view did.
            SetCurrentValue(SelectedNodeProperty, rows[0]);
            FocusRow(0);
            e.Handled = true;
            return;
        }
        switch (e.Key)
        {
            case Key.Down:
                next = rows[at < 0 ? 0 : Math.Min(at + 1, rows.Count - 1)];
                break;
            case Key.Up:
                next = rows[at < 0 ? 0 : Math.Max(at - 1, 0)];
                break;
            case Key.PageDown:
                next = rows[Math.Clamp(at + PageRows(), 0, rows.Count - 1)];
                break;
            case Key.PageUp:
                next = rows[Math.Clamp(at - PageRows(), 0, rows.Count - 1)];
                break;
            case Key.Home:
                next = rows[0];
                break;
            case Key.End:
                next = rows[^1];
                break;
            case Key.Right:
                // As in the tree view: expand, else move to the first child.
                if (!SetExpanded(node!, true, subtree) && node!.IsExpanded && node.Children.Count > 0)
                    next = node.Children[0];
                break;
            case Key.Left:
                // Collapse, else move to the parent.
                if (!SetExpanded(node!, false, subtree))
                    next = projection.ParentOf(node!);
                break;
            case Key.Enter when node!.Children.Count > 0:
                SetExpanded(node, !node.IsExpanded, subtree);
                break;
            case Key.Add:
                SetExpanded(node!, true, subtree: false);
                break;
            case Key.Subtract:
                SetExpanded(node!, false, subtree: false);
                break;
            case Key.Multiply:
                SetExpanded(node!, true, subtree: true);
                break;
            case Key.Divide:
                SetExpanded(node!, false, subtree: true);
                break;
            default:
                return;
        }
        e.Handled = true;
        if (next == null)
            return;
        SetCurrentValue(SelectedNodeProperty, next);
        FocusRow(projection.IndexOf(next));
    }

    private static void OnRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        // As on the tree view item's header: not from the chevron, which toggles on each click, nor
        // from the indent. The first click has selected the row; its node may differ after a recycle.
        if (e.Handled || e.Source is not Visual source
            || source.FindAncestorOfType<InfrastructureTreeItem>(includeSelf: true) is not { Node: { } node } row
            || node.Children.Count == 0 || source.FindAncestorOfType<Button>(includeSelf: true) is { } button
                && row.IsVisualAncestorOf(button)
            || e.GetPosition(row).X < row.BorderThickness.Left + row.Padding.Left)
            return;
        node.IsExpanded = !node.IsExpanded;
        e.Handled = true;
    }

    private static bool SetExpanded(InfraTreeNode node, bool expanded, bool subtree)
    {
        var changed = false;
        if (node.Children.Count > 0 && node.IsExpanded != expanded)
        {
            node.IsExpanded = expanded;
            changed = true;
        }
        if (subtree)
        {
            foreach (var child in node.Children)
                changed |= SetExpanded(child, expanded, subtree: true);
        }
        return changed;
    }

    private int PageRows()
        => Math.Max(1, (int)((Scroll?.Viewport.Height ?? Bounds.Height) / RowPitch()) - 1);

    /// <summary>
    /// The arranged row spacing. Layout rounding makes it larger than <see cref="RowHeight"/> at
    /// fractional scaling (33.6 at 125%), and the panel places row i at i times it.
    /// </summary>
    private double RowPitch()
    {
        foreach (var container in GetRealizedContainers())
        {
            if (container is InfrastructureTreeItem { IsVisible: true, Bounds.Height: > 0 } row)
                return row.Bounds.Height;
        }
        return RowHeight;
    }

    private void FocusRow(int index)
    {
        if (index < 0)
            return;
        // SyncSelection has normally scrolled the row into view already, which realizes it.
        var container = ContainerFromIndex(index);
        if (container == null)
        {
            ScrollIntoView(index);
            container = ContainerFromIndex(index);
        }
        if (container == null || !container.Focus(NavigationMethod.Directional))
            ParkFocus();
    }

    /// <summary>First visible node and the pixel offset inside it, taken before a model refresh.</summary>
    public readonly record struct ScrollAnchor(InfraTreeNode? Node, double Inset, double Offset, long SelectionVersion);

    private const double RowTopTolerance = 0.01;

    public ScrollAnchor? CaptureScrollAnchor()
    {
        if (Scroll is not ScrollViewer scroll || _projection is not { Rows.Count: > 0 } projection)
            return null;
        var offset = scroll.Offset.Y;
        // At the top, stay at the top: rows inserted above should show, as before.
        if (offset < 0.5)
            return new ScrollAnchor(null, 0, 0, _selectionScrollVersion);
        var pitch = RowPitch();
        // At fractional scaling an exact row top divides to just under a whole number
        // (61 × 33.6 / 33.6 = 60.99999999999999), so allow for rounding before taking the row.
        var index = Math.Clamp((int)((offset + RowTopTolerance) / pitch), 0, projection.Rows.Count - 1);
        return new ScrollAnchor(projection.Rows[index], Math.Max(0, offset - index * pitch), offset, _selectionScrollVersion);
    }

    /// <summary>
    /// Shows the anchored node at the same position again, unless a selection was scrolled into view
    /// since the anchor was taken (search, inventory navigation, a moved selection).
    /// </summary>
    public void RestoreScrollAnchor(ScrollAnchor? anchor)
    {
        if (anchor is not { } value || value.SelectionVersion != _selectionScrollVersion
            || Scroll is not ScrollViewer scroll || _projection is not { } projection)
            return;
        var index = projection.IndexOf(value.Node);
        var target = index >= 0 ? index * RowPitch() + value.Inset : value.Offset;
        if (Math.Abs(scroll.Offset.Y - target) > 0.5)
            scroll.Offset = scroll.Offset.WithY(target);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new InfrastructureTreeAutomationPeer(this);
}

/// <summary>A recyclable row container. Its node, depth and expander state come from the tree.</summary>
public sealed class InfrastructureTreeItem : ListBoxItem
{
    public static readonly StyledProperty<bool> HasChildrenProperty =
        AvaloniaProperty.Register<InfrastructureTreeItem, bool>(nameof(HasChildren));

    internal InfrastructureTreeItem(InfrastructureTree tree)
    {
        Tree = tree;
        Height = InfrastructureTree.RowHeight;
        MinHeight = 0;
        Classes.Add(StyleClass);
    }

    /// <summary>Style class for the tree view item chrome; type selectors see these rows as ListBoxItem.</summary>
    public const string StyleClass = "infrastructure";

    protected override Type StyleKeyOverride => typeof(ListBoxItem);

    public InfrastructureTree Tree { get; }

    public InfraTreeNode? Node => DataContext as InfraTreeNode;

    public bool HasChildren
    {
        get => GetValue(HasChildrenProperty);
        internal set => SetValue(HasChildrenProperty, value);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new InfrastructureTreeItemAutomationPeer(this);
}
