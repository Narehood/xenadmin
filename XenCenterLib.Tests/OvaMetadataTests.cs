using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using ICSharpCode.SharpZipLib.Tar;
using XenCenterLib.Archive;
using XenOvf;
using Xunit;

namespace XenCenterLib.Tests
{
    public sealed class OvaMetadataTests
    {
        private const int Block = TarBuffer.BlockSize;
        private static readonly byte[] Descriptor = Encoding.UTF8.GetBytes("<Envelope/>");

        [Theory]
        [InlineData(1)]
        [InlineData(512)]
        [InlineData(2 * 1024 * 1024 + 1)]
        public void BrowseReadsOnlyHeadersAndSelectedMetadata(int diskSize)
        {
            byte[] payload = new byte[diskSize];
            byte[] manifest = Encoding.UTF8.GetBytes("manifest");
            var archive = Archive(("disk.vhd", payload), ("配置/测试.ovf", Descriptor),
                ("other.mf", payload), ("配置/测试.mf", manifest), ("other.cert", payload));
            using var input = new Probe(archive);
            var metadata = TarPackage.Metadata.Read(input, ArchiveFactory.Type.Tar);

            Assert.Equal("配置/测试.ovf", metadata.Descriptor);
            Assert.Equal(Descriptor, metadata.Files[metadata.Descriptor]);
            Assert.Equal(manifest, metadata.Files["配置/测试.mf"]);
            Assert.Null(metadata.Files["disk.vhd"]);
            Assert.Null(metadata.Files["other.mf"]);
            Assert.Null(metadata.Files["other.cert"]);
            Assert.Equal(7 * Block + Descriptor.Length + manifest.Length, input.Bytes);
            Assert.Equal(9, input.Reads);
            Assert.Equal(0, input.Rewinds);
        }

        [Theory]
        [InlineData(4L * 1024 * 1024 * 1024 + 1)] // octal
        [InlineData(10L * 1024 * 1024 * 1024 + 511)] // binary
        public void SkipsLargePaddedPayloadWithoutNarrowingTheOffset(long size)
        {
            byte[] archive = Archive(("disk.vhd", Array.Empty<byte>()), ("late.ovf", Descriptor));
            Header("disk.vhd", size).CopyTo(archive, 0);
            using var input = new SparseDisk(archive, size);
            var metadata = TarPackage.Metadata.Read(input, ArchiveFactory.Type.Tar);
            Assert.Equal("late.ovf", metadata.Descriptor);
            Assert.Equal(Descriptor, metadata.Files["late.ovf"]);
            Assert.Equal(4 * Block + Descriptor.Length, input.Bytes);
        }

        [Fact]
        public void ShortReadsPreserveExactBytesAndEarlySiblingsAreFoundOnRetry()
        {
            byte[] manifest = Encoding.UTF8.GetBytes("early");
            byte[] certificate = new byte[] { 4, 5 };
            byte[] archive = Archive(("a.mf", manifest), ("./a.cert", certificate),
                ("a.ovf", Descriptor), ("a.ovf", new byte[] { 9 }), ("b.ovf", new byte[] { 8 }));
            using var first = new Probe(archive) { MaxRead = 3 };
            var initial = TarPackage.Metadata.Read(first, ArchiveFactory.Type.Tar);
            using var second = new Probe(archive) { MaxRead = 3 };
            var result = TarPackage.Metadata.Read(second, ArchiveFactory.Type.Tar, initial);
            Assert.Equal("a.ovf", result.Descriptor);
            Assert.Equal(Descriptor, result.Files["a.ovf"]);
            Assert.Null(result.Files["b.ovf"]);
            Assert.Equal(manifest, result.Files["a.mf"]);
            Assert.Equal(certificate, result.Files["a.cert"]);
            Assert.True(result.Files.ContainsKey("./a.cert"));
            Assert.Null(initial.Files["a.mf"]);
            Assert.Equal(7 * Block + manifest.Length + certificate.Length, second.Bytes);
        }

