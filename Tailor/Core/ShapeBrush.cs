// Tailor - 0.2.13: the shape brushes that look at the cloth around a spot, not just the spot itself.
// Fix clipping fixes every clipping spot under the brush fully and lets the cloth around it ease out (a soft edge);
// Smooth shape evens out bumps without shrinking the cloth. Both are worked out once on the piece's finest points and
// then read back for every point (every LOD), so the far-away models get the same fix.
using System;
using System.Collections.Generic;
using System.Linq;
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
    public string Note = "";                   // 0.3.0: what it did, to say (HairSeam)
    /// <summary>False: a stroke that fades by distance as before (Grab, Pull out) - only its reach is kept here.</summary>
    public bool Moves { get; }
    /// <summary>How far the stroke reaches: at least the brush, and on cloth with big triangles at least the next points
    /// round (2.2 x their edges), so one point never sticks out on its own like a tent.</summary>
    public float Reach => _reach;

    /// <summary>0.2.73: given moves at given points (looked up exactly there, blended nearby).</summary>
    public static ShapeField FromMoves(float reach, IEnumerable<(Vector3 at, Vector3 move)> moves)
    {
        var f = new ShapeField(reach, false);
        foreach (var (at, mv) in moves) f.Add(at, mv, 0f);
        return f;
    }

    /// <summary>0.3.1: a step with picked pieces: by the points' numbers, not by where they are.</summary>
    public PieceField? Pieces { get; private init; }
    public static ShapeField Of(PieceField p) => new(0.001f, false) { Pieces = p };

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

    /// <summary>Fix clipping (0.2.77: Unclip): wherever skin under the brush shows through, the cloth goes the gap over it, and
    /// the cloth around eases out over the soft edge. P: the points (as edited so far), N: their normals, part: each point's
    /// part, tris: the triangles (indices into P), skin: what the cloth is to cover.</summary>
    public static ShapeField FixClip(Stroke k, IReadOnlyList<Vector3> P, IReadOnlyList<Vector3> N, IReadOnlyList<int> part, IReadOnlyList<(int a, int b, int c)> tris, BodySurface skin,
                                     float minSoft = 0f)
    {
        float soft = Math.Clamp(MathF.Max(minSoft, k.Soft > 0 ? k.Soft : k.Radius), 0.003f, 0.08f);
        var fld = new ShapeField(0.01f, false);
        if (skin.Empty) return fld;
        // only the cloth the brush can reach: a dab doesn't look at the whole dress
        float far = k.Radius + 2.5f * soft + Unclip.Over;
        var id = new Dictionary<int, int>(); var back = new List<int>(); var t = new List<(int, int, int)>();
        int Id(int i) { if (!id.TryGetValue(i, out int j)) { id[i] = j = back.Count; back.Add(i); } return j; }
        foreach (var (a, b, c) in tris)
        {
            float span = MathF.Max((P[a] - P[b]).Length(), (P[a] - P[c]).Length());
            if ((P[a] - k.Center).Length() > far + span) continue;
            t.Add((Id(a), Id(b), Id(c)));
        }
        if (t.Count == 0) return fld;
        var p = back.Select(i => P[i]).ToArray(); var n = back.Select(i => N[i]).ToArray();
        var mv = new Unclip(skin, p, n, t, (k.Center, k.Radius)).Solve(p, k.Amount, soft, null, i => k.Hits(part[back[i]]),
            big: k.Radius > 1f ? 0.01f : 1f);        // the whole piece at once: cloth that deep inside is meant to be there (a collar's far side)
        // studs, buckles and the like move whole
        var end = new Vector3[p.Length]; for (int i = 0; i < p.Length; i++) end[i] = p[i] + mv[i];
        HardBits.Settle(HardBits.Find(p, t), p, end, t, i => k.Hits(part[back[i]]));
        for (int i = 0; i < p.Length; i++) if (k.Hits(part[back[i]])) fld.Add(p[i], end[i] - p[i], 0f);
        return fld;
    }

    const float MaxFit = 0.03f, DeepInside = 0.025f;     // Fit onto: never moved further than 3 cm; deeper than 2.5 cm inside stays hidden

    /// <summary>0.2.52, Fit onto: a part sits on another model (socks on shoes). Over: where it's inside the model within the
    /// top band (Delta.Y deep, per side), it moves out just past it (Amount); lower down it stays hidden inside. Into: where
    /// it's outside the model below its top, it moves in. The cloth round each spot eases with it (Soft), so no crease.</summary>
    public static ShapeField FitOnto(Stroke k, IReadOnlyList<Vector3> P, IReadOnlyList<int> part, IReadOnlyList<(int a, int b, int c)> tris, BodySurface on,
                                     BodySurface? hiddenIn = null, BodySurface? bigOf = null)
    {
        float topL = float.MinValue, topR = float.MinValue;
        float bigTopL = float.MinValue, bigTopR = float.MinValue;
        if (bigOf != null) foreach (var p in bigOf.P) { if (p.X >= 0) bigTopL = MathF.Max(bigTopL, p.Y); else bigTopR = MathF.Max(bigTopR, p.Y); }
        float botL = float.MaxValue, botR = float.MaxValue;
        foreach (var p in on.P)
        {
            if (p.X >= 0) { topL = MathF.Max(topL, p.Y); botL = MathF.Min(botL, p.Y); } else { topR = MathF.Max(topR, p.Y); botR = MathF.Min(botR, p.Y); }
        }
        if (botL == float.MaxValue) botL = botR; if (botR == float.MaxValue) botR = botL;
        if (topL == float.MinValue) topL = topR; if (topR == float.MinValue) topR = topL;
        float cover = MathF.Max(0f, k.Delta.Y);
        var need = new Dictionary<int, (float need, Vector3 dir)>();
        void Want(int i, float n, Vector3 dir) { if (!need.TryGetValue(i, out var o) || o.need < n) need[i] = (n, dir); }
        bool Clip(Vector3 q, out float n, out Vector3 dir)
        {
            n = 0; dir = Vector3.Zero;
            float top = q.X >= 0 ? topL : topR;
            if (k.Into ? q.Y > top || q.Y < (q.X >= 0 ? botL : botR) + 0.01f : q.Y < top - cover) return false;
            var (d, _, at, sn) = on.NearestDetail(q, 0.06f);
            if (d > 0.06f || sn.LengthSquared() < 0.5f) return false;
            sn = Vector3.Normalize(sn);
            float over = Vector3.Dot(q - at, sn);                 // outside the model (minus = inside)
            // Over: what's just under its surface comes out over it; deep inside (a sock's foot in the shoe) stays hidden
            if (!k.Into) { if (over >= k.Amount || over < -DeepInside) return false; n = k.Amount - over; dir = sn; }
            // Into: what pokes out of it (within reach: Delta.Y, 4 cm if unset) goes just inside
            else
            {
                // 0.2.58: a small loose bit of this piece (a buckle, a pull) poking out of it goes in from further, anywhere
                // (only above the top of its big pieces: a sole or heel cut into small pieces stays where it is)
                bool small = bigOf != null && q.Y > (q.X >= 0 ? bigTopL : bigTopR) && bigOf.NearestDetail(q, 0.002f).dist > 0.001f;
                if (over <= -k.Amount || over > (small ? 0.06f : k.Delta.Y > 0 ? k.Delta.Y : 0.04f)) return false;
                // only what's right over its surface - not past its edge (a shoe's toe beyond a sock's hem stays put)
                if (!small && over > 0.002f && Vector3.Dot(Vector3.Normalize(q - at), sn) < 0.8f) return false;
                // 0.2.57: and only onto the part of it you can see (a sock's foot hidden inside this shoe doesn't count)
                if (hiddenIn != null && !small)
                {
                    var (hd, _, hat, hn) = hiddenIn.NearestDetail(at, 0.03f);
                    if (hd <= 0.03f && hn.LengthSquared() > 0.5f && Vector3.Dot(at - hat, Vector3.Normalize(hn)) < 0.001f) return false;
                }
                n = over + k.Amount; dir = -sn;
            }
            return n > 0;
        }
        // a few rounds on the moved points (thin straps and tight curves need more than one), the moves added up per point.
        // 0.2.55: in parallel, and after the first round only round the points that moved (and their triangles)
        var mine = Enumerable.Range(0, P.Count).Where(i => k.Hits(part[i])).ToList();
        var myTris = tris.Where(t => k.Hits(part[t.a])).ToArray();
        var cur = P.ToArray();
        var total = new Vector3[P.Count];
        var active = new bool[P.Count]; foreach (int i in mine) active[i] = true;
        for (int round = 0, rounds = k.Into ? 3 : 10; round < rounds; round++)
        {
            need.Clear();
            var pts = mine.Where(i => active[i]).ToArray();
            var pr = new (bool hit, float n, Vector3 dir)[pts.Length];
            System.Threading.Tasks.Parallel.For(0, pts.Length, x => { pr[x].hit = Clip(cur[pts[x]], out pr[x].n, out pr[x].dir); });
            for (int x = 0; x < pts.Length; x++) if (pr[x].hit) Want(pts[x], pr[x].n, pr[x].dir);
            var ts = myTris.Where(t => active[t.a] || active[t.b] || active[t.c]).ToArray();
            var tr = new (bool hit, float n, Vector3 dir)[ts.Length];
            System.Threading.Tasks.Parallel.For(0, ts.Length, x =>
            {
                var (a, b, c) = ts[x];
                Vector3 pa = cur[a], pb = cur[b], pc = cur[c];
                foreach (var q in new[] { (pa + pb + pc) / 3f, (pa + pb) / 2f, (pb + pc) / 2f, (pc + pa) / 2f })
                    if (Clip(q, out var n, out var dir) && n > tr[x].n) tr[x] = (true, n, dir);
            });
            for (int x = 0; x < ts.Length; x++) if (tr[x].hit) { Want(ts[x].a, tr[x].n, tr[x].dir); Want(ts[x].b, tr[x].n, tr[x].dir); Want(ts[x].c, tr[x].n, tr[x].dir); }
            if (need.Count == 0) break;
            var step = new ShapeField(k.Soft, true);
            foreach (var (i, (n, dir)) in need) step.Add(cur[i], dir, n);
            Array.Clear(active);
            foreach (int i in mine)
            {
                var mv = step.At(cur[i]);
                if (mv == Vector3.Zero) continue;
                var t = total[i] + mv;
                if (t.Length() > MaxFit) { t = Vector3.Normalize(t) * MaxFit; mv = t - total[i]; }      // never flung far
                if (mv.LengthSquared() < 1e-10f) continue;
                cur[i] += mv; total[i] = t; active[i] = true;
            }
        }
        // 0.2.57: even the moves out over the cloth around (no ragged hem), keeping the most each spot needed
        if (!k.Into)
        {
            var nb = new Dictionary<int, List<int>>();
            void L(int x, int y) { if (!nb.TryGetValue(x, out var li)) nb[x] = li = new List<int>(); li.Add(y); }
            foreach (var (a, b, c) in myTris) { L(a, b); L(a, c); L(b, a); L(b, c); L(c, a); L(c, b); }
            for (int pass = 0; pass < 4; pass++)
            {
                var next = (Vector3[])total.Clone();
                foreach (int i in mine)
                {
                    if (!nb.TryGetValue(i, out var li)) continue;
                    Vector3 sum = total[i]; foreach (int j in li) sum += total[j];
                    var avg = sum / (li.Count + 1);
                    next[i] = avg.LengthSquared() > total[i].LengthSquared() ? avg : Vector3.Lerp(total[i], avg, 0.5f);
                }
                total = next;
            }
            foreach (int i in mine) if (total[i].Length() > MaxFit) total[i] = Vector3.Normalize(total[i]) * MaxFit;
        }
        // every point of the part goes in (still ones too), so the others' LODs follow their own spot exactly
        var fld = new ShapeField(MathF.Max(k.Soft, 0.005f), false);
        foreach (int i in mine) fld.Add(P[i], total[i], 0f);
        return fld;
    }

    /// <summary>0.2.66, hair mashups: an added hair section pushed out from the head's middle until it clears the rest of the
    /// hair under it (hair is thin two-sided sheets, so "outside" goes by the head, not the surface). Each loose strand moves
    /// smoothly as a whole - the most any of its points needs, fading over 3 cm - so nothing crumples. Bits deep under the
    /// other hair (more than 2.5 cm) stay where they are; no point moves more than 1.5 cm.</summary>
    public static ShapeField HairOver(Stroke k, IReadOnlyList<Vector3> P, IReadOnlyList<int> part, IReadOnlyList<(int a, int b, int c)> tris, Func<int, bool> isBase)
    {
        const float bin = 1.2f * MathF.PI / 180f, deep = 0.025f, cap = 0.015f, soft = 0.03f;
        float gap = MathF.Max(0.0005f, k.Amount);
        var basePts = Enumerable.Range(0, P.Count).Where(isBase).Select(i => P[i]).ToList();
        var fld = new ShapeField(0.005f, false);
        var mine = Enumerable.Range(0, P.Count).Where(i => k.Hits(part[i])).ToList();
        if (basePts.Count == 0 || mine.Count == 0) { foreach (int i in mine) fld.Add(P[i], Vector3.Zero, 0f); return fld; }
        var head = HairMashup.HeadOf(basePts, basePts.Max(p => p.Y));
        (int, int) Bin(Vector3 d) => ((int)MathF.Floor(MathF.Atan2(d.X, d.Z) / bin), (int)MathF.Floor(MathF.Asin(Math.Clamp(d.Y, -1f, 1f)) / bin));
        var shell = new Dictionary<(int, int), float>();
        foreach (var p in basePts)
        {
            var d = p - head; float rr = d.Length(); if (rr < 1e-4f) continue;
            var key = Bin(d / rr); if (!shell.TryGetValue(key, out var o) || o < rr) shell[key] = rr;
        }
        var need = new Dictionary<int, float>();
        foreach (int i in mine)
        {
            var d = P[i] - head; float rr = d.Length(); if (rr < 1e-4f) continue;
            var (a0, e0) = Bin(d / rr); float R = -1;
            for (int da = -1; da <= 1; da++) for (int de = -1; de <= 1; de++) if (shell.TryGetValue((a0 + da, e0 + de), out var o)) R = MathF.Max(R, o);
            if (R < 0 || R - rr > deep) continue;
            float n = Math.Clamp(R + gap - rr, 0f, cap);
            if (n > 0) need[i] = n;
        }
        // loose strands: joined by triangles and by points at one spot
        var up = new Dictionary<int, int>(); foreach (int i in mine) up[i] = i;
        int Find(int x) { while (up[x] != x) { up[x] = up[up[x]]; x = up[x]; } return x; }
        void Join(int a, int b) { if (!up.ContainsKey(a) || !up.ContainsKey(b)) return; a = Find(a); b = Find(b); if (a != b) up[a] = b; }
        foreach (var (a, b, c) in tris) { Join(a, b); Join(b, c); }
        var spot = new Dictionary<(int, int, int), int>();
        foreach (int i in mine)
        {
            var key = ((int)MathF.Round(P[i].X * 2e4f), (int)MathF.Round(P[i].Y * 2e4f), (int)MathF.Round(P[i].Z * 2e4f));
            if (spot.TryGetValue(key, out int o)) Join(i, o); else spot[key] = i;
        }
        var moves = new Vector3[P.Count];
        foreach (var g in mine.GroupBy(Find))
        {
            var src = g.Where(need.ContainsKey).ToArray();
            if (src.Length == 0) continue;
            var pts = g.ToArray();
            var mv = new float[pts.Length];
            System.Threading.Tasks.Parallel.For(0, pts.Length, x =>
            {
                float best = 0; var p = P[pts[x]];
                foreach (int j in src)
                {
                    float dd = (p - P[j]).Length(); if (dd >= soft) continue;
                    float t = dd / soft; best = MathF.Max(best, need[j] * (1 - t * t) * (1 - t * t));
                }
                mv[x] = best;
            });
            for (int x = 0; x < pts.Length; x++)
            {
                var d = P[pts[x]] - head;
                if (mv[x] > 0 && d.LengthSquared() > 1e-8f) moves[pts[x]] = Vector3.Normalize(d) * mv[x];
            }
        }
        foreach (int i in mine) fld.Add(P[i], moves[i], 0f);
        return fld;
    }

    /// <summary>0.2.35, Move strand: the whole loose piece under the brush (a strand, a lock) moves with the drag. Its top end
    /// (the root, on the scalp) stays put and it bends smoothly down to the spot that was grabbed; from there to the tip
    /// it moves the whole way. Everything else stays put, even strands lying right against it.</summary>
    public static ShapeField Strand(Stroke k, IReadOnlyList<Vector3> P, IReadOnlyList<int> part, IReadOnlyList<(int a, int b, int c)> tris)
    {
        var fld = new ShapeField(0.003f, false);
        int n = P.Count, seed = -1;
        float best = MathF.Max(k.Radius, 0.02f); best *= best;
        for (int i = 0; i < n; i++)
            if (k.Hits(part[i])) { float d = (P[i] - k.Center).LengthSquared(); if (d < best) { best = d; seed = i; } }
        if (seed < 0) return fld;
        // loose pieces: joined by their triangles, and by points at the same spot (a strand split at a seam stays one strand)
        var up = new int[n];
        for (int i = 0; i < n; i++) up[i] = i;
        int Find(int x) { while (up[x] != x) { up[x] = up[up[x]]; x = up[x]; } return x; }
        void Join(int a, int b) { a = Find(a); b = Find(b); if (a != b) up[a] = b; }
        foreach (var (a, b, c) in tris) { Join(a, b); Join(b, c); }
        var spot = new Dictionary<(int, int, int), int>();
        for (int i = 0; i < n; i++)
        {
            var key = ((int)MathF.Round(P[i].X * 20000), (int)MathF.Round(P[i].Y * 20000), (int)MathF.Round(P[i].Z * 20000));
            if (spot.TryGetValue(key, out int j)) Join(i, j); else spot[key] = i;
        }
        int root = Find(seed);
        var comp = new List<int>();
        float top = float.MinValue;
        for (int i = 0; i < n; i++) if (k.Hits(part[i]) && Find(i) == root) { comp.Add(i); top = MathF.Max(top, P[i].Y); }
        float span = MathF.Max(0.01f, top - P[seed].Y);
        var mine = new HashSet<int>(comp);
        foreach (int i in comp)
        {
            float t = Math.Clamp((top - P[i].Y) / span, 0f, 1f);
            fld.Add(P[i], k.Delta * (t * t * (3f - 2f * t) * k.Strength), 0f);
        }
        // the points around it that aren't part of it stay where they are (so a strand lying against it isn't dragged along)
        var near = new Dictionary<(int, int, int), bool>();
        foreach (int i in comp) near[fld.Cell(P[i])] = true;
        for (int i = 0; i < n; i++)
        {
            if (mine.Contains(i)) continue;
            var c = fld.Cell(P[i]);
            bool by = false;
            for (int dx = -1; dx <= 1 && !by; dx++) for (int dy = -1; dy <= 1 && !by; dy++) for (int dz = -1; dz <= 1 && !by; dz++)
                by = near.ContainsKey((c.Item1 + dx, c.Item2 + dy, c.Item3 + dz));
            if (by) fld.Add(P[i], Vector3.Zero, 0f);
        }
        return fld;
    }

    /// <summary>Smooth shape: the points under the brush move toward their neighbours' middle, then back out a little
    /// (twice each round, three rounds), so bumps even out but the cloth doesn't shrink onto the body.</summary>
    /// <summary>0.2.74: relax = the pull toward the neighbours only (no step back out), so curves flatten and the cloth shrinks
    /// a little, like the Relax in 3D programs.</summary>
    public static ShapeField Smooth(Stroke k, IReadOnlyList<Vector3> P, IReadOnlyList<int> part, IReadOnlyList<(int a, int b, int c)> tris, bool relax = false)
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
        int rounds = relax ? Math.Max(1, (int)MathF.Round(k.Strength * 2))    // 0.2.74: relax shrinks each round - gentle per dab
                           : Math.Max(3, 2 + (int)MathF.Round(k.Strength * 6));     // 0.2.47: up to 8 at full strength
        for (int round = 0; round < rounds; round++)
            foreach (float step in relax ? new[] { 0.3f } : new[] { 0.5f, -0.53f })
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

    /// <summary>0.2.74 Bridge: paint across a hollow - a cleft, a crease - and the cloth stretches straight over it.
    /// The points under the brush move toward their neighbours' middle, many rounds, but only ever outward along their own
    /// normal: a point in a dip rises, a point on a ridge stays. So it never sinks cloth into the body.</summary>
    public static ShapeField Bridge(Stroke k, IReadOnlyList<Vector3> P, IReadOnlyList<Vector3> N, IReadOnlyList<int> part, IReadOnlyList<(int a, int b, int c)> tris)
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
        var Q = new Vector3[n];
        for (int i = 0; i < n; i++) Q[i] = P[i];
        var next = new Vector3[n];
        int rounds = 10 + (int)MathF.Round(k.Strength * 30);
        for (int round = 0; round < rounds; round++)
        {
            for (int i = 0; i < n; i++)
            {
                next[i] = Q[i];
                if (fall[i] <= 0 || nb[i] is not { Count: > 0 } ns) continue;
                var avg = Vector3.Zero;
                foreach (int j in ns) avg += Q[j];
                avg /= ns.Count;
                var moved = Q[i] + (avg - Q[i]) * (0.5f * fall[i]);
                var nn = i < N.Count && N[i].LengthSquared() > 1e-12f ? Vector3.Normalize(N[i]) : Vector3.Zero;
                float lift = Vector3.Dot(moved - P[i], nn);
                next[i] = P[i] + nn * MathF.Max(0f, lift);          // only out, only along its normal (no sliding)
            }
            (Q, next) = (next, Q);
        }
        float pad2 = (k.Radius + fld._reach) * (k.Radius + fld._reach);
        for (int i = 0; i < n; i++)
        {
            if (fall[i] > 0) fld.Add(P[i], Q[i] - P[i], 0);
            else if (k.Hits(part[i]) && (P[i] - k.Center).LengthSquared() <= pad2) fld.Add(P[i], Vector3.Zero, 0);
        }
        return fld;
    }
}
