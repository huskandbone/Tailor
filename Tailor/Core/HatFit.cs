// Tailor - a hat over your hair: how much of the hair pokes through the hat, and how much bigger the hat has to be.
//
// The game can't tuck hair under a hat: it either hides hair parts (the "hides under hats" mark) or shows them, and a hat
// made for a bare head or flat hair lets a fuller hairstyle through. Seen from the middle of the head, a hair point pokes
// through when it lies farther out than every layer of the hat in that direction. Growing the hat from that middle by the
// right amount puts the hat outside the hair again - that amount is what this works out.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Tailor.Core;

public static class HatFit
{
    /// <param name="Under">Hair points that have the hat over them.</param>
    /// <param name="Poking">Of those, the ones outside every layer of the hat.</param>
    /// <param name="Scale">How much to grow the hat from <paramref name="Centre"/> so the hair is inside (1 = fits already).</param>
    /// <param name="WorstMm">How far the worst point sticks out.</param>
    /// <param name="Left">Hair points still poking after growing by Scale (stray strands are not chased: growing a hat a
    /// lot for three points looks worse than three points).</param>
    public sealed record Fit(int Under, int Poking, float Scale, Vector3 Centre, float WorstMm, int Left);

    /// <summary>The most a hat is grown (40%) - past that it's the wrong hat for the hair, not a fit.</summary>
    public const float MaxScale = 1.4f;
    const int Az = 72, El = 36, Sectors = 36;

    /// <summary>Every triangle of a model's LOD 0 (three points each), moved by <paramref name="xf"/>.</summary>
    public static List<Vector3> Triangles(MdlFile m, Matrix4x4 xf)
    {
        var res = new List<Vector3>();
        foreach (int mi in m.LodMeshes(0))
        {
            var me = m.Meshes[mi];
            var pe = m.Element(mi, VUsage.Position);
            if (pe == null || me.VertexCount == 0) continue;
            var p = new Vector3[me.VertexCount];
            for (int v = 0; v < p.Length; v++) { var q = m.ReadVec(mi, pe, v); p[v] = Vector3.Transform(new Vector3(q.X, q.Y, q.Z), xf); }
            var idx = m.ReadIndices(mi);
            for (int t = 0; t + 2 < idx.Length; t += 3)
                if (idx[t] < p.Length && idx[t + 1] < p.Length && idx[t + 2] < p.Length) { res.Add(p[idx[t]]); res.Add(p[idx[t + 1]]); res.Add(p[idx[t + 2]]); }
        }
        return res;
    }

    /// <summary>A hair model's points (LOD 0), without the parts that hide under hats when <paramref name="skipHidden"/>.</summary>
    public static List<Vector3> HairPoints(MdlFile hair, bool skipHidden, string hiddenAttribute = "atr_kam")
    {
        var res = new List<Vector3>();
        foreach (int mi in hair.LodMeshes(0))
        {
            var me = hair.Meshes[mi];
            var pe = hair.Element(mi, VUsage.Position);
            if (pe == null || me.VertexCount == 0) continue;
            if (skipHidden && hair.MeshHasAttribute(mi, hiddenAttribute)) continue;
            for (int v = 0; v < me.VertexCount; v++) { var q = hair.ReadVec(mi, pe, v); res.Add(new Vector3(q.X, q.Y, q.Z)); }
        }
        return res;
    }

