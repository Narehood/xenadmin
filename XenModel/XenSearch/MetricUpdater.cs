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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.IO;
using System.Xml;
using XenAPI;
using XenAdmin.Core;
using XenAdmin.Network;
using System.Threading.Tasks;

namespace XenAdmin.XenSearch
{
    public class MetricUpdater
    {
        private static readonly log4net.ILog log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);
        private const int _sleep = 30000;

        private Thread _metricUpdaterThread;
        private readonly object _monitor = new object();
        private bool _run;
        private bool _pause;
        private bool _refreshPending;

        // Only the event thread builds membership. Once published, only metric values change.
        private volatile Dictionary<Host, HostMetric> _hosts = new Dictionary<Host, HostMetric>(HostComparer.Instance);
        private readonly HashSet<object> _seenMetrics = new HashSet<object>();

        public event EventHandler MetricsUpdated;

        /// <summary>
        /// start or resume thread
        /// </summary>
        public void Start()
        {
            lock (_monitor)
            {
                if (_run && !_pause)
                    return;

                _run = true;
                _pause = false;
                if (_metricUpdaterThread == null)
                {
                    log.Info("Starting MetricUpdater thread");
                    _metricUpdaterThread = new Thread(UpdateMetrics) {IsBackground = true, Name = "MetricUpdater"};
                    _metricUpdaterThread.Start();
                }

                RequestRefresh();
            }
        }

        public void Pause()
        {
            lock (_monitor)
                _pause = true;
        }

        public void Stop()
        {
            log.Info("Stopping MetricUpdater thread");
            lock (_monitor)
            {
                _run = false;
                Monitor.PulseAll(_monitor);
            }
        }

        private void UpdateMetrics()
        {
            while (true)
            {
                Dictionary<Host, HostMetric> hosts;
                lock (_monitor)
                {
                    // Consume the wake-up before polling. A change during I/O must wake the next pulse.
                    while (_run && (_pause || !_refreshPending))
                    {
                        if (!Monitor.Wait(_monitor, _pause ? Timeout.Infinite : _sleep))
                            _refreshPending = true;
                    }
                    if (!_run)
                    {
                        // Stop and Start may race with a slow poll. Retire the worker under
                        // the same lock so Start either resumes this one or creates a new one.
                        _metricUpdaterThread = null;
                        return;
                    }

                    _refreshPending = false;
                    hosts = _hosts;
                }

                Poll(hosts);
                OnMetricsUpdate(EventArgs.Empty);
            }
        }

        private static void DistributeValues(Dictionary<string, double> value, HostMetric host)
        {
            foreach (KeyValuePair<string, double> kvp in value)
            {
                string[] bits = kvp.Key.Split(':');
                if (bits.Length < 4)
                    continue;

                double currentValue = kvp.Value;
                string key = GetSetName(kvp.Key);

                if (bits[1].ToLowerInvariant() == "host")
                {
                    host.Values[key] = currentValue;
                }
                else
                {
                    VmMetric vm = host.GetVmByUuid(bits[2]);
                    if (vm == null)
                        continue;
                    vm.Values[key] = currentValue;
                }
            }
        }

        private static Dictionary<string, double> ValuesFor(Host host)
        {
            if (string.IsNullOrEmpty(host.address))
                return new Dictionary<string, double>();

            try
            {
                Session session = host.Connection.Session;
                if (session != null)
                    return AllValues(HTTPHelper.GET(GetUri(session, host), host.Connection, true));
            }
            catch (Exception e)
            {
                log.Warn(string.Format("Exception getting metrics for {0}", Helpers.GetName(host)), e);
            }
            return new Dictionary<string, double>();
        }

        private static Dictionary<string, double> AllValues(Stream httpstream)
        {
            var result = new Dictionary<string, double>();
            var keys = new List<string>();

            using (var reader = XmlReader.Create(httpstream))
            {
                string lastnode = "";
                int lastkey = 0;

                while (reader.Read())
                {
                    if (reader.NodeType == XmlNodeType.Element)
                    {
                        lastnode = reader.Name;
                        if (lastnode == "row")
                            lastkey = 0;
                    }

                    if (reader.NodeType != XmlNodeType.Text)
                        continue;

                    if (lastnode == "entry")
                        keys.Add(reader.ReadContentAsString());

                    if (lastnode == "v")
                    {
                        result[keys[lastkey]] = Helpers.StringToDouble(reader.ReadContentAsString());
                        lastkey++;
                    }
                }
            }
            return result;
        }

