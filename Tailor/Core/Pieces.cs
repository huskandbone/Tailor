// Tailor - 0.3.1: loose pieces inside a part (a buckle, a strand, a button) picked and moved, turned or sized together, as in
// Blender. LoosePieces finds them in the file, PiecePicker is what's picked, PieceMove is one step (it's kept in a brush stroke, so
// Undo, Redo and projects have it already), PieceField is what that step does to every point.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading;

namespace Tailor.Core;

/// <summary>What picked pieces turn and size round.</summary>
public enum PiecePivot { Middle, Own, Last }

/// <summary>One step with picked pieces. Never changed once it's in a stroke: the next step is a new one.</summary>
public sealed class PieceMove
{
    /// <summary>The pieces, by a point of each: its part, its number there and where it is in the file (should the numbers ever change,
    /// the place still finds it). The picked ones first, in the order they were picked; then the matching ones on the other side.</summary>
    public int[] Part = Array.Empty<int>(), Seed = Array.Empty<int>(); public Vector3[] At = Array.Empty<Vector3>();
    /// <summary>How many of them are picked; and for each of the others, which of those it matches.</summary>
    public int Picked; public int[] TwinOf = Array.Empty<int>();
    public Vector3 Move, Rotate, Scale = Vector3.One;           // together, since they were picked
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public PiecePivot Pivot;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public float Soft;       // how far a shared edge eases out (metres)
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Stay;        // shared edges stay put
    /// <summary>In place of the step right before it (the same pieces, more of the move): only the last of such a run counts.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Instead;

    [JsonIgnore] public bool Nothing => Move == Vector3.Zero && Rotate == Vector3.Zero && Scale == Vector3.One;
    public PieceMove Copy() => (PieceMove)MemberwiseClone();
    /// <summary>The same picked ones (whatever comes along on the other side).</summary>
    public bool SamePicks(PieceMove o) => Picked == o.Picked && Part.AsSpan(0, Picked).SequenceEqual(o.Part.AsSpan(0, Picked)) && Seed.AsSpan(0, Picked).SequenceEqual(o.Seed.AsSpan(0, Picked));
    public bool SamePieces(PieceMove o) => Picked == o.Picked && Part.AsSpan().SequenceEqual(o.Part) && Seed.AsSpan().SequenceEqual(o.Seed);

    public string Key()
    {
        var sb = new StringBuilder(); for (int i = 0; i < Part.Length; i++) sb.Append(Part[i]).Append('.').Append(Seed[i]).Append(',');
        return sb.Append(Picked).Append(Move).Append(Rotate).Append(Scale).Append(Pivot).Append(Soft).Append(Stay).ToString();
    }

    /// <summary>Parts got other numbers: a piece of one that's gone goes too. Null when none are left.</summary>
    public PieceMove? Renumber(Func<int, int> to)
    {
        var keep = Enumerable.Range(0, Part.Length).Where(i => to(Part[i]) >= 0 && (i < Picked || to(Part[TwinOf[i - Picked]]) >= 0)).ToList();
        int own = keep.Count(i => i < Picked); if (own == 0) return null;
        var c = Copy(); c.Part = keep.Select(i => to(Part[i])).ToArray(); c.Seed = keep.Select(i => Seed[i]).ToArray(); c.At = keep.Select(i => At[i]).ToArray();
        c.Picked = own; c.TwinOf = keep.Where(i => i >= Picked).Select(i => keep.IndexOf(TwinOf[i - Picked])).ToArray(); return c;
    }

    /// <summary>What it does to a point, turning and sizing round pivot.</summary>
    public Matrix4x4 On(Vector3 pivot) => Matrix4x4.CreateTranslation(-pivot) * GizmoMath.Compose(Move, Rotate, Scale, pivot);
    /// <summary>The same seen in a mirror standing at x = c.</summary>
    public static Matrix4x4 Mirrored(Matrix4x4 t, float c)
    {
        var r = Matrix4x4.CreateScale(-1, 1, 1) * Matrix4x4.CreateTranslation(2 * c, 0, 0); return r * t * r;
    }
}

/// <summary>The loose pieces of a model: triangles joined by a point, or by points at the same spot (where the texture or the shading
/// is cut). All in the file's own places and numbers, which no edit changes.</summary>
public sealed class LoosePieces
{
    public sealed class Piece
    {
        public int No, Part, Seed;           // Seed: its lowest point number in the part
        public int[] Points = Array.Empty<int>(), Tris = Array.Empty<int>();      // in P, in Triangles
        public Vector3 Lo, Hi; public bool Skin;
        public Vector3 Mid => (Lo + Hi) / 2; public Vector3 Size => Hi - Lo;
    }

    public readonly List<Piece> All = new();
    public Vector3[] P = Array.Empty<Vector3>(); public int[] PartOf = Array.Empty<int>(), PointOf = Array.Empty<int>(), Of = Array.Empty<int>();     // Of: a point's piece, -1 for none
    public (int a, int b, int c)[] Triangles = Array.Empty<(int, int, int)>();
    int[] _off = Array.Empty<int>(), _count = Array.Empty<int>(), _spot = Array.Empty<int>(); int _spots;
    public const float SameSpot = 0.00005f;

    public int Index(int part, int v) => part >= 0 && part < _off.Length && v >= 0 && v < _count[part] ? _off[part] + v : -1;
    /// <summary>The piece a point belongs to, or null.</summary>
    public Piece? At(int part, int v) => Index(part, v) is var i and >= 0 && Of[i] >= 0 ? All[Of[i]] : null;

