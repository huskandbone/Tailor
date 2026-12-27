// Tailor 0.3.0 - a texture's pixels: the biggest picture of a .tex read (BC1, BC3, BC4, BC5, BC7 and plain 32-bit), and a plain 32-bit one
// written with all its smaller copies. For matching an added hair's look to the hair it's added to (HairLook); nothing is written back
// over a mod's own file.
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Tailor.Core;

/// <summary>A picture, four bytes a pixel: red, green, blue, alpha.</summary>
public sealed class TexPixels
{
    public int W, H; public byte[] P = Array.Empty<byte>();
    public const int Most = 2048;

    /// <summary>Reads the biggest picture; throws InvalidDataException, in plain words, when it can't.</summary>
    public static TexPixels Read(byte[] b, CancellationToken ct = default)
    {
        var t = TexShrink.Read(b) ?? throw new InvalidDataException("it isn't a texture Tailor can read");
        if (t.Depth > 1 || t.ArraySize > 1 || t.Width > 8192 || t.Height > 8192) throw new InvalidDataException("it's a kind of texture Tailor can't read");
        int at = t.Surface[0] >= TexShrink.HeaderSize ? (int)Math.Min(t.Surface[0], int.MaxValue) : TexShrink.HeaderSize, w = t.Width, h = t.Height; var px = new byte[4 * w * h];
        bool plain = t.Format is 0x1450 or 0x1451; int size = t.Format switch { TexShrink.BC1 or TexShrink.BC4 => 8, TexShrink.BC3 or TexShrink.BC5 or TexShrink.BC7 => 16, _ => 0 };
        if (!plain && size == 0) throw new InvalidDataException($"its format ({t.FormatName}) isn't one Tailor can read");
        long need = plain ? 4L * w * h : (long)((w + 3) / 4) * ((h + 3) / 4) * size; if (at + need > b.Length) throw new InvalidDataException("the file is shorter than its header says");
        if (plain)
            for (int i = 0; i < w * h; i++) { int s = at + 4 * i; px[4 * i] = b[s + 2]; px[4 * i + 1] = b[s + 1]; px[4 * i + 2] = b[s]; px[4 * i + 3] = t.Format == 0x1451 ? (byte)255 : b[s + 3]; }
        else
        {
            int across = (w + 3) / 4;
            Parallel.For(0, (h + 3) / 4, new ParallelOptions { CancellationToken = ct }, by =>
            {
                Span<byte> o = stackalloc byte[64];
                for (int bx = 0; bx < across; bx++)
                {
                    var c = b.AsSpan(at + (by * across + bx) * size, size); o.Clear();
                    switch (t.Format)
                    {
                        case TexShrink.BC1: Colours(c, o, false); break;
                        case TexShrink.BC3: Colours(c[8..], o, true); One(c, o, 3); break;
                        case TexShrink.BC4: One(c, o, 0); for (int i = 0; i < 16; i++) { o[4 * i + 1] = o[4 * i + 2] = o[4 * i]; o[4 * i + 3] = 255; } break;
                        case TexShrink.BC5: One(c, o, 0); One(c[8..], o, 1); for (int i = 0; i < 16; i++) o[4 * i + 3] = 255; break;
                        default: Bc7(c, o); break;
                    }
                    for (int y = 0; y < 4 && 4 * by + y < h; y++) for (int x = 0; x < 4 && 4 * bx + x < w; x++) o.Slice(4 * (4 * y + x), 4).CopyTo(px.AsSpan(4 * ((4 * by + y) * w + 4 * bx + x)));
                }
            });
        }
        return new TexPixels { W = w, H = h, P = px };
    }

