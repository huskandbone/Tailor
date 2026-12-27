// Tailor 0.3.0 - where an added hair section meets the hair it's on, for the sections the player picked and no others:
//   Close: its edge at the temple slides over to the hair next to it, the rest of it giving way smoothly;
//   Rest:  where its layers cut through the hair's, it lies on top (or under), as one smooth lift, never strand by strand.
// "Out" goes by the head: straight out from its middle above the ears, straight out from its axis below them.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace Tailor.Core;

public static class HairSeam
{
    public const float CloseMost = 0.015f, RestMost = 0.015f, RestStart = 0.008f, PastStart = 0.002f, PastMost = 0.006f, Gap = 0.001f;
    const float R0 = 0.1f, Bin = 0.004f, Flat = 0.008f, Soft = 0.03f;       // the head's nominal radius; one spot on it; how far a lift holds, and fades

    /// <summary>A point's spot on the head (at the nominal radius), how far out it is, and which way out is.</summary>
    static (Vector3 u, float r, Vector3 o) Spot(Vector3 p, Vector3 mid)
    {
        var d = p - mid; if (d.Y >= 0) { float r = d.Length(); if (!(r > 1e-4f)) return (default, 0, default); var o = d / r; return (o * R0, r, o); }
        var h = new Vector3(d.X, 0, d.Z); float q = h.Length(); if (!(q > 1e-4f)) return (default, 0, default); h /= q; return (h * R0 + new Vector3(0, d.Y, 0), q, h);
    }
    static (int, int, int) Key(Vector3 u, float bin) => ((int)MathF.Floor(u.X / bin), (int)MathF.Floor(u.Y / bin), (int)MathF.Floor(u.Z / bin));

    /// <summary>Points all over these triangles, no more than 2.5 mm apart (12 cm triangles and up: sparser).</summary>
    static IEnumerable<(Vector3 p, int t)> Cover(IReadOnlyList<Vector3> P, IReadOnlyList<(int a, int b, int c)> tris)
    {
        for (int t = 0; t < tris.Count; t++)
        {
            var (a, b, c) = tris[t];
            var p = P[a]; var x = P[b] - p; var y = P[c] - p; float e = MathF.Max(x.Length(), MathF.Max(y.Length(), (x - y).Length())); if (!float.IsFinite(e)) continue; int n = Math.Clamp((int)MathF.Ceiling(e / 0.0025f), 1, 48);
            for (int i = 0; i <= n; i++) for (int j = 0; j <= n - i; j++) yield return (p + x * (i / (float)n) + y * (j / (float)n), t);
        }
    }

    /// <summary>How far along o from q this triangle is (NaN: it isn't on the way).</summary>
    static float Hit(Vector3 q, Vector3 o, Vector3 a, Vector3 b, Vector3 c)
    {
        var x = b - a; var y = c - a; var h = Vector3.Cross(o, y); float det = Vector3.Dot(x, h); if (MathF.Abs(det) < 1e-12f) return float.NaN;
        var s = q - a; float u = Vector3.Dot(s, h) / det; if (!(u is >= -0.02f and <= 1.02f)) return float.NaN; var k = Vector3.Cross(s, x); float v = Vector3.Dot(o, k) / det; return v < -0.02f || u + v > 1.02f ? float.NaN : Vector3.Dot(y, k) / det;
    }