    static Vector3[] Points(MdlFile m, int mi)
    {
        var pe = m.Element(mi, VUsage.Position); var r = new Vector3[pe == null ? 0 : m.Meshes[mi].VertexCount];
        for (int v = 0; v < r.Length; v++) { var q = m.ReadVec(mi, pe!, v); r[v] = new Vector3(q.X, q.Y, q.Z); } return r;
    }

    static int Find(int[] root, int a) { while (root[a] != a) a = root[a] = root[root[a]]; return a; }

    /// <summary>Which points are one: a root per point (triangles, the same spot, and the points a shape the game swaps in uses).</summary>
    static int[] Join(MdlFile m, int mi, Vector3[] P, ushort[] idx, CancellationToken ct = default)
    {
        int n = P.Length; var root = new int[n]; for (int i = 0; i < n; i++) root[i] = i; void One(int a, int b) { a = Find(root, a); b = Find(root, b); if (a != b) root[Math.Max(a, b)] = Math.Min(a, b); }
        for (int t = 0; t + 2 < idx.Length; t += 3) if (Good(idx, t, n)) { One(idx[t], idx[t + 1]); One(idx[t], idx[t + 2]); }
        Near(P, SameSpot, One, ct);
        foreach (var sh in m.Shapes) foreach (var (a, b) in m.ShapeTargets(sh.Name, mi)) if (a < n && b < n) One(a, b);
        return root;
    }

    static bool Good(ushort[] idx, int t, int n) => idx[t] < n && idx[t + 1] < n && idx[t + 2] < n && idx[t] != idx[t + 1] && idx[t + 1] != idx[t + 2] && idx[t] != idx[t + 2];

