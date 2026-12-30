using System.Buffers.Binary;
using System.Text;
using XcpNgCenter.Rfb;
using Xunit;

namespace XcpNgCenter.Shell.Tests;

/// <summary>
/// The console client can decode Hextile but does not advertise it. These
/// scripted servers send it anyway and compare every decoded pixel with an
/// independent reference decoder. Each script ends with a clipboard message,
/// which is only read correctly if the decoder consumed exactly its own bytes.
/// XenAdmin/VNC/VNCStream.cs has the same decoder; it needs GDI+ and Win32
/// timers, so it is not run here. Keep the two copies' fixes in step.
/// </summary>
public sealed class RfbHextileDecoderTests
{
    private const int Width = 128;
    private const int Height = 112;
    private const int HextileEncoding = 5;
    private const string EndMarker = "hextile-end";
    private const uint Unpainted = 0x0BADF00D;

    // 0: whole requested reads; 1: one byte per read; 7: 1, 2, ... 7 bytes in rotation.
    private static readonly int[] ReadSizes = [0, 1, 7];

    private static readonly string[] SceneNames =
    [
        "hand-checked", "raw-tiles", "solid-tiles", "monochrome-subrects", "colored-subrects",
        "thin-subrects", "thin-rectangles", "edge-tiles", "incremental-updates", "raw-only",
    ];