    /// <summary>The middle of the head under a hat: the middle of the hat from above, a little above its lowest edge (never
    /// more than 6 cm - a tall hat is tall above the head, the head doesn't climb into it).</summary>
    public static Vector3 CentreOf(IReadOnlyList<Vector3> hatTris)
    {
        if (hatTris.Count == 0) return Vector3.Zero;
        var lo = new Vector3(float.MaxValue); var hi = new Vector3(float.MinValue);
        foreach (var p in hatTris) { lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
        return new Vector3((lo.X + hi.X) / 2, lo.Y + MathF.Min(0.35f * (hi.Y - lo.Y), 0.06f), (lo.Z + hi.Z) / 2);
    }

    static (int, int) Cell(Vector3 d)
    {
        float az = MathF.Atan2(d.Z, d.X), el = MathF.Asin(Math.Clamp(d.Y, -1f, 1f));
        int a = (int)((az + MathF.PI) / (2 * MathF.PI) * Az); if (a >= Az) a = Az - 1; if (a < 0) a = 0;
        int e = (int)((el + MathF.PI / 2) / MathF.PI * El); if (e >= El) e = El - 1; if (e < 0) e = 0;
        return (a, e);
    }

    /// <param name="hatTris">The hat as it sits now (three points a triangle, see <see cref="Triangles"/>).</param>
    /// <param name="hair">The hair's points.</param>
    /// <param name="margin">How far inside the hat the hair should end up (2 mm).</param>
    public static Fit Measure(IReadOnlyList<Vector3> hatTris, IReadOnlyList<Vector3> hair, float margin = 0.002f)
    {
        var c = CentreOf(hatTris);
        int nt = hatTris.Count / 3;
        if (nt == 0 || hair.Count == 0) return new Fit(0, 0, 1f, c, 0, 0);
        // the hat's triangles by the direction they lie in, seen from the middle
        var grid = new List<int>[Az, El];
        var rim = new float[Sectors]; Array.Fill(rim, float.MaxValue);
        for (int t = 0; t < nt; t++)
        {
            int a0 = Az, a1 = -1, e0 = El, e1 = -1;
            for (int k = 0; k < 3; k++)
            {
                var p = hatTris[t * 3 + k];
                var d = p - c; float len = d.Length();
                if (len < 1e-6f) { a0 = 0; a1 = Az - 1; e0 = 0; e1 = El - 1; continue; }
                var (a, e) = Cell(d / len);
                a0 = Math.Min(a0, a); a1 = Math.Max(a1, a); e0 = Math.Min(e0, e); e1 = Math.Max(e1, e);
                int s = (int)((MathF.Atan2(d.Z, d.X) + MathF.PI) / (2 * MathF.PI) * Sectors); if (s >= Sectors) s = Sectors - 1; if (s < 0) s = 0;
                if (p.Y < rim[s]) rim[s] = p.Y;
            }
            // a triangle across the seam of the compass (or over the pole) goes into the whole ring
            bool wrap = a1 - a0 > Az / 2 || e0 == 0 || e1 == El - 1;
            for (int a = wrap ? 0 : a0; a <= (wrap ? Az - 1 : a1); a++)
                for (int e = e0; e <= e1; e++)
                    (grid[a, e] ??= new List<int>()).Add(t);
        }
        // an empty sector takes its neighbours' edge (a hat with a gap at the back)
        for (int s = 0; s < Sectors; s++)
            if (rim[s] == float.MaxValue)
                for (int k = 1; k < Sectors && rim[s] == float.MaxValue; k++)
                {
                    float l = rim[(s - k + Sectors) % Sectors], r = rim[(s + k) % Sectors];
                    if (l != float.MaxValue || r != float.MaxValue) rim[s] = MathF.Min(l, r);
                }

        int step = Math.Max(1, hair.Count / 15000);
        var need = new List<float>();
        int under = 0, poking = 0; float worst = 0;
        for (int i = 0; i < hair.Count; i += step)
        {
            var d = hair[i] - c; float r = d.Length();
            if (r < 1e-4f) continue;
            d /= r;
            int s = (int)((MathF.Atan2(d.Z, d.X) + MathF.PI) / (2 * MathF.PI) * Sectors); if (s >= Sectors) s = Sectors - 1; if (s < 0) s = 0;
            if (hair[i].Y <= rim[s] + 0.002f) continue;                 // below the hat's edge there: hair hanging out from under it
            var (a, e) = Cell(d);
            var list = grid[a, e];
            if (list == null) continue;
            float tmax = -1;
            foreach (int t in list)
            {
                float hit = Ray(c, d, hatTris[t * 3], hatTris[t * 3 + 1], hatTris[t * 3 + 2]);
                if (hit > tmax) tmax = hit;
            }
            if (tmax <= 0) continue;                                    // no hat that way
            under++;
            if (tmax < r - 0.0005f) { poking++; worst = MathF.Max(worst, r - tmax); }
            need.Add(MathF.Max(1f, (r + margin) / tmax));
        }
        if (under == 0) return new Fit(0, 0, 1f, c, 0, 0);
        need.Sort();
        float scale = poking == 0 ? 1f : MathF.Min(MaxScale, need[Math.Min(need.Count - 1, (int)(need.Count * 0.995f))]);
        int left = poking == 0 ? 0 : need.Count(n => n > scale + 1e-4f);
        return new Fit(under * step, poking * step, scale, c, worst * 1000f, left * step);
    }

    /// <summary>Where a ray from o along d (unit) meets a triangle, as a distance; -1 when it doesn't. Either face counts.</summary>
    static float Ray(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c)
    {
        var e1 = b - a; var e2 = c - a;
        var p = Vector3.Cross(d, e2);
        float det = Vector3.Dot(e1, p);
        if (MathF.Abs(det) < 1e-12f) return -1;
        float inv = 1f / det;
        var s = o - a;
        float u = Vector3.Dot(s, p) * inv;
        if (u < -1e-5f || u > 1 + 1e-5f) return -1;
        var q = Vector3.Cross(s, e1);
        float v = Vector3.Dot(d, q) * inv;
        if (v < -1e-5f || u + v > 1 + 1e-5f) return -1;
        float t = Vector3.Dot(e2, q) * inv;
        return t > 1e-6f ? t : -1;
    }

    /// <summary>The whole-piece edit that grows the hat by <paramref name="scale"/> from <paramref name="centre"/>, on top of
    /// the edit it has (pivot: the point Tailor sizes the piece around).</summary>
    public static (Vector3 move, Vector3 scale) Grow(Vector3 move, Vector3 scaleNow, Vector3 pivot, Vector3 centre, float scale)
        => ((1 - scale) * (centre - pivot) + scale * move, scaleNow * scale);
}