    /// <summary>mine: the picked sections' points; isBase: the hair they're on. most: the furthest anything moves.</summary>
    public static ShapeField Rest(IReadOnlyList<Vector3> P, IReadOnlyList<(int a, int b, int c)> tris, Func<int, bool> isMine, Func<int, bool> isBase, Vector3 mid, bool under, float most, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested(); most = Math.Clamp(most, 0f, RestMost); float upTo = most; var mine = Enumerable.Range(0, P.Count).Where(isMine).ToArray(); var total = new float[P.Count]; var now = P.ToArray(); var mt = tris.Where(t => isMine(t.a)).ToList();
        var bt = tris.Where(t => isBase(t.a)).ToList(); var layers = new Dictionary<(int, int, int), List<int>>(); int k = 0;       // the hair's triangles over each spot
        foreach (var (p, t) in Cover(P, bt)) { if ((++k & 0xFFFF) == 0) ct.ThrowIfCancellationRequested(); var (u, r, _) = Spot(p, mid); if (r <= 0) continue; if (!layers.TryGetValue(Key(u, Bin), out var l)) layers[Key(u, Bin)] = l = new(); if (l.Count == 0 || l[^1] != t) l.Add(t); }
        // how far a spot of it has to go to clear every layer it can clear
        float Need(Vector3 p, Vector3 u, float r, Vector3 o) { if (!layers.TryGetValue(Key(u, Bin), out var l)) return 0f; float n = 0f; var q = p - o * r; foreach (int t in l) { float b = Hit(q, o, P[bt[t].a], P[bt[t].b], P[bt[t].c]); float x = under ? r + Gap - b : b + Gap - r; if (x > n && x <= most + Gap) n = x; } return n; }
        Dictionary<(int, int, int), (Vector3 u, float n)> Look()
        {
            int all = 0; var at = new Dictionary<(int, int, int), (Vector3, float)>();
            foreach (var (p, _) in Cover(now, mt)) { if ((all++ & 0xFFFF) == 0) ct.ThrowIfCancellationRequested(); var (u, r, o) = Spot(p, mid); if (r <= 0) continue; float n = Need(p, u, r, o); if (n > 0.0002f && (!at.TryGetValue(Key(u, Bin), out var had) || had.Item2 < n)) at[Key(u, Bin)] = (u, n); }
            return at;
        }
        // the share of its triangles a layer of the hair really runs through: what shows as cutting
        float Crossed()
        {
            int no = 0, all = 0;
            foreach (var (a, b, c) in mt)
            {
                if ((all++ & 0xFFF) == 0) ct.ThrowIfCancellationRequested(); if (Runs(now[a], now[b]) || Runs(now[b], now[c]) || Runs(now[c], now[a])) no++;
            }
            return all == 0 ? 0 : 100f * no / all;
        }
        bool Runs(Vector3 p, Vector3 q)
        {
            var d = q - p; float len = d.Length(); if (!(len > 1e-6f) || !float.IsFinite(len)) return false; int n = Math.Clamp((int)MathF.Ceiling(len / Bin), 1, 48); (int, int, int) had = (int.MinValue, 0, 0);
            for (int i = 0; i <= n; i++)
            {
                var key = Key(Spot(p + d * (i / (float)n), mid).u, Bin); if (key == had || !layers.TryGetValue(key, out var l)) continue; had = key;
                foreach (int t in l) if (Hit(p, d, P[bt[t].a], P[bt[t].b], P[bt[t].c]) is > 0.001f and < 0.999f) return true;
            }
            return false;
        }
        // the furthest move isn't always the cleanest (a strand can come up out of one layer into the next): a few are tried, the one that
        // leaves the least cut is kept, and nothing moves when none of them is better than leaving it
        float cutWas = Crossed(), cutNow = cutWas; Vector3[] best = P.ToArray(); float moved = 0;
        foreach (float share in new[] { 1f, 0.7f, 0.45f, 0.25f })
        {
            most = upTo * share; now = P.ToArray(); Array.Clear(total); Lift(); float c = Crossed();
            if (c < cutNow - 0.01f || cutWas <= 0 && c <= 0) { cutNow = c; best = now; moved = mine.Max(i => total[i]); } if (cutNow <= 0) break;
        }
        now = best;
        void Lift()
        {
            var last = Look();
            for (int round = 0; round < 3 && last.Count > 0; round++)
            {
                float reach = Flat + Soft; var near = new Dictionary<(int, int, int), List<(Vector3 u, float n)>>(); foreach (var x in last.Values) { if (!near.TryGetValue(Key(x.u, reach), out var l)) near[Key(x.u, reach)] = l = new(); l.Add(x); }
                Parallel.ForEach(mine, new ParallelOptions { CancellationToken = ct }, i =>
                {
                    var (u, r, o) = Spot(now[i], mid); if (r <= 0) return; var c = Key(u, reach); float n = 0;
                    for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++) for (int dz = -1; dz <= 1; dz++) if (near.TryGetValue((c.Item1 + dx, c.Item2 + dy, c.Item3 + dz), out var l)) foreach (var (v, need) in l) if (need > n) n = MathF.Max(n, need * ShapeField.Fall(MathF.Max(0f, (u - v).Length() - Flat) / Soft));
                    float t = MathF.Min(total[i] + n, most); if (under) t = MathF.Min(t, 0.4f * (r + total[i])); now[i] = P[i] + Spot(P[i], mid).o * (under ? -t : t); total[i] = t;
                });
                last = Look();
            }
        }
        var f = ShapeField.FromMoves(0.005f, mine.Select(i => (P[i], now[i] - P[i])));
        f.Note = cutWas <= 0 ? moved > 0.0002f ? $"Layers: moved {(under ? "under" : "on top")} whole, by {moved * 1000:0.#} mm at most." : "Layers: nothing cuts through." : moved <= 0 ? $"Layers: {Pc(cutWas)} of it is cut through, and moving it only made that worse, so it stays. Try moving it by hand first." : $"Layers: {Pc(cutWas)} of it was cut through; now {Pc(cutNow)}. The most it moved is {moved * 1000:0.#} mm."; return f;
        static string Pc(float p) => p <= 0 ? "none" : p < 1 ? "under 1%" : $"{p:0}%";
    }

    /// <summary>reach: the widest gap it closes; past: how much further its edge goes, under or over the hair there.</summary>
    public static ShapeField Close(IReadOnlyList<Vector3> P, IReadOnlyList<(int a, int b, int c)> tris, Func<int, bool> isMine, Func<int, bool> isBase, Vector3 mid, float reach, float past, CancellationToken ct = default)
    {
        reach = Math.Clamp(reach, 0f, CloseMost); past = Math.Clamp(past, 0f, PastMost); var now = P.ToArray(); var mine = Enumerable.Range(0, P.Count).Where(isMine).ToArray(); var mt = tris.Where(t => isMine(t.a)).ToList(); var says = new List<string>();
        foreach (int side in new[] { 1, -1 })
        {
            var g = new HeadGrid(mid, Vector3.UnitX * side); foreach (var (a, b, c) in tris) if (isBase(a)) g.Put(P[a], P[b], P[c], 0.03f, 0.4f); ct.ThrowIfCancellationRequested();
            bool Temple(int x, int y) => x * -side is >= -3 and <= 65 && y is >= -5 and <= 60;
            // its edge cells that look over a gap at the hair, and the way there (in cells)
            (List<(int x, int y, Vector2 go, float mm)> edge, int open) Look(HeadGrid m)
            {
                var res = new List<(int, int, Vector2, float)>(); var gap = new HashSet<(int, int)>();
                for (int y = -5; y <= 60; y++) for (int x = -HeadEdge; x <= HeadEdge; x++)
                {
                    if (!Temple(x, y) || m.Open(x, y) || !g.Open(x, y)) continue; bool rim = false; foreach (var (dx, dy) in HeadGrid.Four) if (m.Open(x + dx, y + dy) && g.Open(x + dx, y + dy)) rim = true; if (!rim) continue;
                    float cos = MathF.Cos(y * HeadGrid.Cell), cell = m.Near[m.At(x, y)] * HeadGrid.Cell; int most = (int)MathF.Ceiling(reach / cell / MathF.Max(0.3f, cos)); float best = reach + cell; (int, int)? to = null;
                    for (int dy = -most; dy <= most; dy++) for (int dx = -most; dx <= most; dx++) { if (g.Open(x + dx, y + dy)) continue; float d = MathF.Sqrt(dx * dx * cos * cos + dy * dy) * cell; if (d < best) { best = d; to = (dx, dy); } }
                    if (to is not { } t) continue; int steps = Math.Max(Math.Abs(t.Item1), Math.Abs(t.Item2)); bool clear = steps > 1; for (int s = 1; s < steps && clear; s++) { int cx = x + (int)MathF.Round(t.Item1 * s / (float)steps), cy = y + (int)MathF.Round(t.Item2 * s / (float)steps); if (!m.Open(cx, cy)) clear = false; else if (g.Open(cx, cy)) gap.Add((cx, cy)); }
                    if (clear) res.Add((x, y, new Vector2(t.Item1, t.Item2) * MathF.Max(0.3f, (best - cell + past) / best), MathF.Max(0.001f, best - cell)));
                }
                return (res, gap.Count);
            }
            HeadGrid Mine(Vector3[] at) { ct.ThrowIfCancellationRequested(); var m = new HeadGrid(mid, Vector3.UnitX * side); foreach (var (a, b, c) in mt) m.Put(at[a], at[b], at[c], 0.03f, 0.4f); return m; }
            var start = Look(Mine(now)); if (start.edge.Count == 0) continue; var last = start; var best = now; int left = start.open;
            for (int round = 0; round < 3 && last.edge.Count > 0; round++)
            {
                var next = (Vector3[])now.Clone(); var edge = last.edge; var from = now;
                Parallel.ForEach(mine, new ParallelOptions { CancellationToken = ct }, i =>
                {
                    var (x, y, r) = g.To(from[i]); if (r <= 0 || MathF.Abs(x) > 89) return; Vector2 sum = default; float ws = 0, top = 0; float cos = MathF.Cos(y * HeadGrid.Cell);
                    foreach (var (ex, ey, go, _) in edge)
                    {
                        float dx = (x - ex) * cos, dy = y - ey, d2 = dx * dx + dy * dy, wide = MathF.Max(16f, 3.5f * go.Length()); if (d2 >= wide * wide) continue; float f = ShapeField.Fall(MathF.Max(0, MathF.Sqrt(d2) - 1.5f) / wide); float w = f / (d2 + 1f); sum += go * w; ws += w; top = MathF.Max(top, f);
                    }
                    if (ws <= 0) return; var mv = sum / ws * top; var to = g.From(x + mv.X, y + mv.Y, r); var d = to - P[i]; float l = d.Length(), cap = reach + past; next[i] = l > cap ? P[i] + d * (cap / l) : to;
                });
                now = next; last = Look(Mine(now)); if (last.open < left) { left = last.open; best = now; }
            }
            now = best; says.Add($"{(side > 0 ? "left" : "right")} temple: a gap of up to {start.edge.Max(e => e.mm) * 1000:0} mm, {(left == 0 ? "closed" : $"{100f * (start.open - left) / start.open:0}% closed")}");
        }
        var fl = ShapeField.FromMoves(0.005f, mine.Select(i => (P[i], now[i] - P[i]))); fl.Note = says.Count == 0 ? $"Temple: no gap under {reach * 1000:0} mm between it and the hair." : char.ToUpperInvariant(says[0][0]) + string.Join("; ", says)[1..] + "."; return fl;
    }
    const int HeadEdge = 70;
}
