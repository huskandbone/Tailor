// Tailor - the piece as a surface under the brush on your character (0.2.77). It used to find the nearest point of the piece
// within 14 pixels and draw a dot on every point in reach: on a strap, or cloth with big triangles, that jumped from point to
// point and showed a few scattered dots. Now the mouse is cast onto the cloth itself, anywhere on a triangle, and the brush
// shows as one smooth round patch lying on it.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace Tailor.Core;

public sealed class BrushSurface
{
    public Vector3[] P = Array.Empty<Vector3>();
    public int[] Part = Array.Empty<int>(), V = Array.Empty<int>();       // the part, and the point's own number in it
    public (int a, int b, int c)[] Tris = Array.Empty<(int, int, int)>();
    public string[] Bones = Array.Empty<string>();
    int[] _from = { 0 }; int[] _bone = Array.Empty<int>(); float[] _w = Array.Empty<float>();

    /// <summary>Where each point is now in the world, on the screen, and how far from the camera (0: not to be seen).</summary>
    public Vector3[] World = Array.Empty<Vector3>(); public Vector2[] Screen = Array.Empty<Vector2>(); public float[] Depth = Array.Empty<float>();

    public static BrushSurface Read(MdlFile m)
    {
        var P = new List<Vector3>(); var pt = new List<int>(); var vi = new List<int>(); var tr = new List<(int, int, int)>();
        var from = new List<int> { 0 }; var bo = new List<int>(); var we = new List<float>(); var id = new Dictionary<string, int>();
        int part = -1;
        foreach (int mi in m.LodMeshes(0))
        {
            part++;
            var me = m.Meshes[mi]; var pe = m.Element(mi, VUsage.Position);
            if (pe == null || me.VertexCount == 0) continue;
            var table = me.BoneTableIndex < m.BoneTables.Count ? m.BoneTables[me.BoneTableIndex] : null; int off = P.Count, n = me.VertexCount;
            for (int v = 0; v < n; v++)
            {
                var p4 = m.ReadVec(mi, pe, v); P.Add(new Vector3(p4.X, p4.Y, p4.Z)); pt.Add(part); vi.Add(v);
                if (table != null)
                    foreach (var (sl, w) in m.ReadWeights(mi, v))
                    {
                        if (w == 0 || sl >= table.Count || table[sl] >= m.BoneNames.Count) continue;
                        string bn = m.BoneNames[table[sl]]; if (!id.TryGetValue(bn, out int b)) id[bn] = b = id.Count;
                        bo.Add(b); we.Add(w / 255f);
                    }
                from.Add(bo.Count);
            }
            var idx = m.ReadIndices(mi);
            for (int i = 0; i + 2 < idx.Length; i += 3)
                if (idx[i] < n && idx[i + 1] < n && idx[i + 2] < n && idx[i] != idx[i + 1] && idx[i + 1] != idx[i + 2] && idx[i] != idx[i + 2]) tr.Add((off + idx[i], off + idx[i + 1], off + idx[i + 2]));
        }
        return new BrushSurface { P = P.ToArray(), Part = pt.ToArray(), V = vi.ToArray(), Tris = tr.ToArray(), Bones = id.OrderBy(x => x.Value).Select(x => x.Key).ToArray(),
                                  _from = from.ToArray(), _bone = bo.ToArray(), _w = we.ToArray(),
                                  World = new Vector3[P.Count], Screen = new Vector2[P.Count], Depth = new float[P.Count] };
    }

