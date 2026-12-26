using XenAdmin.Core;
using XenAdmin.Network;
using XenAPI;
using Xunit;

namespace XenCenterLib.Tests
{
    public sealed class SrMultipathTests
    {
        [Fact]
        public void ResolvesDisksOnceAcrossPbdsAndKeepsTheLastValidStatus()
        {
            using var connection = new Inventory();
            var sr = connection.Sr;
            connection.Second.other_config["mpath-b"] = "invalid";

            var disks = Assert.Single(sr.GetMultiPathStatusLunPerVDI()).Value;
            Assert.Equal(sr.VDIs.Count, connection.VdiResolutions);
            Assert.Equal("[2L, 2L]", disks[connection.DiskA]);
            Assert.Equal("[4, 4]", disks[connection.DiskB]);
            Assert.True(sr.MultipathAOK());

            sr.PBDs.Reverse();
            Assert.Equal("[1, 2]", Assert.Single(sr.GetMultiPathStatusLunPerVDI()).Value[connection.DiskA]);
            Assert.False(sr.MultipathAOK());
        }

        [Theory]
        [InlineData("disk-a", "DISK-A")]
        [InlineData(null, "")]
        [InlineData("", null)]
        public void FirstResolvedExactUuidWinsEvenForDuplicateOrNullIds(string uuid, string other)
        {
            using var connection = new Inventory();
            var sr = connection.Sr;
            connection.DiskA.uuid = uuid;
            connection.DiskB.uuid = other;
            connection.Add("duplicate", new VDI { uuid = uuid, VBDs = [new("vbd-b")] });
            sr.VDIs = [new("missing"), null, new("b"), new("a"), new("duplicate")];
            sr.sm_config["scsi-a"] = uuid;
            sr.sm_config["scsi-b"] = "unresolved";

            var disk = Assert.Single(Assert.Single(sr.GetMultiPathStatusLunPerVDI()).Value);
            Assert.Same(connection.DiskA, disk.Key);
            Assert.Equal("[2L, 2L]", disk.Value);
        }

        [Fact]
        public void InactiveMalformedAndUnmappedPathsNeverResolveDisks()
        {
            using var connection = new Inventory();
            connection.Sr.PBDs.Add(new("missing"));
            connection.First.other_config["multipathed"] = "false";
            connection.Second.other_config["mpath-a"] = "invalid";
            connection.Second.other_config["mpath-unmapped"] = "[0, 2]";
            connection.Second.other_config["other-a"] = "[0, 2]";

            Assert.Empty(connection.Sr.GetMultiPathStatusLunPerVDI());
            Assert.True(connection.Sr.MultipathAOK());
            Assert.Equal(0, connection.VdiResolutions);
        }

        [Fact]
        public void OnlyRunningGuestsWithResolvedAttachmentsContribute()
        {
            using var connection = new Inventory();
            var sr = connection.Sr;
            connection.Add("missing-vm", new VBD { VM = new("gone") });
            connection.Add("another-vbd", new VBD { VM = new("another") });
            var another = connection.Add("another", new VM { power_state = vm_power_state.Running });
            connection.DiskA.VBDs.AddRange([new("gone"), new("missing-vm"), new("another-vbd"), new("another-vbd")]);
            sr.PBDs.Add(new("first"));
            var rows = sr.GetMultiPathStatusLunPerVDI();
            Assert.Contains(connection.Guest, rows.Keys);
            Assert.Contains(another, rows.Keys);

            connection.Guest.power_state = vm_power_state.Halted;
            var row = Assert.Single(sr.GetMultiPathStatusLunPerVDI());
            Assert.Same(another, row.Key);
            Assert.Same(connection.DiskA, Assert.Single(row.Value).Key);
            Assert.False(sr.MultipathAOK());

            another.power_state = vm_power_state.Paused;
            Assert.Empty(sr.GetMultiPathStatusLunPerVDI());
            Assert.True(sr.MultipathAOK());
        }

        [Fact]
        public void EachCheckUsesCurrentSrMembershipAndCacheContents()
        {
            using var connection = new Inventory();
            var sr = connection.Sr;
            connection.Second.other_config["mpath-a"] = "[0, 2]";
            Assert.False(sr.MultipathAOK());

            sr.VDIs.RemoveAt(0);
            Assert.True(sr.MultipathAOK());
            sr.VDIs.Insert(0, new("a"));
            connection.Cache.UpdateFrom(connection, [new ObjectChange(typeof(VDI), "a", null)]);
            Assert.True(sr.MultipathAOK());
            var replacement = connection.Add("a", new VDI { uuid = "disk-a", VBDs = [new("vbd-a")] });
            Assert.False(sr.MultipathAOK());
            Assert.Contains(Assert.Single(sr.GetMultiPathStatusLunPerVDI()).Value.Keys,
                disk => ReferenceEquals(disk, replacement));

            connection.Cache.Clear();
            Assert.True(sr.MultipathAOK());
            sr.Connection = null;
            Assert.Empty(sr.GetMultiPathStatusLunPerVDI());
        }

        private sealed class Inventory : XenConnection
        {
            public readonly SR Sr;
            public readonly VM Guest;
            public readonly VDI DiskA, DiskB;
            public readonly PBD First, Second;
            public int VdiResolutions { get; private set; }

            public Inventory()
            {
                Guest = Add("guest", new VM { power_state = vm_power_state.Running });
                Add("vbd-a", new VBD { VM = new("guest"), VDI = new("a") });
                Add("vbd-b", new VBD { VM = new("guest"), VDI = new("b") });
                DiskA = Add("a", new VDI { uuid = "disk-a", VBDs = [new("vbd-a")] });
                DiskB = Add("b", new VDI { uuid = "disk-b", VBDs = [new("vbd-b")] });
                First = Add("first", new PBD
                {
                    other_config = new() { ["multipathed"] = "true", ["mpath-a"] = "[1, 2]", ["mpath-b"] = "[4, 4]" }
                });
                Second = Add("second", new PBD
                {
                    other_config = new() { ["multipathed"] = "true", ["mpath-a"] = "[2L, 2L]" }
                });
                Sr = Add("sr", new SR
                {
                    type = "hba", VDIs = [new("a"), new("b")], PBDs = [new("first"), new("second")],
                    sm_config = new() { ["multipathable"] = "true", ["scsi-a"] = "disk-a", ["scsi-b"] = "disk-b" }
                });
            }

            public T Add<T>(string key, T record) where T : XenObject<T>
            {
                Cache.UpdateFrom(this, [new ObjectChange(typeof(T), key, record)]);
                return Cache.Resolve(new XenRef<T>(key));
            }

            public override T Resolve<T>(XenRef<T> xenRef)
            {
                if (typeof(T) == typeof(VDI))
                    VdiResolutions++;
                return base.Resolve(xenRef);
            }
        }
    }
}
