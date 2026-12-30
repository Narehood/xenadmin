using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using XcpNgCenter.Shell.Controls;
using XcpNgCenter.Shell.Services;
using XcpNgCenter.Shell.ViewModels;
using XcpNgCenter.Shell.Views;
using Xunit;
using static XcpNgCenter.Shell.Tests.InfrastructureTreeProjectionTests;

namespace XcpNgCenter.Shell.Tests;

[Collection("Infrastructure rendering")]
public sealed class InfrastructureTreeRenderingTests(InfrastructureRenderingFixture rendering)
{
    [Fact]
    public Task FiveThousandVmsKeepRealizationBoundedAndDistantSelectionVisible() => WithTree((window, tree) =>
    {
        var root = Node("pool", Enumerable.Range(0, 64).Select(i => Node($"host {i}")).ToArray());
        for (var i = 0; i < 5000; i++) root.Children[i % 64].Children.Add(Node($"VM {i}"));
        tree.Roots = [root];
        Layout(window);
        Assert.Equal(5065, tree.ItemCount);
        Assert.InRange(tree.GetRealizedContainers().Count(), 1, 40);
        var last = root.Children[^1].Children[^1];
        Assert.Null(tree.ContainerFromIndex(tree.ItemCount - 1));
        tree.SelectedNode = last;
        Layout(window);
        var row = Visible(window, tree, last);
        Assert.True(row.IsSelected);
        Assert.InRange(tree.GetRealizedContainers().Count(), 1, 40);
        tree.SelectedNode = root.Children[32].Children[40];
        Layout(window);
        Assert.True(Visible(window, tree, tree.SelectedNode).IsSelected);
        tree.SelectedNode = root.Children[0].Children[0];
        Layout(window);
        Visible(window, tree, tree.SelectedNode);
        Assert.InRange(tree.GetRealizedContainers().Count(), 1, 40);
    });