    public static TheoryData<string, int> Cases()
    {
        var cases = new TheoryData<string, int>();
        foreach (var scene in SceneNames)
            foreach (var reads in ReadSizes)
                cases.Add(scene, reads);
        return cases;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task ShellClientMatchesReferenceDecoder(string scene, int maxRead)
    {
        var script = Scene(scene);
        var decoded = await DecodeWithShellClient(script, maxRead);
        AssertMatchesReference(scene, maxRead, script, decoded);
    }

    [Fact]
    public void ReferenceDecoderMatchesHandComputedPixels()
    {
        // Pins the reference decoder itself to pixels worked out by hand.
        var (pixels, cutText) = ReferenceDecode(Scene("hand-checked"));
        Assert.Equal(EndMarker, cutText);
        AssertSamePixels("reference decoder", HandCheckedPixels(), pixels);
    }

    #region Scenes

    private static byte[] Scene(string name) => name switch
    {
        // 16x16 and 1x80 use the buffered path (more than 64 pixels); 8x8 draws tile by tile.
        "hand-checked" => Script(
        [
            Hextile(0, 0, 16, 16, (_, _, _) => new Tile(Background: 0x112233,
                Subrects: [new(5, 2, 1, 9, 0xff0000), new(0, 15, 16, 1, 0x00ff00), new(15, 0, 1, 1, 0x0000ff)])),
            Hextile(20, 0, 1, 80, (i, _, _) => i switch
            {
                2 => new Tile(),
                3 => new Tile(Background: 0x303030, Foreground: 0xf0f0f0, Subrects: [new(0, 4, 1, 8)]),
                _ => new Tile(Background: 0x101010u * (uint)(i + 1)),
            }),
            Hextile(30, 0, 8, 8, (_, _, _) => new Tile(Background: 0x445566,
                Subrects: [new(0, 0, 8, 1, 0x778899), new(7, 0, 1, 8, 0xaabbcc), new(3, 3, 2, 2, 0xddeeff)])),
            new Raw(40, 0, 2, 1, [0x123456, 0x654321]),
        ]),

        "raw-tiles" => Script(
        [
            Hextile(0, 0, 20, 18, RawTile),
            Hextile(30, 20, 8, 8, RawTile),
            Hextile(40, 30, 9, 8, RawTile),
            Hextile(60, 0, 64, 1, RawTile),
        ]),

        "solid-tiles" => Script(
        [
            // Two of every three tiles carry the previous background over.
            Hextile(0, 0, 40, 20, (i, _, _) => i % 3 == 0 ? new Tile(Background: Rgb(i)) : new Tile()),
            Hextile(50, 30, 7, 9, (i, _, _) => new Tile(Background: Rgb(100 + i))),
            Hextile(70, 40, 16, 4, (i, _, _) => new Tile(Background: Rgb(200 + i))),
        ]),

        "monochrome-subrects" => Script(
        [
            Hextile(0, 0, 32, 32, (i, _, _) => i switch
            {
                0 => new Tile(Background: Rgb(1), Foreground: Rgb(2),
                    Subrects: [new(2, 3, 5, 4), new(0, 15, 16, 1), new(15, 0, 1, 16)]),
                1 => new Tile(Subrects: [new(0, 0, 16, 16), new(4, 4, 8, 8)]),
                2 => new Tile(Foreground: Rgb(3), Subrects: [new(1, 1, 1, 14), new(1, 1, 14, 1)]),
                _ => new Tile(Background: Rgb(4), Subrects: [new(6, 6, 3, 3)]),
            }),
            Hextile(40, 40, 8, 8, (_, _, _) => new Tile(Background: Rgb(5), Foreground: Rgb(6),
                Subrects: [new(0, 0, 8, 1), new(7, 0, 1, 8), new(3, 3, 2, 2)])),
            Hextile(60, 60, 4, 16, (_, _, _) => new Tile(Background: Rgb(7), Foreground: Rgb(8),
                Subrects: [new(0, 0, 1, 16), new(0, 15, 4, 1)])),
        ]),

        "colored-subrects" => Script(
        [
            Hextile(1, 1, 33, 17, (i, w, h) => new Tile(Background: Rgb(i),
                Subrects: [new(0, 0, w, 1, Rgb(10 + i)), new(w - 1, 0, 1, h, Rgb(20 + i)), new(0, h - 1, 1, 1, Rgb(30 + i))])),
            Hextile(40, 40, 8, 8, (_, _, _) => new Tile(Background: Rgb(40),
                Subrects: [new(0, 0, 8, 2, Rgb(41)), new(2, 2, 3, 5, Rgb(42)), new(7, 7, 1, 1, Rgb(43))])),
            Hextile(60, 60, 5, 12, (_, _, _) => new Tile(Background: Rgb(50),
                Subrects: [new(0, 0, 1, 12, Rgb(51)), new(4, 0, 1, 12, Rgb(52)), new(1, 5, 3, 2, Rgb(53))])),
            Hextile(0, 80, 64, 1, (i, _, _) => new Tile(Background: i == 2 ? null : Rgb(60 + i),
                Subrects: [new(i, 0, 1, 1, Rgb(70 + i)), new(8, 0, 3, 1, Rgb(80 + i))])),
        ]),

        "thin-subrects" => Script(
        [
            Hextile(0, 0, 16, 16, (_, _, _) => new Tile(Background: Rgb(1), Subrects: ThinSubrects(colored: true))),
            Hextile(16, 0, 16, 16, (_, _, _) => new Tile(Background: Rgb(2), Foreground: Rgb(3), Subrects: ThinSubrects(colored: false))),
            Hextile(40, 0, 16, 16, (_, _, _) => new Tile(Background: Rgb(4), Subrects: Pixels(16, 255))),
            Hextile(64, 0, 16, 4, (_, _, _) => new Tile(Background: Rgb(5), Subrects: Pixels(16, 64))),
            Hextile(64, 8, 8, 8, (_, _, _) => new Tile(Background: Rgb(6), Foreground: Rgb(7),
                Subrects: [new(0, 0, 1, 8), new(3, 1, 1, 6), new(0, 7, 8, 1), new(2, 4, 4, 1), new(7, 0, 1, 1)])),
        ]),

        "thin-rectangles" => Script(
        [
            Hextile(0, 0, 1, 40, (i, _, h) => i switch
            {
                0 => new Tile(Background: Rgb(1)),
                1 => new Tile(Background: Rgb(2), Subrects: [new(0, 3, 1, 9, Rgb(3))]),
                _ => new Tile(Background: Rgb(4), Foreground: Rgb(5), Subrects: [new(0, 0, 1, h)]),
            }),
            Hextile(Width - 1, 0, 1, 100, (i, _, h) => (i % 3) switch
            {
                0 => new Tile(Background: Rgb(10 + i)),
                1 => new Tile(Foreground: Rgb(20 + i), Subrects: [new(0, 1, 1, h - 1)]),
                _ => new Tile(Subrects: [new(0, 0, 1, 1, Rgb(30 + i)), new(0, h - 1, 1, 1, Rgb(40 + i))]),
            }),
            Hextile(2, Height - 1, 100, 1, (i, w, _) => i % 2 == 0
                ? new Tile(Background: Rgb(50 + i), Foreground: Rgb(60 + i), Subrects: [new(w / 2, 0, w - w / 2, 1)])
                : new Tile(Subrects: [new(0, 0, 1, 1, Rgb(70 + i))])),
            Hextile(5, 50, 40, 1, (i, w, _) => new Tile(Background: Rgb(80 + i), Subrects: [new(0, 0, w, 1, Rgb(90 + i))])),
            Hextile(10, 60, 1, 1, (_, _, _) => new Tile(Background: Rgb(100))),
            Hextile(20, 60, 1, 1, RawTile),
        ]),

        "edge-tiles" => Script(
        [
            RandomHextile(new Random(37), 5, 3, 37, 21),
            RandomHextile(new Random(17), 60, 40, 17, 33),
            RandomHextile(new Random(51), 77, 61, Width - 77, Height - 61),
        ]),

        "incremental-updates" => IncrementalScript(new Random(20261230)),

        // RAW alone, to show the unchanged path still decodes as before.
        "raw-only" => Script(
            [new Raw(0, 0, Width, Height, Gradient(Width * Height, 1))],
            [new Raw(10, 10, 1, 30, Gradient(30, 2)), new Raw(50, 50, 33, 1, Gradient(33, 3))]),

        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    private static uint[] HandCheckedPixels()
    {
        var pixels = BlankDesktop();
        Fill(pixels, 0, 0, 16, 16, 0x112233);
        Fill(pixels, 5, 2, 1, 9, 0xff0000);
        Fill(pixels, 0, 15, 16, 1, 0x00ff00);
        Fill(pixels, 15, 0, 1, 1, 0x0000ff);
        Fill(pixels, 20, 0, 1, 16, 0x101010);
        Fill(pixels, 20, 16, 1, 32, 0x202020); // The third tile reuses the second background.
        Fill(pixels, 20, 48, 1, 16, 0x303030);
        Fill(pixels, 20, 52, 1, 8, 0xf0f0f0);
        Fill(pixels, 20, 64, 1, 16, 0x505050);
        Fill(pixels, 30, 0, 8, 8, 0x445566);
        Fill(pixels, 30, 0, 8, 1, 0x778899);
        Fill(pixels, 37, 0, 1, 8, 0xaabbcc);
        Fill(pixels, 33, 3, 2, 2, 0xddeeff);
        Fill(pixels, 40, 0, 1, 1, 0x123456);
        Fill(pixels, 41, 0, 1, 1, 0x654321);
        return pixels;
    }

    private static Tile RawTile(int index, int width, int height) => new(RawPixels: Gradient(width * height, index + 1));

    private static Subrect[] ThinSubrects(bool colored)
    {
        Subrect[] shapes =
        [
            new(0, 0, 1, 16), new(5, 2, 1, 9), new(15, 0, 1, 16), new(0, 7, 16, 1),
            new(3, 12, 6, 1), new(8, 8, 1, 1), new(15, 15, 1, 1), new(10, 3, 2, 2),
        ];
        return colored ? shapes.Select((s, i) => s with { Color = Rgb(300 + i) }).ToArray() : shapes;
    }

    // One colored 1x1 subrectangle for each of the first count pixels of a tile.
    private static Subrect[] Pixels(int tileWidth, int count) =>
        Enumerable.Range(0, count).Select(i => new Subrect(i % tileWidth, i / tileWidth, 1, 1, Rgb(500 + i))).ToArray();

    private static byte[] IncrementalScript(Random random)
    {
        var updates = new List<Rect[]> { new Rect[] { RandomHextile(random, 0, 0, Width, Height) } };
        for (var update = 0; update < 6; update++)
        {
            var rects = new Rect[random.Next(1, 5)];
            for (var i = 0; i < rects.Length; i++)
            {
                // Mostly small rectangles, so both decoder paths stay in play.
                var w = random.Next(3) == 0 ? random.Next(1, 71) : random.Next(1, 12);
                var h = random.Next(3) == 0 ? random.Next(1, 71) : random.Next(1, 12);
                var x = random.Next(Width - w + 1);
                var y = random.Next(Height - h + 1);
                rects[i] = random.Next(4) == 0
                    ? new Raw(x, y, w, h, Gradient(w * h, random.Next()))
                    : RandomHextile(random, x, y, w, h);
            }
            updates.Add(rects);
        }
        return Script([.. updates]);
    }

    // Uses every tile type, and only relies on a carried color when the
    // previous tile defined it unambiguously.
    private static HextileRect RandomHextile(Random random, int x, int y, int width, int height)
    {
        bool hasBackground = false, hasForeground = false;
        return Hextile(x, y, width, height, (_, w, h) =>
        {
            uint? background = hasBackground && random.Next(2) == 0 ? null : (uint)random.Next(0x1000000);
            switch (random.Next(5))
            {
                case 0:
                    hasBackground = hasForeground = false;
                    return new Tile(RawPixels: Gradient(w * h, random.Next()));
                case 1:
                    hasBackground = true;
                    return new Tile(Background: background);
                case 2:
                case 3:
                    uint? foreground = hasForeground && random.Next(2) == 0 ? null : (uint)random.Next(0x1000000);
                    hasBackground = hasForeground = true;
                    return new Tile(Background: background, Foreground: foreground, Subrects: RandomSubrects(random, w, h, false));
                default:
                    hasBackground = true;
                    hasForeground = false;
                    return new Tile(Background: background, Subrects: RandomSubrects(random, w, h, true));
            }
        });
    }

    private static Subrect[] RandomSubrects(Random random, int tileWidth, int tileHeight, bool colored)
    {
        var subrects = new Subrect[random.Next(13)];
        for (var i = 0; i < subrects.Length; i++)
        {
            var x = random.Next(tileWidth);
            var y = random.Next(tileHeight);
            var shape = random.Next(4); // column, row, single pixel or any size
            var w = shape is 0 or 2 ? 1 : random.Next(1, tileWidth - x + 1);
            var h = shape is 1 or 2 ? 1 : random.Next(1, tileHeight - y + 1);
            subrects[i] = new Subrect(x, y, w, h, colored ? (uint)random.Next(0x1000000) : null);
        }
        return subrects;
    }

    private static uint Rgb(int index) => (uint)(index + 1) * 2654435761u >> 8;

    private static uint[] Gradient(int count, int seed) =>
        Enumerable.Range(0, count).Select(i => (uint)(seed * 7919 + i) * 2246822519u >> 8).ToArray();

    #endregion

    #region Script builder

    private abstract record Rect(int X, int Y, int Width, int Height);

    private sealed record Raw(int X, int Y, int Width, int Height, uint[] Pixels) : Rect(X, Y, Width, Height);

    private sealed record HextileRect(int X, int Y, int Width, int Height, Tile[] Tiles) : Rect(X, Y, Width, Height);

    // Colors are 0xRRGGBB. A tile without RawPixels is a background tile; a
    // missing background or foreground is carried over from the previous tile.
    private sealed record Tile(uint[]? RawPixels = null, uint? Background = null, uint? Foreground = null, Subrect[]? Subrects = null);

    // A subrectangle with a Color makes its tile SubrectsColoured.
    private readonly record struct Subrect(int X, int Y, int Width, int Height, uint? Color = null);

    private static HextileRect Hextile(int x, int y, int width, int height, Func<int, int, int, Tile> tile)
    {
        var tiles = new List<Tile>();
        for (var ty = 0; ty < height; ty += 16)
            for (var tx = 0; tx < width; tx += 16)
                tiles.Add(tile(tiles.Count, Math.Min(16, width - tx), Math.Min(16, height - ty)));
        return new HextileRect(x, y, width, height, [.. tiles]);
    }

    private static byte[] Script(params Rect[][] updates)
    {
        using var script = new MemoryStream();
        script.Write(Encoding.ASCII.GetBytes("RFB 003.003\n"));
        Put32(script, 1); // No authentication.
        Put16(script, Width);
        Put16(script, Height);
        script.Write([32, 24, 0, 1]); // 32bpp, depth 24, little-endian, true color.
        Put16(script, 255);
        Put16(script, 255);
        Put16(script, 255);
        script.Write([16, 8, 0, 0, 0, 0]); // Red, green and blue shifts plus padding.
        PutText(script, "hextile");

        foreach (var rects in updates)
        {
            script.Write([0, 0]); // FramebufferUpdate plus padding.
            Put16(script, rects.Length);
            foreach (var rect in rects)
            {
                Put16(script, rect.X);
                Put16(script, rect.Y);
                Put16(script, rect.Width);
                Put16(script, rect.Height);
                switch (rect)
                {
                    case Raw raw:
                        Put32(script, 0);
                        foreach (var pixel in raw.Pixels)
                            PutPixel(script, pixel);
                        break;
                    case HextileRect hextile:
                        Put32(script, HextileEncoding);
                        foreach (var tile in hextile.Tiles)
                            PutTile(script, tile);
                        break;
                }
            }
        }

        script.Write([3, 0, 0, 0]); // ServerCutText plus padding.
        PutText(script, EndMarker);
        return script.ToArray();
    }

    private static void PutTile(Stream script, Tile tile)
    {
        if (tile.RawPixels is { } raw)
        {
            script.WriteByte(1);
            foreach (var pixel in raw)
                PutPixel(script, pixel);
            return;
        }

        var colored = tile.Subrects?.Any(s => s.Color is not null) ?? false;
        if (colored && (tile.Foreground is not null || tile.Subrects!.Any(s => s.Color is null)))
            throw new InvalidOperationException("A SubrectsColoured tile has no foreground and colors every subrectangle.");
        script.WriteByte((byte)((tile.Background is null ? 0 : 2) | (tile.Foreground is null ? 0 : 4) |
                                (tile.Subrects is null ? 0 : 8) | (colored ? 16 : 0)));
        if (tile.Background is { } background)
            PutPixel(script, background);
        if (tile.Foreground is { } foreground)
            PutPixel(script, foreground);
        if (tile.Subrects is not { } subrects)
            return;
        script.WriteByte(checked((byte)subrects.Length));
        foreach (var subrect in subrects)
        {
            if (subrect.Color is { } color)
                PutPixel(script, color);
            script.WriteByte((byte)(subrect.X << 4 | subrect.Y));
            script.WriteByte((byte)((subrect.Width - 1) << 4 | (subrect.Height - 1)));
        }
    }

    // 32bpp little-endian with red at bit 16: B, G, R and a zero padding byte.
    private static void PutPixel(Stream script, uint rgb) =>
        script.Write([(byte)rgb, (byte)(rgb >> 8), (byte)(rgb >> 16), 0]);

    private static void PutText(Stream script, string text)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        Put32(script, bytes.Length);
        script.Write(bytes);
    }

    private static void Put16(Stream script, int value)
    {
        Span<byte> bytes = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, checked((ushort)value));
        script.Write(bytes);
    }

