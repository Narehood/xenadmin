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
using XenAPI;
using XenCenterLib;


namespace XenAdmin.Model
{

    public class Folder : XenObject<Folder>, IComparable
    {
        public bool Grey = false;

        private readonly String _name_label;
        private readonly Folder parent;
        private readonly List<IXenObject> xenObjects;

        // List<T>.Contains made adding n objects to one folder O(n^2). When every member
        // is an exact API type that uses XenObject's opaque_ref equality, or a child
        // folder, the index below answers Contains exactly: member references are
        // hashed and child folders are still compared with Folder.Equals. The index is
        // discarded whenever any assigned opaque_ref changes; other members use the list.
        private const int IndexThreshold = 32;
        // After a reference change, use the list for this many adds without further
        // changes before rebuilding, so frequent changes cost list scans, not rebuilds.
        private const int RebuildDelay = 8;
        private HashSet<string> memberRefs;
        private List<Folder> memberFolders;
        private long indexVersion;
        private bool indexBlocked;
        private long blockedVersion;
        private long pendingVersion = -1;
        private int pendingAdds;
        // Test seams: FolderMembershipTests set these by reflection to change a
        // reference inside a call, after the index is built or after it is probed.
        private Action indexBuiltHook;
        private Action indexedProbeHook;

        public Folder(Folder parent, String name)
        {
            this.parent = parent;
            this._name_label = name;
            xenObjects = new List<IXenObject>();
        }

        public String name_label
        {
            get { return _name_label; }
        }

        public IXenObject[] XenObjects
        {
            get
            {
                lock (xenObjects)
                    return xenObjects.ToArray();
            }
        }

        public IXenObject[] RecursiveXenObjects
        {
            get
            {
                List<IXenObject> objects = new List<IXenObject>();
                lock (xenObjects)
                {
                    foreach (IXenObject o in xenObjects)
                    {
                        if (o is Folder)
                        {
                            Folder f = o as Folder;
                            objects.AddRange(f.RecursiveXenObjects);
                        }
                        else
                            objects.Add(o);
                    }
                }
                return objects.ToArray();
            }
        }

        public int XenObjectsCount
        {
            get
            {
                lock (xenObjects)
                    return xenObjects.Count;
            }
        }

        public Folder Parent
        {
            get { return parent; }
        }

        public void AddObject(IXenObject ixmo)
        {
            lock (xenObjects)
            {
                if (IsIndexedValue(ixmo) && EnsureIndex())
                {
                    bool contained = memberRefs.Contains(ixmo.opaque_ref) || MatchesMemberFolder(ixmo);
                    indexedProbeHook?.Invoke();

                    // References change without this lock. Trust the answer only if none
                    // changed since the index was built; otherwise ask the list.
                    if (indexVersion == XenObjectReferences.Version)
                    {
                        if (contained)
                            return;

                        xenObjects.Add(ixmo);
                        IndexMember(ixmo);
                        return;
                    }
                    DropIndex();
                }

                if (xenObjects.Contains(ixmo))
                    return;

                xenObjects.Add(ixmo);
                if (memberRefs != null)
                    IndexMember(ixmo);
            }
        }

        public bool RemoveObject(IXenObject ixmo)
        {
            lock (xenObjects)
            {
                // The same first-match search and removal as List<T>.Remove.
                int index = xenObjects.IndexOf(ixmo);
                if (index < 0)
                    return false;

                IXenObject removed = xenObjects[index];
                xenObjects.RemoveAt(index);
                UnindexMember(removed);
                return true;
            }
        }

        private bool EnsureIndex()
        {
            long version = XenObjectReferences.Version;
            if (memberRefs != null && indexVersion == version)
                return true;

            DropIndex();
            if (xenObjects.Count < IndexThreshold || (indexBlocked && blockedVersion == version))
                return false;

            if (pendingVersion != version)
            {
                pendingVersion = version;
                pendingAdds = 0;
            }
            if (pendingAdds++ < RebuildDelay)
                return false;

            var refs = new HashSet<string>(xenObjects.Count, StringComparer.Ordinal);
            var folders = new List<Folder>();
            foreach (IXenObject member in xenObjects)
            {
                if (IsReferenceMember(member))
                {
                    if (!refs.Add(member.opaque_ref))
                        return BlockIndex(version);
                }
                else if (member != null && member.GetType() == typeof(Folder))
                {
                    folders.Add((Folder)member);
                }
                else
                {
                    return BlockIndex(version);
                }
            }

            indexBuiltHook?.Invoke();
            // A reference changed while members were read: refs may hold its old value.
            if (XenObjectReferences.Version != version)
                return false;

            memberRefs = refs;
            memberFolders = folders;
            indexVersion = version;
            indexBlocked = false;
            return true;
        }

