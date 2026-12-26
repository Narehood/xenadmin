using System;
using System.Collections.Generic;
using System.Linq;
using XenAPI;

namespace XenAdmin.Core
{
    /// <summary>
    /// Resolves the columns of one RRD response. Each cache getter copies all pool
    /// records of its type. Take snapshots only on demand and keep them off the poller.
    /// </summary>
    public sealed class RrdLegend
    {
        public IXenObject Target { get; }

        private Dictionary<string, Host> _hostsByUuid;
        private VM[] _vmSnapshot;
        private string _firstVmUuid;
        private VM _firstVm;
        private Dictionary<string, VM> _vmsByUuid;
        private VIF[] _vifSnapshot;
        private string _firstVifOwner;
        private VIF[] _firstOwnerVifs;
        private ILookup<string, VIF> _vifsByVm;

        public RrdLegend(IXenObject target)
        {
            Target = target;
        }

        /// <summary>Finds the first matching owner and flags sources from a different host or VM.</summary>
        public IXenObject Resolve(string objectType, string uuid, out bool hide)
        {
            switch (objectType)
            {
                case "host":
                    hide = (Target as Host)?.uuid != uuid;
                    if (_hostsByUuid == null)
                        _hostsByUuid = Index(Target.Connection.Cache.Hosts, h => h.uuid);
                    return _hostsByUuid.TryGetValue(uuid, out var host) ? host : null;
                case "vm":
                    hide = (Target as VM)?.uuid != uuid;
                    return FindVm(uuid);
                default:
                    hide = true;
                    return null;
            }
        }

        private VM FindVm(string uuid)
        {
            // A VM poll normally asks about one UUID. Remember even a miss, and
            // only build a pool-wide index if another VM actually appears.
            if (_vmSnapshot == null)
            {
                _vmSnapshot = Target.Connection.Cache.VMs;
                _firstVmUuid = uuid;
                _firstVm = Array.Find(_vmSnapshot, vm => vm.uuid == _firstVmUuid);
            }
            if (uuid == _firstVmUuid)
                return _firstVm;

            if (_vmsByUuid == null)
                _vmsByUuid = Index(_vmSnapshot, vm => vm.uuid);
            return _vmsByUuid.TryGetValue(uuid, out var match) ? match : null;
        }

        private static Dictionary<string, T> Index<T>(T[] records, Func<T, string> getUuid)
        {
            var index = new Dictionary<string, T>(records.Length, StringComparer.Ordinal);
            foreach (var record in records)
            {
                // Match the original FirstOrDefault, including duplicate and empty UUIDs.
                var uuid = getUuid(record);
                if (uuid != null && !index.ContainsKey(uuid))
                    index.Add(uuid, record);
            }
            return index;
        }

        internal IEnumerable<VIF> VifsFor(IXenObject owner)
        {
            if (!ReferenceEquals(owner.Connection, Target.Connection))
                return owner.Connection.Cache.VIFs;

            if (_vifSnapshot == null)
                _vifSnapshot = Target.Connection.Cache.VIFs;

            // A host can match any resident VM. Preserve cache order across VMs.
            if (!(owner is VM))
                return _vifSnapshot;

            // One VM can have several devices and directions, even on a host poll.
            if (_firstOwnerVifs == null)
            {
                _firstVifOwner = owner.opaque_ref;
                _firstOwnerVifs = Array.FindAll(_vifSnapshot, vif => vif.VM?.opaque_ref == _firstVifOwner);
            }
            if (owner.opaque_ref == _firstVifOwner)
                return _firstOwnerVifs;

            // Keep all candidates in order. An earlier VIF with the same device
            // may reference a network the connection cannot resolve.
            if (_vifsByVm == null)
                _vifsByVm = _vifSnapshot.ToLookup(vif => vif.VM?.opaque_ref, StringComparer.Ordinal);
            return _vifsByVm[owner.opaque_ref];
        }
    }
}
