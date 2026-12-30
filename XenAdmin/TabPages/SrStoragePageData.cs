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
using System.Linq;
using System.Text;
using XenAdmin.Network;
using XenAPI;

namespace XenAdmin.TabPages
{
    /// <summary>
    /// The row changes for one Storage tab refresh. It only decides which rows
    /// to keep, remove or add; cell text is produced later on the event thread.
    /// Generic over the row type so it can be tested without WinForms.
    /// </summary>
    internal sealed class SrStoragePageData<TRow>
    {
        /// <summary>Rows whose VDI is still shown, in their current order.</summary>
        internal readonly List<TRow> Updates;

        /// <summary>Rows whose VDI is no longer shown, in their current order.</summary>
        internal readonly List<TRow> Removals;

        /// <summary>Shown VDIs without a row, in the SR's VDI order.</summary>
        internal readonly List<VDI> Additions;

        internal readonly bool ShowStorageLink;

        internal SrStoragePageData(SR sr, IList<TRow> currentRows, Func<TRow, VDI> disk, bool showHidden)
        {
            var vdis = sr.Connection.ResolveAll(sr.VDIs)
                .Where(vdi => vdi.Show(showHidden) && !vdi.IsAnIntermediateStorageMotionSnapshot()).ToList();
            ShowStorageLink = vdis.Any(vdi => vdi.sm_config.ContainsKey("SVID"));

            // Same opaque-reference equality as List.Contains, without scanning
            // every shown VDI for every existing row. An empty grid (the first
            // refresh of a newly selected SR) has nothing to look up.
            var shown = currentRows.Count == 0 ? null : new HashSet<VDI>(vdis);
            Removals = currentRows.Where(row => !shown.Contains(disk(row))).ToList();
            Updates = currentRows.Except(Removals).ToList();
            Additions = vdis.Except(Updates.Select(disk)).ToList();
        }
    }

    /// <summary>
    /// The text of the Storage tab's VM column for one refresh. Use a new
    /// instance for every refresh, on the event thread that applies cache
    /// changes, so it sees the same cache as <see cref="VDI.VMsOfVDI"/>.
    /// For suspend images, VDI.VMsOfVDI checks every VM in the cache, once for
    /// each image. This finds the owners of all suspend images with one pass
    /// over the VMs, made when the first suspend image needs it.
    /// </summary>
    internal sealed class SrStorageVmNames
    {
        private readonly Dictionary<IXenConnection, SuspendOwners> owners =
            new Dictionary<IXenConnection, SuspendOwners>();

        internal string For(VDI vdi)
        {
            if (vdi.type != vdi_type.suspend)
                return vdi.VMsOfVDI();

            if (!owners.TryGetValue(vdi.Connection, out var index))
                owners.Add(vdi.Connection, index = new SuspendOwners(vdi.Connection));
            return index.Names(vdi.uuid);
        }

        /// <summary>
        /// The VMs whose suspend image resolves to each UUID, matched and sorted
        /// as VDI.GetVMs does for a suspend image.
        /// </summary>
        private sealed class SuspendOwners
        {
            private readonly Dictionary<string, List<VM>> byUuid =
                new Dictionary<string, List<VM>>(StringComparer.Ordinal);

            // VDI.GetVMs compares UUIDs with ==, so a null UUID matches null.
            private readonly List<VM> nullUuid = new List<VM>();

            internal SuspendOwners(IXenConnection connection)
            {
                foreach (var vm in connection.Cache.VMs)
                {
                    var vdi = connection.Resolve(vm.suspend_VDI);
                    if (vdi == null)
                        continue;

                    List<VM> list;
                    if (vdi.uuid == null)
                        list = nullUuid;
                    else if (!byUuid.TryGetValue(vdi.uuid, out list))
                        byUuid.Add(vdi.uuid, list = new List<VM>());
                    list.Add(vm);
                }

                nullUuid.Sort();
                foreach (var list in byUuid.Values)
                    list.Sort();
            }

            /// <summary>Formatted as VDI.VMsOfVDI formats its VMs.</summary>
            internal string Names(string uuid)
            {
                List<VM> list;
                if (uuid == null)
                    list = nullUuid;
                else if (!byUuid.TryGetValue(uuid, out list))
                    return "";

                var text = new StringBuilder();
                bool comma = false;
                foreach (var vm in list.Where(vm => vm.Show(true)))
                {
                    if (comma)
                        text.Append(", ");
                    else
                        comma = true;

                    text.Append(vm.is_a_snapshot ? string.Format(Messages.SNAPSHOT_BRACKETS, vm.Name()) : vm.Name());
                }
                return text.ToString();
            }
        }
    }
}