    private static void Put32(Stream script, int value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        script.Write(bytes);
    }

    #endregion

    #region Reference decoder

    /// <summary>
    /// Decodes the server side of a script pixel by pixel, following RFC 6143
    /// section 7.7.4. Rejects streams that rely on an undefined carried color
    /// or a subrectangle outside its tile.
    /// </summary>
    private static (uint[] Pixels, string? CutText) ReferenceDecode(byte[] script)
    {
        var reader = new ScriptReader(script);
        Assert.Equal("RFB 003.003\n", Encoding.ASCII.GetString(reader.Take(12)));
        Assert.Equal(1, reader.Card32());
        var width = reader.Card16();
        var height = reader.Card16();
        reader.Take(16); // Pixel format, fixed by Script().
        reader.Take(reader.Card32());

        var pixels = Enumerable.Repeat(Unpainted, width * height).ToArray();
        string? cutText = null;
        while (!reader.AtEnd)
        {
            switch (reader.Card8())
            {
                case 0:
                    reader.Take(1);
                    for (var count = reader.Card16(); count > 0; count--)
                    {
                        int x = reader.Card16(), y = reader.Card16(), w = reader.Card16(), h = reader.Card16();
                        var encoding = reader.Card32();
                        if (encoding == 0)
                        {
                            for (var row = 0; row < h; row++)
                                for (var column = 0; column < w; column++)
                                    Set(pixels, width, x + column, y + row, reader.Pixel());
                        }
                        else
                        {
                            Assert.Equal(HextileEncoding, encoding);
                            ReferenceHextile(reader, pixels, width, x, y, w, h);
                        }
                    }
                    break;
                case 3:
                    reader.Take(3);
                    cutText = Encoding.ASCII.GetString(reader.Take(reader.Card32()));
                    break;
                default:
                    throw new InvalidDataException("Unexpected server message.");
            }
        }
        return (pixels, cutText);
    }

