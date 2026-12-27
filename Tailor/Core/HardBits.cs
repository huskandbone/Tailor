using System;
using System.Collections.Generic;
using System.Numerics;

namespace Tailor.Core;

/// <summary>0.2.77: the small solid bits on a piece (bullets, studs, buttons, buckles, bows). A refit or Fix clipping moves every
/// point on its own, which bends them where the body changes quickly; these move and turn whole instead.</summary>
public static class HardBits
{
    /// <summary>A bit is at most this big (corner to corner); under Tiny anything counts; a thin closed one up to Closed.</summary>
    public const float Most = 0.06f, Tiny = 0.012f, Closed = 0.045f;
    const float Thick = 0.12f, Round = 0.45f, Weld = 0.0001f;

    /// <summary>The solid bits among these points: each one's point numbers. Cloth that hangs together with more than a small bit
    /// (points at the same place count as joined) isn't one, nor is a small flat patch.</summary>
    /// <param name="flat">Thin ones too (jewellery: there is no cloth among it).</param>
    public static List<int[]> Find(IReadOnlyList<Vector3> P, IReadOnlyList<(int a, int b, int c)> tris, bool flat = false)
    {
        int n = P.Count; var up = new int[n]; for (int i = 0; i < n; i++) up[i] = i;
        int Root(int i) { while (up[i] != i) i = up[i] = up[up[i]]; return i; }
        var used = new bool[n]; foreach (var (a, b, c) in tris) used[a] = used[b] = used[c] = true;
        var same = new int[n]; var at = new Dictionary<(int, int, int), int>();
        for (int i = 0; i < n; i++)
        {
            same[i] = i; if (!used[i]) continue;
            var k = ((int)MathF.Round(P[i].X / Weld), (int)MathF.Round(P[i].Y / Weld), (int)MathF.Round(P[i].Z / Weld));
            if (at.TryGetValue(k, out int j)) { same[i] = j; up[Root(i)] = Root(j); } else at[k] = i;
        }
        foreach (var (a, b, c) in tris) { up[Root(a)] = Root(b); up[Root(b)] = Root(c); }
        var bits = new Dictionary<int, List<int>>();
        for (int i = 0; i < n; i++) if (used[i]) { int r = Root(i); if (!bits.TryGetValue(r, out var l)) bits[r] = l = new(); l.Add(i); }
        var small = new HashSet<int>();
        foreach (var (r, l) in bits) if (l.Count >= 4 && Size(P, l) <= Most) small.Add(r);
        // how many of each small bit's edges have one side only (a sheet has a rim, a solid hasn't)
        var edges = new Dictionary<(int, int), int>(); var of = new Dictionary<(int, int), int>();
        foreach (var (a, b, c) in tris)
        {
            int r = Root(a); if (!small.Contains(r)) continue;
            foreach (var (x, y) in new[] { (same[a], same[b]), (same[b], same[c]), (same[c], same[a]) })
            { var e = x < y ? (x, y) : (y, x); edges[e] = edges.TryGetValue(e, out int had) ? had + 1 : 1; of[e] = r; }
        }
        var all = new Dictionary<int, (int edges, int rim)>();
        foreach (var (e, times) in edges) { var (c, rim) = all.TryGetValue(of[e], out var had) ? had : (0, 0); all[of[e]] = (c + 1, rim + (times == 1 ? 1 : 0)); }
        var res = new List<int[]>();
        foreach (int r in small)
        {
            var l = bits[r]; float size = Size(P, l); var (count, rim) = all.TryGetValue(r, out var had) ? had : (0, 0);
            var (thick, round) = Thickness(P, l);
            if (flat || size <= Tiny || thick >= Thick || round >= Round || (size <= Closed && count > 0 && rim < 0.05f * count)) res.Add(l.ToArray());
        }
        return res;
    }

    /// <summary>A bit this near to cloth sits on it.</summary>
    const float On = 0.012f;

