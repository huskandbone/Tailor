// Tailor - texture files (.tex): how big one is, and making it smaller.
//
// A .tex is an 80-byte header and then the picture at full size followed by its smaller copies (mipmaps), each half
// the width and height of the one before. Making a texture smaller here means dropping the biggest copies and
// keeping the rest: nothing is re-drawn or re-compressed, so the smaller picture is exactly the one the game already
// shows when you're a little further away. A texture with no smaller copies inside isn't touched.
using System;
using System.Collections.Generic;

namespace Tailor.Core;

public sealed class TexInfo
{
    public uint Attribute;
    public uint Format;
    public int Width, Height, Depth, Mips, ArraySize;
    public byte MipFlag;                      // the top bit of the mip byte, kept as it was
    public uint[] Lod = new uint[3];
    public uint[] Surface = new uint[13];     // where each copy starts in the file
    public long FileSize;

    /// <summary>Block-compressed (BC1-BC7): the 0x3000 and 0x6000 families of the game's texture formats.</summary>
    public bool Compressed => (Format & 0xF000) is 0x3000 or 0x6000;
    /// <summary>What it takes in graphics memory: the pictures as they are in the file.</summary>
    public long Vram => Math.Max(0, FileSize - TexShrink.HeaderSize);
    public int Largest => Math.Max(Width, Height);

    public string FormatName => Format switch
    {
        0x1130 => "L8", 0x1131 => "A8", 0x1440 => "B4G4R4A4", 0x1441 => "B5G5R5A1",
        0x1450 => "A8R8G8B8", 0x1451 => "X8R8G8B8", 0x2150 => "R32F", 0x2250 => "R16G16F", 0x2260 => "R32G32F",
        0x2460 => "R16G16B16A16F", 0x2470 => "R32G32B32A32F",
        0x3420 => "BC1", 0x3430 => "BC2", 0x3431 => "BC3", 0x6120 => "BC4", 0x6230 => "BC5", 0x6330 => "BC6H", 0x6730 => "BC6H", 0x6432 => "BC7",
        _ => $"0x{Format:X4}",
    };
}

public static class TexShrink
{
    public const int HeaderSize = 80;

    /// <summary>The header, or null when this isn't a texture Tailor understands.</summary>
    public static TexInfo? Read(ReadOnlySpan<byte> b)
    {
        if (b.Length < HeaderSize) return null;
        var t = new TexInfo
        {
            Attribute = BitConverter.ToUInt32(b.Slice(0, 4)),
            Format = BitConverter.ToUInt32(b.Slice(4, 4)),
            Width = BitConverter.ToUInt16(b.Slice(8, 2)),
            Height = BitConverter.ToUInt16(b.Slice(10, 2)),
            Depth = BitConverter.ToUInt16(b.Slice(12, 2)),
            Mips = b[14] & 0x7F,
            MipFlag = (byte)(b[14] & 0x80),
            ArraySize = b[15],
            FileSize = b.Length,
        };
        for (int i = 0; i < 3; i++) t.Lod[i] = BitConverter.ToUInt32(b.Slice(16 + i * 4, 4));
        for (int i = 0; i < 13; i++) t.Surface[i] = BitConverter.ToUInt32(b.Slice(28 + i * 4, 4));
        if (t.Width == 0 || t.Height == 0) return null;
        return t;
    }

    /// <summary>How many of the biggest copies to drop so the longest side is <paramref name="target"/> (0: it's
    /// already that size or smaller).</summary>
    public static int DropsFor(TexInfo t, int target)
    {
        int k = 0;
        while ((t.Largest >> k) > target) k++;
        return k;
    }