    /// <summary>Joins every two points no further apart than eps, straight away or through others between them (pair may leave out ones that
    /// are joined by then). 0.3.2: quick however many points lie on one spot, or close around it.</summary>
    static void Near(IReadOnlyList<Vector3> P, float eps, Action<int, int> pair, CancellationToken ct = default)
    {
        // small cubes in which any two points are near enough; one of them stands for the rest
        double cell = eps * 0.57; var cubes = new Dictionary<(long, long, long), int>(); var at = new List<(long x, long y, long z)>(); var next = new int[P.Count]; var first = new List<int>(); var far = new Dictionary<Vector3, int>();
        for (int i = 0; i < P.Count; i++)
        {
            if ((i & 1023) == 0) ct.ThrowIfCancellationRequested(); var p = P[i]; next[i] = -1; if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) continue;
            if (!Reach.Ok(p)) { if (!far.TryAdd(p, i)) pair(far[p], i); continue; }      // (that far off, two points are one only when they're the same)
            var k = ((long)Math.Floor(p.X / cell), (long)Math.Floor(p.Y / cell), (long)Math.Floor(p.Z / cell));
            if (cubes.TryGetValue(k, out int c)) { pair(first[c], i); next[i] = first[c]; first[c] = i; } else { cubes[k] = at.Count; at.Add(k); first.Add(i); }
        }
        // cubes near each other: found through bigger ones, eight across
        const int Big = 8; var big = new Dictionary<(long, long, long), List<int>>(); static long B(long v) => v >> 3; for (int c = 0; c < at.Count; c++) { var k = (B(at[c].x), B(at[c].y), B(at[c].z)); (big.TryGetValue(k, out var l) ? l : big[k] = new()).Add(c); }
        var root = new int[at.Count]; for (int c = 0; c < root.Length; c++) root[c] = c; float e2 = eps * eps;
        void Meet(int c, int d)
        {
            if (Find(root, c) is var rc && Find(root, d) is var rd && rc == rd) return; int n = 0;
            for (int i = first[c]; i >= 0; i = next[i]) for (int j = first[d]; j >= 0; j = next[j])
            {
                if ((++n & 4095) == 0) ct.ThrowIfCancellationRequested();
                if ((P[i] - P[j]).LengthSquared() <= e2) { pair(i, j); root[Math.Max(rc, rd)] = Math.Min(rc, rd); return; }
            }
        }
        var ks = new (long, long, long)[Big];
        for (int c = 0; c < at.Count; c++)
        {
            if ((c & 255) == 0) ct.ThrowIfCancellationRequested(); var (x, y, z) = at[c]; int many = 0, nk = 0;
            for (long i = B(x - 2); i <= B(x + 2); i++) for (long j = B(y - 2); j <= B(y + 2); j++) for (long k = B(z - 2); k <= B(z + 2); k++) if (big.TryGetValue((i, j, k), out var l)) { ks[nk++] = (i, j, k); many += l.Count; }
            if (many == 1) continue;
            if (many > 125) { for (long i = x - 2; i <= x + 2; i++) for (long j = y - 2; j <= y + 2; j++) for (long k = z - 2; k <= z + 2; k++) if (cubes.TryGetValue((i, j, k), out int d) && d > c) Meet(c, d); }
            else for (int q = 0; q < nk; q++) foreach (int d in big[ks[q]]) if (d > c && Math.Abs(at[d].x - x) <= 2 && Math.Abs(at[d].y - y) <= 2 && Math.Abs(at[d].z - z) <= 2) Meet(c, d);
        }
    }

    public static LoosePieces Read(MdlFile m, Func<int, bool>? stays = null, CancellationToken ct = default)
    {
        var r = new LoosePieces(); var P = new List<Vector3>(); var part = new List<int>(); var no = new List<int>(); var of = new List<int>(); var tr = new List<(int, int, int)>();
        var lm = m.LodMeshes(0).ToList(); r._off = new int[lm.Count]; r._count = new int[lm.Count];
        for (int k = 0; k < lm.Count; k++)
        {
            ct.ThrowIfCancellationRequested();
            int mi = lm[k], off = P.Count; var p = Points(m, mi); var idx = m.ReadIndices(mi); r._off[k] = off; r._count[k] = p.Length; if (p.Length == 0) continue;
            var root = Join(m, mi, p, idx, ct); var tris = new Dictionary<int, List<int>>(); var pts = new Dictionary<int, List<int>>();
            for (int t = 0; t + 2 < idx.Length; t += 3) if (Good(idx, t, p.Length)) { int q = Find(root, idx[t]); (tris.TryGetValue(q, out var l) ? l : tris[q] = new()).Add(tr.Count); tr.Add((off + idx[t], off + idx[t + 1], off + idx[t + 2])); }
            var name = new Dictionary<int, int>(); bool skin = stays != null ? stays(mi) : BodySurface.StaysPut(m, mi);
            for (int v = 0; v < p.Length; v++)
            {
                int q = Find(root, v); P.Add(p[v]); part.Add(k); no.Add(v); if (!tris.ContainsKey(q)) { of.Add(-1); continue; }
                if (!name.TryGetValue(q, out int x)) { name[q] = x = r.All.Count; r.All.Add(new Piece { No = x, Part = k, Seed = v, Skin = skin, Tris = tris[q].ToArray(), Lo = p[v], Hi = p[v] }); pts[x] = new(); }
                of.Add(x); pts[x].Add(off + v); var pc = r.All[x]; if (!Reach.Ok(pc.Lo)) pc.Lo = pc.Hi = p[v]; else if (Reach.Ok(p[v])) { pc.Lo = Vector3.Min(pc.Lo, p[v]); pc.Hi = Vector3.Max(pc.Hi, p[v]); }
            }
            foreach (var (x, l) in pts) r.All[x].Points = l.ToArray();
        }
        r.P = P.ToArray(); r.PartOf = part.ToArray(); r.PointOf = no.ToArray(); r.Of = of.ToArray(); r.Triangles = tr.ToArray();
        // points at one spot, over all the parts
        ct.ThrowIfCancellationRequested(); var at = Enumerable.Range(0, r.P.Length).ToArray(); Near(r.P, SameSpot * 2, (a, b) => { a = Find(at, a); b = Find(at, b); if (a != b) at[Math.Max(a, b)] = Math.Min(a, b); }, ct);
        r._spot = new int[at.Length]; for (int i = 0; i < at.Length; i++) { int q = Find(at, i); r._spot[i] = q == i ? r._spots++ : r._spot[q]; }
        return r;
    }

    /// <summary>The pieces a step is about, by its points (or, where the numbers changed, by their places); null where one is gone.</summary>
    public Piece?[] Named(PieceMove k) => Enumerable.Range(0, k.Part.Length).Select(i =>
    {
        var at = k.At[i]; int x = Index(k.Part[i], k.Seed[i]); if (x >= 0 && Of[x] >= 0 && (P[x] - at).LengthSquared() < 1e-8f) return All[Of[x]];
        float best = 1e-8f; Piece? hit = null; for (int j = 0; j < P.Length; j++) { float d = (P[j] - at).LengthSquared(); if (d < best && Of[j] >= 0) { best = d; hit = All[Of[j]]; } } return hit;
    }).ToArray();

    /// <summary>The matching piece on the other side (x is left / right): about as big, about as many points, where a mirror puts it.</summary>
    public Piece? Twin(Piece a)
    {
        if (MathF.Abs(a.Mid.X) < 0.001f || (a.Lo.X < -0.001f && a.Hi.X > 0.001f && MathF.Abs(a.Mid.X) < a.Size.X * 0.25f)) return null;
        var want = new Vector3(-a.Mid.X, a.Mid.Y, a.Mid.Z); float big = a.Size.Length(), near = MathF.Max(0.002f, big * 0.08f), best = near; Piece? hit = null;
        foreach (var b in All)
        {
            if (b == a || b.Skin || (b.Mid - want).Length() is var d && d >= best) continue;
            var s = b.Size - a.Size; float off = MathF.Max(0.001f, big * 0.1f); if (MathF.Abs(s.X) > off || MathF.Abs(s.Y) > off || MathF.Abs(s.Z) > off) continue;
            if (Math.Abs(b.Points.Length - a.Points.Length) > 2 + a.Points.Length / 5) continue; best = d; hit = b;
        }
        return hit;
    }

    /// <summary>The pieces that touch any of these: the surfaces no further apart than near. (Triangles with a point out of reach don't count.)</summary>
    public List<Piece> Touching(IReadOnlyCollection<int> of, float near, CancellationToken ct = default)
    {
        var res = new List<Piece>(); if (of.Count == 0) return res; near = MathF.Max(near, 1e-5f); var on = new HashSet<int>(of); var e = new Vector3(near); Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        foreach (int x in on) { lo = Vector3.Min(lo, All[x].Lo - e); hi = Vector3.Max(hi, All[x].Hi + e); }
        bool Meets(Vector3 a, Vector3 b, Vector3 c, Vector3 d) => a.X <= d.X && b.X >= c.X && a.Y <= d.Y && b.Y >= c.Y && a.Z <= d.Z && b.Z >= c.Z;
        // the picked triangles in small cubes; a cube a little bigger than most of them
        var mine = on.SelectMany(x => All[x].Tris).ToArray(); float cell = MathF.Max(near * 2, 0.004f); var grid = new Dictionary<(int, int, int), List<int>>(); int C(float v) => (int)MathF.Floor(v / cell); long Cubes(Vector3 l, Vector3 h) => Reach.Cubes((C(l.X), C(l.Y), C(l.Z)), (C(h.X), C(h.Y), C(h.Z))); var wide = new List<int>();
        foreach (int t in mine)
        {
            ct.ThrowIfCancellationRequested(); var (a, b, c) = Triangles[t]; if (!Reach.Ok(P[a], P[b], P[c])) continue; var l = Vector3.Min(P[a], Vector3.Min(P[b], P[c])) - e; var h = Vector3.Max(P[a], Vector3.Max(P[b], P[c])) + e;
            if (Cubes(l, h) > 400) { wide.Add(t); continue; }
            for (int x = C(l.X); x <= C(h.X); x++) for (int y = C(l.Y); y <= C(h.Y); y++) for (int z = C(l.Z); z <= C(h.Z); z++) (grid.TryGetValue((x, y, z), out var g) ? g : grid[(x, y, z)] = new()).Add(t);
        }
        float n2 = near * near; bool Hit(int t, Vector3 p) { var (a, b, c) = Triangles[t]; return (Closest(p, P[a], P[b], P[c]) - p).LengthSquared() <= n2; }
        var minePts = on.SelectMany(x => All[x].Points).Where(i => Reach.Ok(P[i])).ToArray(); var ptGrid = new Dictionary<(int, int, int), List<int>>(); foreach (int i in minePts) { var k = (C(P[i].X), C(P[i].Y), C(P[i].Z)); (ptGrid.TryGetValue(k, out var g) ? g : ptGrid[k] = new()).Add(i); }
        foreach (var b in All)
        {
            ct.ThrowIfCancellationRequested(); if (on.Contains(b.No) || !Meets(b.Lo, b.Hi, lo, hi)) continue; bool hit = false;
            foreach (int i in b.Points) { if (!Reach.Ok(P[i])) continue; if (wide.Count > 0) ct.ThrowIfCancellationRequested(); if (grid.TryGetValue((C(P[i].X), C(P[i].Y), C(P[i].Z)), out var g) && g.Any(t => Hit(t, P[i])) || wide.Any(t => Hit(t, P[i]))) { hit = true; break; } }
            if (!hit) foreach (int t in b.Tris)
            {
                ct.ThrowIfCancellationRequested(); var (x0, y0, z0) = Triangles[t]; if (!Reach.Ok(P[x0], P[y0], P[z0])) continue; var l = Vector3.Min(P[x0], Vector3.Min(P[y0], P[z0])) - e; var h = Vector3.Max(P[x0], Vector3.Max(P[y0], P[z0])) + e; if (!Meets(l, h, lo, hi)) continue;
                if (Cubes(l, h) > ptGrid.Count) { if (minePts.Any(i => Hit(t, P[i]))) { hit = true; break; } continue; }
                for (int x = C(l.X); x <= C(h.X) && !hit; x++) for (int y = C(l.Y); y <= C(h.Y) && !hit; y++) for (int z = C(l.Z); z <= C(h.Z) && !hit; z++) if (ptGrid.TryGetValue((x, y, z), out var g) && g.Any(i => Hit(t, P[i]))) hit = true;
                if (hit) break;
            }
            if (hit) res.Add(b);
        }
        return res;
    }

    /// <summary>The spot of a triangle nearest to p.</summary>
    static Vector3 Closest(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 ab = b - a, ac = c - a, ap = p - a; float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap); if (d1 <= 0 && d2 <= 0) return a;
        var bp = p - b; float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp); if (d3 >= 0 && d4 <= d3) return b;
        float vc = d1 * d4 - d3 * d2; if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + ab * (d1 / (d1 - d3));
        var cp = p - c; float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp); if (d6 >= 0 && d5 <= d6) return c;
        float vb = d5 * d2 - d1 * d6; if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + ac * (d2 / (d2 - d6));
        float va = d3 * d6 - d5 * d4; if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return b + (c - b) * ((d4 - d3) / (d4 - d3 + (d5 - d6)));
        float s = va + vb + vc; return MathF.Abs(s) < 1e-30f ? a : a + ab * (vb / s) + ac * (vc / s);
    }

    /// <summary>Whether any of these is joined (points at the same spot) to a piece that isn't one of them.</summary>
    public bool Joined(IReadOnlyCollection<int> of)
    {
        var on = new HashSet<int>(of); var mine = new HashSet<int>(on.SelectMany(x => All[x].Points).Select(i => _spot[i])); for (int i = 0; i < P.Length; i++) if (Of[i] >= 0 && !on.Contains(Of[i]) && mine.Contains(_spot[i])) return true; return false;
    }

    // ------------------------------------------------------------------ who comes along
    /// <summary>How much of a step each point takes (0 - 1) and whose: at a spot shared with something that isn't picked, either that comes
    /// along and fades out over soft, or (stay) it stays and the picked piece eases in. A spot shared with skin or a locked part always stays.</summary>
    public (float[] share, int[] whose) Shares(IReadOnlyList<Piece?> pieces, float soft, bool stay, Func<int, bool> still, CancellationToken ct = default)
    {
        var share = new float[P.Length]; var whose = new int[P.Length]; Array.Fill(whose, -1); var by = new int[All.Count]; Array.Fill(by, -1);
        for (int i = pieces.Count - 1; i >= 0; i--) if (pieces[i] is { } x && !x.Skin && !still(x.Part)) by[x.No] = i;
        bool Fixed(int i) => still(PartOf[i]) || (Of[i] >= 0 && All[Of[i]].Skin); bool Picked(int i) => Of[i] >= 0 && by[Of[i]] >= 0;
        var pick = new int[_spots]; Array.Fill(pick, -1); var hold = new bool[_spots]; var other = new bool[_spots];
        for (int i = 0; i < P.Length; i++) { int s = _spot[i]; if (Picked(i)) { if (pick[s] < 0) pick[s] = by[Of[i]]; } else if (Of[i] >= 0) { if (Fixed(i)) hold[s] = true; else other[s] = true; } }
        bool shared = false, held = false; for (int s = 0; s < _spots; s++) if (pick[s] >= 0) { shared |= other[s]; held |= hold[s] || (stay && other[s]); }
        if (stay) for (int s = 0; s < _spots; s++) if (pick[s] >= 0 && other[s]) hold[s] = true;
        for (int i = 0; i < P.Length; i++) if (Picked(i)) { share[i] = 1; whose[i] = by[Of[i]]; }
        if (!(shared || held)) return (share, whose);
        float Ease(float d) { if (soft <= 0) return d > 0 ? 1 : 0; float t = Math.Clamp(d / soft, 0, 1); return t * t * (3 - 2 * t); }
        if (!stay && shared)
        {
            var (d, from) = Walk(s => pick[s] >= 0 && other[s], s => pick[s], i => !Picked(i) && !Fixed(i), soft, ct);
            for (int i = 0; i < P.Length; i++) { if (Picked(i) || Fixed(i) || Of[i] < 0) continue; int s = _spot[i]; if (from[s] >= 0) { share[i] = 1 - Ease(d[s]); whose[i] = from[s]; } }
        }
        bool any = false; for (int i = 0; i < P.Length && !any; i++) any = share[i] > 0 && hold[_spot[i]];
        if (any)
        {
            var (d, _) = Walk(s => hold[s], _ => 0, i => share[i] > 0, soft, ct); for (int i = 0; i < P.Length; i++) if (share[i] > 0) share[i] *= Ease(d[_spot[i]]);
        }
        return (share, whose);
    }

    /// <summary>How far each spot is from the nearest start, along the triangles whose points all pass; only out to reach.</summary>
    (float[] d, int[] from) Walk(Func<int, bool> start, Func<int, int> name, Func<int, bool> pass, float reach, CancellationToken ct)
    {
        var d = new float[_spots]; Array.Fill(d, float.MaxValue); var from = new int[_spots]; Array.Fill(from, -1); var next = new Dictionary<int, List<(int, float)>>();
        void Link(int a, int b) { int x = _spot[a], y = _spot[b]; if (x == y) return; float l = (P[a] - P[b]).Length(); (next.TryGetValue(x, out var g) ? g : next[x] = new()).Add((y, l)); (next.TryGetValue(y, out g) ? g : next[y] = new()).Add((x, l)); }
        foreach (var (a, b, c) in Triangles) if (pass(a) && pass(b) && pass(c)) { Link(a, b); Link(b, c); Link(c, a); }
        ct.ThrowIfCancellationRequested(); var q = new PriorityQueue<int, float>(); for (int s = 0; s < _spots; s++) if (start(s)) { d[s] = 0; from[s] = name(s); q.Enqueue(s, 0); }
        while (q.TryDequeue(out int s, out float at)) { if (at > d[s] || at > reach || !next.TryGetValue(s, out var l)) continue; foreach (var (n, w) in l) if (at + w < d[n]) { d[n] = at + w; from[n] = from[s]; q.Enqueue(n, at + w); } }
        return (d, from);
    }

    // ------------------------------------------------------------------ picking on the screen
    /// <summary>The pieces in a box on the screen: the ones with at least half their points in it - only those that can be seen there, unless
    /// through. Depth 0: a point that's not to be seen at all. index: a point of the picture's list to one of P.</summary>
    public HashSet<int> InBox(IReadOnlyList<Vector2> screen, IReadOnlyList<float> depth, Vector2 a, Vector2 b, bool through, Func<Piece, bool>? skip = null, CancellationToken ct = default)
    {
        var lo = Vector2.Min(a, b); var hi = Vector2.Max(a, b); var res = new HashSet<int>(); bool In(int i) => depth[i] > 0 && screen[i].X >= lo.X && screen[i].X <= hi.X && screen[i].Y >= lo.Y && screen[i].Y <= hi.Y;
        foreach (var x in All) { if (x.Skin || (skip != null && skip(x))) continue; int n = 0; foreach (int i in x.Points) if (In(i)) n++; if (n > 0 && 2 * n >= x.Points.Length) res.Add(x.No); }
        if (through || res.Count == 0) return res;
        var seen = See(screen, depth, lo, hi, skip, ct); res.IntersectWith(seen); return res;
    }

    /// <summary>The pieces that show in a box on the screen (nothing of the piece itself in front of all of them).</summary>
    public HashSet<int> See(IReadOnlyList<Vector2> screen, IReadOnlyList<float> depth, Vector2 lo, Vector2 hi, Func<Piece, bool>? skip = null, CancellationToken ct = default)
    {
        float big = MathF.Max(hi.X - lo.X, hi.Y - lo.Y), k = big > 700 ? 700 / big : 1; int w = Math.Max(1, (int)MathF.Ceiling((hi.X - lo.X) * k)), h = Math.Max(1, (int)MathF.Ceiling((hi.Y - lo.Y) * k));
        var z = new float[w * h]; Array.Fill(z, float.MaxValue); var id = new int[w * h]; Array.Fill(id, -1); int n = 0;
        foreach (var x in All)
        {
            if (skip != null && skip(x)) continue;
            foreach (int t in x.Tris)
            {
                if ((++n & 8191) == 0) ct.ThrowIfCancellationRequested(); var (i, j, l) = Triangles[t]; if (depth[i] <= 0 || depth[j] <= 0 || depth[l] <= 0) continue;
                Vector2 A = (screen[i] - lo) * k, B = (screen[j] - lo) * k, C = (screen[l] - lo) * k; float x0 = MathF.Min(A.X, MathF.Min(B.X, C.X)), x1 = MathF.Max(A.X, MathF.Max(B.X, C.X)), y0 = MathF.Min(A.Y, MathF.Min(B.Y, C.Y)), y1 = MathF.Max(A.Y, MathF.Max(B.Y, C.Y));
                if (x1 < 0 || y1 < 0 || x0 > w || y0 > h) continue; float d = (B.X - A.X) * (C.Y - A.Y) - (C.X - A.X) * (B.Y - A.Y);
                void Put(int px, int py, float dz) { if (px < 0 || py < 0 || px >= w || py >= h) return; int o = py * w + px; if (dz < z[o]) { z[o] = dz; id[o] = x.No; } }
                Put((int)A.X, (int)A.Y, depth[i]); if (MathF.Abs(d) < 1e-6f) continue;       // (a tiny piece still gets its pixel)
                for (int py = Math.Max(0, (int)y0); py <= Math.Min(h - 1, (int)y1); py++) for (int px = Math.Max(0, (int)x0); px <= Math.Min(w - 1, (int)x1); px++)
                {
                    float fx = px + 0.5f, fy = py + 0.5f, v = ((fx - A.X) * (C.Y - A.Y) - (C.X - A.X) * (fy - A.Y)) / d, u = ((B.X - A.X) * (fy - A.Y) - (fx - A.X) * (B.Y - A.Y)) / d; if (v < 0 || u < 0 || u + v > 1) continue;
                    Put(px, py, 1 / ((1 - u - v) / depth[i] + v / depth[j] + u / depth[l]));
                }
            }
        }
        var res = new HashSet<int>(id); res.Remove(-1); return res;
    }

    /// <summary>The pieces under one place on the screen, the nearest first (then the ones behind it).</summary>
    public List<int> Under(IReadOnlyList<Vector2> screen, IReadOnlyList<float> depth, Vector2 at, Func<Piece, bool>? skip = null)
    {
        var hit = new Dictionary<int, float>();
        foreach (var x in All)
        {
            if (skip != null && skip(x)) continue;
            foreach (int t in x.Tris)
            {
                var (i, j, l) = Triangles[t]; if (depth[i] <= 0 || depth[j] <= 0 || depth[l] <= 0) continue; Vector2 A = screen[i], B = screen[j], C = screen[l];
                if (MathF.Min(A.X, MathF.Min(B.X, C.X)) > at.X || MathF.Max(A.X, MathF.Max(B.X, C.X)) < at.X || MathF.Min(A.Y, MathF.Min(B.Y, C.Y)) > at.Y || MathF.Max(A.Y, MathF.Max(B.Y, C.Y)) < at.Y) continue;
                float d = (B.X - A.X) * (C.Y - A.Y) - (C.X - A.X) * (B.Y - A.Y); if (MathF.Abs(d) < 1e-6f) continue;
                float v = ((at.X - A.X) * (C.Y - A.Y) - (C.X - A.X) * (at.Y - A.Y)) / d, u = ((B.X - A.X) * (at.Y - A.Y) - (at.X - A.X) * (B.Y - A.Y)) / d; if (v < 0 || u < 0 || u + v > 1) continue;
                float z = 1 / ((1 - u - v) / depth[i] + v / depth[j] + u / depth[l]); if (!hit.TryGetValue(x.No, out float o) || z < o) hit[x.No] = z;
            }
        }
        return hit.OrderBy(x => x.Value).Select(x => x.Key).ToList();
    }

    // ------------------------------------------------------------------ the other levels of detail
    /// <summary>What a step does on a far-away model of a part: each of its loose pieces goes with the one it lies on in the finest.</summary>
    internal (float[] share, int[] whose) OnFar(MdlFile m, int mi, int part, float[] share, int[] whose)
    {
        var p = Points(m, mi); var s = new float[p.Length]; var w = new int[p.Length]; Array.Fill(w, -1); if (p.Length == 0 || part >= _off.Length || _count[part] == 0) return (s, w);
        const float cell = 0.01f; var grid = new Dictionary<(int, int, int), List<int>>(); (int, int, int) In(Vector3 q) => ((int)MathF.Floor(q.X / cell), (int)MathF.Floor(q.Y / cell), (int)MathF.Floor(q.Z / cell));
        for (int i = _off[part]; i < _off[part] + _count[part]; i++) if (Of[i] >= 0) (grid.TryGetValue(In(P[i]), out var g) ? g : grid[In(P[i])] = new()).Add(i);
        var bySelf = Enumerable.Range(0, All.Count).Where(x => All[x].Part == part).ToDictionary(x => x, x => All[x].Points);
        int Best(Vector3 q, int only)
        {
            if (only >= 0 && bySelf[only].Length < 64) return bySelf[only].MinBy(i => (P[i] - q).LengthSquared());
            var c = In(q); int hit = -1; float b = float.MaxValue;
            for (int r = 1; r <= 8 && hit < 0; r *= 2) for (int x = -r; x <= r; x++) for (int y = -r; y <= r; y++) for (int z = -r; z <= r; z++) if (grid.TryGetValue((c.Item1 + x, c.Item2 + y, c.Item3 + z), out var g)) foreach (int i in g) if ((only < 0 || Of[i] == only) && (P[i] - q).LengthSquared() is var d && d < b) { b = d; hit = i; }
            return hit;
        }
        var root = Join(m, mi, p, m.ReadIndices(mi)); var votes = new Dictionary<int, Dictionary<int, int>>(); for (int v = 0; v < p.Length; v++) if (Best(p[v], -1) is var i and >= 0) { var d = votes.TryGetValue(Find(root, v), out var g) ? g : votes[Find(root, v)] = new(); d[Of[i]] = d.GetValueOrDefault(Of[i]) + 1; }
        var goes = votes.ToDictionary(x => x.Key, x => x.Value.OrderByDescending(y => y.Value).ThenBy(y => y.Key).First().Key);
        for (int v = 0; v < p.Length; v++) if (goes.TryGetValue(Find(root, v), out int to) && Best(p[v], to) is var i and >= 0) { s[v] = share[i]; w[v] = whose[i]; }
        return (s, w);
    }
}