    static void Colours(ReadOnlySpan<byte> c, Span<byte> o, bool four)
    {
        int a = c[0] | c[1] << 8, b = c[2] | c[3] << 8; Span<int> p = stackalloc int[16];
        void Rgb(int v, Span<int> q) { int r = v >> 11, g = v >> 5 & 63, bl = v & 31; q[0] = r << 3 | r >> 2; q[1] = g << 2 | g >> 4; q[2] = bl << 3 | bl >> 2; q[3] = 255; }
        Rgb(a, p); Rgb(b, p[4..]);
        for (int k = 0; k < 3; k++) { if (four || a > b) { p[8 + k] = (2 * p[k] + p[4 + k]) / 3; p[12 + k] = (p[k] + 2 * p[4 + k]) / 3; } else { p[8 + k] = (p[k] + p[4 + k]) / 2; p[12 + k] = 0; } }
        p[11] = 255; p[15] = four || a > b ? 255 : 0; uint ix = BitConverter.ToUInt32(c[4..]);
        for (int i = 0; i < 16; i++) { int s = (int)(ix >> 2 * i & 3) * 4; for (int k = 0; k < 4; k++) o[4 * i + k] = (byte)p[s + k]; }
    }

    static void One(ReadOnlySpan<byte> c, Span<byte> o, int ch)
    {
        int a = c[0], b = c[1]; Span<int> p = stackalloc int[8]; p[0] = a; p[1] = b;
        if (a > b) for (int i = 1; i < 7; i++) p[1 + i] = ((7 - i) * a + i * b) / 7; else { for (int i = 1; i < 5; i++) p[1 + i] = ((5 - i) * a + i * b) / 5; p[6] = 0; p[7] = 255; }
        ulong ix = BitConverter.ToUInt64(c) >> 16; for (int i = 0; i < 16; i++) o[4 * i + ch] = (byte)p[(int)(ix >> 3 * i & 7)];
    }

    // ------------------------------------------------------------------ BC7: eight ways to pack a block of 4 by 4
    // subsets, partition bits, rotation bits, index selection bits, colour bits, alpha bits, own p-bits, shared p-bits, index bits, second index bits
    static readonly byte[,] Modes = { { 3, 4, 0, 0, 4, 0, 1, 0, 3, 0 }, { 2, 6, 0, 0, 6, 0, 0, 1, 3, 0 }, { 3, 6, 0, 0, 5, 0, 0, 0, 2, 0 }, { 2, 6, 0, 0, 7, 0, 1, 0, 2, 0 },
                                      { 1, 0, 2, 1, 5, 6, 0, 0, 2, 3 }, { 1, 0, 2, 0, 7, 8, 0, 0, 2, 2 }, { 1, 0, 0, 0, 7, 7, 1, 0, 4, 0 }, { 2, 6, 0, 0, 5, 5, 1, 0, 2, 0 } };
    static readonly int[][] Mix = { Array.Empty<int>(), Array.Empty<int>(), new[] { 0, 21, 43, 64 }, new[] { 0, 9, 18, 27, 37, 46, 55, 64 }, new[] { 0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64 } };
    const string Two =
        "00110011001100110001000100010001011101110111011100010011001101110000000100010011001101110111111100010011011111110000000100110111" +
        "00000000000100110011011111111111000000010111111100000000000101110001011111111111000000001111111100001111111111110000000000001111" +
        "00001000111011110111000100000000000000001000111001110011000100000011000100000000000010001100111000000000100011000111001100110001" +
        "00110001000100000000100010001100011001100110011000110110011011000001011111101000000011111111000001110001100011100011100110011100" +
        "01010101010101010000111100001111010110100101101000110011110011000011110000111100010101011010101001101001011010010101101010100101" +
        "01110011110011100001001111001000001100100100110000111011110111000110100110010110001111001100001101100110100110010000011001100000" +
        "01001110010000000010011100100000000000100111001000000100111001000110110010010011001101101100100101100011100111000011100111000110" +
        "01101100110010010110001100111001011111101000000100011000111001110000111100110011001100111111000000100010111011100100010001110111";
    const string Three =
        "00110011022122220001001122112221000020012211221102220022001101110000000011221122001100110022002200220022111111110011001122112211" +
        "00000000111122220000111111112222000011112222222200120012001200120112011201120112012201220122012200110112112212220011200122002220" +
        "00010011011211220111001120012200000011221122112200220022002211110111011102220222000100012221222100000011012201220000110022102210" +
        "01220122001100000012001211222222011012211221011000000110122112210022110211020022011001102002222200110122012200110000200022112221" +
        "00000002112212220222002200120011001100120022022201200120012001200000111122220000012012012012012001202012120101200011220011220011" +
        "00111122220000110101010122222222000000002121212100221122002211220022001100220011022012210220122101012222222201010000212121212121" +
        "01010101010122220222011102220111000211120002111200002112211221120222011101110222000211121112000201100110011022220000000021122112" +
        "01100110222222220022001100110022002211221122002200000000000021120002000100020001022212220222122201012222222222220111201122012220";
    const string Anchor2 = "fffffffffffffffff282288f28228822ff6828ff28222ff66268ff22fffff22f";
    const string Anchor3A = "33ff83ff88666533338f336a588685ff8f356a8ff3f5ffff3f55585a5a8dfc33";
    const string Anchor3B = "f883ff38fffffff8f8f3f8f83f6affa8f3faa89a6f8f3668f3ffffffffff3ff8";
    static int Hex(char c) => c <= '9' ? c - '0' : c - 'a' + 10;

