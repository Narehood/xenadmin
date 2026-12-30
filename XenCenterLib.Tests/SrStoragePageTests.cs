using System;
using System.Collections.Generic;
using System.Linq;
using XenAdmin.Core;
using XenAdmin.Network;
using XenAdmin.TabPages;
using XenAPI;
using Xunit;

namespace XenCenterLib.Tests
{
    public sealed class SrStoragePageTests
    {
        [Fact]
        public void RefreshAddsRemovesAndRetainsRowsInExistingOrder()
        {
            using var c = new Inventory();
            var a = c.Disk("a");
            var b = c.Disk("b");
            var d = c.Disk("d");
            var rows = new[] { new Row(b), new Row(a), new Row(d) };
            var e = c.Disk("e");
            var f = c.Disk("f");
            c.Sr.VDIs = [new("f"), new("b"), new("e"), new("b"), new("missing"), null];

            var data = c.Refresh(rows);
            Assert.Equal(new[] { rows[1], rows[2] }, data.Removals);
            Assert.Same(rows[0], Assert.Single(data.Updates));
            Assert.Equal(new[] { f, e }, data.Additions);

            c.Sr.VDIs.Reverse();
            var retained = c.Refresh([new Row(e), new Row(b), new Row(f)]);
            Assert.Empty(retained.Removals);
            Assert.Empty(retained.Additions);
            Assert.Equal(new[] { e, b, f }, retained.Updates.Select(row => row.Disk));
        }

        [Fact]
        public void FiltersHiddenMissingUnmanagedAndIntermediateDisksBeforeStorageLinkDetection()
        {
            using var c = new Inventory();
            var hidden = c.Disk("hidden");
            hidden.other_config["HideFromXenCenter"] = "true";
            hidden.sm_config["SVID"] = "volume";
            c.Disk("missing").missing = true;
            c.Disk("unmanaged").managed = false;
            c.Disk("intermediate").sm_config["base_mirror"] = "true";
            var visible = c.Disk("visible");
            Assert.Same(visible, Assert.Single(c.Refresh().Additions));
            Assert.False(c.Refresh().ShowStorageLink);

            var shown = c.Refresh(showHidden: true);
            Assert.Equal(new[] { hidden, visible }, shown.Additions);
            Assert.True(shown.ShowStorageLink);

            // A row for a disk that becomes hidden is removed.
            var row = new Row(hidden);
            Assert.Same(row, Assert.Single(c.Refresh([row]).Removals));
        }

        [Theory]
        [InlineData("duplicate")]
        [InlineData(null)]
        [InlineData("")]
        public void RowMembershipUsesOpaqueReferencesEvenWithDuplicateOrNullUuids(string uuid)
        {
            using var c = new Inventory();
            var a = c.Disk("a");
            var b = c.Disk("b");
            a.uuid = b.uuid = uuid;
            var sameReference = (VDI)a.Clone();
            sameReference.uuid = "different";
            var row = new Row(sameReference);

            var data = c.Refresh([row]);
            Assert.Empty(data.Removals);
            Assert.Same(row, Assert.Single(data.Updates));
            Assert.Same(b, Assert.Single(data.Additions));
        }

        [Fact]
        public void LargeRefreshMatchesListMembershipForEveryRow()
        {
            using var c = new Inventory();
            var disks = Enumerable.Range(0, 400).Select(i => c.Disk("d" + i)).ToList();
            var rows = disks.Where((_, i) => i % 3 != 0).Select(disk => new Row(disk)).ToList();
            rows.Add(new Row(new VDI { opaque_ref = "gone" }));
            c.Sr.VDIs.RemoveAll(reference => int.Parse(reference.opaque_ref.Substring(1)) % 5 == 0);

            var data = c.Refresh(rows);
            var shown = c.ResolveAll(c.Sr.VDIs);
            Assert.Equal(rows.Where(row => !shown.Contains(row.Disk)), data.Removals);
            Assert.Equal(rows.Where(row => shown.Contains(row.Disk)), data.Updates);
            Assert.Equal(shown.Where(disk => !rows.Any(row => row.Disk.Equals(disk))), data.Additions);
        }