/// <summary>What one step does to every point of the file, by the point's number (pieces that lie on each other can go different ways).</summary>
public sealed class PieceField
{
    readonly Dictionary<int, (float[] share, int[] whose)> _on = new(); Matrix4x4[] _t = Array.Empty<Matrix4x4>();
    public Stand Before = new(); public Vector3 Pivot => Before.Pivot;      // where they were before the step, and what they turned round
    public int Points, Missing, Held;     // points moved (finest model), pieces that aren't in the file any more, pieces that couldn't move at all
    public bool Touches(int mesh) => _on.ContainsKey(mesh);
    public float Share(int mesh, int v) => _on.TryGetValue(mesh, out var x) && v < x.share.Length ? x.share[v] : 0;

    public Vector3 Move(int mesh, int v, Vector3 q)
    {
        if (!_on.TryGetValue(mesh, out var x) || v >= x.share.Length || x.share[v] <= 0) return q; var to = Vector3.Transform(q, _t[x.whose[v]]); return x.share[v] >= 1 ? to : q + (to - q) * x.share[v];
    }
    /// <summary>How directions at that point turn and stretch.</summary>
    public Matrix4x4 Turn(int mesh, int v)
    {
        if (!_on.TryGetValue(mesh, out var x) || v >= x.share.Length || x.share[v] <= 0) return Matrix4x4.Identity; var t = _t[x.whose[v]]; t.M41 = t.M42 = t.M43 = 0; return x.share[v] >= 1 ? t : Matrix4x4.Lerp(Matrix4x4.Identity, t, x.share[v]);
    }
    /// <summary>A normal goes by the turn and the stretch the other way round, a tangent by them as they are.</summary>
    public static Vector3 Direction(Vector3 d, in Matrix4x4 turn, bool normal)
    {
        if (turn.IsIdentity) return d; var t = turn; if (normal) { if (!Matrix4x4.Invert(turn, out var i)) return d; t = Matrix4x4.Transpose(i); t.M14 = t.M24 = t.M34 = 0; }
        var r = Vector3.TransformNormal(d, t); float l = r.Length(); return l > 1e-9f && float.IsFinite(l) ? r / l * d.Length() : d;
    }

