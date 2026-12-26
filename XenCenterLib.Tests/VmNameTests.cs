using System.Linq;
using XenAdmin;
using XenAdmin.Core;
using XenAdmin.Network;
using XenAPI;
using Xunit;

namespace XenCenterLib.Tests
{
    public class VmNameTests
    {
        private const string Template = "Linux {test} (2)";

        private static string Name(int suffix) => string.Format(Messages.NEWVM_DEFAULTNAME, Template, suffix);

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(3)]
        [InlineData(50)]
        public void DefaultVMNameFindsFirstGapAmongVisibleAndHiddenLabels(int occupied)
        {
            using var connection = new XenConnection();
            var labels = Enumerable.Range(1, occupied)
                .Select(i => i % 2 == 0 ? Name(i) : Helpers.MakeHiddenName(Name(i)))
                .Reverse().ToList();
            string gap = Name(occupied + 1);
            labels.AddRange(new[] { Name(occupied + 2), Name(occupied + 2), gap.ToUpperInvariant(), gap + "\0", null });
            connection.Cache.UpdateFrom(connection, labels.Select((label, i) =>
                new ObjectChange(typeof(VM), $"vm-{i}", new VM { name_label = label })).ToList());

            Assert.Equal(gap, Helpers.DefaultVMName(Template, connection));
            connection.EndConnect();
            Assert.Equal(Name(1), Helpers.DefaultVMName(Template, connection));
        }

        [Fact]
        public void DefaultVMNameTakesOneSnapshotEvenWithManyCollisions()
        {
            using var connection = new CountingConnection();
            Assert.Equal(Name(51), Helpers.DefaultVMName(Template, connection));
            Assert.Equal(1, connection.Inventory.Reads);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(3)]
        [InlineData(50)]
        public void MakeUniqueNameTriesBareStubThenExactLabelsOnly(int occupied)
        {
            string gap = Name(occupied + 1);
            var names = Enumerable.Range(1, occupied).Select(Name).Reverse().ToList();
            names.AddRange(new[] { Name(occupied + 2), Helpers.MakeHiddenName(gap), gap.ToUpperInvariant(), gap + "\0", null });
            Assert.Equal(Template, Helpers.MakeUniqueName(Template, names));

            names.Add(Template);
            var original = names.ToArray();
            Assert.Equal(gap, Helpers.MakeUniqueName(Template, names));
            Assert.Equal(original, names);
        }

        private sealed class CountingConnection : XenConnection, IXenConnection
        {
            public CountingCache Inventory { get; } = new CountingCache();
            ICache IXenConnection.Cache => Inventory;
        }

        private sealed class CountingCache : Cache, ICache
        {
            public int Reads { get; private set; }

            VM[] ICache.VMs
            {
                get
                {
                    Reads++;
                    return Enumerable.Range(1, 50).Select(i => new VM { name_label = Name(i) }).ToArray();
                }
            }
        }
    }
}