    private static void ReferenceHextile(ScriptReader reader, uint[] pixels, int stride, int x, int y, int width, int height)
    {
        uint? background = null, foreground = null;
        for (var tileY = 0; tileY < height; tileY += 16)
        {
            for (var tileX = 0; tileX < width; tileX += 16)
            {
                var tileWidth = Math.Min(16, width - tileX);
                var tileHeight = Math.Min(16, height - tileY);
                var mask = reader.Card8();
                if ((mask & 1) != 0)
                {
                    for (var row = 0; row < tileHeight; row++)
                        for (var column = 0; column < tileWidth; column++)
                            Set(pixels, stride, x + tileX + column, y + tileY + row, reader.Pixel());
                    background = foreground = null;
                    continue;
                }

                if ((mask & 2) != 0)
                    background = reader.Pixel();
                var tileBackground = background ?? throw new InvalidDataException("Tile relies on an undefined background.");
                for (var row = 0; row < tileHeight; row++)
                    for (var column = 0; column < tileWidth; column++)
                        Set(pixels, stride, x + tileX + column, y + tileY + row, tileBackground);

                var colored = (mask & 16) != 0;
                if ((mask & 4) != 0)
                    foreground = reader.Pixel();
                if ((mask & 8) != 0)
                {
                    for (var count = reader.Card8(); count > 0; count--)
                    {
                        var color = colored ? reader.Pixel()
                            : foreground ?? throw new InvalidDataException("Subrectangle relies on an undefined foreground.");
                        var position = reader.Card8();
                        var size = reader.Card8();
                        int left = position >> 4, top = position & 15, right = left + (size >> 4) + 1, bottom = top + (size & 15) + 1;
                        if (right > tileWidth || bottom > tileHeight)
                            throw new InvalidDataException("Subrectangle extends outside its tile.");
                        for (var row = top; row < bottom; row++)
                            for (var column = left; column < right; column++)
                                Set(pixels, stride, x + tileX + column, y + tileY + row, color);
                    }
                }
                if (colored)
                    foreground = null; // Not carried: decoders disagree after SubrectsColoured.
            }
        }
    }

