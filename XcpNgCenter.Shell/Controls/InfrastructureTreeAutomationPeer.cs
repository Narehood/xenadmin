using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using XcpNgCenter.Shell.ViewModels;

namespace XcpNgCenter.Shell.Controls;

/// <summary>Exposes the infrastructure list as a tree, as the tree view it replaces did.</summary>
public sealed class InfrastructureTreeAutomationPeer(InfrastructureTree owner) : ListBoxAutomationPeer(owner)
{
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Tree;
}

/// <summary>Tree item role, selection and expand/collapse for the node a recycled row shows now.</summary>
public sealed class InfrastructureTreeItemAutomationPeer(InfrastructureTreeItem owner)
    : ListItemAutomationPeer(owner), IExpandCollapseProvider
{
    private ExpandCollapseState _lastState = StateOf(owner.Node);

    private InfraTreeNode? Node => owner.Node;

    /// <summary>One-based tree level (roots are 1), or 0 without a node.</summary>
    public int Level => Node is { } node && owner.Tree.Projection is { } projection
        ? projection.DepthOf(node) + 1
        : 0;

    public ExpandCollapseState ExpandCollapseState => StateOf(Node);

    public bool ShowsMenu => false;

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.TreeItem;

    protected override string GetNameCore() => Node?.Title ?? string.Empty;

    protected override string GetItemTypeCore() => Node?.KindLabel ?? string.Empty;

    protected override string GetItemStatusCore() => Node?.StatusTooltip ?? string.Empty;

    // Avalonia 12 has no tree-level automation property, and HeadingLevel would announce a heading.
    // The tree also sets the sibling position and set size as attached properties for the bridges.
    protected override string GetHelpTextCore()
    {
        if (Node is not { } node || owner.Tree.Projection is not { } projection)
            return string.Empty;
        var siblings = projection.SiblingsOf(node);
        return $"Level {Level}, {siblings.IndexOf(node) + 1} of {siblings.Count}. {node.Subtitle}";
    }

    public void Expand() => SetExpanded(true);

    public void Collapse() => SetExpanded(false);

    private void SetExpanded(bool expanded)
    {
        EnsureEnabled();
        if (Node is not { Children.Count: > 0 } node)
            throw new InvalidOperationException("A leaf cannot expand or collapse.");
        node.IsExpanded = expanded;
    }

    internal void Refresh()
    {
        var state = ExpandCollapseState;
        if (_lastState == state)
            return;
        var previous = _lastState;
        _lastState = state;
        RaisePropertyChangedEvent(ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty, previous, state);
    }

    private static ExpandCollapseState StateOf(InfraTreeNode? node) => node is not { Children.Count: > 0 }
        ? ExpandCollapseState.LeafNode
        : node.IsExpanded ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;
}