        [Fact]
        public void PackageRetainsFirstDescriptorLastMatchingSiblingAndExactMembership()
        {
            var archive = Archive(("dir/a.cert", new byte[] { 1 }), ("dir/a.ovf", Descriptor),
                ("dir/a.ovf", new byte[] { 9 }), ("dir/b.ovf", new byte[] { 8 }),
                ("dir/./a.cert", new byte[] { 2 }), ("dir/a.cert", new byte[] { 3 }),
                ("a.mf", new byte[] { 4 }), ("dir/a.mf", Array.Empty<byte>()));
            WithPackage(archive, package =>
            {
                Assert.True(package.HasSignature());
                Assert.Equal(new byte[] { 3 }, package.RawCertificate);
                Assert.False(package.HasManifest());
                Assert.Equal("dir/a.ovf", package.DescriptorFileName);
                Assert.Equal("<Envelope/>", package.DescriptorXml);
                Assert.True(package.HasFile("dir/b.ovf"));
                Assert.True(package.HasFile("dir/./a.cert"));
                Assert.True(package.HasFile("a.mf"));
                Assert.True(package.HasFile("dir/a.mf"));
                Assert.False(package.HasFile("DIR/b.ovf"));
            });
        }

        [Fact]
        public void FirstByteReadCanLoadMetadataWithoutLookingUpTheDescriptorName()
        {
            WithPackage(Archive(("vm.ovf", Descriptor)), package =>
            {
                var reader = new DirectReader(package.PackageSourceFile);
                Assert.Equal(Descriptor, reader.Read("vm.ovf"));
                Assert.Equal("vm.ovf", reader.DescriptorFileName);
            });
        }

        private sealed class DirectReader : TarPackage
        {
            public DirectReader(string path) : base(path) { }
            public byte[] Read(string name) => ReadAllBytes(name);
        }

        [Theory]
        [InlineData(TarHeader.LF_GNU_LONGNAME)]
        [InlineData(TarHeader.LF_XHDR)]
        [InlineData(TarHeader.LF_DIR)]
        [InlineData(TarHeader.LF_LINK)]
        [InlineData(TarHeader.LF_SYMLINK)]
        public void UnsupportedRecordRestartsWithTheOriginalStreamingReader(byte type)
        {
            string longName = new string('a', 120) + ".ovf";
            string path = " path=" + longName + "\n";
            byte[] extension = type == TarHeader.LF_GNU_LONGNAME ? Encoding.UTF8.GetBytes(longName + "\0") :
                type == TarHeader.LF_XHDR ? Encoding.UTF8.GetBytes((path.Length + 3) + path) : Array.Empty<byte>();
            byte[] archive = Archive(("first.vhd", new byte[17]), ("extension", extension), ("short.ovf", Descriptor));
            Header("extension", extension.Length, type).CopyTo(archive, 2 * Block);
            using var input = new Probe(archive);
            using var sequential = new Probe(archive) { Seekable = false };
            var expected = TarPackage.Metadata.Read(sequential, ArchiveFactory.Type.Tar);
            var actual = TarPackage.Metadata.Read(input, ArchiveFactory.Type.Tar);
            Assert.Equal(1, input.Rewinds);
            Assert.Equal(0, sequential.Rewinds);
            Assert.Equal(expected.Descriptor, actual.Descriptor);
            Assert.Equal(expected.Files.Keys, actual.Files.Keys);
            Assert.Equal(Descriptor, actual.Files[actual.Descriptor]);
            if (type == TarHeader.LF_GNU_LONGNAME || type == TarHeader.LF_XHDR)
                Assert.Equal(longName, actual.Descriptor);
        }