    private static void Set(uint[] pixels, int stride, int x, int y, uint color)
    {
        if (x < 0 || x >= stride || y < 0 || y >= pixels.Length / stride)
            throw new InvalidDataException($"Pixel ({x},{y}) is outside the desktop.");
        pixels[y * stride + x] = color;
    }

    private sealed class ScriptReader(byte[] script)
    {
        private int _offset;
        public bool AtEnd => _offset == script.Length;
        public ReadOnlySpan<byte> Take(int count)
        {
            var bytes = script.AsSpan(_offset, count);
            _offset += count;
            return bytes;
        }
        public int Card8() => Take(1)[0];
        public int Card16() => BinaryPrimitives.ReadUInt16BigEndian(Take(2));
        public int Card32() => BinaryPrimitives.ReadInt32BigEndian(Take(4));
        public uint Pixel() => 0xff000000 | (BinaryPrimitives.ReadUInt32LittleEndian(Take(4)) & 0xffffff);
    }

    #endregion

    #region Clients under test

    private sealed record Decoded(uint[] Pixels, string? CutText, Exception Error, byte[] Written);

    private static async Task<Decoded> DecodeWithShellClient(byte[] script, int maxRead)
    {
        using var server = new SlowServer(script, maxRead);
        var canvas = new ShellCanvas();
        var client = new RfbClient(canvas, server, startPaused: false);
        var stopped = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.ErrorOccurred += (_, error) => stopped.TrySetResult(error);
        try
        {
            client.Connect([]);
            var error = await stopped.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            return new Decoded(canvas.Pixels, canvas.Clipboard, error, server.Written);
        }
        finally
        {
            client.Close();
        }
    }