        private bool BlockIndex(long version)
        {
            // Keep using the list until a member leaves or a counted reference changes.
            // Assigning a null-reference member its first reference is not counted, so
            // such a folder stays on the list (still exact) until a removal.
            DropIndex();
            indexBlocked = true;
            blockedVersion = version;
            return false;
        }

        private void DropIndex()
        {
            memberRefs = null;
            memberFolders = null;
        }

        private void IndexMember(IXenObject member)
        {
            if (indexVersion != XenObjectReferences.Version)
            {
                DropIndex();
            }
            else if (IsReferenceMember(member))
            {
                if (!memberRefs.Add(member.opaque_ref))
                    BlockIndex(indexVersion);
            }
            else if (member != null && member.GetType() == typeof(Folder))
            {
                memberFolders.Add((Folder)member);
            }
            else
            {
                BlockIndex(indexVersion);
            }
        }

        private void UnindexMember(IXenObject member)
        {
            // The removed member may be the one that prevented indexing.
            indexBlocked = false;
            if (memberRefs == null)
                return;

            if (indexVersion != XenObjectReferences.Version)
            {
                DropIndex();
            }
            else if (IsReferenceMember(member))
            {
                memberRefs.Remove(member.opaque_ref);
            }
            else
            {
                int index = memberFolders.FindIndex(folder => ReferenceEquals(folder, member));
                if (index >= 0)
                {
                    memberFolders.RemoveAt(index);
                }
                else
                {
                    DropIndex();
                }
            }
        }

        private bool MatchesMemberFolder(IXenObject ixmo)
        {
            // Folder.Equals only accepts folders.
            if (!(ixmo is Folder))
                return false;

            foreach (Folder folder in memberFolders)
            {
                if (folder.Equals(ixmo))
                    return true;
            }
            return false;
        }

        private static bool IsIndexedValue(IXenObject ixmo)
        {
            // Exact types: subclasses could override Equals or reimplement opaque_ref.
            return ixmo != null && (XenObjectReferences.IsIndexedType(ixmo.GetType()) || ixmo.GetType() == typeof(Folder));
        }

        private static bool IsReferenceMember(IXenObject member)
        {
            // Only these members are hashed, so only their reference changes are counted.
            return member != null && member.opaque_ref != null && XenObjectReferences.IsIndexedType(member.GetType());
        }

        public override string ToString()
        {
            return _name_label;
        }

        public bool IsRootFolder
        {
            get
            {
                return (Parent == null);
            }
        }

        public override bool Equals(object obj)
        {
            Folder other = obj as Folder;

            return other != null &&
                FullPath().Equals(other.FullPath());
        }

        private string FullPath()
        {
            if (this.Path != "/")
                return string.Format("{0}/{1}", this.Path, _name_label);
            return string.Format("/{0}",name_label);
        }


        public override int GetHashCode()
        {
            return FullPath().GetHashCode();
        }

        #region IComparable Members


        public override int CompareTo(Folder other)
        {
            if (other == null)
                return 1;

            return StringUtility.NaturalCompare(_name_label, other._name_label);
        }

        #endregion

        public override void UpdateFrom(Folder update)
        {
        }

        public override string SaveChanges(Session session, string _serverOpaqueRef, Folder serverObject)
        {
            return String.Empty;
        }

        public bool IsChildOf(IXenObject target)
        {
            if (Parent == null)
                return false;

            if (Parent.opaque_ref == target.opaque_ref)
                return true;

            return Parent.IsChildOf(target);
        }

        public override string Name()
        {
            return name_label;
        }
    }
}