    static void Bc7(ReadOnlySpan<byte> c, Span<byte> o)
    {
        ulong lo = BitConverter.ToUInt64(c), hi = BitConverter.ToUInt64(c[8..]); int pos = 0;
        int Bits(int n) { if (n == 0) return 0; ulong v = pos >= 64 ? hi >> (pos - 64) : pos == 0 ? lo : lo >> pos | hi << (64 - pos); pos += n; return (int)(v & ((1ul << n) - 1)); }
        int mode = 0; while (mode < 8 && Bits(1) == 0) mode++; if (mode > 7) return;      // (a block that says nothing is clear black)
        int sets = Modes[mode, 0], part = Bits(Modes[mode, 1]), rot = Bits(Modes[mode, 2]), sel = Bits(Modes[mode, 3]), cb = Modes[mode, 4], ab = Modes[mode, 5], ib = Modes[mode, 8], ib2 = Modes[mode, 9];
        Span<int> e = stackalloc int[24];                                                  // ends: subset, which end, channel
        for (int k = 0; k < 3; k++) for (int i = 0; i < 2 * sets; i++) e[4 * i + k] = Bits(cb);
        for (int i = 0; i < 2 * sets; i++) e[4 * i + 3] = ab > 0 ? Bits(ab) : 255;
        int own = Modes[mode, 6], shared = Modes[mode, 7];
        if (own + shared > 0) { Span<int> pb = stackalloc int[6]; for (int i = 0; i < (own > 0 ? 2 * sets : sets); i++) pb[i] = Bits(1); for (int i = 0; i < 2 * sets; i++) { int q = own > 0 ? pb[i] : pb[i / 2]; for (int k = 0; k < (ab > 0 ? 4 : 3); k++) e[4 * i + k] = e[4 * i + k] << 1 | q; } cb++; if (ab > 0) ab++; }
        for (int i = 0; i < 2 * sets; i++) { for (int k = 0; k < 3; k++) { int v = e[4 * i + k] << (8 - cb); e[4 * i + k] = v | v >> cb; } if (ab > 0) { int v = e[4 * i + 3] << (8 - ab); e[4 * i + 3] = v | v >> ab; } }
        Span<int> set = stackalloc int[16], ix = stackalloc int[16], ix2 = stackalloc int[16];
        for (int i = 0; i < 16; i++) set[i] = sets == 1 ? 0 : (sets == 2 ? Two : Three)[16 * part + i] - '0';
        int a1 = sets == 2 ? Hex(Anchor2[part]) : sets == 3 ? Hex(Anchor3A[part]) : 0, a2 = sets == 3 ? Hex(Anchor3B[part]) : 0;
        for (int i = 0; i < 16; i++) ix[i] = Bits(i == 0 || sets > 1 && i == a1 || sets > 2 && i == a2 ? ib - 1 : ib);
        if (ib2 > 0) for (int i = 0; i < 16; i++) ix2[i] = Bits(i == 0 ? ib2 - 1 : ib2);
        for (int i = 0; i < 16; i++)
        {
            int s = 8 * set[i], wc = Mix[ib][ix[i]], wa = wc; if (ib2 > 0) { wa = Mix[ib2][ix2[i]]; if (sel == 1) (wc, wa) = (wa, wc); }
            for (int k = 0; k < 4; k++) { int w = k < 3 ? wc : wa; o[4 * i + k] = (byte)(((64 - w) * e[s + k] + w * e[s + 4 + k] + 32) >> 6); }
            if (rot > 0) (o[4 * i + 3], o[4 * i + rot - 1]) = (o[4 * i + rot - 1], o[4 * i + 3]);
        }
    }