    /// <summary>Puts each bit where it belongs in its own shape: where the cloth right under it went (a stud stays on its strap), or
    /// its own points where there's none. was: where the points were; now: where they are (changed here). may: false for a point
    /// that has to stay (its bit is left alone).</summary>
    public static void Settle(IReadOnlyList<int[]> bits, IReadOnlyList<Vector3> was, IList<Vector3> now, IReadOnlyList<(int a, int b, int c)> tris, Func<int, bool>? may = null)
    {
        if (bits.Count == 0) return;
        var solid = new bool[was.Count]; foreach (var b in bits) foreach (int i in b) solid[i] = true;
        var none = new Dictionary<string, float>(); var cloth = new BodySurface(); cloth.P.AddRange(was); for (int i = 0; i < was.Count; i++) cloth.W.Add(none);
        foreach (var t in tris) if (!solid[t.a]) cloth.Tris.Add(t);
        if (cloth.Tris.Count > 0)
        {
            cloth.Build(); var to = new Vector3[was.Count];
            System.Threading.Tasks.Parallel.ForEach(bits, b =>
            {
                foreach (int i in b)
                {
                    var (d, tri, bar) = cloth.NearestTri(was[i], On); to[i] = now[i]; if (tri < 0 || d >= On) continue;
                    var (x, y, z) = cloth.Tris[tri];
                    to[i] = was[i] + (now[x] - was[x]) * bar.X + (now[y] - was[y]) * bar.Y + (now[z] - was[z]) * bar.Z;
                }
            });
            foreach (var b in bits) if (may == null || !Array.Exists(b, i => !may(i))) foreach (int i in b) now[i] = to[i];
        }
        foreach (var b in bits)
        {
            if (may != null && Array.Exists(b, i => !may(i))) continue;
            var w = new Vector3[b.Length]; var to = new Vector3[b.Length]; for (int i = 0; i < b.Length; i++) { w[i] = was[b[i]]; to[i] = now[b[i]]; }
            to = Whole(w, to); for (int i = 0; i < b.Length; i++) now[b[i]] = to[i];
        }
    }

    /// <summary>These points in the shape they had, moved and turned as one to lie as near as they can to where they're wanted.</summary>
    public static Vector3[] Whole(IReadOnlyList<Vector3> was, IReadOnlyList<Vector3> to)
    {
        var t = Fit(was, to); var res = new Vector3[was.Count]; for (int i = 0; i < res.Length; i++) res[i] = t.At(was[i]);
        return res;
    }

    /// <summary>A whole move: turned round From, which ends up at To.</summary>
    public readonly record struct Rigid(Vector3 From, Quaternion Turn, Vector3 To)
    {
        public Vector3 At(Vector3 p) => To + Vector3.Transform(p - From, Turn);
    }