    /// <param name="now">Where a point (part, number) is when the step comes: after the moves, the refit and the brushes before it.</param>
    /// <param name="still">Parts that stay as they are (locked).</param>
    public static PieceField Make(MdlFile m, LoosePieces lp, PieceMove k, Func<int, int, Vector3> now, Func<int, bool> still, CancellationToken ct = default)
    {
        var f = new PieceField(); var pc = lp.Named(k); f.Missing = pc.Take(k.Picked).Count(x => x == null); var here = pc.Take(k.Picked).Where(x => x != null).ToList(); if (here.Count == 0) return f;
        f.Before = StandOf(lp, k, pc, now); f._t = Turns(k, f.Before);
        var (share, whose) = lp.Shares(pc, k.Soft, k.Stay, still, ct); f.Points = share.Count(x => x > 0); f.Held = here.Count(x => x!.Points.All(i => share[i] <= 0));
        int part = 0; foreach (int mi in m.LodMeshes(0))
        {
            int n = part++, at = lp.Index(n, 0); if (at < 0) continue; int c = m.Meshes[mi].VertexCount; var s = share.AsSpan(at, c); if (s.IndexOfAnyExcept(0f) < 0) continue; f._on[mi] = (s.ToArray(), whose.AsSpan(at, c).ToArray());
        }
        var moved = f._on.Keys.ToHashSet(); var parts = m.LodMeshes(0).Select((mi, i) => (mi, i)).Where(x => moved.Contains(x.mi)).Select(x => x.i).ToList();
        for (int l = 1; l < m.LodCount; l++) { var lm = m.LodMeshes(l).ToList(); foreach (int n in parts) if (n < lm.Count) { ct.ThrowIfCancellationRequested(); var (s, w) = lp.OnFar(m, lm[n], n, share, whose); if (s.Any(x => x > 0)) f._on[lm[n]] = (s, w); } }
        return f;
    }