    /// <summary>Half the width and height, each pixel the mean of the ones it covers.</summary>
    public TexPixels Half()
    {
        int w = Math.Max(1, W / 2), h = Math.Max(1, H / 2); var r = new TexPixels { W = w, H = h, P = new byte[4 * w * h] };
        Parallel.For(0, h, y =>
        {
            int y0 = Math.Min(2 * y, H - 1), y1 = Math.Min(2 * y + 1, H - 1);
            for (int x = 0; x < w; x++) { int x0 = Math.Min(2 * x, W - 1), x1 = Math.Min(2 * x + 1, W - 1); for (int k = 0; k < 4; k++) r.P[4 * (y * w + x) + k] = (byte)((P[4 * (y0 * W + x0) + k] + P[4 * (y0 * W + x1) + k] + P[4 * (y1 * W + x0) + k] + P[4 * (y1 * W + x1) + k] + 2) / 4); }
        });
        return r;
    }

    /// <summary>A plain 32-bit .tex with its smaller copies; header: another texture's, for the bits that say what it's for.</summary>
    public byte[] Write(byte[]? header = null, CancellationToken ct = default)
    {
        int mips = 1; while (Math.Max(W, H) >> mips > 0 && mips < 13) mips++; long size = TexShrink.HeaderSize; for (int i = 0; i < mips; i++) size += 4L * Math.Max(1, W >> i) * Math.Max(1, H >> i);
        var b = new byte[size]; var s = b.AsSpan(); BitConverter.TryWriteBytes(s, header is { Length: >= 80 } ? BitConverter.ToUInt32(header) : 0x800000u); BitConverter.TryWriteBytes(s[4..], 0x1450u);
        BitConverter.TryWriteBytes(s[8..], (ushort)W); BitConverter.TryWriteBytes(s[10..], (ushort)H); BitConverter.TryWriteBytes(s[12..], (ushort)1); b[14] = (byte)mips; b[15] = 1;
        for (int i = 0; i < 3; i++) BitConverter.TryWriteBytes(s[(16 + 4 * i)..], (uint)Math.Min(i, mips - 1));
        int at = TexShrink.HeaderSize; var t = this;
        for (int i = 0; i < mips; i++)
        {
            ct.ThrowIfCancellationRequested(); if (i > 0) t = t.Half(); BitConverter.TryWriteBytes(s[(28 + 4 * i)..], (uint)at);
            for (int p = 0; p < t.P.Length; p += 4) { b[at + p] = t.P[p + 2]; b[at + p + 1] = t.P[p + 1]; b[at + p + 2] = t.P[p]; b[at + p + 3] = t.P[p + 3]; }
            at += t.P.Length;
        }
        return b;
    }
}