    private static void AssertMatchesReference(string scene, int maxRead, byte[] script, Decoded decoded)
    {
        var context = $"{scene} with {maxRead switch { 0 => "whole", 1 => "one-byte", _ => $"1-{maxRead} byte" }} reads";
        var (expected, expectedCutText) = ReferenceDecode(script);
        Assert.Equal(EndMarker, expectedCutText);

        // Reaching the end marker and then the end of the script proves the
        // decoder stayed aligned with the stream.
        Assert.True(decoded.Error is EndOfStreamException && decoded.CutText == EndMarker,
            $"{context}: stopped with {decoded.Error.GetType().Name} ({decoded.Error.Message}), " +
            $"end marker {(decoded.CutText == EndMarker ? "read" : "not read")}, {Mismatches(expected, decoded.Pixels)} pixels differ");
        AssertSamePixels(context, expected, decoded.Pixels);
        Assert.DoesNotContain(HextileEncoding, AdvertisedEncodings(decoded.Written));
    }

    private static void AssertSamePixels(string context, uint[] expected, uint[] actual)
    {
        var first = -1;
        for (var i = 0; i < expected.Length && first < 0; i++)
            if (expected[i] != actual[i])
                first = i;
        Assert.True(first < 0,
            first < 0 ? "" : $"{context}: {Mismatches(expected, actual)} of {expected.Length} pixels differ; first at " +
                             $"({first % Width},{first / Width}) expected {expected[first]:X8}, decoded {actual[first]:X8}");
    }

