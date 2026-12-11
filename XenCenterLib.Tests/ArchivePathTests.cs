using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using XenCenterLib.Archive;
using Xunit;

namespace XenCenterLib.Tests
{
    public class ArchivePathTests
    {
        [Fact]
        public void GetSafeExtractPath_NullOrEmptyDestination_ThrowsArgumentNullException()
        {
            Assert.Throws<ArgumentNullException>(() => ArchivePath.GetSafeExtractPath(null, "file.txt"));
            Assert.Throws<ArgumentNullException>(() => ArchivePath.GetSafeExtractPath("", "file.txt"));
        }

        [Fact]
        public void GetSafeExtractPath_NullOrEmptyEntryName_ThrowsInvalidDataException()
        {
            Assert.Throws<InvalidDataException>(() => ArchivePath.GetSafeExtractPath(Path.GetTempPath(), null));
            Assert.Throws<InvalidDataException>(() => ArchivePath.GetSafeExtractPath(Path.GetTempPath(), ""));
        }

        [Theory]
        [InlineData("../evil.txt")]
        [InlineData(@"..\outside.txt")]
        [InlineData(@"C:\root.txt")]
        [InlineData("name:stream")]
        [InlineData("safe/../../evil.txt")]
        [InlineData("/tmp/evil.txt")]
        public void GetSafeExtractPath_RejectsTraversalOrRootedPaths(string entryName)
        {
            var destination = Path.Combine(Path.GetTempPath(), "xcpng-archive-safe-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(destination);
            try
            {
                Assert.Throws<InvalidDataException>(() => ArchivePath.GetSafeExtractPath(destination, entryName));
            }
            finally
            {
                Directory.Delete(destination, true);
            }
        }

        [Fact]
        public void RejectsEvenAnAbsolutePathInsideTheDestination()
        {
            var root = Path.GetTempPath();
            Assert.Throws<InvalidDataException>(() => ArchivePath.GetSafeExtractPath(root, Path.Combine(root, "file.txt")));
        }

        [Fact]
        public void DigestVerificationStopsAtTheEntryBoundaryAndRejectsEarlyEof()
        {
            using var sha = SHA256.Create();
            var payload = new byte[65537];
            var digest = sha.ComputeHash(payload);
            using var input = new MemoryStream();
            input.Write(payload, 0, payload.Length);
            input.WriteByte(42);
            input.Position = 0;
            Assert.True(StreamUtilities.VerifyAgainstDigest(input, payload.Length, "SHA256", digest));
            Assert.Equal(42, input.ReadByte());
            input.SetLength(payload.Length);
            input.Position = 0;
            Assert.False(StreamUtilities.VerifyAgainstDigest(input, payload.Length + 1, "SHA256", digest));
            Assert.True(StreamUtilities.VerifyAgainstDigest(input, 0, "SHA256", sha.ComputeHash(Array.Empty<byte>())));
        }

        [Fact]
        public void ZipEntryDigestChecksReadTheCurrentEntryOnly()
        {
            using var sha = SHA256.Create();
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
            {
                using var entry = zip.CreateEntry("file").Open();
                entry.WriteByte(42);
            }
            stream.Position = 0;
            using var iterator = new ZipArchiveIterator(stream);
            Assert.True(iterator.HasNext());
            Assert.True(iterator.VerifyCurrentFileAgainstDigest("SHA256", sha.ComputeHash(new byte[] { 42 })));
            Assert.False(iterator.VerifyCurrentFileAgainstDigest("SHA256", sha.ComputeHash(new byte[] { 43 })));
        }

        [Fact]
        public void ZipDirectoryMarkersAndCancellationAreHonoredDuringACopy()
        {
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
            {
                zip.CreateEntry("folder/").ExternalAttributes = 1 << 16;
                using var entry = zip.CreateEntry("folder/file").Open();
                var bytes = new byte[256 * 1024];
                entry.Write(bytes, 0, bytes.Length);
            }
            stream.Position = 0;
            using var iterator = new ZipArchiveIterator(stream);
            Assert.True(iterator.HasNext());
            Assert.True(iterator.IsDirectory());
            Assert.True(iterator.HasNext());
            using var output = new MemoryStream();
            Assert.Throws<OperationCanceledException>(() => iterator.ExtractCurrentFile(output, () =>
            {
                if (output.Length > 0)
                    throw new OperationCanceledException();
            }));
            Assert.InRange(output.Length, 1, 64 * 1024);
        }

        [Fact]
        public void GetSafeExtractPath_AllowsNestedRelativePaths()
        {
            var destination = Path.Combine(Path.GetTempPath(), "xcpng-archive-safe-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(destination);
            try
            {
                var resolved = ArchivePath.GetSafeExtractPath(destination, "nested/file.txt");
                Assert.StartsWith(Path.GetFullPath(destination), Path.GetFullPath(resolved));
                Assert.EndsWith(Path.Combine("nested", "file.txt"), resolved);
            }
            finally
            {
                Directory.Delete(destination, true);
            }
        }

        [Fact]
        public void ExtractAllContents_RejectsZipSlipEntries()
        {
            var destination = Path.Combine(Path.GetTempPath(), "xcpng-archive-extract-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(destination);

            try
            {
                using (var zipStream = new MemoryStream())
                {
                    using (var zip = new ZipArchive(zipStream, ZipArchiveMode.Create, true))
                    {
                        var entry = zip.CreateEntry("../evil.txt");
                        using (var writer = new StreamWriter(entry.Open(), Encoding.UTF8))
                            writer.Write("should-not-extract");
                    }

                    zipStream.Position = 0;
                    using (var iterator = new ZipArchiveIterator(zipStream))
                    {
                        Assert.Throws<InvalidDataException>(() => iterator.ExtractAllContents(destination));
                    }
                }

                Assert.Empty(Directory.GetFiles(destination, "*", SearchOption.AllDirectories));
            }
            finally
            {
                if (Directory.Exists(destination))
                    Directory.Delete(destination, true);
            }
        }

        [Fact]
        public void ExtractAllContents_WritesSafeNestedEntries()
        {
            var destination = Path.Combine(Path.GetTempPath(), "xcpng-archive-extract-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(destination);

            try
            {
                using (var zipStream = new MemoryStream())
                {
                    using (var zip = new ZipArchive(zipStream, ZipArchiveMode.Create, true))
                    {
                        var entry = zip.CreateEntry("nested/ok.txt");
                        using (var writer = new StreamWriter(entry.Open(), Encoding.UTF8))
                            writer.Write("ok");
                    }

                    zipStream.Position = 0;
                    using (var iterator = new ZipArchiveIterator(zipStream))
                        iterator.ExtractAllContents(destination);
                }

                var extracted = Path.Combine(destination, "nested", "ok.txt");
                Assert.True(File.Exists(extracted));
                Assert.Equal("ok", File.ReadAllText(extracted));
            }
            finally
            {
                if (Directory.Exists(destination))
                    Directory.Delete(destination, true);
            }
        }
    }
}
