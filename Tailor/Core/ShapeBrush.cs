// Tailor - 0.2.13: the shape brushes that look at the cloth around a spot, not just the spot itself.
// Fix clipping fixes every clipping spot under the brush fully and lets the cloth around it ease out (a soft edge);
// Smooth shape evens out bumps without shrinking the cloth. Both are worked out once on the piece's finest points and
// then read back for every point (every LOD), so the far-away models get the same fix.
using System;
using System.Collections.Generic;
using System.Numerics;

namespace Tailor.Core;

/// <summary>What one brush stroke does to any point near it: worked out once (on LOD 0's points), read for every point.</summary>
public sealed class ShapeField
{
    readonly List<Vector3> _at = new();
    readonly List<Vector3> _move = new();      // FixClip: the way out (skin normal) x how far; Smooth: the move itself
    readonly List<float> _need = new();        // FixClip: how far the spot has to go
    readonly Dictionary<(int, int, int), List<int>> _grid = new();
    readonly float _reach;
    readonly bool _lift;

    ShapeField(float reach, bool lift, bool moves = true) { _reach = MathF.Max(0.0005f, reach); _lift = lift; Moves = moves; }

    public int Count => _at.Count;
    /// <summary>False: a stroke that fades by distance as before (Grab, Pull out) - only its reach is kept here.</summary>
    public bool Moves { get; }
    /// <summary>How far the stroke reaches: at least the brush, and on cloth with big triangles at least the next points
    /// round (2.2 x their edges), so one point never sticks out on its own like a tent.</summary>
    public float Reach => _reach;

    /// <summary>A stroke that fades by distance (Grab, Pull out) out to reach.</summary>
    public static ShapeField ReachOnly(float reach) => new(reach, false, false);

    /// <summary>How long the cloth's edges are around c (the triangles with a corner within r; all of them if none).</summary>
    public static float EdgeNear(Vector3 c, float r, IReadOnlyList<Vector3> P, IReadOnlyList<(int a, int b, int c)> tris)
    {
        double near = 0, all = 0; int nn = 0, na = 0;
        float r2 = r * r;
        foreach (var (a, b, cc) in tris)
        {
            double e = (P[a] - P[b]).Length() + (P[b] - P[cc]).Length() + (P[cc] - P[a]).Length();
            all += e; na += 3;
            if ((P[a] - c).LengthSquared() <= r2 || (P[b] - c).LengthSquared() <= r2 || (P[cc] - c).LengthSquared() <= r2) { near += e; nn += 3; }
        }
        return nn > 0 ? (float)(near / nn) : na > 0 ? (float)(all / na) : 0f;
    }
    (int, int, int) Cell(Vector3 p) => ((int)MathF.Floor(p.X / _reach), (int)MathF.Floor(p.Y / _reach), (int)MathF.Floor(p.Z / _reach));

    void Add(Vector3 at, Vector3 move, float need)
    {
        var c = Cell(at);
        if (!_grid.TryGetValue(c, out var li)) _grid[c] = li = new List<int>();
        li.Add(_at.Count);
        _at.Add(at); _move.Add(move); _need.Add(need);
    }

    /// <summary>Soft fall-off, 1 at 0 and 0 at 1, flat at both ends ((1 - t^2)^2).</summary>
    public static float Fall(float t) => t >= 1f ? 0f : (1f - t * t) * (1f - t * t);

