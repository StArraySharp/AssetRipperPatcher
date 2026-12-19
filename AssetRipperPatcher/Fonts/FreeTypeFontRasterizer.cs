using FreeTypeSharp;
using static FreeTypeSharp.FT;

namespace AssetRipperPatcher.Fonts;

internal sealed record RasterGlyph(uint Index, byte[] Pixels, int Width, int Height,
    float BearingX, float BearingY, float Advance, float MetricWidth, float MetricHeight);

/// <summary>Owns the FreeType face and the pinned source bytes for one atlas build.</summary>
internal sealed unsafe class FreeTypeFontRasterizer : IDisposable
{
    private FT_LibraryRec_* library;
    private FT_FaceRec_* face;
    private System.Runtime.InteropServices.GCHandle source;
    private readonly int spread;
    private readonly bool sdf;

    public FreeTypeFontRasterizer(byte[] bytes, int faceIndex, int pointSize, int spread, bool sdf)
    {
        this.spread = spread;
        this.sdf = sdf;
        source = System.Runtime.InteropServices.GCHandle.Alloc(bytes, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            fixed (FT_LibraryRec_** pointer = &library)
                Check(FT_Init_FreeType(pointer));
            fixed (FT_FaceRec_** pointer = &face)
                Check(FT_New_Memory_Face(library, (byte*)source.AddrOfPinnedObject(), bytes.Length, faceIndex, pointer));
            Check(FT_Set_Pixel_Sizes(face, 0, (uint)pointSize));
            if (sdf)
            {
                uint distance = (uint)spread;
                fixed (byte* module = "sdf\0"u8)
                fixed (byte* property = "spread\0"u8)
                    Check(FT_Property_Set(library, module, property, &distance));
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public uint GetGlyphIndex(uint unicode) => FT_Get_Char_Index(face, unicode);

    public RasterGlyph Render(uint index)
    {
        Check(FT_Load_Glyph(face, index, FT_LOAD.FT_LOAD_NO_HINTING | FT_LOAD.FT_LOAD_NO_BITMAP));
        FT_GlyphSlotRec_* slot = face->glyph;
        var metrics = slot->metrics;
        float advance = (float)metrics.horiAdvance / 64;
        // Spaces have metrics but no outline. They must still appear in the TMP character table.
        if (metrics.width == 0 || metrics.height == 0)
            return new(index, [], 0, 0, (float)metrics.horiBearingX / 64,
                (float)metrics.horiBearingY / 64, advance, 0, 0);
        // Resolve overlapping contours with the normal fill rule first. Computing
        // the SDF directly from overlapping outlines cuts holes in e.g. Inter Bold.
        Check(FT_Render_Glyph(slot, FT_Render_Mode_.FT_RENDER_MODE_NORMAL));
        if (sdf)
            Check(FT_Render_Glyph(slot, FT_Render_Mode_.FT_RENDER_MODE_SDF));
        int width = checked((int)slot->bitmap.width);
        int height = checked((int)slot->bitmap.rows);
        byte[] pixels = new byte[checked(width * height)];
        int pitch = slot->bitmap.pitch;
        for (int y = 0; y < height; y++)
        {
            int row = pitch >= 0 ? y : height - 1 - y;
            new ReadOnlySpan<byte>(slot->bitmap.buffer + row * Math.Abs(pitch), width)
                .CopyTo(pixels.AsSpan(y * width, width));
        }
        int border = sdf ? spread : 0;
        return new(index, pixels, width, height, slot->bitmap_left + border,
            slot->bitmap_top - border, advance, width - border * 2, height - border * 2);
    }

    public void Dispose()
    {
        if (face != null)
        {
            FT_Done_Face(face);
            face = null;
        }
        if (library != null)
        {
            FT_Done_FreeType(library);
            library = null;
        }
        if (source.IsAllocated)
            source.Free();
    }

    private static void Check(FT_Error error)
    {
        if (error != FT_Error.FT_Err_Ok)
            throw new InvalidDataException($"FreeType failed with {error}.");
    }
}