    /// <summary>Whether dropping <paramref name="drops"/> copies is safe for this texture; why not, if it isn't.</summary>
    public static bool CanShrink(TexInfo t, int drops, out string why)
    {
        why = "";
        if (drops < 1) { why = "It's already that size."; return false; }
        if (t.Depth > 1 || t.ArraySize > 1) { why = "A layered texture (several pictures in one) - left as it is."; return false; }
        if (t.Mips <= drops) { why = "It has no smaller copies inside to keep, so making it smaller would mean redrawing it."; return false; }
        if ((t.Width >> drops) < 4 || (t.Height >> drops) < 4) { why = "That would make it too small."; return false; }
        if (t.Mips > 13) { why = "Its header doesn't look right."; return false; }
        if (t.Surface[0] < HeaderSize) { why = "Its header doesn't look right."; return false; }
        for (int i = 1; i < t.Mips; i++)
            if (t.Surface[i] <= t.Surface[i - 1]) { why = "Its copies aren't laid out the usual way - left as it is."; return false; }
        if (t.Surface[t.Mips - 1] >= t.FileSize) { why = "The file is shorter than its header says."; return false; }
        // each copy is about a quarter of the one before (while the short side is still 4 pixels or more)
        int shortSide = Math.Min(t.Width, t.Height);
        for (int i = 0; i + 2 < t.Mips && (shortSide >> (i + 2)) >= 4; i++)
        {
            long a = t.Surface[i + 1] - t.Surface[i], c = t.Surface[i + 2] - t.Surface[i + 1];
            if (c <= 0 || a < 3 * c || a > 5 * c) { why = "Its copies aren't the sizes they should be - left as it is."; return false; }
        }
        return true;
    }

    /// <summary>The texture with its <paramref name="drops"/> biggest copies dropped. Throws if <see cref="CanShrink"/> says no.</summary>
    public static byte[] Shrink(byte[] b, int drops)
    {
        var t = Read(b) ?? throw new InvalidOperationException("Not a texture Tailor understands.");
        if (!CanShrink(t, drops, out var why)) throw new InvalidOperationException(why);
        int from = (int)t.Surface[drops];
        int newMips = t.Mips - drops;
        var res = new byte[HeaderSize + (b.Length - from)];
        Array.Copy(b, 0, res, 0, HeaderSize);
        Array.Copy(b, from, res, HeaderSize, b.Length - from);
        var s = res.AsSpan();
        BitConverter.TryWriteBytes(s.Slice(8, 2), (ushort)Math.Max(1, t.Width >> drops));
        BitConverter.TryWriteBytes(s.Slice(10, 2), (ushort)Math.Max(1, t.Height >> drops));
        s[14] = (byte)(t.MipFlag | newMips);
        for (int i = 0; i < 3; i++) BitConverter.TryWriteBytes(s.Slice(16 + i * 4, 4), Math.Min(t.Lod[i], (uint)(newMips - 1)));
        for (int i = 0; i < 13; i++)
        {
            uint v = i < newMips ? t.Surface[i + drops] - (uint)from + HeaderSize : 0u;
            BitConverter.TryWriteBytes(s.Slice(28 + i * 4, 4), v);
        }
        return res;
    }

    /// <summary>What the texture would take in graphics memory after dropping copies (the file's size minus the header).</summary>
    public static long VramAfter(TexInfo t, int drops) => drops < 1 || t.Mips <= drops ? t.Vram : t.FileSize - t.Surface[drops];

    // ------------------------------------------------------------------ the second way: through Penumbra's converter
    // Most mod textures have no smaller copies inside (only about one in five of hers do). For those, Penumbra's own
    // texture converter rewrites the file in the same format with its smaller copies added (or, for an uncompressed
    // one, as BC7), into a spare file outside the mod; Tailor checks what came back and then drops copies as above.

    public const uint BC1 = 0x3420, BC3 = 0x3431, BC4 = 0x6120, BC5 = 0x6230, BC7 = 0x6432;

    /// <summary>Penumbra's TextureType to ask for (Penumbra.Api Enums/TextureType): the same compression, or BC7 for
    /// an ordinary uncompressed colour texture. 0: Tailor doesn't send this kind to Penumbra.</summary>
    public static int PenumbraType(TexInfo t) => t.Format switch
    {
        BC1 => 10,          // Bc1Tex
        BC3 => 5,           // Bc3Tex
        BC4 => 12,          // Bc4Tex
        BC5 => 14,          // Bc5Tex
        BC7 => 7,           // Bc7Tex
        0x1450 or 0x1451 => 7,   // A8R8G8B8 / X8R8G8B8 -> Bc7Tex
        _ => 0,
    };