    /// <summary>Bends the piece to these bones (one matrix per name in Bones; null: that bone isn't there) and finds it on the screen.</summary>
    public void Pose(Matrix4x4?[] bones, Matrix4x4 viewProj, Vector2 at, Vector2 size, Func<int, Vector3>? where = null)
    {
        var bm = new Matrix4x4[bones.Length]; var ok = new bool[bones.Length];
        for (int i = 0; i < bones.Length; i++) if (bones[i] is { } m) { bm[i] = m; ok[i] = true; }
        Many(P.Length, (lo, hi) =>
        {
            for (int i = lo; i < hi; i++)
            {
                Vector3 acc = Vector3.Zero, p = where == null ? P[i] : where(i); float tot = 0; Depth[i] = 0;
                for (int k = _from[i]; k < _from[i + 1]; k++) { int b = _bone[k]; if (!ok[b]) continue; acc += Vector3.Transform(p, bm[b]) * _w[k]; tot += _w[k]; }
                if (tot <= 1e-6f) continue;
                World[i] = acc / tot;
                var c = Vector4.Transform(new Vector4(World[i], 1f), viewProj); if (c.W <= 0.01f) continue;
                Screen[i] = new Vector2(at.X + (c.X / c.W * 0.5f + 0.5f) * size.X, at.Y + (0.5f - c.Y / c.W * 0.5f) * size.Y); Depth[i] = c.W;
            }
        });
    }

    /// <summary>0.3.1: the bone these points mostly hang from.</summary>
    public string Anchor(IEnumerable<int> points)
    {
        var sum = new Dictionary<string, float>(); foreach (int i in points) for (int k = _from[i]; k < _from[i + 1]; k++) sum[Bones[_bone[k]]] = sum.GetValueOrDefault(Bones[_bone[k]]) + _w[k];
        return sum.Count == 0 ? "j_kao" : GizmoMath.Anchor(sum);
    }

    static void Many(int n, Action<int, int> work)
    {
        const int step = 4096; if (n <= step) { work(0, n); return; }
        Parallel.For(0, (n + step - 1) / step, new ParallelOptions { MaxDegreeOfParallelism = 3 }, i => work(i * step, Math.Min(n, (i + 1) * step)));
    }

    /// <summary>A spot on the piece: its triangle and where on it, its place in the piece's own space and in the world, and which way it
    /// faces there (toward the camera).</summary>
    public readonly record struct Spot(int Tri, Vector3 Bar, Vector3 Own, Vector3 World, Vector3 N, int Part, int Point);

    /// <summary>The cloth under this place on the screen, nearest the camera; with none right under it, the edge within slack pixels.</summary>
    public Spot? Pick(Vector2 mouse, Func<int, bool>? skip = null, float slack = 6f)
    {
        var gate = new object(); float best = float.MaxValue, bestEdge = slack * slack; int tri = -1, edgeTri = -1; Vector3 bar = default, edgeBar = default;
        Many(Tris.Length, (lo, hi) =>
        {
            float b1 = float.MaxValue, e1 = slack * slack; int t1 = -1, et1 = -1; Vector3 r1 = default, er1 = default;
            for (int t = lo; t < hi; t++)
            {
                var (a, b, c) = Tris[t]; if (Depth[a] <= 0 || Depth[b] <= 0 || Depth[c] <= 0) continue;
                Vector2 A = Screen[a], B = Screen[b], C = Screen[c];
                if (MathF.Min(A.X, MathF.Min(B.X, C.X)) > mouse.X + slack || MathF.Max(A.X, MathF.Max(B.X, C.X)) < mouse.X - slack
                    || MathF.Min(A.Y, MathF.Min(B.Y, C.Y)) > mouse.Y + slack || MathF.Max(A.Y, MathF.Max(B.Y, C.Y)) < mouse.Y - slack) continue;
                if (skip != null && skip(Part[a])) continue;
                float d = (B.X - A.X) * (C.Y - A.Y) - (C.X - A.X) * (B.Y - A.Y);
                if (MathF.Abs(d) > 1e-6f)
                {
                    float v = ((mouse.X - A.X) * (C.Y - A.Y) - (C.X - A.X) * (mouse.Y - A.Y)) / d, w = ((B.X - A.X) * (mouse.Y - A.Y) - (mouse.X - A.X) * (B.Y - A.Y)) / d, u = 1 - v - w;
                    if (u >= 0 && v >= 0 && w >= 0)
                    {
                        // evenly on the screen isn't evenly on the cloth: nearer corners count for more
                        var q = new Vector3(u / Depth[a], v / Depth[b], w / Depth[c]); float z = 1 / (q.X + q.Y + q.Z);
                        if (z < b1) { b1 = z; t1 = t; r1 = q * z; }
                        continue;
                    }
                }
                if (t1 >= 0) continue;
                Edge(A, B, 0); Edge(B, C, 1); Edge(C, A, 2);
                void Edge(Vector2 p, Vector2 q, int k)
                {
                    var pq = q - p; float l = pq.LengthSquared(), s = l < 1e-9f ? 0 : Math.Clamp(Vector2.Dot(mouse - p, pq) / l, 0, 1), m = (p + pq * s - mouse).LengthSquared();
                    if (m < e1) { e1 = m; et1 = t; er1 = k == 0 ? new Vector3(1 - s, s, 0) : k == 1 ? new Vector3(0, 1 - s, s) : new Vector3(s, 0, 1 - s); }
                }
            }
            lock (gate)
            {
                if (t1 >= 0 && b1 < best) { best = b1; tri = t1; bar = r1; }
                if (et1 >= 0 && e1 < bestEdge) { bestEdge = e1; edgeTri = et1; edgeBar = er1; }
            }
        });
        if (tri < 0) { tri = edgeTri; bar = edgeBar; }
        if (tri < 0) return null;
        var (x, y, zz) = Tris[tri]; var n = Vector3.Cross(World[y] - World[x], World[zz] - World[x]);
        n = n.LengthSquared() > 1e-20f ? Vector3.Normalize(n) : Vector3.UnitY;
        var area = (Screen[y].X - Screen[x].X) * (Screen[zz].Y - Screen[x].Y) - (Screen[zz].X - Screen[x].X) * (Screen[y].Y - Screen[x].Y);
        if (area > 0) n = -n;               // on a screen with y down, what faces you goes round the other way
        return new Spot(tri, bar, P[x] * bar.X + P[y] * bar.Y + P[zz] * bar.Z, World[x] * bar.X + World[y] * bar.Y + World[zz] * bar.Z, n, Part[x], bar.X >= bar.Y && bar.X >= bar.Z ? x : bar.Y >= bar.Z ? y : zz);
    }