    /// <summary>Where the pieces are before a step: all that's needed to say what any move of them does.</summary>
    public sealed class Stand { public Vector3 Pivot; public Vector3[] Mid = Array.Empty<Vector3>(); public bool[] Here = Array.Empty<bool>(); public float Mirror; }

    public static Stand StandOf(LoosePieces lp, PieceMove k, LoosePieces.Piece?[] pc, Func<int, int, Vector3> now)
    {
        var box = pc.Select(x =>
        {
            if (x == null) return default; Vector3 lo = new(float.MaxValue), hi = new(float.MinValue); foreach (int i in x.Points) { var q = now(lp.PartOf[i], lp.PointOf[i]); lo = Vector3.Min(lo, q); hi = Vector3.Max(hi, q); } return (lo, hi);
        }).ToArray();
        var r = new Stand { Mid = box.Select(b => (b.lo + b.hi) / 2).ToArray(), Here = pc.Select(x => x != null).ToArray() }; var own = Enumerable.Range(0, k.Picked).Where(i => r.Here[i]).ToList(); if (own.Count == 0) return r;
        r.Pivot = k.Pivot == PiecePivot.Last ? r.Mid[own[^1]] : (own.Aggregate(new Vector3(float.MaxValue), (a, i) => Vector3.Min(a, box[i].lo)) + own.Aggregate(new Vector3(float.MinValue), (a, i) => Vector3.Max(a, box[i].hi))) / 2;
        // where the mirror stands: between the pieces and their matches (a piece moved sideways as a whole has it elsewhere than x = 0)
        var pairs = Enumerable.Range(k.Picked, pc.Length - k.Picked).Where(i => r.Here[i] && r.Here[k.TwinOf[i - k.Picked]]).ToList(); r.Mirror = pairs.Count == 0 ? 0 : pairs.Average(i => (r.Mid[i].X + r.Mid[k.TwinOf[i - k.Picked]].X) / 2); if (MathF.Abs(r.Mirror) < 0.0005f) r.Mirror = 0;
        return r;
    }