        [Fact]
        public void FallbackPublishesOnlyTheDirectoryFromTheRestartedScan()
        {
            byte[] archive = Archive(("first.ovf", Descriptor), ("folder/", Array.Empty<byte>()));
            Header("folder/", 0, TarHeader.LF_DIR).CopyTo(archive, 2 * Block);
            using var input = new Probe(archive);
            // Change the backing header after the candidate has read it. Only the
            // restarted reader should see this name.
            input.AfterRead = () =>
            {
                if (input.Reads == 1)
                    Header("second.ovf", Descriptor.Length).CopyTo(archive, 0);
            };
            var result = TarPackage.Metadata.Read(input, ArchiveFactory.Type.Tar);
            Assert.Equal(1, input.Rewinds);
            Assert.Equal("second.ovf", result.Descriptor);
            Assert.False(result.Files.ContainsKey("first.ovf"));
        }

        [Fact]
        public void GzipNeverSeeksEvenWhenItsSourceIsSeekable()
        {
            byte[] archive = Archive(("disk.vhd", new byte[32769]), ("late.ovf", Descriptor));
            using var compressed = new MemoryStream();
            using (var gzip = new GZipStream(compressed, CompressionMode.Compress, true))
                gzip.Write(archive, 0, archive.Length);
            using var input = new Probe(compressed.ToArray());
            var metadata = TarPackage.Metadata.Read(input, ArchiveFactory.Type.TarGz);
            Assert.Equal(Descriptor, metadata.Files["late.ovf"]);
            Assert.Equal(0, input.Seeks);
        }

        [Fact]
        public void InvalidLateChecksumDoesNotPublishOrRetainAHandle()
        {
            byte[] archive = Archive(("wrong.ovf", Descriptor), ("disk.vhd", new byte[13]));
            archive[2 * Block] ^= 1;
            WithPackage(archive, package =>
            {
                Assert.Throws<TarException>(() => package.DescriptorFileName);
                File.WriteAllBytes(package.PackageSourceFile, Archive(("fixed.ovf", Descriptor)));
                Assert.Equal("fixed.ovf", package.DescriptorFileName);
                Assert.False(package.HasFile("wrong.ovf"));
            });
        }

        [Fact]
        public void VerificationAndExtractionStillConsumeTheActualDisk()
        {
            byte[] descriptor = Encoding.UTF8.GetBytes(
                "<Envelope xmlns=\"http://schemas.dmtf.org/ovf/envelope/1\" xmlns:ovf=\"http://schemas.dmtf.org/ovf/envelope/1\">" +
                "<References><File ovf:id=\"disk\" ovf:href=\"disk.vhd\"/></References></Envelope>");
            byte[] disk = new byte[32769];
            disk[disk.Length - 1] = 42;
            using var sha = SHA256.Create();
            var manifest = Encoding.UTF8.GetBytes(
                new FileDigest("a.ovf", sha.ComputeHash(descriptor), "SHA256").ToManifestLine() + "\n" +
                new FileDigest("disk.vhd", sha.ComputeHash(disk), "SHA256").ToManifestLine() + "\n");
            byte[] CreateArchive() => Archive(("a.mf", manifest), ("disk.vhd", disk), ("a.ovf", descriptor));
            WithPackage(CreateArchive(), package =>
            {
                Assert.True(package.HasManifest());
                package.VerifyManifest();
                try
                {
                    package.ExtractToWorkingDir(null);
                    Assert.Equal(disk, File.ReadAllBytes(Path.Combine(package.WorkingDir, "disk.vhd")));
                }
                finally { package.CleanUpWorkingDir(); }
                Assert.False(Directory.Exists(package.WorkingDir));

                disk[disk.Length - 1] ^= 1;
                File.WriteAllBytes(package.PackageSourceFile, CreateArchive());
                Assert.Contains("disk.vhd", Assert.Throws<Exception>(package.VerifyManifest).Message);
            });
        }

        [Theory]
        [InlineData(1)] // partial header
        [InlineData(514)] // partial descriptor
        [InlineData(1023)] // missing padding
        [InlineData(1024 + 511)] // partial second header
        [InlineData(1536 + 511)] // partial payload
        [InlineData(2048 + 1023)] // partial second end marker
        public void TruncationFailsWithoutFallingBackToZeroFilledRecords(int bytes)
        {
            byte[] archive = Archive(("a.ovf", Descriptor), ("disk.vhd", new byte[512]));
            using var input = new Probe(archive.Take(bytes).ToArray());
            Assert.Throws<EndOfStreamException>(() => TarPackage.Metadata.Read(input, ArchiveFactory.Type.Tar));
            Assert.Equal(0, input.Rewinds);
        }

