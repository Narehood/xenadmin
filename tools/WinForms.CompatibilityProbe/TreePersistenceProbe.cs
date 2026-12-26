using System.Collections;
using System.Reflection;

internal sealed partial class LifecycleDesignerProbe
{
    private void CheckTreePersistence()
    {
        var treeType = ClientType("Controls.FlickerFreeTreeView");
        var viewType = ClientType("Controls.VirtualTreeView");
        var nodeType = ClientType("Controls.VirtualTreeNode");
        using var tree = (TreeView)Activator.CreateInstance(treeType)!;
        var mode = treeType.GetProperty("SelectionMode")!;
        mode.SetValue(tree, Enum.Parse(mode.PropertyType, "MultiSelect"));

        // Use the virtual collections so collapsed descendants participate too.
        const BindingFlags declared = InstanceMembers | BindingFlags.DeclaredOnly;
        TreeNode Add(TreeNode? parent, object? tag)
        {
            var node = (TreeNode)Activator.CreateInstance(nodeType, "row")!;
            node.Tag = tag;
            var nodes = (parent == null ? viewType : nodeType).GetProperty("Nodes", declared)!;
            ((IList)nodes.GetValue((object?)parent ?? tree)!).Add(node);
            return node;
        }

        var root = Add(null, new object());
        var left = Add(root, new object());
        var right = Add(root, new object());
        var shared = new object();
        var first = Add(left, shared);
        var second = Add(right, shared);
        var sibling = Add(left, new string('s', 2));
        Add(left, sibling.Tag);
        Add(right, new string('s', 2)); // Equal value, different tag reference.
        var nested = Add(Add(right, null), new object());

        var selected = viewType.GetProperty("SelectedNodes", declared)!.GetValue(tree)!;
        var select = selected.GetType().GetMethod("Add")!;
        foreach (var node in new[] { second, nested, first, sibling })
            select.Invoke(selected, [node]);

        var capture = treeType.GetMethod("BeginUpdate", declared)!;
        var saved = treeType.GetField("_persistedSelectionInfo", InstanceMembers)!;
        IList Save()
        {
            capture.Invoke(tree, null);
            return (IList)saved.GetValue(tree)!;
        }

        void Check(object info, TreeNode node, object?[] path, object?[] scope)
        {
            var type = info.GetType();
            Require(ReferenceEquals(type.GetProperty("Node")!.GetValue(info), node), "Selection order changed.");
            void CheckPath(string name, object?[] expected)
            {
                var actual = (IList)type.GetProperty(name)!.GetValue(info)!;
                Require(actual.Count == expected.Length && expected.Select((tag, i) => ReferenceEquals(tag, actual[i])).All(x => x),
                    $"Virtual tree {name} must retain exact tag references.");
            }
            CheckPath("Path", path);
            CheckPath("PathToMaximalSubTree", scope);
        }

        var before = Save();
        Require(before.Count == 4, "All selected rows must be saved.");
        Check(before[0]!, second, [right.Tag, shared], [right.Tag]);
        Check(before[1]!, nested, [right.Tag, nested.Tag], []);
        Check(before[2]!, first, [left.Tag, shared], [left.Tag]);
        // The duplicate on a direct sibling is outside the descendant search.
        Check(before[3]!, sibling, [left.Tag, sibling.Tag], []);

        second.Tag = new object();
        Check(Save()[2]!, first, [left.Tag, shared], []);
        Check(before[2]!, first, [left.Tag, shared], [left.Tag]);
    }
}
