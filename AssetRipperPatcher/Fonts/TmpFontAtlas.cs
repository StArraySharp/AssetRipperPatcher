using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Hashing;

namespace AssetRipperPatcher.Fonts;

internal sealed record PackedGlyph(RasterGlyph Glyph, int Atlas, int X, int Y);

internal sealed class TmpFontAtlas(int width, int height)
{
    private int x = 1;
    private int y = 1;
    private int rowHeight;
    public List<byte[]> Pages { get; } = [new byte[checked(width * height)]];

    public PackedGlyph Add(RasterGlyph glyph)
    {
        if (glyph.Width == 0 || glyph.Height == 0)
            return new(glyph, 0, 0, 0);
        if (glyph.Width + 2 > width || glyph.Height + 2 > height)
            throw new InvalidDataException($"Glyph {glyph.Index} exceeds the {width}x{height} atlas.");
        if (x + glyph.Width >= width)
        {
            x = 1;
            y += rowHeight + 1;
            rowHeight = 0;
        }
        if (y + glyph.Height >= height)
        {
            // Bound memory when a corrupt character set or source font produces excessive pages.
            if (Pages.Count == 64 || (long)(Pages.Count + 1) * width * height > 128 * 1024 * 1024)
                throw new InvalidDataException("TMP font exceeds the atlas memory limit.");
            Pages.Add(new byte[checked(width * height)]);
            x = y = 1;
            rowHeight = 0;
        }
        var packed = new PackedGlyph(glyph, Pages.Count - 1, x, y);
        for (int row = 0; row < glyph.Height; row++)
        {
            // TMP glyph rectangles use a bottom-left origin. PNG rows have a top-left origin.
            glyph.Pixels.AsSpan(row * glyph.Width, glyph.Width).CopyTo(
                Pages[^1].AsSpan((height - 1 - (y + glyph.Height - 1 - row)) * width + x, glyph.Width));
        }
        x += glyph.Width + 1;
        rowHeight = Math.Max(rowHeight, glyph.Height);
        return packed;
    }

    public byte[] EncodePng(int page)
    {
        using MemoryStream png = new();
        png.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        byte[] header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = 6; // White RGB and the distance field in alpha, as expected by TMP shaders.
        WriteChunk(png, "IHDR"u8, header);
        using MemoryStream compressed = new();
        using (ZLibStream zlib = new(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            byte[] row = new byte[checked(width * 4 + 1)];
            for (int j = 0; j < height; j++)
            {
                for (int i = 0; i < width; i++)
                {
                    int pixel = 1 + i * 4;
                    row[pixel] = row[pixel + 1] = row[pixel + 2] = 255;
                    row[pixel + 3] = Pages[page][j * width + i];
                }
                zlib.Write(row);
            }
        }
        WriteChunk(png, "IDAT"u8, compressed.ToArray());
        WriteChunk(png, "IEND"u8, []);
        return png.ToArray();
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> kind, ReadOnlySpan<byte> data)
    {
        Span<byte> integer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(integer, data.Length);
        output.Write(integer);
        output.Write(kind);
        output.Write(data);
        var crc = new Crc32();
        crc.Append(kind);
        crc.Append(data);
        BinaryPrimitives.WriteUInt32BigEndian(integer, crc.GetCurrentHashAsUInt32());
        output.Write(integer);
    }
}