    [Fact]
    public Task RowsMatchTheTreeViewLayoutAndFollowTheirNodes() => WithTree((window, tree) =>
    {
        var vm = Node("VM title");
        vm.Subtitle = "Running";
        vm.ShowStatusIcon = true;
        vm.StatusTooltip = "VM running";
        var host = Node("host", vm);
        var root = Node("pool", host);
        tree.Roots = [root];
        Layout(window);
        foreach (var (node, depth) in new[] { (root, 0), (host, 1), (vm, 2) })
        {
            var row = Visible(window, tree, node);
            Assert.Equal(InfrastructureTree.RowHeight, row.Bounds.Height);
            Assert.Equal(depth * InfrastructureTree.IndentWidth, row.Padding.Left);
            var expander = Assert.Single(row.GetVisualDescendants().OfType<ToggleButton>());
            Assert.Equal(node.Children.Count > 0, expander.IsVisible);
            var texts = row.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
            Assert.Contains(node.Title, texts);
            Assert.Contains(node.Subtitle, texts);
        }
        var icon = Assert.Single(Visible(window, tree, vm).GetVisualDescendants().OfType<Image>());
        Assert.True(icon.IsVisible);
        Assert.Equal("VM running", ToolTip.GetTip(icon));
        // A child added to a leaf shows its expander; a rename reaches the realized row.
        vm.Children.Add(Node("snapshot"));
        vm.Title = "Renamed";
        Layout(window);
        var vmRow = Visible(window, tree, vm);
        Assert.True(Assert.Single(vmRow.GetVisualDescendants().OfType<ToggleButton>()).IsVisible);
        Assert.Contains("Renamed", vmRow.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
        Assert.Equal(4, tree.ItemCount);
        // Rows keep the content their template built, so a new template must not reuse them.
        tree.ItemTemplate = new FuncDataTemplate<InfraTreeNode>((_, _) => new TextBlock { Name = "Replacement" });
        Layout(window);
        Assert.Equal(4, tree.GetRealizedContainers().Count());
        Assert.All(tree.GetRealizedContainers(), row =>
        {
            Assert.Empty(row.GetVisualDescendants().OfType<ToggleButton>());
            Assert.Equal("Replacement", Assert.Single(row.GetVisualDescendants().OfType<TextBlock>()).Name);
        });
    });

    [Fact]
    public Task RowsUseTheTreeViewItemChromeInBothThemes() => WithTree((window, tree) =>
    {
        var vms = Enumerable.Range(0, 4).Select(i => Node($"VM {i}")).ToArray();
        tree.Roots = [Node("pool", Node("host", vms))];
        tree.SelectedNode = vms[1];
        var app = Application.Current!;
        var previous = app.RequestedThemeVariant;
        try
        {
            var selectedBrushes = new List<object?>();
            foreach (var variant in new[] { ThemeVariant.Dark, ThemeVariant.Light })
            {
                app.RequestedThemeVariant = variant;
                Layout(window);
                object? Resource(string key) => tree.TryFindResource(key, variant, out var value) ? value : null;
                ContentPresenter Chrome(InfraTreeNode node) => Visible(window, tree, node).GetVisualDescendants()
                    .OfType<ContentPresenter>().First(p => p.Name == "PART_ContentPresenter");
                void Hover(InfraTreeNode? node)
                {
                    var target = node == null ? new Point(window.Width - 1, window.Height - 1)
                        : Visible(window, tree, node).TranslatePoint(new Point(200, 15), window)!.Value;
                    window.MouseMove(target, RawInputModifiers.None);
                    Layout(window);
                }
                void Expect(InfraTreeNode node, string state)
                {
                    var chrome = Chrome(node);
                    Assert.Same(Resource("TreeViewItemBackground" + state), chrome.Background);
                    Assert.Equal(Resource("TreeViewItemBorderThemeThickness"), chrome.BorderThickness);
                    Assert.Same(Resource("TreeViewItemBorderBrush" + state), chrome.BorderBrush);
                }

                Hover(null);
                var normal = Chrome(vms[2]);
                Assert.Same(Resource("TreeViewItemBackground"), Visible(window, tree, vms[2]).Background);
                Assert.Same(Resource("TreeViewItemBorderBrush"), normal.BorderBrush);
                Assert.Equal(Resource("TreeViewItemBorderThemeThickness"), normal.BorderThickness);
                Expect(vms[1], "Selected");
                selectedBrushes.Add(Chrome(vms[1]).Background);
                Hover(vms[3]);
                Expect(vms[3], "PointerOver");
                Hover(vms[1]);
                Expect(vms[1], "SelectedPointerOver");
                Hover(null);
            }
            Assert.NotSame(selectedBrushes[0], selectedBrushes[1]);
        }
        finally
        {
            app.RequestedThemeVariant = previous;
        }
    });

    [Fact]
    public Task CollapseReappearanceAndMigrationKeepPinWithoutSelectionPingPong() => WithTree((window, tree) =>
    {
        var selected = Node("selected");
        var a = Node("a", selected);
        var b = Node("b", Node("other"));
        tree.Roots = [Node("pool", a, b)];
        tree.SelectedNode = selected;
        Layout(window);
        var changes = 0;
        tree.PropertyChanged += (_, e) => { if (e.Property == InfrastructureTree.SelectedNodeProperty) changes++; };
        a.IsExpanded = false;
        Layout(window);
        Assert.Same(selected, tree.SelectedNode);
        Assert.Null(tree.SelectedItem);
        a.IsExpanded = true;
        Layout(window);
        Assert.Same(selected, tree.SelectedItem);
        Assert.True(Visible(window, tree, selected).IsSelected);
        a.Children.Remove(selected);
        Layout(window);
        Assert.Same(selected, tree.SelectedNode);
        b.Children.Add(selected);
        Layout(window);
        Assert.Same(selected, tree.SelectedItem);
        Assert.Single(tree.Projection!.Rows, n => ReferenceEquals(n, selected));
        Assert.Same(b, tree.Projection.ParentOf(selected));
        // A deselection by the list (Ctrl+click) is undone: the model keeps its pin.
        tree.SelectedItem = null;
        Layout(window);
        Assert.Same(selected, tree.SelectedItem);
        Assert.Equal(0, changes);
        Visible(window, tree, selected);
    });

    [Fact]
    public Task MigrationToADistantParentBeatsThePreviousScrollAnchor() => WithTree((window, tree) =>
    {
        var selected = Node("moving VM");
        var source = Node("source", selected);
        var destination = Node("destination");
        var root = Node("pool", new[] { source }.Concat(Enumerable.Range(0, 200).Select(i => Node($"VM {i}")))
            .Append(destination).ToArray());
        tree.Roots = [root];
        tree.SelectedNode = selected;
        Layout(window);
        Scroll(tree).Offset = new Vector(0, 100 * InfrastructureTree.RowHeight);
        Layout(window);
        var anchor = tree.CaptureScrollAnchor();
        Assert.NotNull(anchor?.Node);
        source.Children.Remove(selected);
        destination.Children.Add(selected);
        tree.RestoreScrollAnchor(anchor);
        Layout(window);
        Assert.Same(selected, tree.SelectedItem);
        Visible(window, tree, selected);
    });

    [Fact]
    public Task AnchorRestoresSameVisibleNodeWhenRowsBeforeItChange() => WithTree((window, tree) =>
    {
        var root = Node("pool", Enumerable.Range(0, 200).Select(i => Node($"VM {i}")).ToArray());
        tree.Roots = [root];
        tree.SelectedNode = root.Children[120];
        Layout(window);
        Scroll(tree).Offset = new Vector(0, Scroll(tree).Offset.Y + 7);
        Layout(window);
        var anchor = tree.CaptureScrollAnchor();
        Assert.NotNull(anchor?.Node);
        root.Children.Insert(0, Node("inserted"));
        root.Children.Insert(0, Node("inserted"));
        Layout(window);
        tree.RestoreScrollAnchor(anchor);
        Layout(window);
        var restored = tree.CaptureScrollAnchor();
        Assert.Same(anchor!.Value.Node, restored?.Node);
        Assert.InRange(Math.Abs(anchor.Value.Inset - restored!.Value.Inset), 0, 1);
        // At the top the list stays at the top, so a row inserted first is shown.
        Scroll(tree).Offset = default;
        Layout(window);
        anchor = tree.CaptureScrollAnchor();
        var first = Node("first");
        root.Children.Insert(0, first);
        tree.RestoreScrollAnchor(anchor);
        Layout(window);
        Assert.Equal(0, Scroll(tree).Offset.Y);
        Visible(window, tree, first);
        // A search selection made after the anchor was taken wins over it.
        Scroll(tree).Offset = new Vector(0, 50 * InfrastructureTree.RowHeight);
        Layout(window);
        anchor = tree.CaptureScrollAnchor();
        tree.SelectedNode = root.Children[^1];
        tree.RestoreScrollAnchor(anchor);
        Layout(window);
        Visible(window, tree, root.Children[^1]);
    });

    [Fact]
    public Task KeysCrossRootsAndRecycledRowsRetainCorrectFocus() => WithTree((window, tree) =>
    {
        var root = Node("pool", Enumerable.Range(0, 100).Select(i => Node($"VM {i}")).ToArray());
        var saved = Node("saved");
        tree.Roots = [root, saved];
        tree.SelectedNode = root;
        Layout(window);
        Assert.True(Visible(window, tree, root).Focus());
        void Key(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPressQwerty(key, modifiers);
            window.KeyReleaseQwerty(key, modifiers);
            Layout(window);
        }
        InfraTreeNode? Focused() => Assert.IsType<InfrastructureTreeItem>(window.FocusManager!.GetFocusedElement()).Node;
        Key(PhysicalKey.End);
        Assert.Same(saved, tree.SelectedNode);
        Assert.Same(saved, Focused());
        Key(PhysicalKey.ArrowUp);
        Assert.Same(root.Children[^1], tree.SelectedNode);
        Key(PhysicalKey.ArrowDown);
        Assert.Same(saved, tree.SelectedNode);
        Key(PhysicalKey.Home);
        Assert.Same(root, tree.SelectedNode);
        Key(PhysicalKey.PageDown);
        var page = tree.Projection!.IndexOf(tree.SelectedNode);
        Assert.InRange(page, 5, 30);
        Assert.Same(tree.SelectedNode, Focused());
        Key(PhysicalKey.PageUp);
        Assert.Same(root, tree.SelectedNode);
        Key(PhysicalKey.ArrowRight);
        Assert.Same(root.Children[0], tree.SelectedNode);
        Key(PhysicalKey.ArrowLeft);
        Assert.Same(root, tree.SelectedNode);
        Key(PhysicalKey.ArrowLeft);
        Assert.False(root.IsExpanded);
        Assert.Equal(2, tree.ItemCount);
        Assert.Same(root, Focused());
        Key(PhysicalKey.ArrowRight);
        Assert.True(root.IsExpanded);
        Key(PhysicalKey.Enter);
        Assert.False(root.IsExpanded);
        Key(PhysicalKey.Enter);
        Assert.True(root.IsExpanded);
        for (var i = 0; i < 40; i++) Key(PhysicalKey.ArrowDown);
        Assert.Same(root.Children[39], tree.SelectedNode);
        Assert.Same(tree.SelectedNode, Focused());
        Assert.InRange(tree.GetRealizedContainers().Count(), 1, 40);
        // The focused row scrolls out of view: keys still move from the selection.
        Scroll(tree).Offset = default;
        Layout(window);
        Key(PhysicalKey.ArrowDown);
        Assert.Same(root.Children[40], tree.SelectedNode);
        Assert.Same(root.Children[40], Focused());
        Visible(window, tree, root.Children[40]);
    });

    [Fact]
    public Task FocusedRowHiddenByCollapseKeepsFocusInTheTreeAndReturns() => WithTree((window, tree) =>
    {
        var vm = Node("VM");
        var host = Node("host", vm);
        tree.Roots = [Node("pool", host, Node("other host", Node("other VM")))];
        tree.SelectedNode = vm;
        Layout(window);
        Assert.True(Visible(window, tree, vm).Focus());
        host.IsExpanded = false;
        Layout(window);
        Assert.True(tree.IsFocused);
        Assert.Same(vm, tree.SelectedNode);
        // Keys continue from the collapsed ancestor that hides the selection.
        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        Layout(window);
        Assert.Equal("other host", tree.SelectedNode!.Title);
        tree.SelectedNode = vm;
        host.IsExpanded = true;
        Layout(window);
        Assert.Same(vm, tree.SelectedItem);
    });

    [Fact]
    public Task AutomationAndExpanderFollowRecycledNodeAndHierarchy() => WithTree((window, tree) =>
    {
        var root = Node("pool", Enumerable.Range(0, 100).Select(i => Node($"host {i}", Node($"VM {i}"))).ToArray());
        tree.Roots = [root];
        Layout(window);
        var treePeer = ControlAutomationPeer.CreatePeerForElement(tree)!;
        Assert.Equal(AutomationControlType.Tree, treePeer.GetAutomationControlType());
        Assert.Equal("Infrastructure", treePeer.GetName());
        var row = Visible(window, tree, root);
        var peer = ControlAutomationPeer.CreatePeerForElement(row)!;
        Assert.Equal(AutomationControlType.TreeItem, peer.GetAutomationControlType());
        Assert.Equal("pool", peer.GetName());
        var provider = peer.GetProvider<IExpandCollapseProvider>()!;
        Assert.Equal(ExpandCollapseState.Expanded, provider.ExpandCollapseState);
        var stateEvents = 0;
        peer.PropertyChanged += (_, e) => { if (e.Property == ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty) stateEvents++; };
        provider.Collapse();
        Layout(window);
        Assert.False(root.IsExpanded);
        Assert.Single(tree.Projection!.Rows);
        Assert.Equal(ExpandCollapseState.Collapsed, provider.ExpandCollapseState);
        Assert.Equal(1, stateEvents);
        provider.Expand();
        Layout(window);
        Assert.True(root.IsExpanded);
        var childRow = Visible(window, tree, root.Children[0]);
        var expander = Assert.Single(childRow.GetVisualDescendants().OfType<ToggleButton>());
        expander.IsChecked = false;
        Assert.False(root.Children[0].IsExpanded);
        root.Children[0].IsExpanded = true;
        Assert.True(expander.IsChecked);
        // Recycled rows keep their peers: each must report, and announce, the node it shows now.
        var before = tree.GetRealizedContainers().OfType<InfrastructureTreeItem>()
            .Select(r => (Row: r, Peer: ControlAutomationPeer.CreatePeerForElement(r)!, Node: r.Node)).ToList();
        var announced = before.ToDictionary(b => b.Peer, _ => new List<object?>());
        foreach (var (_, rowPeer, _) in before)
            rowPeer.PropertyChanged += (_, e) =>
            {
                if (e.Property == AutomationElementIdentifiers.NameProperty) announced[rowPeer].Add(e.NewValue);
            };
        tree.SelectedNode = root.Children[^1];
        Layout(window);
        var rebound = before.Where(b => b.Row.IsVisible && tree.IndexFromContainer(b.Row) >= 0
            && !ReferenceEquals(b.Row.Node, b.Node)).ToList();
        Assert.NotEmpty(rebound);
        Assert.All(rebound, b =>
        {
            Assert.Same(b.Peer, ControlAutomationPeer.FromElement(b.Row));
            Assert.Equal(b.Row.Node!.Title, b.Peer.GetName());
            Assert.Equal(b.Row.Node.Title, announced[b.Peer].Last());
            Assert.StartsWith($"Level {tree.Projection!.DepthOf(b.Row.Node) + 1},", b.Peer.GetHelpText());
        });
        var last = Visible(window, tree, root.Children[^1]);
        var lastPeer = ControlAutomationPeer.CreatePeerForElement(last)!;
        Assert.Equal("host 99", lastPeer.GetName());
        Assert.StartsWith("Level 2, 100 of 100.", lastPeer.GetHelpText());
        Assert.Equal(100, AutomationProperties.GetPositionInSet(last));
        Assert.Equal(100, AutomationProperties.GetSizeOfSet(last));
        Assert.True(lastPeer.GetProvider<ISelectionItemProvider>()!.IsSelected);
        lastPeer.GetProvider<IExpandCollapseProvider>()!.Collapse();
        Assert.False(root.Children[^1].IsExpanded);
        Assert.True(root.Children[0].IsExpanded);
        tree.SelectedNode = root.Children[0].Children[0];
        var leaf = ControlAutomationPeer.CreatePeerForElement(Visible(window, tree, tree.SelectedNode))!
            .GetProvider<IExpandCollapseProvider>()!;
        Assert.Equal(ExpandCollapseState.LeafNode, leaf.ExpandCollapseState);
        Assert.Throws<InvalidOperationException>(leaf.Expand);
    });

    [Fact]
    public Task RightClickOnARecycledRowSelectsItsCurrentModelNode() => WithTree((window, tree) =>
    {
        var privacy = typeof(IdentifierPrivacy).GetField("_settings", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var previousSettings = privacy.GetValue(null);
        var profile = Directory.CreateTempSubdirectory("tree-rendering-");
        try
        {
            using var settings = new ShellAppSettings(Path.Combine(profile.FullName, "settings.json"));
            using var model = new MainViewModel(new SavedServerStore(Path.Combine(profile.FullName, "servers.json")), settings);
            typeof(MainViewModel).GetMethod("DisposeUpdateCheck", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(model, null);
            var root = Node("pool", Enumerable.Range(0, 200).Select(i => Node($"VM {i}")).ToArray());
            model.Servers.Add(new ServerNode());
            model.InfrastructureRoots.Add(root);
            window.DataContext = model;
            model.SelectedInfraNode = root.Children[^1];
            Layout(window);
            Visible(window, tree, root.Children[^1]);
            var target = root.Children[^2];
            var row = Visible(window, tree, target);
            var point = row.TranslatePoint(new Point(80, 15), window)!.Value;
            window.MouseDown(point, MouseButton.Right, RawInputModifiers.None);
            window.MouseUp(point, MouseButton.Right, RawInputModifiers.None);
            Layout(window);
            Assert.Same(target, model.SelectedInfraNode);
            Assert.Same(target, tree.SelectedNode);
            Assert.Same(target, tree.SelectedItem);
            tree.ContextMenu?.Close();
            // Collapsing the parent never writes null or a hidden node to the model.
            var modelSelections = 0;
            PropertyChangedEventHandler count = (_, e) =>
            {
                if (e.PropertyName == nameof(MainViewModel.SelectedInfraNode)) modelSelections++;
            };
            model.PropertyChanged += count;
            root.IsExpanded = false;
            Layout(window);
            Assert.Same(target, model.SelectedInfraNode);
            root.IsExpanded = true;
            Layout(window);
            Assert.Same(target, tree.SelectedItem);
            Assert.Equal(0, modelSelections);
            model.PropertyChanged -= count;
            window.DataContext = null;
        }
        finally
        {
            window.DataContext = null;
            privacy.SetValue(null, previousSettings);
            profile.Delete(true);
        }
    });

    private Task WithTree(Action<MainWindow, InfrastructureTree> check) => rendering.Run(() =>
    {
        var styles = Application.Current!.Styles;
        var theme = new FluentTheme();
        styles.Add(theme);
        var window = new MainWindow { Width = 960, Height = 640 };
        try
        {
            var tree = window.FindControl<InfrastructureTree>("InfraTree")!;
            window.Show();
            Layout(window);
            check(window, tree);
        }
        finally
        {
            window.FindControl<InfrastructureTree>("InfraTree")!.Roots = null;
            window.Close();
            styles.Remove(theme);
        }
    });

    private static ScrollViewer Scroll(InfrastructureTree tree) => Assert.IsType<ScrollViewer>(tree.Scroll);

    private static void Layout(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static InfrastructureTreeItem Visible(Window window, InfrastructureTree tree, InfraTreeNode node)
    {
        Layout(window);
        var row = Assert.IsType<InfrastructureTreeItem>(tree.ContainerFromIndex(tree.Projection!.IndexOf(node)));
        var point = row.TranslatePoint(default, tree)!.Value;
        Assert.InRange(point.Y, -1, tree.Bounds.Height - InfrastructureTree.RowHeight + 1);
        Assert.Same(node, row.Node);
        return row;
    }
}