    /// <summary>What each named piece does as a whole.</summary>
    public static Matrix4x4[] Turns(PieceMove k, Stand b)
    {
        var t = new Matrix4x4[k.Part.Length]; var all = k.On(b.Pivot);
        for (int i = 0; i < t.Length; i++) { int of = i < k.Picked ? i : k.TwinOf[i - k.Picked]; t[i] = !b.Here[i] || !b.Here[of] ? Matrix4x4.Identity : k.Pivot == PiecePivot.Own ? k.On(b.Mid[of]) : all; if (i >= k.Picked && !t[i].IsIdentity) t[i] = PieceMove.Mirrored(t[i], b.Mirror); }
        return t;
    }
}

/// <summary>What's picked, and the ways to pick. The last one picked is the last in the list.</summary>
public sealed class PiecePicker
{
    public LoosePieces Pieces = new(); public readonly List<int> Picked = new(); public int Version;      // goes up with every change
    /// <summary>Pieces that can't be picked: a locked part's, skin.</summary>
    public Func<LoosePieces.Piece, bool> Skip = x => x.Skin;
    bool Can(int x) => x >= 0 && x < Pieces.All.Count && !Pieces.All[x].Skin && !Skip(Pieces.All[x]);

    /// <summary>A click: just this one, or with Shift added, or taken away when it's picked already.</summary>
    public bool Click(int x, bool shift)
    {
        if (!Can(x)) return false; bool had = Picked.Contains(x); if (!shift && had && Picked.Count == 1) return false;
        if (!shift) { Picked.Clear(); Picked.Add(x); } else if (had) Picked.Remove(x); else Picked.Add(x); Version++; return true;
    }
    public int Add(IEnumerable<int> xs) { int n = 0; foreach (int x in xs) if (Can(x) && !Picked.Contains(x)) { Picked.Add(x); n++; } if (n > 0) Version++; return n; }
    public void Take(IEnumerable<int> xs) { var s = xs.ToHashSet(); if (Picked.RemoveAll(s.Contains) > 0) Version++; }
    /// <summary>Every piece (of one part, or of all).</summary>
    public void All(int part = -1) { var had = Picked.ToHashSet(); foreach (var x in Pieces.All) if ((part < 0 || x.Part == part) && Can(x.No) && !had.Contains(x.No)) Picked.Add(x.No); Version++; }
    public void None() { if (Picked.Count == 0) return; Picked.Clear(); Version++; }
    /// <summary>The other way round: what isn't picked is, what is isn't.</summary>
    public void Other(int part = -1) { var had = Picked.ToHashSet(); if (part < 0) Picked.Clear(); else Picked.RemoveAll(x => Pieces.All[x].Part == part); foreach (var x in Pieces.All) if ((part < 0 || x.Part == part) && Can(x.No) && !had.Contains(x.No)) Picked.Add(x.No); Version++; }

