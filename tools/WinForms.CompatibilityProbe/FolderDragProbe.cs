using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;

internal sealed partial class LifecycleDesignerProbe
{
    private void CheckFolderDragAndDrop()
    {
        var model = Assembly.Load("XenModel");
        var folderType = model.GetType("XenAdmin.Model.Folder", true)!;
        var vmType = model.GetType("XenAPI.VM", true)!;
        var nodeType = ClientType("Controls.VirtualTreeNode");
        var commandType = ClientType("Commands.DragDropIntoFolderCommand");
        var canRun = commandType.GetMethod("CanRun")!;
        var prepareDrop = commandType.GetMethod("PrepareDrop", InstanceMembers)!;
        // Skip the application's profile and connections. Stop at the handoff to the async move action.
        var main = RuntimeHelpers.GetUninitializedObject(ClientType("MainWindow"));
        GC.SuppressFinalize(main);

        object Folder(object? parent, string path)
        {
            var folder = Activator.CreateInstance(folderType, parent, path.Split('/').Last())!;
            folderType.GetProperty("opaque_ref")!.SetValue(folder, path);
            folderType.GetProperty("Path")!.SetValue(folder, path.Substring(0, Math.Max(1, path.LastIndexOf('/'))));
            return folder;
        }

        object Vm(string reference)
        {
            var vm = Activator.CreateInstance(vmType)!;
            vmType.GetProperty("opaque_ref")!.SetValue(vm, reference);
            return vm;
        }

        TreeNode Node(object tag)
        {
            var node = (TreeNode)Activator.CreateInstance(nodeType, "item")!;
            node.Tag = tag;
            return node;
        }

        object TreeDrag(object target, params object[] items)
        {
            var nodes = Array.CreateInstance(nodeType, items.Length);
            for (int i = 0; i < items.Length; i++)
                nodes.SetValue(Node(items[i]), i);
            return Activator.CreateInstance(commandType, main, Node(target), new DataObject(nodes))!;
        }

        bool Valid(object command) => (bool)canRun.Invoke(command, null)!;
        bool Grey(object folder) => (bool)folderType.GetField("Grey")!.GetValue(folder)!;
        var root = Folder(null, "/");
        var target = Folder(root, "/target");
        var source = Folder(root, "/source");
        var child = Folder(target, "/target/child");
        var moving = Folder(source, "/source/moving");
        var other = Folder(moving, "/source/moving/other");
        var present = Vm("vm-A");
        var first = Vm("vm-a");
        var second = Vm("vm-B");
        void Add(object item) => folderType.GetMethod("AddObject")!.Invoke(target, new[] { item });
        IList Drop(object command) => (IList)prepareDrop.Invoke(command, new[] { target })!;
        Add(present);
        Add(child);

        Require(!Valid(TreeDrag(target, present, Vm("vm-A"))), "Reject all-present references.");
        Require(!Valid(TreeDrag(target, first, child)), "Validate direct parents even for filtered members.");
        Require(!Valid(TreeDrag(target, first, "invalid")), "Reject a mixed non-Xen selection.");
        Require(!Valid(TreeDrag(root, first)) && !Valid(TreeDrag(target, root)) && !Valid(TreeDrag(target, target)),
            "Reject root, self and resource-to-root moves.");
        Require(!Valid(TreeDrag(other, moving)) && !Valid(TreeDrag(target, moving, other)),
            "Reject descendants and inconsistent folder parents.");

        var mixed = TreeDrag(target, second, present, first, second);
        Require(Valid(mixed), "Accept a mixed selection.");
        var pending = Drop(mixed);
        Require(pending.Count == 3 && ReferenceEquals(pending[0], second) && ReferenceEquals(pending[1], first)
            && ReferenceEquals(pending[2], second), "Keep order, repeated references and case-distinct IDs.");
        var repeated = TreeDrag(target, Enumerable.Repeat(new[] { second, present, first, second }, 4)
            .SelectMany(items => items).ToArray());
        var expected = Enumerable.Repeat(new[] { second, first, second }, 4).SelectMany(items => items);
        Require(Valid(repeated) && Drop(repeated).Cast<object>().SequenceEqual(expected),
            "Filter large selections without reordering or deduplicating eligible items.");
        Add(first);
        Require(Drop(mixed).Count == 2 && Drop(repeated).Count == 8, "Drop must refresh membership after validation.");
        Add(second);
        Require(!Valid(mixed) && !Valid(repeated), "A later drag event must see a fully populated target.");

        var rowType = ClientType("Controls.CustomGridView.GridRow");
        var rows = (IList)Activator.CreateInstance(ClientType("Controls.CustomGridView.GridRowCollection"))!;
        foreach (var item in new[] { present, moving })
        {
            var row = Activator.CreateInstance(rowType, new object?[] { null })!;
            rowType.GetProperty("Tag")!.SetValue(row, item);
            rows.Add(row);
        }
        var grid = Activator.CreateInstance(commandType, main, Node(target), new DataObject(rows))!;
        Require(Valid(grid) && Drop(grid) is { Count: 1 } filtered && ReferenceEquals(filtered[0], moving)
            && !Grey(moving), "Filter grid drags without greying tree nodes.");
        var folders = TreeDrag(target, moving, present);
        Require(Valid(folders) && Drop(folders).Count == 1 && Grey(moving), "Grey the folder being moved.");

        for (int i = 0; i < 256; i++)
            Add(Vm($"existing-{i}"));
        var bulk = TreeDrag(target, Enumerable.Range(0, 20).Select(i => Vm($"incoming-{i}")).ToArray());
        Require(Valid(bulk) && Drop(bulk).Count == 20, "Warm up the bulk drag path.");
        long before = GC.GetAllocatedBytesForCurrentThread();
        bool accepted = Valid(bulk);
        var batch = Drop(bulk);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        // A single snapshot is about 2 KiB. The former nested scans copied over 1 MiB.
        Require(accepted && batch.Count == 20 && bytes < 64 * 1024, $"Bulk drag allocated {bytes} bytes.");
    }
}