    /// <summary>How the piece is bent at a spot (its own space to the world).</summary>
    public Matrix4x4 BentAt(in Spot s, Matrix4x4?[] bones)
    {
        var sum = new Matrix4x4(); float tot = 0; var (a, b, c) = Tris[s.Tri];
        foreach (var (v, u) in new[] { (a, s.Bar.X), (b, s.Bar.Y), (c, s.Bar.Z) })
            for (int k = _from[v]; k < _from[v + 1]; k++) if (bones[_bone[k]] is { } m) { sum += m * (_w[k] * u); tot += _w[k] * u; }
        return tot > 1e-6f ? sum * (1 / tot) : Matrix4x4.Identity;
    }

    public const int Spokes = 48, Rings = 9;
    /// <summary>The brush's round patch lying on the cloth: Rings + 1 circles of Spokes points round the spot (the first is the spot
    /// itself), out to <paramref name="r"/>; on: whether there's cloth there.</summary>
    public (Vector3 at, bool on)[,] Patch(in Spot s, float r, Func<int, bool>? skip = null)
    {
        var res = new (Vector3, bool)[Rings + 1, Spokes]; var c = s.World;
        // the cloth round the spot, and the way it faces on the whole (one small triangle's own way would make the patch shake)
        var near = new List<int>(); Vector3 n = s.N * 1e-9f;
        for (int t = 0; t < Tris.Length; t++)
        {
            var (a, b, e) = Tris[t]; if (Depth[a] <= 0 || Depth[b] <= 0 || Depth[e] <= 0) continue;
            var A = World[a]; var B = World[b]; var C = World[e];
            var lo = Vector3.Min(A, Vector3.Min(B, C)); var hi = Vector3.Max(A, Vector3.Max(B, C));
            if ((Vector3.Clamp(c, lo, hi) - c).LengthSquared() > r * r * 1.21f || (skip != null && skip(Part[a]))) continue;
            near.Add(t);
            var w = Vector3.Cross(B - A, C - A); float f = 1 - ((A + B + C) / 3 - c).Length() / r; if (f <= 0) continue;
            if (Vector3.Dot(w, s.N) < 0) w = -w;
            if (Vector3.Dot(w, s.N) > 0.3f * w.Length()) n += w * f;
        }
        n = Vector3.Normalize(n);
        var u = Vector3.Normalize(Vector3.Cross(MathF.Abs(n.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX, n)); var v = Vector3.Cross(n, u);
        // laid flat and sorted into small squares, so each point of the patch only looks at a few triangles
        const int G = 14; float cell = 2.2f * r / G; var grid = new List<(Vector3 a, Vector3 b, Vector3 c)>[G * G];
        Vector3 Flat(Vector3 p) { var d = p - c; return new Vector3(Vector3.Dot(d, u), Vector3.Dot(d, v), Vector3.Dot(d, n)); }
        int Ix(float x) => Math.Clamp((int)((x + 1.1f * r) / cell), 0, G - 1);
        foreach (int t in near)
        {
            var (a, b, e) = Tris[t]; var T = (a: Flat(World[a]), b: Flat(World[b]), c: Flat(World[e]));
            int x0 = Ix(MathF.Min(T.a.X, MathF.Min(T.b.X, T.c.X))), x1 = Ix(MathF.Max(T.a.X, MathF.Max(T.b.X, T.c.X))), y0 = Ix(MathF.Min(T.a.Y, MathF.Min(T.b.Y, T.c.Y))), y1 = Ix(MathF.Max(T.a.Y, MathF.Max(T.b.Y, T.c.Y)));
            for (int x = x0; x <= x1; x++) for (int y = y0; y <= y1; y++) (grid[y * G + x] ??= new()).Add(T);
        }
        // how high the cloth is over a flat spot: the layer nearest to the height it had a step further in
        float? High(float x, float y, float prev)
        {
            if (grid[Ix(y) * G + Ix(x)] is not { } l) return null;
            float? best = null;
            foreach (var (a, b, e) in l)
            {
                float d = (b.X - a.X) * (e.Y - a.Y) - (e.X - a.X) * (b.Y - a.Y); if (MathF.Abs(d) < 1e-14f) continue;
                float p = ((x - a.X) * (e.Y - a.Y) - (e.X - a.X) * (y - a.Y)) / d, q = ((b.X - a.X) * (y - a.Y) - (x - a.X) * (b.Y - a.Y)) / d;
                if (p < -1e-4f || q < -1e-4f || p + q > 1.0001f) continue;
                float h = a.Z + (b.Z - a.Z) * p + (e.Z - a.Z) * q;
                if (best == null || MathF.Abs(h - prev) < MathF.Abs(best.Value - prev)) best = h;
            }
            return best != null && MathF.Abs(best.Value - prev) < r * 0.45f ? best : null;
        }
        var hs = new float[Rings + 1, Spokes]; var on = new bool[Rings + 1, Spokes];
        for (int k = 0; k < Spokes; k++)
        {
            float ang = k * MathF.Tau / Spokes, cx = MathF.Cos(ang), sy = MathF.Sin(ang), prev = 0; on[0, k] = true;
            for (int i = 1; i <= Rings; i++)
            {
                float d = r * i / Rings;
                if (High(cx * d, sy * d, prev) is { } h) { hs[i, k] = prev = h; on[i, k] = true; } else hs[i, k] = prev;
            }
        }
        // the small bumps of the cloth (a stitch, a chain) evened out: the patch lies over them
        for (int pass = 0; pass < 2; pass++)
        {
            var was = (float[,])hs.Clone();
            for (int i = 1; i <= Rings; i++) for (int k = 0; k < Spokes; k++)
            {
                float sum = was[i, k] * 2 + was[i, (k + 1) % Spokes] + was[i, (k + Spokes - 1) % Spokes] + (i == 1 ? 0 : was[i - 1, k]) + (i < Rings ? was[i + 1, k] : was[i, k]);
                hs[i, k] = sum / 6;
            }
        }
        float over = MathF.Min(0.002f, r * 0.03f);
        for (int i = 0; i <= Rings; i++) for (int k = 0; k < Spokes; k++)
        {
            float ang = k * MathF.Tau / Spokes, d = r * i / Rings; res[i, k] = (c + u * (MathF.Cos(ang) * d) + v * (MathF.Sin(ang) * d) + n * (hs[i, k] + over), on[i, k]);
        }
        return res;
    }
}