    /// <summary>How far, and which way, the point at q moves.</summary>
    public Vector3 At(Vector3 q)
    {
        if (_at.Count == 0) return Vector3.Zero;
        var c = Cell(q);
        if (_lift)
        {
            // the most any clipping spot nearby asks for, faded by how far away it is; the way out blended from them
            // (nearest first: on tight curves the way out turns quickly, and a plain average would slide a spot sideways)
            float lift = 0f, close = _reach * _reach * 0.0025f; Vector3 dir = Vector3.Zero;
            for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++) for (int dz = -1; dz <= 1; dz++)
                if (_grid.TryGetValue((c.Item1 + dx, c.Item2 + dy, c.Item3 + dz), out var li))
                    foreach (int j in li)
                    {
                        float d2 = (_at[j] - q).LengthSquared();
                        float f = Fall(MathF.Sqrt(d2) / _reach);
                        if (f <= 0f) continue;
                        float a = _need[j] * f;
                        lift = MathF.Max(lift, a);
                        dir += _move[j] * (a / (d2 + close));
                    }
            if (lift <= 0f || dir.LengthSquared() < 1e-20f) return Vector3.Zero;
            return Vector3.Normalize(dir) * lift;
        }
        // smooth: the move of the points right there (exact on LOD 0's own points), blended by distance for the others
        Vector3 sum = Vector3.Zero; float ws = 0f;
        for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++) for (int dz = -1; dz <= 1; dz++)
            if (_grid.TryGetValue((c.Item1 + dx, c.Item2 + dy, c.Item3 + dz), out var li))
                foreach (int j in li)
                {
                    float d2 = (_at[j] - q).LengthSquared();
                    if (d2 < 1e-12f) return _move[j];
                    if (d2 > _reach * _reach) continue;
                    float w = 1f / d2;
                    sum += _move[j] * w; ws += w;
                }
        return ws > 0f ? sum / ws : Vector3.Zero;
    }

    /// <summary>Fix clipping: every spot under the brush that's inside the skin (or less than the gap over it) - the points,
    /// and the middles of the cloth's edges and triangles, so a long edge through the leg counts too - goes the gap
    /// over the skin; the cloth around eases out over the soft edge. P: the points (as edited so far), part: each
    /// point's part, tris: the triangles (indices into P).</summary>
    public static ShapeField FixClip(Stroke k, IReadOnlyList<Vector3> P, IReadOnlyList<int> part, IReadOnlyList<(int a, int b, int c)> tris, BodySurface body,
                                     float minSoft = 0f)
    {
        var fld = new ShapeField(MathF.Max(minSoft, k.Soft > 0 ? k.Soft : k.Radius), true);
        if (body.Empty) return fld;
        float r2 = k.Radius * k.Radius;
        var need = new Dictionary<int, (float need, Vector3 dir)>();
        void Want(int i, float n, Vector3 dir)
        {
            if (!need.TryGetValue(i, out var o) || o.need < n) need[i] = (n, dir);
        }
        bool Clip(Vector3 q, out float n, out Vector3 dir)
        {
            n = 0; dir = Vector3.Zero;
            var (d, _, at, sn) = body.NearestDetail(q, 0.05f);
            if (d > 0.05f || sn.LengthSquared() < 0.5f) return false;
            float over = Vector3.Dot(q - at, sn);                   // how far outside the skin (minus = inside)
            if (over >= k.Amount) return false;
            n = (k.Amount - over) * k.Strength; dir = sn;
            return n > 0;
        }
        for (int i = 0; i < P.Count; i++)
        {
            if (!k.Hits(part[i]) || (P[i] - k.Center).LengthSquared() > r2) continue;
            if (Clip(P[i], out var n, out var dir)) Want(i, n, dir);
        }
        // the middles: an edge (or triangle) can go through the skin while its corners are outside
        foreach (var (a, b, c) in tris)
        {
            if (!k.Hits(part[a])) continue;
            Vector3 pa = P[a], pb = P[b], pc = P[c];
            var mid = (pa + pb + pc) / 3f;
            float span = MathF.Max((pa - mid).Length(), MathF.Max((pb - mid).Length(), (pc - mid).Length()));
            if ((mid - k.Center).Length() > k.Radius + span) continue;
            foreach (var q in new[] { mid, (pa + pb) / 2f, (pb + pc) / 2f, (pc + pa) / 2f })
            {
                if ((q - k.Center).LengthSquared() > r2) continue;
                if (!Clip(q, out var n, out var dir)) continue;
                Want(a, n, dir); Want(b, n, dir); Want(c, n, dir);
            }
        }
        foreach (var (i, (n, dir)) in need) fld.Add(P[i], dir, n);
        return fld;
    }

    /// <summary>Smooth shape: the points under the brush move toward their neighbours' middle, then back out a little
    /// (twice each round, three rounds), so bumps even out but the cloth doesn't shrink onto the body.</summary>
    public static ShapeField Smooth(Stroke k, IReadOnlyList<Vector3> P, IReadOnlyList<int> part, IReadOnlyList<(int a, int b, int c)> tris)
    {
        var fld = new ShapeField(0.01f, false);
        int n = P.Count;
        var fall = new float[n];
        bool any = false;
        for (int i = 0; i < n; i++) { if (k.Hits(part[i])) { fall[i] = k.Falloff(P[i]); any |= fall[i] > 0; } }
        if (!any) return fld;
        var nb = new HashSet<int>?[n];
        void Link(int a, int b) { if (a == b) return; (nb[a] ??= new()).Add(b); (nb[b] ??= new()).Add(a); }
        foreach (var (a, b, c) in tris)
        {
            if (fall[a] <= 0 && fall[b] <= 0 && fall[c] <= 0) continue;
            Link(a, b); Link(b, c); Link(c, a);
        }
        // points at the same spot (a seam, or where two parts meet) share neighbours, so seams smooth together
        var spot = new Dictionary<(int, int, int), List<int>>();
        for (int i = 0; i < n; i++)
        {
            if (fall[i] <= 0) continue;
            var key = ((int)MathF.Round(P[i].X * 5000), (int)MathF.Round(P[i].Y * 5000), (int)MathF.Round(P[i].Z * 5000));
            if (!spot.TryGetValue(key, out var sl)) spot[key] = sl = new List<int>();
            sl.Add(i);
        }
        foreach (var sl in spot.Values)
            for (int a = 0; a < sl.Count; a++)
                for (int b = a + 1; b < sl.Count; b++)
                {
                    if (nb[sl[b]] != null) foreach (var x in nb[sl[b]]!) Link(sl[a], x);
                    if (nb[sl[a]] != null) foreach (var x in nb[sl[a]]!) Link(sl[b], x);
                }
        var Q = new Vector3[n];
        for (int i = 0; i < n; i++) Q[i] = P[i];
        var next = new Vector3[n];
        for (int round = 0; round < 3; round++)
            foreach (float step in new[] { 0.5f, -0.53f })
            {
                for (int i = 0; i < n; i++)
                {
                    next[i] = Q[i];
                    if (fall[i] <= 0 || nb[i] is not { Count: > 0 } ns) continue;
                    var avg = Vector3.Zero;
                    foreach (int j in ns) avg += Q[j];
                    avg /= ns.Count;
                    next[i] = Q[i] + (avg - Q[i]) * (step * fall[i]);
                }
                (Q, next) = (next, Q);
            }
        // every point the brush touches, and the ones just past it (standing still), so points past the brush stay put
        float pad2 = (k.Radius + fld._reach) * (k.Radius + fld._reach);
        for (int i = 0; i < n; i++)
        {
            if (fall[i] > 0) fld.Add(P[i], Q[i] - P[i], 0);
            else if (k.Hits(part[i]) && (P[i] - k.Center).LengthSquared() <= pad2) fld.Add(P[i], Vector3.Zero, 0);
        }
        return fld;
    }
}