        [Theory]
        [InlineData("same")]
        [InlineData(null)]
        [InlineData("")]
        public void SuspendOwnersMatchVmsOfVdiForResolvedUuidsSortingAndSnapshotLabels(string uuid)
        {
            using var c = new Inventory();
            var a = c.Disk("a", vdi_type.suspend);
            var alias = c.Disk("alias", vdi_type.user);
            a.uuid = alias.uuid = uuid;
            c.Guest("z", "Guest 10", "a");
            c.Guest("a", "Guest 2", "alias");
            c.Guest("snapshot", "Saved", "a").is_a_snapshot = true;
            c.Guest("hidden", "Hidden", "alias").other_config["HideFromXenCenter"] = "true";
            c.Guest("internal", Helpers.GuiTempObjectPrefix + "temporary", "alias");
            c.Guest("unresolved", "Gone", "gone");
            c.Guest("null-ref", "Null ref", null);
            var distinct = c.Disk("distinct", vdi_type.suspend);
            distinct.uuid = uuid == null ? "" : null;
            c.Guest("other", "Other UUID", "distinct");
            var unowned = c.Disk("unowned", vdi_type.suspend);

            var names = new SrStorageVmNames();
            foreach (var disk in new[] { a, alias, distinct, unowned, a })
                Assert.Equal(disk.VMsOfVDI(), names.For(disk));

            var text = names.For(a);
            Assert.Contains("Guest 2, Guest 10", text);
            Assert.Contains("Hidden", text);
            Assert.Contains(string.Format(XenAdmin.Messages.SNAPSHOT_BRACKETS, "Saved"), text);
            Assert.DoesNotContain("Other UUID", text);
            Assert.DoesNotContain("temporary", text);
            Assert.Equal("", names.For(unowned));
        }

        [Fact]
        public void EmptyNamesSharedDisksCrashdumpsAndVbdOwnersMatchVmsOfVdi()
        {
            using var c = new Inventory();
            var suspend = c.Disk("suspend", vdi_type.suspend);
            c.Guest("empty", "", "suspend");
            c.Guest("named", "Named", "suspend");
            c.Guest("second", "Second", null);
            var crash = c.Disk("crash", vdi_type.crashdump);
            c.Add("dump", new Crashdump { VM = new("named") });
            crash.crash_dumps = [new("missing"), new("dump"), new("dump")];
            var shared = c.Disk("shared");
            c.Add("vbd", new VBD { VM = new("named") });
            c.Add("vbd2", new VBD { VM = new("second") });
            c.Add("orphan", new VBD { VM = new("missing") });
            shared.VBDs = [new("vbd2"), new("vbd"), new("orphan"), new("gone"), new("vbd")];

            var names = new SrStorageVmNames();
            foreach (var disk in new[] { suspend, crash, shared })
                Assert.Equal(disk.VMsOfVDI(), names.For(disk));
            Assert.Equal(", Named", names.For(suspend));
            Assert.Equal("Named, Named, Second", names.For(shared));
        }

        [Fact]
        public void NextRefreshSeesRenamesMovesResumesAndDeletions()
        {
            using var c = new Inventory();
            var a = c.Disk("a", vdi_type.suspend);
            var b = c.Disk("b", vdi_type.suspend);
            var vm = c.Guest("vm", "Before", "a");
            var first = new SrStorageVmNames();
            Assert.Equal("Before", first.For(a));

            vm.name_label = "After";
            vm.suspend_VDI = new("b");
            var moved = new SrStorageVmNames();
            Assert.Equal("", moved.For(a));
            Assert.Equal("After", moved.For(b));

            vm.power_state = vm_power_state.Running;
            vm.suspend_VDI = new("OpaqueRef:NULL");
            Assert.Equal("", new SrStorageVmNames().For(b));

            vm.suspend_VDI = new("b");
            c.Cache.UpdateFrom(c, [new ObjectChange(typeof(VM), "vm", null)]);
            Assert.Equal("", new SrStorageVmNames().For(b));

            var row = new Row(a);
            c.Cache.UpdateFrom(c, [new ObjectChange(typeof(VDI), "a", null)]);
            Assert.Same(row, Assert.Single(c.Refresh([row]).Removals));
        }

