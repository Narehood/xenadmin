using System;
using System.Linq;
using XenAdmin.Core;
using XenAdmin.Network;
using XenAPI;
using Xunit;

namespace XenCenterLib.Tests
{
    public sealed class HostMaintenanceVmTests
    {
        [Fact]
        public void MissingOrEmptyListsDoNotRequireAConnection()
        {
            var host = new Host { other_config = null };
            Assert.Empty(host.GetMigratedEvacuatedVMs());
            host.other_config = new()
            {
                [Host.MAINTENANCE_MODE_EVACUATED_VMS_HALTED] = null,
                [Host.MAINTENANCE_MODE_EVACUATED_VMS_SUSPENDED] = ""
            };
            Assert.Empty(host.GetMigratedEvacuatedVMs());
            Assert.Empty(host.GetHaltedEvacuatedVMs());
            Assert.Empty(host.GetSuspendedEvacuatedVMs());
        }

        [Fact]
        public void SavedOrderAndExactTokensIncludeEmptyButNotNullUuids()
        {
            using var connection = new XenConnection();
            var host = HostWithMigratedVms(connection, "b,UNKNOWN, a,,c,b,a,");
            AddVm(connection, "null", null);
            var empty = AddVm(connection, "empty", "");
            var a = AddVm(connection, "first", "a");
            var b = AddVm(connection, "second", "b");
            var c = AddVm(connection, "third", "c");
            AddVm(connection, "different-case", "unknown");

            Assert.Equal(new[] { b, empty, c, a }, host.GetMigratedEvacuatedVMs());
        }

        [Theory]
        [InlineData("duplicate")]
        [InlineData("missing,duplicate,duplicate")]
        public void FirstCachedMatchWinsBeforePowerStateFiltering(string saved)
        {
            using var connection = new XenConnection();
            var host = HostWithMigratedVms(connection, saved);
            host.other_config[Host.MAINTENANCE_MODE_EVACUATED_VMS_HALTED] = saved;
            host.other_config[Host.MAINTENANCE_MODE_EVACUATED_VMS_SUSPENDED] = saved;
            AddVm(connection, "one", "duplicate");
            AddVm(connection, "two", "duplicate");
            var snapshot = connection.Cache.VMs;
            snapshot[0].power_state = vm_power_state.Halted;

            Assert.Empty(host.GetMigratedEvacuatedVMs());
            Assert.Same(snapshot[0], Assert.Single(host.GetHaltedEvacuatedVMs()));
            snapshot[0].power_state = vm_power_state.Suspended;
            Assert.Empty(host.GetHaltedEvacuatedVMs());
            Assert.Same(snapshot[0], Assert.Single(host.GetSuspendedEvacuatedVMs()));

            connection.Cache.UpdateFrom(connection, [new ObjectChange(typeof(VM), snapshot[0].opaque_ref, null)]);
            Assert.Same(snapshot[1], Assert.Single(host.GetMigratedEvacuatedVMs()));
        }

        [Theory]
        [InlineData("shared-ref")]
        [InlineData(null)]
        public void DeduplicatesByOpaqueReferenceInSavedOrder(string reference)
        {
            using var connection = new XenConnection();
            var host = HostWithMigratedVms(connection, "b,a,b");
            var a = AddVm(connection, "first", "a");
            var b = AddVm(connection, "second", "b");
            a.opaque_ref = b.opaque_ref = reference;

            Assert.Same(b, Assert.Single(host.GetMigratedEvacuatedVMs()));
        }

        [Fact]
        public void ReadsCurrentMembershipAndResidencyAfterMigrationReplacementAndDisconnect()
        {
            using var connection = new XenConnection();
            var host = HostWithMigratedVms(connection, "guest,missing");
            var vm = AddVm(connection, "ref", "guest");
            vm.resident_on = new XenRef<Host>("elsewhere");
            Assert.Same(vm, Assert.Single(host.GetMigratedEvacuatedVMs()));

            // Both clients reconcile residency after reading the saved list.
            vm.resident_on = new XenRef<Host>(host.opaque_ref);
            Assert.Same(vm, Assert.Single(host.GetMigratedEvacuatedVMs()));
            vm.uuid = "changed";
            Assert.Empty(host.GetMigratedEvacuatedVMs());
            var replacement = AddVm(connection, "replacement", "guest");
            Assert.Same(replacement, Assert.Single(host.GetMigratedEvacuatedVMs()));

            connection.EndConnect(clearCache: true);
            Assert.Empty(host.GetMigratedEvacuatedVMs());
            var reconnected = AddVm(connection, "replacement", "guest");
            Assert.NotSame(replacement, reconnected);
            Assert.Same(reconnected, Assert.Single(host.GetMigratedEvacuatedVMs()));
        }

        [Theory]
        [InlineData("")]
        [InlineData("guest")]
        [InlineData("guest,missing,guest,other")]
        public void UnrelatedInventoryAddsAtMostOneSnapshotPerSavedList(string saved)
        {
            using var connection = new XenConnection();
            var host = HostWithMigratedVms(connection, saved);
            AddVm(connection, "ref", "guest");
            long small = AllocatedBytes();
            const int extra = 2048;
            connection.Cache.UpdateFrom(connection, Enumerable.Range(0, extra)
                .Select(i => new ObjectChange(typeof(VM), $"ref-{i}", new VM { uuid = $"uuid-{i}" })).ToArray());
            long large = AllocatedBytes();

            int snapshotBytes = saved.Length == 0 ? 0 : extra * IntPtr.Size;
            Assert.True(large <= small + snapshotBytes + 4096, $"Allocations grew from {small} to {large} bytes.");

            long AllocatedBytes()
            {
                host.GetMigratedEvacuatedVMs();
                long before = GC.GetAllocatedBytesForCurrentThread();
                host.GetMigratedEvacuatedVMs();
                return GC.GetAllocatedBytesForCurrentThread() - before;
            }
        }

        private static Host HostWithMigratedVms(XenConnection connection, string saved) => new()
        {
            Connection = connection,
            opaque_ref = "host",
            other_config = new() { [Host.MAINTENANCE_MODE_EVACUATED_VMS_MIGRATED] = saved }
        };

        private static VM AddVm(XenConnection connection, string reference, string uuid)
        {
            var vm = new VM { uuid = uuid, power_state = vm_power_state.Running };
            connection.Cache.UpdateFrom(connection, [new ObjectChange(typeof(VM), reference, vm)]);
            return connection.Resolve(new XenRef<VM>(reference));
        }
    }
}