        [Fact]
        public void SignedBinarySizeIsRejectedBeforeAnyPayloadSeek()
        {
            var header = Header("disk.vhd", 0);
            const int size = TarHeader.NAMELEN + TarHeader.MODELEN + TarHeader.UIDLEN + TarHeader.GIDLEN;
            Array.Clear(header, size, TarHeader.SIZELEN);
            header[size] = 0x80;
            for (int i = size + TarHeader.SIZELEN - sizeof(long); i < size + TarHeader.SIZELEN; i++)
                header[i] = 0xff;
            FixChecksum(header);

            using var input = new Probe(header);
            // SharpZipLib assigns the decoded size through TarHeader.Size, which rejects negatives.
            Assert.Throws<ArgumentOutOfRangeException>(() => TarPackage.Metadata.Read(input, ArchiveFactory.Type.Tar));
            Assert.Equal(1, input.Reads);
            Assert.Equal(0, input.Seeks);
        }

        [Fact]
        public void InvalidSizeCannotWrapIntoAnotherHeaderOrCauseAnUnboundedAllocation()
        {
            var invalid = Header("disk.vhd", 0);
            invalid[124] = (byte)'9';
            FixChecksum(invalid);
            Assert.Throws<InvalidDataException>(() => ReadHeader(invalid));
            var binary = Header("disk.vhd", 0);
            binary[124] = 0x80;
            binary[125] = 1;
            FixChecksum(binary);
            Assert.Throws<InvalidDataException>(() => ReadHeader(binary));
            Assert.Throws<EndOfStreamException>(() => ReadHeader(Header("disk.vhd", long.MaxValue)));
            using var huge = new SparseDisk(Header("huge.ovf", 1L << 32), 1L << 32);
            Assert.Throws<InvalidDataException>(() => TarPackage.Metadata.Read(huge, ArchiveFactory.Type.Tar));
        }

        [Fact]
        public void PrefixUsesSharpZipLibNameAndUnsafeSiblingsStillFail()
        {
            var archive = Archive(("a.ovf", Descriptor));
            Encoding.UTF8.GetBytes("nested").CopyTo(archive, 345);
            FixChecksum(archive);
            using var input = new Probe(archive);
            Assert.Equal("nested/a.ovf", TarPackage.Metadata.Read(input, ArchiveFactory.Type.Tar).Descriptor);
            using var unsafeInput = new Probe(Archive(("a.ovf", Descriptor), ("../a.cert", Descriptor)));
            Assert.Throws<InvalidDataException>(() => TarPackage.Metadata.Read(unsafeInput, ArchiveFactory.Type.Tar));
        }

        [Fact]
        public void CancellationDuringReadIsObservedBeforeSkippingToTheNextEntry()
        {
            using var cancellation = new CancellationTokenSource();
            var input = new Probe(Archive(("disk.vhd", new byte[1025]), ("a.ovf", Descriptor)))
                { AfterRead = cancellation.Cancel };
            using var source = new CancellableReadStream(input, cancellation.Token);
            Assert.Throws<OperationCanceledException>(() => TarPackage.Metadata.Read(source, ArchiveFactory.Type.Tar));
            Assert.Equal(1, input.Reads);
            Assert.Equal(0, input.Seeks);
        }

        [Fact]
        public void EarlyEofDuringMetadataReadIsAnErrorEvenWhenLengthLooksValid()
        {
            using var input = new Probe(Archive(("a.ovf", Descriptor))) { MaxRead = 5 };
            input.AfterRead = () =>
            {
                if (input.Bytes > Block)
                    input.MaxRead = 0;
            };
            Assert.Throws<EndOfStreamException>(() => TarPackage.Metadata.Read(input, ArchiveFactory.Type.Tar));
            Assert.Equal(Block + 5, input.Bytes);
            Assert.Equal(0, input.Rewinds);
        }