        public void SetXenObjects(IXenObject[] objects)
        {
            InvokeHelper.AssertOnEventThread();

            var current = _hosts;
            if (SameScope(objects, current))
                return;

            var hosts = new Dictionary<Host, HostMetric>(HostComparer.Instance);
            Dictionary<(IXenConnection, string), HostMetric> previousLocations = null;
            bool refresh = false;
            foreach (var obj in objects)
            {
                var host = GetHost(obj);
                if (host == null)
                    continue;

                current.TryGetValue(host, out var previous);
                if (previous != null && !previous.Matches(host))
                    previous = null;

                if (!hosts.TryGetValue(host, out var metric))
                {
                    // Share live samples only for retained members. A late response for a
                    // removed VM must not reach a later search that selects it again.
                    metric = new HostMetric(host, previous?.Values);
                    hosts.Add(host, metric);
                    // Search creates a new addressless placeholder for each disconnected server.
                    refresh |= previous == null && !string.IsNullOrEmpty(host.address);
                }

                if (obj is VM vm && !metric.VMs.ContainsKey(vm.uuid))
                {
                    var retained = previous?.GetVmByUuid(vm.uuid);
                    refresh |= retained == null;
                    metric.VMs.Add(vm.uuid, retained ?? NewVmMetric(host, vm.uuid));
                }
            }

            lock (_monitor)
            {
                _hosts = hosts;
                if (refresh)
                    RequestRefresh();
            }

            VmMetric NewVmMetric(Host destination, string uuid)
            {
                var sample = new VmMetric();
                if (current.Count == 0 || (current.Count == 1 && current.ContainsKey(destination)))
                    return sample;

                // Build this index only if a VM could have moved. One scan covers a bulk migration.
                if (previousLocations == null)
                {
                    previousLocations = new Dictionary<(IXenConnection, string), HostMetric>();
                    foreach (var previousHost in current.Values)
                        foreach (var id in previousHost.VMs.Keys)
                            previousLocations[(previousHost.Host.Connection, id)] = previousHost;
                }

                // Copy the last values so a late response from the old host stays detached.
                if (previousLocations.TryGetValue((destination.Connection, uuid), out var source) &&
                    ReferenceEquals(source.Host.Connection, destination.Connection) &&
                    source.Host.opaque_ref != destination.opaque_ref)
                {
                    foreach (var value in source.VMs[uuid].Values)
                        sample.Values[value.Key] = value.Value;
                }
                return sample;
            }
        }

        private bool SameScope(IXenObject[] objects, Dictionary<Host, HostMetric> current)
        {
            // QueryPanel may repeat or reorder rows. Count each distinct metric once,
            // including the implicit host of a VM, without rebuilding unchanged scopes.
            try
            {
                int expected = current.Count;
                foreach (var obj in objects)
                {
                    var host = GetHost(obj);
                    if (host == null)
                        continue;

                    if (!current.TryGetValue(host, out var metric) || !metric.Matches(host))
                        return false;

                    if (_seenMetrics.Add(metric))
                        expected += metric.VMs.Count;

                    if (obj is VM vm)
                    {
                        if (!metric.VMs.TryGetValue(vm.uuid, out var guest))
                            return false;
                        _seenMetrics.Add(guest);
                    }
                }
                return _seenMetrics.Count == expected;
            }
            finally
            {
                _seenMetrics.Clear();
            }
        }

        public double GetValue(IXenObject obj, string property)
        {
            Host host = GetHost(obj);
            if (host == null)
                return 0d;

            HostMetric host_resident;
            if (!_hosts.TryGetValue(host, out host_resident))
                return 0d;

            if (obj is Host)
            {
                double result;
                if (host_resident.Values.TryGetValue(property, out result))
                    return result;
                return 0d;
            }

            string uuid = Helpers.GetUuid(obj);

            VmMetric vm = host_resident.GetVmByUuid(uuid);

            if (vm != null)
            {
                double result;
                if (vm.Values.TryGetValue(property, out result))
                    return result;
            }

            return 0d;
       }

