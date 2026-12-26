using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using ICSharpCode.SharpZipLib.Tar;
using XenCenterLib.Archive;

namespace XenOvf
{
    internal partial class TarPackage
    {
        /// <summary>A staged directory for browsing only. Verification and extraction always reopen the full archive.</summary>
        internal sealed class Metadata
        {
            private readonly Dictionary<string, byte[]> _files;
            public IReadOnlyDictionary<string, byte[]> Files => _files;
            public string Descriptor { get; private set; }

            private Metadata(Metadata previous)
            {
                // A subsequent lookup can find siblings that preceded the first descriptor.
                Descriptor = previous?.Descriptor;
                _files = previous == null ? new Dictionary<string, byte[]>() : new Dictionary<string, byte[]>(previous._files);
            }

            public static Metadata Read(Stream input, ArchiveFactory.Type type, Metadata previous = null)
            {
                if (type == ArchiveFactory.Type.Tar && input.CanSeek)
                {
                    var candidate = new Metadata(previous);
                    if (candidate.TryReadPlain(input))
                        return candidate;

                    // An extension record can change the meaning of the following header.
                    // Discard the entire attempt and let SharpZipLib start at the beginning.
                    input.Position = 0;
                }

                var result = new Metadata(previous);
                using (var reader = ArchiveFactory.Reader(type, input))
                {
                    while (reader.HasNext())
                    {
                        var key = result.Record(reader.CurrentFileName());
                        if (key == null)
                            continue;
                        using (var content = new MemoryStream())
                        {
                            reader.ExtractCurrentFile(content, null);
                            result._files[key] = content.Length > 0 ? content.ToArray() : null;
                        }
                    }
                }
                return result;
            }

            // Keep exact directory names, the first descriptor, and the last matching
            // sibling under its canonical key. Other .mf and .cert files are payloads.
            private string Record(string name)
            {
                if (!_files.ContainsKey(name))
                    _files.Add(name, null);

                var extension = Path.GetExtension(name);
                if (Descriptor == null)
                {
                    if (string.Compare(extension, OVF_EXT, true) != 0)
                        return null;
                    Descriptor = name;
                    return name;
                }

                string sibling;
                if (string.Compare(extension, MANIFEST_EXT, true) == 0)
                    sibling = Path.ChangeExtension(Descriptor, MANIFEST_EXT);
                else if (string.Compare(extension, CERTIFICATE_EXT, true) == 0)
                    sibling = Path.ChangeExtension(Descriptor, CERTIFICATE_EXT);
                else
                    return null;
                return SamePackagePath(name, sibling) ? sibling : null;
            }

            private bool TryReadPlain(Stream input)
            {
                const int blockSize = TarBuffer.BlockSize;
                var block = new byte[blockSize];
                var length = input.Length;
                while (true)
                {
                    ReadFully(input, block);
                    if (TarBuffer.IsEndOfArchiveBlock(block))
                    {
                        ReadFully(input, block);
                        return TarBuffer.IsEndOfArchiveBlock(block);
                    }

                    // Use the same header parser, UTF-8 names (including USTAR prefixes)
                    // and checksum as TarArchiveIterator. Only skip ordinary files.
                    var header = new TarHeader();
                    header.ParseBuffer(block, Encoding.UTF8);
                    if (!header.IsChecksumValid)
                        throw new TarException("Header checksum is invalid");
                    if (header.Magic != TarHeader.TMAGIC ||
                        (header.TypeFlag != TarHeader.LF_NORMAL && header.TypeFlag != TarHeader.LF_OLDNORM) ||
                        header.LinkName.Length != 0 || header.Name.Length == 0 ||
                        header.Name.EndsWith("/", StringComparison.Ordinal) || header.Name.IndexOf('\ufffd') >= 0)
                        return false;

                    ValidateSizeField(block);
                    var start = input.Position;
                    var padding = (blockSize - header.Size % blockSize) % blockSize;
                    if (header.Size > length - start - padding)
                        throw new EndOfStreamException("Incomplete OVA entry.");
                    var next = checked(start + header.Size + padding);

                    var key = Record(header.Name);
                    if (key != null)
                    {
                        if (header.Size > int.MaxValue)
                            throw new InvalidDataException("OVA metadata is too large to buffer.");
                        // Do not allocate a large array up front from an untrusted header.
                        // Leave unusually large metadata to the incremental reader.
                        if (header.Size > 4 * 1024 * 1024)
                            return false;
                        var content = new byte[(int)header.Size];
                        ReadFully(input, content);
                        _files[key] = content.Length > 0 ? content : null;
                    }

                    if (input.Position != next && input.Seek(next, SeekOrigin.Begin) != next)
                        throw new IOException("Could not seek to the next OVA header.");
                }
            }

            private static void ReadFully(Stream input, byte[] buffer)
            {
                for (int offset = 0; offset < buffer.Length;)
                {
                    // Bound the interval between CancellableReadStream checks.
                    int count = input.Read(buffer, offset, Math.Min(32768, buffer.Length - offset));
                    if (count == 0)
                        throw new EndOfStreamException("Incomplete OVA metadata or header.");
                    offset += count;
                }
            }

            // SharpZipLib decodes the value, but accepts non-octal digits and ignores
            // the high bytes of binary sizes. Never use a malformed size for seeking.
            private static void ValidateSizeField(byte[] block)
            {
                const int start = TarHeader.NAMELEN + TarHeader.MODELEN + TarHeader.UIDLEN + TarHeader.GIDLEN;
                const int end = start + TarHeader.SIZELEN;
                if (block[start] >= 0x80)
                {
                    if (block[start] != 0x80 || block[start + 1] != 0 || block[start + 2] != 0 || block[start + 3] != 0)
                        throw new InvalidDataException("OVA entry size exceeds the supported range.");
                    return;
                }

                int i = start;
                while (i < end && block[i] == ' ')
                    i++;
                int digits = i;
                while (i < end && block[i] >= '0' && block[i] <= '7')
                    i++;
                if (i > digits)
                {
                    while (i < end && (block[i] == 0 || block[i] == ' '))
                        i++;
                    if (i == end)
                        return;
                }
                throw new InvalidDataException("Invalid OVA entry size.");
            }
        }
    }
}