        private static void WithPackage(byte[] archive, Action<Package> test)
        {
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".ova");
            try
            {
                File.WriteAllBytes(path, archive);
                test(Package.Create(path, TestContext.Current.CancellationToken));
                using var exclusive = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            finally { File.Delete(path); }
        }

        private static void ReadHeader(byte[] header)
        {
            using var input = new Probe(header);
            TarPackage.Metadata.Read(input, ArchiveFactory.Type.Tar);
        }

        private static byte[] Header(string name, long length, byte type = TarHeader.LF_NORMAL)
        {
            var block = new byte[Block];
            new TarHeader { Name = name, Size = length, TypeFlag = type, ModTime = DateTime.UtcNow }
                .WriteHeader(block, Encoding.UTF8);
            return block;
        }

        private static void FixChecksum(byte[] archive)
        {
            Encoding.ASCII.GetBytes("        ").CopyTo(archive, TarHeader.CHKSUMOFS);
            var sum = archive.Take(Block).Sum(b => (int)b);
            Encoding.ASCII.GetBytes(Convert.ToString(sum, 8).PadLeft(6, '0') + "\0 ").CopyTo(archive, TarHeader.CHKSUMOFS);
        }

        private static byte[] Archive(params (string Name, byte[] Data)[] entries)
        {
            using var output = new MemoryStream();
            foreach (var entry in entries)
            {
                output.Write(Header(entry.Name, entry.Data.Length), 0, Block);
                output.Write(entry.Data, 0, entry.Data.Length);
                output.Position += (Block - entry.Data.Length % Block) % Block;
            }
            output.SetLength(output.Position + 2 * Block);
            return output.ToArray();
        }

        private class Probe : MemoryStream
        {
            public int Reads, Bytes, Seeks, Rewinds;
            public int MaxRead = int.MaxValue;
            public bool Seekable = true;
            public Action AfterRead;
            public Probe(byte[] data) : base(data, false) { }
            public override bool CanSeek => Seekable && base.CanSeek;
            public override long Length => CanSeek ? base.Length : throw new NotSupportedException();
            public override long Position
            {
                get => CanSeek ? base.Position : throw new NotSupportedException();
                set => Seek(value, SeekOrigin.Begin);
            }
            public override long Seek(long offset, SeekOrigin origin)
            {
                if (!CanSeek) throw new NotSupportedException();
                Seeks++;
                if (offset == 0 && origin == SeekOrigin.Begin) Rewinds++;
                return base.Seek(offset, origin);
            }
            public override int Read(byte[] buffer, int offset, int count)
            {
                Reads++;
                var read = base.Read(buffer, offset, Math.Min(count, MaxRead));
                Bytes += read;
                AfterRead?.Invoke();
                return read;
            }
        }

        // Represent a multi-GiB hole immediately after the first header without
        // requiring a sparse filesystem or allowing a regression to read the disk.
        private sealed class SparseDisk : Probe
        {
            private readonly long _gap;
            private long _skipped;
            public SparseDisk(byte[] archive, long size) : base(archive) => _gap = (size + Block - 1) / Block * Block;
            public override long Length => base.Length + _gap;
            public override long Position { get => base.Position + _skipped; set => Seek(value, SeekOrigin.Begin); }
            public override long Seek(long offset, SeekOrigin origin)
            {
                Assert.Equal(SeekOrigin.Begin, origin);
                Assert.InRange(offset, Block + _gap, Length);
                _skipped = _gap;
                return base.Seek(offset - _gap, origin) + _gap;
            }
            public override int Read(byte[] buffer, int offset, int count)
            {
                Assert.False(base.Position == Block && _skipped == 0, "Read inside the omitted disk.");
                return base.Read(buffer, offset, count);
            }
        }
    }
}