    private static int Mismatches(uint[] expected, uint[] actual) => expected.Where((pixel, i) => pixel != actual[i]).Count();

    // After the 12-byte version, shared flag and 20-byte SetPixelFormat.
    private static int[] AdvertisedEncodings(byte[] written)
    {
        Assert.Equal(2, written[33]);
        var count = BinaryPrimitives.ReadUInt16BigEndian(written.AsSpan(35, 2));
        return Enumerable.Range(0, count).Select(i => BinaryPrimitives.ReadInt32BigEndian(written.AsSpan(37 + i * 4, 4))).ToArray();
    }

    private static uint[] BlankDesktop() => Enumerable.Repeat(Unpainted, Width * Height).ToArray();

    private static void Fill(uint[] pixels, int x, int y, int width, int height, uint rgb)
    {
        for (var row = y; row < y + height; row++)
            for (var column = x; column < x + width; column++)
                Set(pixels, Width, column, row, 0xff000000 | rgb);
    }

    // Callbacks outside the desktop or of unscripted kinds fail the decode.
    private sealed class ShellCanvas : IRfbFramebuffer
    {
        public uint[] Pixels { get; } = BlankDesktop();
        public string? Clipboard { get; private set; }
        public string VmName => "hextile-fixture";
        public string Uuid => "hextile-fixture";
        public void Bell() => throw new InvalidOperationException("Unexpected bell.");
        public void CopyRectangle(int x, int y, int width, int height, int dx, int dy) =>
            throw new InvalidOperationException("Unexpected CopyRect.");
        public void CutText(string text) => Clipboard = text;
        public void DesktopSize(int width, int height) => Assert.Equal((Width, Height), (width, height));
        public void DrawImage(byte[] bgra, int offset, int stride, int x, int y, int width, int height)
        {
            for (var row = 0; row < height; row++)
                for (var column = 0; column < width; column++)
                    Set(Pixels, Width, x + column, y + row,
                        BinaryPrimitives.ReadUInt32LittleEndian(bgra.AsSpan(offset + row * stride + column * 4, 4)));
        }
        public void FillRectangle(int x, int y, int width, int height, RfbColor color)
        {
            for (var row = y; row < y + height; row++)
                for (var column = x; column < x + width; column++)
                    Set(Pixels, Width, column, row, color.ToBgra32());
        }
        public void FrameBufferUpdate() { }
        public void SetCursor(byte[] bgra, int offset, int stride, int hotspotX, int hotspotY, int width, int height) =>
            throw new InvalidOperationException("Unexpected cursor.");
    }

    // A server that returns at most maxRead bytes per read (0: no limit),
    // cycling 1, 2, ... maxRead so every field boundary is eventually split.
    private sealed class SlowServer(byte[] script, int maxRead) : Stream
    {
        private readonly MemoryStream _input = new(script);
        private readonly MemoryStream _output = new();
        private int _reads;
        private volatile bool _closed;
        public byte[] Written
        {
            get { lock (_output) return _output.ToArray(); }
        }
        public override bool CanRead => !_closed;
        public override bool CanWrite => !_closed;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            var limit = maxRead == 0 ? count : 1 + _reads++ % maxRead;
            return _input.Read(buffer, offset, Math.Min(count, limit));
        }
        public override void Write(byte[] buffer, int offset, int count)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            lock (_output)
                _output.Write(buffer, offset, count);
        }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) => _closed = true;
    }

    #endregion
}
