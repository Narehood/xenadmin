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
using System.Collections.ObjectModel;
using System.Diagnostics;

namespace XenAdmin.Controls
{
    partial class VirtualTreeNode
    {
        [DebuggerDisplay("{Tag}")]
        public class PersistenceInfo : IEquatable<PersistenceInfo>
        {
            public ReadOnlyCollection<object> Path { get; private set; }
            public ReadOnlyCollection<object> PathToMaximalSubTree { get; private set; }
            public VirtualTreeNode Node { get; private set; }
            public object Tag { get; private set; }

            public PersistenceInfo(VirtualTreeNode node) : this(node, false)
            {
            }

            private PersistenceInfo(VirtualTreeNode node, bool unique)
            {
                Util.ThrowIfParameterNull(node, "node");

                Node = node;
                Tag = node.Tag;
                Path = GetPath(node);
                PathToMaximalSubTree = GetPath(unique ? null : MaximalSubTree(node, Tag));
            }

            internal static ReadOnlyCollection<object> GetPath(VirtualTreeNode node)
            {
                var path = new List<object>();
                for (; node?.Parent != null; node = node.Parent)
                {
                    if (node.Tag != null)
                        path.Add(node.Tag);
                }
                path.Reverse();
                return path.AsReadOnly();
            }

            internal static List<PersistenceInfo> Capture(VirtualTreeView tree, List<VirtualTreeNode> nodes)
            {
                if (nodes.Count <= 1)
                    return nodes.ConvertAll(node => node.GetPersistenceInfo());

                // A tag seen only on the captured node can be found from the root (empty path).
                // Track just the requested references, for this snapshot of the virtual tree.
                var unique = new Dictionary<object, VirtualTreeNode>(nodes.Count, ReferenceEqualityComparer.Instance);
                foreach (var node in nodes)
                {
                    if (node.Tag != null)
                        unique[node.Tag] = null;
                }

                FindUniqueTags(tree.Nodes, unique);
                return nodes.ConvertAll(node => new PersistenceInfo(node,
                    node.Tag != null && unique.TryGetValue(node.Tag, out var only) && ReferenceEquals(only, node)));
            }

            private static void FindUniqueTags(VirtualTreeView.VirtualTreeNodeCollection nodes,
                Dictionary<object, VirtualTreeNode> unique)
            {
                for (int i = 0; i < nodes.Count && unique.Count > 0; i++)
                {
                    var node = nodes[i];
                    if (node.Tag != null && unique.TryGetValue(node.Tag, out var first))
                    {
                        if (first == null)
                            unique[node.Tag] = node;
                        else
                            unique.Remove(node.Tag);
                    }

                    if (node.Nodes.Count > 0)
                        FindUniqueTags(node.Nodes, unique);
                }
            }

            /// <summary>
            /// Find the maximal sub-tree under which the object appears only once
            /// </summary>
            /// <param name="me"></param>
            /// <param name="o"></param>
            /// <returns></returns>
            private VirtualTreeNode MaximalSubTree(VirtualTreeNode me, Object o)
            {
                if (me.Parent == null)
                    return me;

                foreach (VirtualTreeNode sibling in me.Parent.Nodes)
                {
                    if (sibling == me)
                        continue;

                    if (sibling.Nodes.Count > 0 && ObjectExistsUnder(o, sibling))
                        return me;
                }

                return MaximalSubTree(me.Parent, o);
            }

            private bool ObjectExistsUnder(Object o, VirtualTreeNode parent)
            {
                for (int i = 0; i < parent.Nodes.Count; i++)
                {
                    var child = parent.Nodes[i];
                    if (child.Tag == o)
                        return true;

                    if (child.Nodes.Count > 0 && ObjectExistsUnder(o, child))
                        return true;
                }

                return false;
            }

            public override bool Equals(object obj)
            {
                return Equals(obj as PersistenceInfo);
            }

            public override int GetHashCode()
            {
                if (Tag == null)
                {
                    return string.Empty.GetHashCode();
                }
                return Tag.GetHashCode();
            }

            #region IEquatable<SelectionInfo> Members

            public bool Equals(PersistenceInfo other)
            {
                return other != null && MatchesTag(other.Tag);
            }

            internal bool MatchesTag(object tag)
            {
                return Tag == null ? tag == null : tag != null && Tag.Equals(tag);
            }

            #endregion
        }
    }
}
