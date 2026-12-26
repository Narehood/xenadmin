/* Copyright (c) Cloud Software Group, Inc. 
 * 
 * Redistribution and use in source and binary forms, 
 * with or without modification, are permitted provided 
 * that the following conditions are met: 
 * 
 * *   Redistributions of source code must retain the above 
 *     copyright notice, this list of conditions and the 
 *     following disclaimer. 
 * *   Redistributions in binary form must reproduce the above 
 *     copyright notice, this list of conditions and the 
 *     following disclaimer in the documentation and/or other 
 *     materials provided with the distribution. 
 * 
 * THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND 
 * CONTRIBUTORS "AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, 
 * INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF 
 * MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE 
 * DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR 
 * CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, 
 * SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, 
 * BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR 
 * SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS 
 * INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, 
 * WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING 
 * NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE 
 * OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF 
 * SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using XenAdmin.Controls;
using XenAdmin.Model;
using XenAPI;
using System.Windows.Forms;
using System.Threading;
using XenAdmin.Actions;


namespace XenAdmin.Commands
{
    internal class DragDropIntoFolderCommand : DragDropCommand
    {
        public DragDropIntoFolderCommand(IMainWindow mainWindow, VirtualTreeNode targetNode, IDataObject dragData)
            : base(mainWindow, targetNode, dragData)
        {
        }

        protected override bool CanRunCore()
        {
            Folder targetFolder = GetTargetNodeAncestorAsXenObjectOrGroupingTag<Folder>();

            if (targetFolder == null)
                return false;

            var draggedItems = GetDraggedItemsAsXenObjects<IXenObject>();
            // Folder restrictions apply even to items that would be filtered out of the move.
            if (draggedItems.Count == 0 || !DraggedObjectsAreValid(targetFolder, draggedItems))
                return false;

            RemoveCurrentMembers(targetFolder, draggedItems);
            return draggedItems.Count > 0;
        }

        public override VirtualTreeNode HighlightNode => GetTargetNodeAncestor<Folder>();

        private static bool DraggedObjectsAreValid(Folder targetFolder, List<IXenObject> draggedItems)
        {
            // all selected folders must have the same parent
            string commonParent = null;
            foreach (IXenObject obj in draggedItems)
            {
                Folder folder = obj as Folder;

                // can't drag non-folder items to the root folder
                if (targetFolder.IsRootFolder && !(obj is Folder))
                {
                    return false;
                }
                
                if (folder != null)
                {
                    // can't drag root folder
                    if (folder.IsRootFolder)
                    {
                        return false;
                    }

                    // can't drag folder to itself
                    if (targetFolder.opaque_ref == folder.opaque_ref)
                    {
                        return false;
                    }

                    // can't drag to direct parent
                    string parent = Folders.GetParent(folder.opaque_ref);
                    if (targetFolder.opaque_ref == parent)
                    {
                        return false;
                    }

                    // can't drag to a child folder
                    if (targetFolder.opaque_ref.StartsWith(folder.opaque_ref + "/"))
                    {
                        return false;
                    }

                    // all folders must have same parent folder
                    if (commonParent != null && parent != commonParent)
                    {
                        return false;
                    }
                    commonParent = parent;
                }
            }
            return true;
        }

        private static void RemoveCurrentMembers(Folder targetFolder, List<IXenObject> draggedItems)
        {
            // XenObjects copies the entire folder. Take one fresh snapshot per validation or drop.
            var members = targetFolder.XenObjects;
            if (members.Length == 0)
                return;

            // For small drags, direct comparisons cost less than hashing every member's reference.
            const int directScanLimit = 8;
            if (draggedItems.Count <= directScanLimit)
            {
                for (int i = draggedItems.Count - 1; i >= 0; i--)
                {
                    string reference = draggedItems[i].opaque_ref;
                    foreach (var member in members)
                    {
                        if (member.opaque_ref == reference)
                        {
                            draggedItems.RemoveAt(i);
                            break;
                        }
                    }
                }
                return;
            }

            // Index the selection, which can be much smaller than the target folder.
            var missing = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in draggedItems)
                missing.Add(item.opaque_ref);

            foreach (var member in members)
            {
                if (missing.Remove(member.opaque_ref) && missing.Count == 0)
                {
                    draggedItems.Clear();
                    return;
                }
            }

            // Keep the original order and any repeated occurrences of eligible items.
            draggedItems.RemoveAll(item => !missing.Contains(item.opaque_ref));
        }

        private List<IXenObject> PrepareDrop(Folder targetFolder)
        {
            var items = GetDraggedItemsAsXenObjects<IXenObject>();
            RemoveCurrentMembers(targetFolder, items);

            if (DraggedNodes != null)
            {
                foreach (VirtualTreeNode draggedNode in DraggedNodes)
                {
                    if (draggedNode.Tag is Folder folder && items.Contains(folder))
                        GreyAll(draggedNode);
                }
            }

            return items;
        }

        protected override void RunCore()
        {
            Folder targetFolder = GetTargetNodeAncestorAsXenObjectOrGroupingTag<Folder>();
            new MoveToFolderAction(PrepareDrop(targetFolder), targetFolder).RunAsync();

            // need to now wait until the operation has finished... then we can expand the node.
            ThreadPool.QueueUserWorkItem(delegate
            {
                for (int i = 0; i < 20 && TargetNode.Nodes.Count == 0; i++)
                {
                    Thread.Sleep(100);
                }

                MainWindowCommandInterface.Invoke(delegate { TargetNode.Expand(); });
            });
        }

        /// <summary>
        /// Grey out all the folders from the given node downwards.
        /// </summary>
        private static void GreyAll(VirtualTreeNode node)
        {
            Folder folder = node.Tag as Folder;
            if (folder != null)
            {
                folder.Grey = true;
                node.SelectedImageIndex = (int)Icons.FolderGrey;
                node.ImageIndex = node.SelectedImageIndex;

                foreach (VirtualTreeNode child in node.Nodes)
                {
                    GreyAll(child);
                }
            }
        }
    }
}