    /// <summary>The format a Penumbra TextureType gives back.</summary>
    public static uint FormatOf(int penumbraType) => penumbraType switch { 10 => BC1, 5 => BC3, 12 => BC4, 14 => BC5, 7 => BC7, _ => 0 };

    /// <summary>Whether the file Penumbra made is what was asked for: the same size, the asked-for format, and
    /// smaller copies inside that line up.</summary>
    public static bool CheckConverted(TexInfo src, TexInfo? got, int penumbraType, out string why)
    {
        why = "";
        if (got == null) { why = "Penumbra's file isn't a texture Tailor can read."; return false; }
        if (got.Width != src.Width || got.Height != src.Height) { why = $"Penumbra's file is {got.Width}x{got.Height}, not {src.Width}x{src.Height}."; return false; }
        if (got.Format != FormatOf(penumbraType)) { why = $"Penumbra's file came back as {got.FormatName}, not {new TexInfo { Format = FormatOf(penumbraType) }.FormatName}."; return false; }
        if (got.Mips < 2) { why = "Penumbra's file has no smaller copies inside."; return false; }
        if (!CanShrink(got, 1, out var w)) { why = "Penumbra's file: " + w; return false; }
        return true;
    }

    static int BlockBytes(uint format) => format is BC1 or BC4 ? 8 : 16;

    /// <summary>A compressed texture's size in graphics memory with every smaller copy down to 4x4 (how Penumbra writes them).</summary>
    public static long CompressedBytes(uint format, int w, int h)
    {
        long total = 0;
        for (int i = 0; i < 13; i++)
        {
            int mw = Math.Max(1, w >> i), mh = Math.Max(1, h >> i);
            total += (long)((mw + 3) / 4) * ((mh + 3) / 4) * BlockBytes(format);
            if (mw <= 4 && mh <= 4) break;
        }
        return total;
    }

    /// <summary>How a texture would be made <paramref name="target"/> (0: kept its size, only compressed).</summary>
    public readonly record struct Plan(bool Ok, bool ViaPenumbra, int Drops, int PenumbraType, long After, string Why);

    public static Plan PlanFor(TexInfo t, int target)
    {
        int drops = target > 0 ? DropsFor(t, target) : 0;
        bool compress = !t.Compressed;
        if (drops == 0 && !compress) return new Plan(false, false, 0, 0, t.Vram, "It's already that size.");
        if (t.Depth > 1 || t.ArraySize > 1) return new Plan(false, false, 0, 0, t.Vram, "A layered texture (several pictures in one) - left as it is.");
        if ((t.Width >> drops) < 4 || (t.Height >> drops) < 4) return new Plan(false, false, 0, 0, t.Vram, "That would make it too small.");
        if (!compress && CanShrink(t, drops, out _)) return new Plan(true, false, drops, 0, VramAfter(t, drops), "");
        int type = PenumbraType(t);
        if (type == 0) return new Plan(false, false, 0, 0, t.Vram, $"Tailor doesn't convert {t.FormatName} textures - left as it is.");
        long after = CompressedBytes(FormatOf(type), Math.Max(1, t.Width >> drops), Math.Max(1, t.Height >> drops));
        if (after >= t.Vram) return new Plan(false, true, drops, type, t.Vram, "That wouldn't make it any smaller.");
        return new Plan(true, true, drops, type, after, "");
    }

    /// <summary>A model's triangles (its closest level of detail), from its header alone: about, since a few may be
    /// shape-key extras.</summary>
    public static int ModelTriangles(ReadOnlySpan<byte> mdl)
    {
        // version, stack size, runtime size (4 each), two counts (2 each), then vertex offsets, index offsets,
        // vertex buffer sizes (3 x 4 each), then the index buffer sizes: 16-bit indices, three per triangle
        if (mdl.Length < 0x44) return 0;
        uint indexBytes = BitConverter.ToUInt32(mdl.Slice(52, 4));
        return (int)(indexBytes / 6);
    }
}