    /// <summary>The whole move that takes these points nearest to where they're wanted.</summary>
    public static Rigid Fit(IReadOnlyList<Vector3> was, IReadOnlyList<Vector3> to)
    {
        int n = was.Count; Vector3 c0 = Vector3.Zero, c1 = Vector3.Zero; for (int i = 0; i < n; i++) { c0 += was[i]; c1 += to[i]; } c0 /= n; c1 /= n;
        // the turn that fits best (Müller's way: no flips, and a flat bit is fine; a thin bar takes many steps to settle round its own length)
        Vector3 ax = default, ay = default, az = default;
        for (int i = 0; i < n; i++) { var p = was[i] - c0; var q = to[i] - c1; ax += q * p.X; ay += q * p.Y; az += q * p.Z; }
        var rot = Quaternion.Identity;
        for (int it = 0; it < 1000; it++)
        {
            var ex = Vector3.Transform(Vector3.UnitX, rot); var ey = Vector3.Transform(Vector3.UnitY, rot); var ez = Vector3.Transform(Vector3.UnitZ, rot);
            var w = (Vector3.Cross(ex, ax) + Vector3.Cross(ey, ay) + Vector3.Cross(ez, az)) / (MathF.Abs(Vector3.Dot(ex, ax) + Vector3.Dot(ey, ay) + Vector3.Dot(ez, az)) + 1e-12f);
            float turn = w.Length(); if (turn < 1e-6f) break;
            rot = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(w / turn, turn) * rot);
        }
        return new(c0, rot, c1);
    }

    /// <summary>Bits that touch (the balls and bar of one piercing) as one.</summary>
    public static List<int[]> Together(List<int[]> bits, IReadOnlyList<Vector3> P, float near)
    {
        var res = new List<List<int>>(); foreach (var b in bits) res.Add(new List<int>(b));
        for (int i = 0; i < res.Count; i++)
            for (int j = i + 1; j < res.Count; j++)
            {
                if (!Touch(res[i], res[j], P, near)) continue;
                res[i].AddRange(res[j]); res.RemoveAt(j); j = i;        // the bigger one may touch others now
            }
        return res.ConvertAll(l => l.ToArray());
    }

    static bool Touch(List<int> a, List<int> b, IReadOnlyList<Vector3> P, float near)
    {
        Vector3 lo = P[a[0]], hi = lo, lo2 = P[b[0]], hi2 = lo2;
        foreach (int i in a) { lo = Vector3.Min(lo, P[i]); hi = Vector3.Max(hi, P[i]); }
        foreach (int i in b) { lo2 = Vector3.Min(lo2, P[i]); hi2 = Vector3.Max(hi2, P[i]); }
        lo -= new Vector3(near); hi += new Vector3(near);
        if (lo2.X > hi.X || hi2.X < lo.X || lo2.Y > hi.Y || hi2.Y < lo.Y || lo2.Z > hi.Z || hi2.Z < lo.Z) return false;
        foreach (int i in a) foreach (int j in b) if ((P[i] - P[j]).LengthSquared() < near * near) return true;
        return false;
    }

    static float Size(IReadOnlyList<Vector3> P, List<int> l)
    {
        var lo = P[l[0]]; var hi = lo; foreach (int i in l) { lo = Vector3.Min(lo, P[i]); hi = Vector3.Max(hi, P[i]); }
        return (hi - lo).Length();
    }

    /// <summary>How thick against how long (0 a flat sheet, 1 a ball), and against how wide (a rod is as thick as it's wide, a strap isn't).</summary>
    static (float thick, float round) Thickness(IReadOnlyList<Vector3> P, List<int> l)
    {
        var m = Vector3.Zero; foreach (int i in l) m += P[i]; m /= l.Count;
        double xx = 0, yy = 0, zz = 0, xy = 0, xz = 0, yz = 0;
        foreach (int i in l) { var d = P[i] - m; xx += d.X * d.X; yy += d.Y * d.Y; zz += d.Z * d.Z; xy += d.X * d.Y; xz += d.X * d.Z; yz += d.Y * d.Z; }
        // the spreads along its own three directions (the eigenvalues of a symmetric 3 x 3)
        double q = (xx + yy + zz) / 3, off = xy * xy + xz * xz + yz * yz, p = Math.Sqrt(((xx - q) * (xx - q) + (yy - q) * (yy - q) + (zz - q) * (zz - q) + 2 * off) / 6);
        if (p < 1e-15) return (1f, 1f);
        double a = (xx - q) / p, b = (yy - q) / p, c = (zz - q) / p, d1 = xy / p, e = xz / p, f = yz / p;
        double phi = Math.Acos(Math.Clamp((a * (b * c - f * f) - d1 * (d1 * c - f * e) + e * (d1 * f - b * e)) / 2, -1, 1)) / 3;
        double most = q + 2 * p * Math.Cos(phi), least = q + 2 * p * Math.Cos(phi + 2 * Math.PI / 3);
        double mid = 3 * q - most - least; float Of(double w) => w <= 0 ? 0f : (float)Math.Sqrt(Math.Max(0, least) / w);
        return (Of(most), Of(mid));
    }
}
