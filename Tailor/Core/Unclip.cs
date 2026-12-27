// Tailor - 0.2.77: skin showing through cloth, found and put right. One solver for the refit (every point of the cloth) and the
// Fix clipping brush (the cloth under it).
// Before, both asked of each cloth point "is it inside the skin?". A nipple goes through the middle of a cloth triangle whose
// three corners are all outside, so that found nothing. Now the skin itself is asked, spot by spot (every 3 mm): is the cloth
// that should cover this spot under it, with nothing over it? Skin under another layer of cloth doesn't show and asks for
// nothing; nor does bare skin, or the hidden lining of a cup.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace Tailor.Core;

public sealed class Unclip
{
    /// <summary>How deep under the skin cloth is still taken as "should be over it", and how far out cloth counts as covering it.</summary>
    public const float Deep = 0.02f, Over = 0.05f;
    /// <summary>The spacing of the spots looked at on the skin.</summary>
    const float Every = 0.003f;
    const float Cell = 0.01f;
    /// <summary>For the tests: how long each step took, in milliseconds (null: not kept).</summary>
    public static Dictionary<string, double>? Took;
    /// <summary>Cloth this much over the gap may get too close while the cloth round it moves.</summary>
    const float Close = 0.004f;
    /// <summary>Cloth this close together is layers on each other.</summary>
    public static float Layers = 0.008f;
    public static float Ease = 0.6f;

    readonly Vector3[] _at; readonly Vector3[] _n; readonly float[] _area; readonly float[] _deep;
    readonly (int a, int b, int c)[] _tris; readonly float _flip;

    /// <summary>A spot of skin that shows through: where, its way out, how much skin it stands for (m²), the cloth triangle that
    /// should be over it, where on that triangle, and how far that cloth is under it (metres; minus = over it but closer than asked).</summary>
    public readonly record struct Spot(Vector3 At, Vector3 N, float Area, int Tri, Vector3 Bar, float Under);

