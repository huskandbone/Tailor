// Tailor 0.3.0 - one side of the head as a map: every spot is an angle round the head (across, up) and how far out the hair is
// there. The ear cover and the mashup seams measure on it: what's open, what's covered, and by which layer.
using System;
using System.Collections.Generic;
using System.Numerics;

namespace Tailor.Core;

public sealed class HeadGrid
{
    /// <summary>One cell (radians), about 1.3 mm on a head.</summary>
    public const float Cell = MathF.PI / 180f;
    public readonly Vector3 Mid, Out, Across, Up;
    public readonly int Half, Side;
    /// <summary>The nearest and the furthest hair out, per cell (metres from the middle; NaN: none).</summary>
    public readonly float[] Near, Far;

    /// <summary>mid: the middle of the head at the height looked at; side: +1 your left, -1 your right; half: cells each way.</summary>
    public HeadGrid(Vector3 mid, Vector3 outward, int half = 75)
    {
        Mid = mid; Out = Vector3.Normalize(outward); Half = half; Side = 2 * half + 1;
        Up = Vector3.Normalize(Vector3.UnitY - Out * Vector3.Dot(Vector3.UnitY, Out)); Across = Vector3.Cross(Up, Out);
        Near = new float[Side * Side]; Far = new float[Side * Side]; Array.Fill(Near, float.NaN); Array.Fill(Far, float.NaN);
    }

    public int At(int x, int y) => (y + Half) * Side + x + Half;
    public bool In(int x, int y) => x >= -Half && x <= Half && y >= -Half && y <= Half;
    public bool Open(int x, int y) => !In(x, y) || float.IsNaN(Near[At(x, y)]);

    /// <summary>A point's place on the map: cells across and up, and how far out.</summary>
    public (float x, float y, float r) To(Vector3 p)
    {
        var d = p - Mid; float r = d.Length(); if (!(r > 1e-6f)) return (0, 0, 0);
        return (MathF.Atan2(Vector3.Dot(d, Across), Vector3.Dot(d, Out)) / Cell, MathF.Asin(Math.Clamp(Vector3.Dot(d, Up) / r, -1f, 1f)) / Cell, r);
    }
    public Vector3 From(float x, float y, float r)
    {
        var (dir, _, _) = Frame(x, y); return Mid + dir * r;
    }
    /// <summary>The way out of the head there, and which way across and up run.</summary>
    public (Vector3 dir, Vector3 across, Vector3 up) Frame(float x, float y)
    {
        float a = x * Cell, b = y * Cell; float ca = MathF.Cos(a), sa = MathF.Sin(a), cb = MathF.Cos(b), sb = MathF.Sin(b);
        return ((Out * ca + Across * sa) * cb + Up * sb, Across * ca - Out * sa, -(Out * ca + Across * sa) * sb + Up * cb);
    }

    /// <summary>The cells a triangle covers, with how far out it is there. Nothing for one that runs round the back of the map.</summary>
    public void Cover(Vector3 p0, Vector3 p1, Vector3 p2, Action<int, int, float> at)
    {
        var (ax, ay, ar) = To(p0); var (bx, by, br) = To(p1); var (cx, cy, cr) = To(p2);
        float lx = MathF.Min(ax, MathF.Min(bx, cx)), hx = MathF.Max(ax, MathF.Max(bx, cx)), ly = MathF.Min(ay, MathF.Min(by, cy)), hy = MathF.Max(ay, MathF.Max(by, cy));
        if (!(hx - lx < 120f) || hx < -Half || lx > Half || hy < -Half || ly > Half || !(ar > 0f && br > 0f && cr > 0f)) return;
        float det = (by - cy) * (ax - cx) + (cx - bx) * (ay - cy);
        if (MathF.Abs(det) < 1e-6f) return;                             // edge on from the middle of the head: it hides nothing
        int x0 = Math.Max(-Half, (int)MathF.Ceiling(lx)), x1 = Math.Min(Half, (int)MathF.Floor(hx)), y0 = Math.Max(-Half, (int)MathF.Ceiling(ly)), y1 = Math.Min(Half, (int)MathF.Floor(hy));
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                float u = ((by - cy) * (x - cx) + (cx - bx) * (y - cy)) / det, v = ((cy - ay) * (x - cx) + (ax - cx) * (y - cy)) / det, w = 1f - u - v;
                if (u < -1e-4f || v < -1e-4f || w < -1e-4f) continue;
                at(x, y, u * ar + v * br + w * cr);
            }
    }

    public void Put(Vector3 p0, Vector3 p1, Vector3 p2, float from, float to) => Cover(p0, p1, p2, (x, y, r) =>
    {
        if (r < from || r > to) return; int i = At(x, y);
        if (!(Near[i] <= r)) Near[i] = r; if (!(Far[i] >= r)) Far[i] = r;
    });

    /// <summary>A map read between its cells; outside: the nearest cell's.</summary>
    public float Read(float[] map, float x, float y)
    {
        x = Math.Clamp(x, -Half, Half - 0.001f); y = Math.Clamp(y, -Half, Half - 0.001f);
        int i = (int)MathF.Floor(x), j = (int)MathF.Floor(y); float u = x - i, v = y - j;
        return (map[At(i, j)] * (1 - u) + map[At(i + 1, j)] * u) * (1 - v) + (map[At(i, j + 1)] * (1 - u) + map[At(i + 1, j + 1)] * u) * v;
    }

    /// <summary>A map with its unknown cells (NaN) drawn smoothly between the known ones, like a skin over a frame.</summary>
    public float[] Skin(float[] map, int rounds, System.Threading.CancellationToken ct = default)
    {
        var f = (float[])map.Clone(); var free = new List<int>(); double sum = 0; int n = 0;
        for (int i = 0; i < f.Length; i++) if (float.IsNaN(f[i])) free.Add(i); else { sum += f[i]; n++; }
        if (n == 0 || free.Count == 0) return f;
        // a start from the nearest known cells, ring by ring, then evened out
        var known = new Queue<int>(); var seen = new bool[f.Length];
        for (int i = 0; i < f.Length; i++) if (!float.IsNaN(f[i])) { known.Enqueue(i); seen[i] = true; }
        while (known.Count > 0)
        {
            int i = known.Dequeue(); int x = i % Side, y = i / Side;
            foreach (var (dx, dy) in Four) { int a = x + dx, b = y + dy; if (a < 0 || b < 0 || a >= Side || b >= Side) continue; int j = b * Side + a; if (seen[j]) continue; seen[j] = true; f[j] = f[i]; known.Enqueue(j); }
        }
        for (int k = 0; k < rounds; k++)
        {
            ct.ThrowIfCancellationRequested();
            foreach (int i in free)
            {
                int x = i % Side, y = i / Side; float s = 0; int c = 0;
                foreach (var (dx, dy) in Four) { int a = x + dx, b = y + dy; if (a < 0 || b < 0 || a >= Side || b >= Side) continue; s += f[b * Side + a]; c++; }
                f[i] += (s / c - f[i]) * 1.6f;
            }
        }
        return f;
    }
    public static readonly (int, int)[] Four = { (1, 0), (-1, 0), (0, 1), (0, -1) };
}