        private const string RrdUpdatesPath = "rrd_updates";
        private const string RrdHostAndVmUpdatesQuery = "session_id={0}&start={1}&cf={2}&interval={3}&host=true";
        private const long TicksInTenSeconds = 100000000;
        private const string RrdCFAverage = "AVERAGE";

        private static Uri GetUri(Session session, Host host)
        {
            UriBuilder builder = new UriBuilder();
            builder.Scheme = host.Connection.UriScheme;
            builder.Host = host.address;
            builder.Port = host.Connection.Port;
            builder.Path = RrdUpdatesPath;
            builder.Query = string.Format(RrdHostAndVmUpdatesQuery, Uri.EscapeDataString(session.opaque_ref), Util.TicksToSecondsSince1970(DateTime.UtcNow.Ticks - (host.Connection.ServerTimeOffset.Ticks + TicksInTenSeconds)), RrdCFAverage, 5);
            return builder.Uri;
        }

        private static Host GetHost(IXenObject obj)
        {
            Host host = obj as Host;
            if (host == null && obj is VM)
            {
                host = obj.Connection.Resolve<Host>(((VM)obj).resident_on);
                if (host == null)
                {
                    host = Helpers.GetCoordinator(obj.Connection);
                }
            }
            return host;
        }

        private static string GetSetName(string p)
        {
            string[] bits = p.Split(':');
            return bits[bits.Length - 1];
        }

        public void Prod()
        {
            lock (_monitor)
                RequestRefresh();
        }

        private void RequestRefresh()
        {
            _refreshPending = true;
            Monitor.PulseAll(_monitor);
        }

        protected virtual void OnMetricsUpdate(EventArgs e)
        {
            EventHandler handler = MetricsUpdated;

            if (handler != null)
            {
                handler(this, e);
            }
        }

        // Host.Equals compares only opaque_ref, which is scoped to one connection.
        private sealed class HostComparer : IEqualityComparer<Host>
        {
            public static readonly HostComparer Instance = new HostComparer();

            public bool Equals(Host x, Host y) =>
                ReferenceEquals(x.Connection, y.Connection) && x.opaque_ref == y.opaque_ref;

            public int GetHashCode(Host host) => (host.Connection, host.opaque_ref).GetHashCode();
        }

        private class HostMetric
        {
            public readonly Host Host;
            public readonly ConcurrentDictionary<string, double> Values;
            public readonly Dictionary<string, VmMetric> VMs = new Dictionary<string, VmMetric>();

            public HostMetric(Host host, ConcurrentDictionary<string, double> values)
            {
                Host = host;
                Values = values ?? new ConcurrentDictionary<string, double>();
            }

            // HostComparer already matched the connection and opaque reference. Grouped
            // searches recreate disconnected placeholders even when nothing changed.
            public bool Matches(Host host) => ReferenceEquals(Host, host) ||
                (string.IsNullOrEmpty(Host.address) && string.IsNullOrEmpty(host.address) &&
                 host.Connection?.IsConnected == false);

            public VmMetric GetVmByUuid(string uuid)
            {
                VmMetric ans;
                if (VMs.TryGetValue(uuid, out ans))
                    return ans;
                return null;
            }
        }

        private class VmMetric
        {
            public readonly ConcurrentDictionary<string, double> Values = new ConcurrentDictionary<string, double>();
        }

        /// <summary>
        /// This function is used for generate resource report only.
        /// </summary>
        public void UpdateMetricsOnce()
        {
            Poll(_hosts);
        }

        private void Poll(Dictionary<Host, HostMetric> hosts)
        {
            if (hosts.Count == 0)
                return;

            Parallel.ForEach(hosts, pair =>
            {
                // A slow pulse can still have hosts queued after the search has narrowed.
                var host = pair.Key;
                if (host.Connection.IsConnected && _hosts.TryGetValue(host, out var active) &&
                    ReferenceEquals(active.Values, pair.Value.Values))
                    DistributeValues(ValuesFor(host), pair.Value);
            });
        }
    }
}