    /// <param name="skin">The skin the cloth is to stay over (built).</param>
    /// <param name="P">Every cloth point; <paramref name="N"/> their normals (which way the cloth faces), tris: indices into P.</param>
    /// <param name="near">Only skin within this of this spot is looked at (the brush); null: all of it.</param>
    public Unclip(BodySurface skin, IReadOnlyList<Vector3> P, IReadOnlyList<Vector3> N, IReadOnlyList<(int a, int b, int c)> tris, (Vector3 at, float r)? near = null)
    {
        _tris = tris.ToArray();
        double same = 0;
        foreach (var (a, b, c) in _tris) if (Vector3.Dot(Vector3.Cross(P[b] - P[a], P[c] - P[a]), N[a] + N[b] + N[c]) is var way && !float.IsNaN(way)) same += Math.Sign(way);
        _flip = same >= 0 ? 1 : -1;
        var lo = new Vector3(float.MaxValue); var hi = new Vector3(float.MinValue);
        foreach (var p in P) { lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
        lo -= new Vector3(Over); hi += new Vector3(Over);
        var at = new List<Vector3>(); var n = new List<Vector3>(); var ar = new List<float>();
        foreach (var (a, b, c) in skin.Tris)
        {
            Vector3 A = skin.P[a], B = skin.P[b], C = skin.P[c], mid = (A + B + C) / 3;
            if (mid.X < lo.X || mid.Y < lo.Y || mid.Z < lo.Z || mid.X > hi.X || mid.Y > hi.Y || mid.Z > hi.Z) continue;
            float edge = MathF.Max((A - B).Length(), MathF.Max((B - C).Length(), (C - A).Length()));
            if (near is { } nr && (mid - nr.at).Length() > nr.r + Round + edge) continue;
            float area = Vector3.Cross(B - A, C - A).Length() / 2; if (area < 1e-10f) continue;
            int k = Math.Clamp((int)MathF.Ceiling(edge / Every), 1, 40), cnt = k * k;
            // the middles of k x k equal small triangles
            for (int i = 0; i < k; i++)
                for (int j = 0; j < 2 * (k - i) - 1; j++)
                {
                    float u = (i + (j % 2 == 0 ? 1 / 3f : 2 / 3f)) / k, v = (j / 2 + (j % 2 == 0 ? 1 / 3f : 2 / 3f)) / k, w = 1 - u - v;
                    var q = A * w + B * v + C * u;
                    if (near is { } r2 && (q - r2.at).LengthSquared() > (r2.r + Round) * (r2.r + Round)) continue;
                    var nn = skin.N[a] * w + skin.N[b] * v + skin.N[c] * u;
                    if (nn.LengthSquared() < 1e-8f) continue;
                    at.Add(q); n.Add(Vector3.Normalize(nn)); ar.Add(area / cnt);
                }
        }
        // only skin that can be seen: inside a fold (other skin right over it) nothing shows, and cloth behind the body's far side
        // (through a thin fold of skin) belongs to that side
        var st = skin.Tris.Where(t => near is not { } nr || (skin.P[t.Item1] - nr.at).Length() < nr.r + Round + 0.06f).ToArray();
        var g = Grid(skin.P, st);
        float[] Seen() { var deep = new float[at.Count]; Parallel.For(0, at.Count, i =>
        {
            var p = at[i]; var d = n[i]; float back = Deep; bool hidden = false;
            var last = (int.MinValue, 0, 0);
            for (float t = -Deep; !hidden; t += Cell * 0.5f)
            {
                bool end = t >= Fold; if (end) t = Fold;
                var k = C3(p + d * t);
                if (k != last)
                {
                    last = k;
                    if (g.TryGetValue(k, out var l))
                        foreach (int x in l)
                        {
                            var (a, b, e) = st[x];
                            if (!Hit(p, d, skin.P[a], skin.P[b], skin.P[e], out float h, out _, out _)) continue;
                            bool along = Vector3.Dot(skin.N[a] + skin.N[b] + skin.N[e], d) > 0;
                            if (h > (along ? 1e-4f : 3e-4f) && h < Fold) { hidden = true; break; }
                            if (!along && h < -3e-4f && -h < back) back = -h;
                        }
                }
                if (end) break;
            }
            deep[i] = hidden ? -1 : back;
        }); return deep; }
        void Keep(Func<int, bool> which)
        {
            var k = Enumerable.Range(0, at.Count).Where(which).ToList();
            at = k.Select(i => at[i]).ToList(); n = k.Select(i => n[i]).ToList(); ar = k.Select(i => ar[i]).ToList();
        }
        var first = Seen(); Keep(i => first[i] > 0);
        // which way is out: the body's own way there, not each little fold's. Skin that sticks out (a nipple, what's between the
        // legs) has sides that face sideways, and cloth pushed along those would be pulled apart
        n = RoundWays(at, n, ar);
        var deep = Seen();
        var keep = Enumerable.Range(0, at.Count).Where(i => deep[i] > 0 && (near is not { } r3 || (at[i] - r3.at).LengthSquared() <= r3.r * r3.r)).ToArray();
        _at = keep.Select(i => at[i]).ToArray(); _n = keep.Select(i => n[i]).ToArray(); _area = keep.Select(i => ar[i]).ToArray(); _deep = keep.Select(i => deep[i]).ToArray();
    }
    /// <summary>How far round a spot its way out is averaged.</summary>
    public static float Round = 0.015f;
    static List<Vector3> RoundWays(List<Vector3> at, List<Vector3> n, List<float> area)
    {
        if (Round < 1e-4f) return n;
        var g = new Dictionary<(int, int, int), List<int>>();
        (int, int, int) C(Vector3 p) => ((int)MathF.Floor(p.X / Round), (int)MathF.Floor(p.Y / Round), (int)MathF.Floor(p.Z / Round));
        for (int i = 0; i < at.Count; i++) { var k = C(at[i]); if (!g.TryGetValue(k, out var l)) g[k] = l = new(); l.Add(i); }
        var res = new Vector3[at.Count];
        Parallel.For(0, at.Count, i =>
        {
            var (x, y, z) = C(at[i]); Vector3 sum = Vector3.Zero; float tot = 0;
            for (int a = -1; a <= 1; a++) for (int b = -1; b <= 1; b++) for (int c = -1; c <= 1; c++)
                if (g.TryGetValue((x + a, y + b, z + c), out var l))
                    foreach (int j in l)
                    {
                        var d = at[j] - at[i]; float f = 1 - d.LengthSquared() / (Round * Round); if (f <= 0) continue;
                        if (Vector3.Dot(n[i], n[j]) < -0.3f && Vector3.Dot(d, n[i]) > 0) continue;      // across a gap: the other leg
                        sum += n[j] * (f * area[j]); tot += f * area[j];
                    }
            res[i] = tot > 0 && sum.Length() > 0.25f * tot ? Vector3.Normalize(sum) : n[i];
        });
        return res.ToList();
    }
    /// <summary>Skin with other skin this close in front of it is inside a fold.</summary>
    const float Fold = 0.01f;

    static (int, int, int) C3(Vector3 p) => ((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Y / Cell), (int)MathF.Floor(p.Z / Cell));

    static Dictionary<(int, int, int), List<int>> Grid(IReadOnlyList<Vector3> P, (int a, int b, int c)[] _tris)
    {
        var g = new Dictionary<(int, int, int), List<int>>();
        for (int t = 0; t < _tris.Length; t++)
        {
            var (a, b, c) = _tris[t]; if (!Reach.Ok(P[a], P[b], P[c])) continue;      // 0.3.2: it never ended on a point far off
            var (x0, y0, z0) = C3(Vector3.Min(P[a], Vector3.Min(P[b], P[c]))); var (x1, y1, z1) = C3(Vector3.Max(P[a], Vector3.Max(P[b], P[c])));
            if (Reach.Cubes((x0, y0, z0), (x1, y1, z1)) > 20000) continue;         // a broken, body-sized triangle
            for (int x = x0; x <= x1; x++) for (int y = y0; y <= y1; y++) for (int z = z0; z <= z1; z++)
            {
                if (!g.TryGetValue((x, y, z), out var l)) g[(x, y, z)] = l = new List<int>();
                l.Add(t);
            }
        }
        return g;
    }

    /// <summary>The spots where skin shows through (or the cloth is closer than <paramref name="gap"/>), with the cloth at P.
    /// <paramref name="only"/>: just these spots' numbers (null: every one); <paramref name="nums"/>: the numbers of the spots found.</summary>
    public List<Spot> Find(Vector3[] P, float gap, IReadOnlyList<int>? only = null, List<int>? nums = null)
    {
        int n = only?.Count ?? _at.Length;
        // a few spots: only the cloth round them is looked up
        (int a, int b, int c)[]? some = null; int[]? num = null;
        if (only != null)
        {
            const float big = 0.05f; (int, int, int) B(Vector3 p) => ((int)MathF.Floor(p.X / big), (int)MathF.Floor(p.Y / big), (int)MathF.Floor(p.Z / big));
            var round = new HashSet<(int, int, int)>(); var seen0 = new HashSet<(int, int, int)>();
            foreach (int i in only) { var (x, y, z) = B(_at[i]); if (seen0.Add((x, y, z))) for (int a = -1; a <= 1; a++) for (int b = -1; b <= 1; b++) for (int e = -1; e <= 1; e++) round.Add((x + a, y + b, z + e)); }
            var pick = Enumerable.Range(0, _tris.Length).AsParallel().AsOrdered().Where(t =>
            {
                var (a, b, e) = _tris[t]; if (!Reach.Ok(P[a], P[b], P[e])) return false; var lo = B(Vector3.Min(P[a], Vector3.Min(P[b], P[e]))); var hi = B(Vector3.Max(P[a], Vector3.Max(P[b], P[e])));
                if (Reach.Cubes(lo, hi) > round.Count) return round.Any(k => k.Item1 >= lo.Item1 && k.Item1 <= hi.Item1 && k.Item2 >= lo.Item2 && k.Item2 <= hi.Item2 && k.Item3 >= lo.Item3 && k.Item3 <= hi.Item3);
                for (int x = lo.Item1; x <= hi.Item1; x++) for (int y = lo.Item2; y <= hi.Item2; y++) for (int z = lo.Item3; z <= hi.Item3; z++) if (round.Contains((x, y, z))) return true;
                return false;
            }).ToArray();
            num = pick; some = pick.Select(t => _tris[t]).ToArray();
        }
        var tr = some ?? _tris; var g = Grid(P, tr);
        var res = new Spot?[n];
        Parallel.For(0, n, i0 =>
        {
            int i = only != null ? only[i0] : i0;
            var s = _at[i]; var d = _n[i];
            float top = float.MinValue; int tri = -1; Vector3 bar = default;
            var seen = (stackalloc int[96]); int ns = 0; var last = (int.MinValue, 0, 0);
            for (float t = -Deep; ; t += Cell * 0.5f)
            {
                bool end = t >= Over; if (end) t = Over;
                var c = C3(s + d * t);
                if (c != last)
                {
                    last = c;
                    if (g.TryGetValue(c, out var l))
                        foreach (int k in l)
                        {
                            bool had = false; for (int x = 0; x < ns; x++) if (seen[x] == k) { had = true; break; }
                            if (had) continue;
                            if (ns < 96) seen[ns++] = k;
                            var (a, b, e) = tr[k];
                            if (!Hit(s, d, P[a], P[b], P[e], out float at, out var br, out float facing) || facing * _flip < 0.25f) continue;
                            if (at < -_deep[i] || at > Over || at <= top) continue;
                            top = at; tri = k; bar = br;
                        }
                }
                if (end) break;
            }
            if (tri >= 0 && top < gap) res[i0] = new Spot(s, d, _area[i], num != null ? num[tri] : tri, bar, -top);
        });
        var list = new List<Spot>();
        for (int i = 0; i < n; i++) if (res[i] is { } sp) { list.Add(sp); nums?.Add(only != null ? only[i] : i); }
        return list;
    }

    /// <summary>Where the line from s along d goes through a triangle; facing: how much the triangle faces along d.</summary>
    static bool Hit(Vector3 s, Vector3 d, Vector3 a, Vector3 b, Vector3 c, out float t, out Vector3 bar, out float facing)
    {
        t = 0; bar = default; facing = 0;
        var e1 = b - a; var e2 = c - a; var p = Vector3.Cross(d, e2); float det = Vector3.Dot(e1, p);
        if (MathF.Abs(det) < 1e-12f) return false;
        float inv = 1 / det; var q = s - a; float u = Vector3.Dot(q, p) * inv; if (u < 0 || u > 1) return false;
        var r = Vector3.Cross(q, e1); float v = Vector3.Dot(d, r) * inv; if (v < 0 || u + v > 1) return false;
        t = Vector3.Dot(e2, r) * inv; bar = new Vector3(1 - u - v, u, v);
        var n = Vector3.Cross(e1, e2); float nl = n.Length(); if (nl < 1e-14f) return false;
        facing = Vector3.Dot(n, d) / nl;
        return true;
    }

    /// <summary>Moves the cloth out until no skin shows through, gently: the cloth round each spot rises with it, fading over
    /// <paramref name="soft"/>, and the rise is evened out so it leaves no edge. Returns each point's move.</summary>
    /// <param name="gap">The room left over the skin.</param>
    /// <param name="spot">Null, or whether a spot counts and how much room it gets: (triangle, where on it) -> room; NaN: leave it (cloth made
    /// to sit in the skin there). Spots close together on one triangle share the answer of the first of them in the list.</param>
    /// <param name="may">Whether a point may move (null: all).</param>
    /// <param name="big">A spot that needs more than this is left: that cloth is inside on purpose (the far side of a collar).</param>
    public Vector3[] Solve(IReadOnlyList<Vector3> P0, float gap, float soft, Func<int, Vector3, float>? spot = null, Func<int, bool>? may = null, float most = 0.04f, int rounds = 14, float big = 1f)
    {
        int n = P0.Count;
        var P = P0.ToArray(); var total = new Vector3[n];
        // points at one spot are one point (a seam stays shut), and who is joined to whom
        var id = new Dictionary<(int, int, int), int>(); var w = new int[n]; var one = new List<int>();
        for (int i = 0; i < n; i++)
        {
            var k = ((int)MathF.Round(P0[i].X * 2e4f), (int)MathF.Round(P0[i].Y * 2e4f), (int)MathF.Round(P0[i].Z * 2e4f));
            if (!id.TryGetValue(k, out int j)) { id[k] = j = one.Count; one.Add(i); }
            w[i] = j;
        }
        int m = one.Count;
        var nbs = new HashSet<int>?[m];
        void L(int a, int b) { if (a == b) return; (nbs[a] ??= new()).Add(b); (nbs[b] ??= new()).Add(a); }
        foreach (var (a, b, c) in _tris) { L(w[a], w[b]); L(w[b], w[c]); L(w[c], w[a]); }
        var nb = nbs.Select(x => x?.ToArray() ?? Array.Empty<int>()).ToArray();
        var free = new bool[m]; for (int i = 0; i < n; i++) free[w[i]] |= may == null || may(i);
        var rise = new Vector3[m];
        List<int>? look = null; int again = 0; var rooms = new Rooms(spot);
        var sw = Took != null ? System.Diagnostics.Stopwatch.StartNew() : null; void T(string w) { if (sw != null) { Took![w] = Took.GetValueOrDefault(w) + sw.Elapsed.TotalMilliseconds; sw.Restart(); } }
        for (int round = 0; round < rounds; round++)
        {
            // the first look is at all the skin; then at the spots that are close, and all of it again before it's called done
            var nums = new List<int>(); bool full = look == null;
            var found = Find(P, full ? gap + Close : gap, look, full ? nums : null);
            if (full) look = nums; T(full ? "find all" : "find some");
            float step = round < rounds - 5 ? Ease : 1f;          // small steps first: neighbours share the lift, so none shoots past
            var need = new float[m]; var way = new Vector3[m]; bool any = false;
            rooms.Ask(found, gap);
            for (int si = 0; si < found.Count; si++)
            {
                var s = found[si]; float room = rooms.Of(si, gap);
                if (float.IsNaN(room)) continue;
                float up = room + s.Under; if (up < 2e-5f || up > big) continue;
                var (a, b, c) = _tris[s.Tri];
                // the corners share the lift so that this very spot of the triangle rises by it
                float A = free[w[a]] ? s.Bar.X : 0, B = free[w[b]] ? s.Bar.Y : 0, C = free[w[c]] ? s.Bar.Z : 0, sq = A * A + B * B + C * C;
                if (sq < 1e-4f) continue;
                // a corner's own share, but never more than 1.6 times the lift (a spot right by one edge's middle asks much of few)
                void Want(int v, float share) { if (share <= 0) return; v = w[v]; float l = MathF.Min(up * share / sq, up * 1.6f) * step; if (l > need[v]) need[v] = l; way[v] += s.N * l; any = true; }
                Want(a, A); Want(b, B); Want(c, C);
            }
            if (!any) { if (full) break; look = null; round--; if (++again > 2) break; continue; }
            T("room"); // the cloth round them rises too: what's near in space (every layer), fading
            var grid = new Dictionary<(int, int, int), List<int>>();
            (int, int, int) G(Vector3 p) => ((int)MathF.Floor(p.X / soft), (int)MathF.Floor(p.Y / soft), (int)MathF.Floor(p.Z / soft));
            // one for each few millimetres (the one that needs most): a dense chain counts like plain cloth
            float fine = soft / 8; var most1 = new Dictionary<(int, int, int), (int i, Vector3 way)>();
            for (int i = 0; i < m; i++)
                if (need[i] > 0)
                {
                    var q = P[one[i]]; var k = ((int)MathF.Floor(q.X / fine), (int)MathF.Floor(q.Y / fine), (int)MathF.Floor(q.Z / fine));
                    most1[k] = most1.TryGetValue(k, out var o) ? (need[i] > need[o.i] ? i : o.i, o.way + way[i]) : (i, way[i]);
                }
            var unit = new Vector3[m];
            foreach (var (i, wy) in most1.Values) { unit[i] = wy.LengthSquared() > 1e-20f ? Vector3.Normalize(wy) : Vector3.Zero; var k = G(P[one[i]]); if (!grid.TryGetValue(k, out var l)) grid[k] = l = new(); l.Add(i); }
            var lift = new float[m]; var d2 = new Vector3[m]; var floor = (float[])need.Clone();
            Parallel.For(0, m, i =>
            {
                if (!free[i]) return;
                var q = P[one[i]]; var (x, y, z) = G(q); float best = need[i], low = need[i]; Vector3 dd = need[i] > 0 && way[i].LengthSquared() > 1e-20f ? Vector3.Normalize(way[i]) * (need[i] * 1e5f) : Vector3.Zero;
                for (int a = -1; a <= 1; a++) for (int b = -1; b <= 1; b++) for (int c = -1; c <= 1; c++)
                    if (grid.TryGetValue((x + a, y + b, z + c), out var l))
                        foreach (int j in l)
                        {
                            float dist = (P[one[j]] - q).Length(); float f = ShapeField.Fall(dist / soft); if (f <= 0) continue;
                            best = MathF.Max(best, need[j] * f);
                            if (dist < Layers) low = MathF.Max(low, need[j] * ShapeField.Fall(dist / Layers));        // a layer lying on it rises as much
                            dd += unit[j] * (need[j] * f / (dist * dist + 1e-6f));
                        }
                lift[i] = best; d2[i] = dd; floor[i] = low;
            });
            T("lift"); // evened out along the cloth, never under what a spot needs: no ridge where two fades meet
            var within = lift.Select(x => x > 0).ToArray();         // nothing past the soft edge moves
            var act = Enumerable.Range(0, m).Where(i => free[i] && within[i] && nb[i].Length > 0).ToArray();
            var nx = (float[])lift.Clone(); var nd = (Vector3[])d2.Clone();
            for (int pass = 0; pass < 12; pass++)
            {
                Parallel.For(0, act.Length, i0 =>
                {
                    int i = act[i0];
                    float sum = 0; Vector3 sd = Vector3.Zero; foreach (int j in nb[i]) { sum += lift[j]; sd += d2[j].LengthSquared() > 1e-20f ? Vector3.Normalize(d2[j]) : Vector3.Zero; }
                    nx[i] = MathF.Max(floor[i], lift[i] + (sum / nb[i].Length - lift[i]) * 0.5f);
                    if (d2[i].LengthSquared() > 1e-20f) nd[i] = Vector3.Normalize(d2[i]) + sd / nb[i].Length;
                    else nd[i] = sd;
                });
                (lift, nx) = (nx, lift); (d2, nd) = (nd, d2);
            }
            T("evening");
            for (int i = 0; i < m; i++)
            {
                if (lift[i] <= 1e-6f || d2[i].LengthSquared() < 1e-16f) continue;
                var t = rise[i] + Vector3.Normalize(d2[i]) * lift[i];
                if (t.Length() > most) t = Vector3.Normalize(t) * most;
                rise[i] = t;
            }
            for (int i = 0; i < n; i++) { total[i] = rise[w[i]]; P[i] = P0[i] + total[i]; }
        }
        return total;
    }

    /// <summary>0.3.3: how much room each spot gets. Spots close together (each edge of a triangle in 16) share an answer, for good: that of the first of
    /// them in the list. It was that of whichever thread came first, so a refit came out a little different each time.</summary>
    sealed class Rooms(Func<int, Vector3, float>? ask)
    {
        readonly Dictionary<long, int> _number = new(); float[] _room = new float[1024]; int[] _of = Array.Empty<int>();
        const int Closer = -1, New = -2;
        static long Key(in Spot s) => ((long)s.Tri << 10) | (long)((int)(s.Bar.X * 16) << 5) | (long)(int)(s.Bar.Y * 16);

        public void Ask(List<Spot> found, float gap)
        {
            if (_of.Length < found.Count) _of = new int[found.Count];
            // who has an answer already is looked up side by side; who's first among the rest is told in the list's order, then those are asked
            Parallel.For(0, found.Count, i => _of[i] = found[i].Under <= -gap ? Closer : ask == null ? 0 : _number.TryGetValue(Key(found[i]), out int k) ? k : New);
            if (ask == null) return;
            int had = _number.Count; var first = new List<int>();
            for (int i = 0; i < found.Count; i++)
            {
                if (_of[i] != New) continue; var key = Key(found[i]);
                if (!_number.TryGetValue(key, out int k)) { _number[key] = k = had + first.Count; first.Add(i); }
                _of[i] = k;
            }
            if (_room.Length < _number.Count) Array.Resize(ref _room, Math.Max(_number.Count, _room.Length * 2));
            Parallel.For(0, first.Count, j => { var s = found[first[j]]; _room[had + j] = ask(s.Tri, s.Bar); });
        }
        /// <summary>The room of a spot of the list just asked about; NaN: leave it.</summary>
        public float Of(int i, float gap) => _of[i] == Closer ? float.NaN : ask == null ? gap : _room[_of[i]];
    }
}