    /// <summary>The matching pieces on the other side (not ones that are picked themselves), and which picked one each matches.</summary>
    public List<(int twin, int of)> Twins()
    {
        var res = new List<(int, int)>(); var had = Picked.ToHashSet(); for (int i = 0; i < Picked.Count; i++) if (Pieces.Twin(Pieces.All[Picked[i]]) is { } t && Can(t.No) && had.Add(t.No)) res.Add((t.No, i)); return res;
    }

    /// <summary>A step with what's picked, nothing moved yet.</summary>
    public PieceMove Step(IReadOnlyList<(int twin, int of)>? twins = null)
    {
        var all = Picked.Concat(twins?.Select(t => t.twin) ?? Array.Empty<int>()).Select(x => Pieces.All[x]).ToList();
        return new PieceMove { Part = all.Select(x => x.Part).ToArray(), Seed = all.Select(x => x.Seed).ToArray(), At = all.Select(x => Pieces.P[x.Points[0]]).ToArray(), Picked = Picked.Count, TwinOf = twins?.Select(t => t.of).ToArray() ?? Array.Empty<int>() };
    }

    /// <summary>The file changed under it (a part came or went): what's picked is found again by its place.</summary>
    public void Use(LoosePieces now)
    {
        var step = Picked.Count > 0 ? Step() : null; Pieces = now; Picked.Clear(); if (step != null) foreach (var x in now.Named(step)) if (x != null && !Picked.Contains(x.No)) Picked.Add(x.No); Version++;
    }
}