        [Fact]
        public void OwnersComeFromEachDisksOwnConnection()
        {
            using var first = new Inventory();
            using var second = new Inventory();
            var here = first.Disk("disk", vdi_type.suspend);
            var there = second.Disk("disk", vdi_type.suspend);
            first.Guest("vm", "First pool", "disk");
            second.Guest("vm", "Second pool", "disk");

            var names = new SrStorageVmNames();
            Assert.Equal("First pool", names.For(here));
            Assert.Equal("Second pool", names.For(there));
            Assert.Equal("First pool", names.For(here));
        }

        [Fact]
        public void DisconnectAndReconnectDiscardRowsAndOwnersFromPreviousRefresh()
        {
            using var c = new Inventory();
            var old = c.Disk("disk", vdi_type.suspend);
            c.Guest("vm", "Old guest", "disk");
            var rows = new[] { new Row(old) };
            Assert.Same(rows[0], Assert.Single(c.Refresh(rows).Updates));
            Assert.Equal("Old guest", new SrStorageVmNames().For(old));

            c.EndConnect(clearCache: true);
            var disconnected = c.Refresh(rows);
            Assert.Same(rows[0], Assert.Single(disconnected.Removals));
            Assert.Empty(disconnected.Updates);
            Assert.Empty(disconnected.Additions);

            c.Sr.VDIs.Clear();
            var replacement = c.Disk("disk", vdi_type.suspend);
            c.Guest("vm", "New guest", "disk");
            var reconnected = Assert.Single(c.Refresh().Additions);
            Assert.Same(replacement, reconnected);
            Assert.Equal("New guest", new SrStorageVmNames().For(reconnected));
        }

        [Fact]
        public void SuspendOwnersAreFoundWithOnePassOverVmsAndOnlyWhenNeeded()
        {
            using var c = new Inventory();
            var disks = new List<VDI> { c.Disk("user") };
            for (int i = 0; i < 100; i++)
                c.Guest("vm" + i, "Guest " + i, "s" + i % 40);

            c.VdiResolutions = 0;
            var names = new SrStorageVmNames();
            names.For(disks[0]);
            Assert.Equal(0, c.VdiResolutions);

            for (int i = 0; i < 30; i++)
                disks.Add(c.Disk("s" + i, vdi_type.suspend));
            c.VdiResolutions = 0;
            foreach (var disk in disks)
                names.For(disk);
            Assert.Equal(100, c.VdiResolutions);

            c.VdiResolutions = 0;
            foreach (var disk in disks)
                disk.VMsOfVDI();
            Assert.Equal(30 * 100, c.VdiResolutions);
        }

        private sealed class Row(VDI disk)
        {
            internal readonly VDI Disk = disk;
        }

        private sealed class Inventory : XenConnection
        {
            internal readonly SR Sr;
            internal int VdiResolutions;

            internal Inventory() => Sr = Add("sr", new SR { type = "nfs", VDIs = [] });

            internal VDI Disk(string reference, vdi_type type = vdi_type.user)
            {
                var vdi = Add(reference, new VDI
                {
                    uuid = reference, name_label = reference, managed = true, type = type,
                    SR = new("sr"), VBDs = [], virtual_size = 1L << 30
                });
                Sr.VDIs.Add(new(reference));
                return vdi;
            }

            internal VM Guest(string reference, string name, string suspend) => Add(reference, new VM
            {
                uuid = reference, name_label = name, suspend_VDI = suspend == null ? null : new(suspend),
                power_state = vm_power_state.Suspended
            });

            internal T Add<T>(string reference, T record) where T : XenObject<T>
            {
                Cache.UpdateFrom(this, [new ObjectChange(typeof(T), reference, record)]);
                return Cache.Resolve(new XenRef<T>(reference));
            }

            internal SrStoragePageData<Row> Refresh(IList<Row> rows = null, bool showHidden = false) =>
                new(Sr, rows ?? Array.Empty<Row>(), row => row.Disk, showHidden);

            public override T Resolve<T>(XenRef<T> reference)
            {
                if (typeof(T) == typeof(VDI))
                    VdiResolutions++;
                return base.Resolve(reference);
            }
        }
    }
}
