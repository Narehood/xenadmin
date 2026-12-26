using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using CommandLib;
using ICSharpCode.SharpZipLib.Tar;
using Xunit;
using YYProject.XXHash;

namespace XenCenterLib.Tests
{
    public sealed class XvaExportTests
    {
        private const int Sector = 512;
        private const int MiB = 1024 * 1024;

        [Theory]
        [InlineData(4097, true)]
        [InlineData(MiB, true)]
        [InlineData(MiB + Sector, false)]
        public void OnlyBoundedBlocksReuseStorageWithinOneVerification(int size, bool reuse)
        {
            var archive = Archive(false, size, size);
            var verifier = new Export(true);
            using var first = new ShortReads(archive);
            using var second = new ShortReads(archive);
            verifier.verify(first, null, () => false);
            verifier.verify(second, null, () => false);

            var a = first.Buffers[Sector];
            var b = first.Buffers[PairLength(size) + Sector];
            if (reuse)
                Assert.Same(a, b);
            else
                Assert.NotSame(a, b);
            Assert.NotSame(a, second.Buffers[Sector]);
        }

        [Theory]
        [InlineData(false, 40)]
        [InlineData(true, 16)]
        public void EchoAndProgressPreserveDistinctBlocksEmptyDataAndShortTail(bool xxHash, int checksumSize)
        {
            // Give the last block the same length as its checksum to catch accidental aliasing.
            var archive = Archive(xxHash, 4096, 4096, 0, checksumSize);
            using var input = new ShortReads(archive);
            using var output = new MemoryStream();
            var progress = new List<uint>();

            new Export(true).verify(input, output, () => false, size =>
            {
                Assert.Equal(output.Length + size, input.Position);
                progress.Add(size);
            });

            uint digest = (uint)checksumSize, padding = Sector - digest;
            Assert.Equal(new uint[]
            {
                Sector, 4096, Sector, digest, padding, 0,
                Sector, 4096, Sector, digest, padding, 0,
                Sector, 0, Sector, digest, padding, 0,
                Sector, digest, Sector, digest, padding, padding,
                Sector, Sector
            }, progress);
            Assert.Equal(archive, output.ToArray());
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void CorruptSecondChecksumStillFailsOnAReusedBlock(bool xxHash)
        {
            const int size = 4096;
            var archive = Archive(xxHash, size, size);
            archive[PairLength(size) + Sector + size + Sector] ^= 1;
            using var input = new ShortReads(archive);
            var error = Assert.Throws<BlockChecksumFailed>(() => new Export(true).verify(input, null, () => false));
            Assert.Contains("Ref:1/00000001", error.ToString());
        }

        [Theory]
        [InlineData(0)]
        [InlineData(751)]
        [InlineData(4095)]
        public void TruncatedReusedBlockIsNeitherReportedNorEchoed(int available)
        {
            const int size = 4096;
            var archive = Archive(false, size, size);
            int completed = PairLength(size) + Sector;
            using var input = new ShortReads(archive.Take(completed + available).ToArray());
            using var output = new MemoryStream();
            long reported = 0;

            var error = Assert.Throws<EndOfStreamException>(() =>
                new Export(true).verify(input, output, () => false, n => reported += n));

            Assert.Equal($"End of stream reached with {size - available} bytes left to read", error.Message);
            Assert.Equal(completed, reported);
            Assert.Equal(archive.Take(completed).ToArray(), output.ToArray());
        }

        [Fact]
        public void CancellationDuringSecondPayloadFinishesBothKindsOfPaddingBeforeReturning()
        {
            const int size = 4097;
            var archive = Archive(true, size, size, size);
            using var input = new ShortReads(archive);
            using var output = new MemoryStream();
            int payloads = 0;
            new Export(true).verify(input, output, () => payloads == 2, n =>
            {
                if (n == size)
                    payloads++;
            });

            int completed = 2 * PairLength(size);
            Assert.Equal(completed, input.Position);
            Assert.Equal(archive.Take(completed).ToArray(), output.ToArray());
        }

        [Fact]
        public void BadHeaderAfterACompleteBlockStopsBeforeTheNextPayload()
        {
            const int size = 4096;
            var archive = Archive(false, size, size);
            archive[PairLength(size)] ^= 1;
            using var input = new ShortReads(archive);
            using var output = new MemoryStream();
            Assert.Throws<HeaderChecksumFailed>(() => new Export(true).verify(input, output, () => false));
            Assert.Equal(archive.Take(PairLength(size) + Sector).ToArray(), output.ToArray());
        }

        private static int PairLength(int size) => 3 * Sector + size + Padding(size);

        private static int Padding(int size) => (Sector - size % Sector) % Sector;

        private static byte[] Archive(bool xxHash, params int[] sizes)
        {
            using var stream = new MemoryStream();
            void Write(byte[] bytes) => stream.Write(bytes, 0, bytes.Length);
            void Entry(string name, byte[] bytes)
            {
                var entry = TarEntry.CreateTarEntry(name);
                entry.Size = bytes.Length;
                var header = new byte[Sector];
                entry.WriteEntryHeader(header, Encoding.UTF8);
                Write(header);
                Write(bytes);
            }

            using HashAlgorithm hash = xxHash ? new XXHash64() : SHA1.Create();
            var random = new Random(42);
            for (int i = 0; i < sizes.Length; i++)
            {
                string name = $"Ref:1/{i:D8}";
                var data = new byte[sizes[i]];
                random.NextBytes(data);
                string digest = BitConverter.ToString(hash.ComputeHash(data)).Replace("-", "");
                Entry(name, data);
                Entry(name + (xxHash ? ".xxhash" : ".checksum"),
                    Encoding.ASCII.GetBytes(xxHash ? digest : digest.ToLowerInvariant()));
                // The existing XVA reader consumes data padding after the checksum and its padding.
                Write(Enumerable.Repeat((byte)0xcc, Padding(digest.Length)).ToArray());
                Write(Enumerable.Repeat((byte)0xdd, Padding(data.Length)).ToArray());
            }
            Write(new byte[2 * Sector]);
            return stream.ToArray();
        }

        private sealed class ShortReads : MemoryStream
        {
            public readonly Dictionary<long, byte[]> Buffers = new Dictionary<long, byte[]>();

            public ShortReads(byte[] archive) : base(archive, writable: false) { }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (offset == 0)
                    Buffers.Add(Position, buffer);
                return base.Read(buffer, offset, Math.Min(count, 251));
            }
        }
    }
}
