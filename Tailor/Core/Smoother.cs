// Tailor - 0.2.89: Smooth shape as one would expect it: the cloth under the brush is laid as one clean curve from the
// cloth around it, so a dent or a ridge as wide as the brush goes, not just its small bumps.
//
// How: the points past the brush stand still. The ones under it go where the cloth bends least between them (a thin plate:
// it meets the cloth around at the same height and the same slope, so a round shape stays round and nothing shrinks). Each
// dab takes a point its share of the way (strength x the fade to the edge). A hem is evened out along itself, so it isn't
// drawn in, and cloth never goes into the skin by it. The shading of what was smoothed follows the new shape (Shade).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Tailor.Core;

public static class Smoother
{
    const int Rounds = 400;              // of the solver: enough for a brush full of points, and a stop for a huge one
    const double Hold = 0.02; const float Most = 0.25f;
    const float KeepOver = 0.001f;       // cloth this close to the skin or closer isn't brought any closer

    /// <summary>Points at one spot (a seam, two parts meeting) are one point to the smoother: their number per point.</summary>
    static (int, int, int) Spot(Vector3 p) => ((int)MathF.Round(p.X * 5000), (int)MathF.Round(p.Y * 5000), (int)MathF.Round(p.Z * 5000));

    public static ShapeField Smooth(Stroke k, IReadOnlyList<Vector3> P, IReadOnlyList<int> part, IReadOnlyList<(int a, int b, int c)> tris, Func<BodySurface?>? skin = null)
    {
        const float reach = 0.01f;
        var fall = new Dictionary<int, float>();
        for (int i = 0; i < P.Count; i++) if (k.Hits(part[i])) { float f = k.Falloff(P[i]); if (f > 0) fall[i] = f; }
        if (fall.Count == 0) return ShapeField.FromMoves(reach, Array.Empty<(Vector3, Vector3)>());

        // the cloth under the brush and two rows past it
        var spotOf = new Dictionary<(int, int, int), int>(); var X = new List<Vector3>(); var F = new List<float>(); var id = new Dictionary<int, int>();
        int Id(int i)
        {
            if (id.TryGetValue(i, out int j)) return j;
            var s = Spot(P[i]); if (!spotOf.TryGetValue(s, out j)) { spotOf[s] = j = X.Count; X.Add(P[i]); F.Add(0); }
            F[j] = MathF.Max(F[j], fall.GetValueOrDefault(i)); return id[i] = j;
        }
        float far = k.Radius * (k.Edge == 3 ? Stroke.SofterReach : 1f), longest = 0;
        foreach (var (a, b, c) in tris) if (fall.ContainsKey(a) || fall.ContainsKey(b) || fall.ContainsKey(c)) longest = MathF.Max(longest, MathF.Max((P[a] - P[b]).Length(), MathF.Max((P[b] - P[c]).Length(), (P[c] - P[a]).Length())));
        float lim = (far + 2.5f * longest) * (far + 2.5f * longest);
        var T = new HashSet<(int, int, int)>(); var turned = new List<(int a, int b, int c)>();      // (turned: the way the face goes round, for its facing)
        foreach (var (a, b, c) in tris)
        {
            if (!k.Hits(part[a]) || (P[a] - k.Center).LengthSquared() > lim && (P[b] - k.Center).LengthSquared() > lim && (P[c] - k.Center).LengthSquared() > lim) continue;
            int x = Id(a), y = Id(b), z = Id(c); if (x == y || y == z || z == x) continue;
            // the same three points twice (cloth drawn from both sides) is one face
            int lo = Math.Min(x, Math.Min(y, z)), hi = Math.Max(x, Math.Max(y, z)); if (T.Add((lo, x + y + z - lo - hi, hi))) turned.Add((x, y, z));
        }
        int n = X.Count; if (n == 0) return ShapeField.FromMoves(reach, fall.Keys.Select(i => (P[i], Vector3.Zero)));

        // how much each neighbour counts: mean value weights, so flat cloth with uneven faces is left exactly as it is
        var w = new Dictionary<int, double>[n]; var faces = new Dictionary<(int, int), int>();
        for (int i = 0; i < n; i++) w[i] = new();
        void Corner(int i, int a, int b)
        {
            var u = X[a] - X[i]; var v = X[b] - X[i]; double lu = Math.Max(u.Length(), 1e-4), lv = Math.Max(v.Length(), 1e-4);
            double cos = Math.Clamp(Vector3.Dot(u, v) / (lu * lv), -0.98, 1); double t = Math.Sqrt((1 - cos) / (1 + cos));
            w[i][a] = w[i].GetValueOrDefault(a) + t / lu; w[i][b] = w[i].GetValueOrDefault(b) + t / lv;
        }
        void Edge(int a, int b) { var e = (Math.Min(a, b), Math.Max(a, b)); faces[e] = faces.GetValueOrDefault(e) + 1; }
        foreach (var (a, b, c) in T) { Corner(a, b, c); Corner(b, c, a); Corner(c, a, b); Edge(a, b); Edge(b, c); Edge(c, a); }
        // a hem goes by the hem on either side only
        var hem = new Dictionary<int, List<int>>();
        foreach (var (e, c) in faces) if (c == 1) { (hem.TryGetValue(e.Item1, out var l1) ? l1 : hem[e.Item1] = new()).Add(e.Item2); (hem.TryGetValue(e.Item2, out var l2) ? l2 : hem[e.Item2] = new()).Add(e.Item1); }
        foreach (var (i, l) in hem) { w[i].Clear(); if (l.Count == 2) foreach (int j in l) w[i][j] = 1.0 / Math.Max((X[j] - X[i]).Length(), 1e-4); }      // (the end of a hem: no say)

        // one row per point whose bend the brush changes: 4 / h2 x (the neighbours' middle - the point), weighed by its share of the cloth
        var free = new bool[n]; for (int i = 0; i < n; i++) free[i] = F[i] > 0;
        FloatPieces(n, w, free, out var loose);
        var rows = new List<(int i, int[] j, double[] c)>();
        for (int i = 0; i < n; i++)
        {
            if (w[i].Count == 0 || !free[i] && !w[i].Keys.Any(j => free[j])) continue;
            double sum = w[i].Values.Sum(), h2 = 0; foreach (var (j, ww) in w[i]) h2 += ww / sum * (X[j] - X[i]).LengthSquared();
            double s = 1 / Math.Sqrt(Math.Max(h2, 1e-8)); rows.Add((i, w[i].Keys.ToArray(), w[i].Values.Select(x => x / sum * s).ToArray())); w[i].Add(-1, s);
        }
        var own = rows.Select(r => w[r.i][-1]).ToArray();
        // a light hold on where each point is: a strap or a strand held at one end only would swing anywhere otherwise (a dent as wide
        // as the brush costs fifty times as much to keep, so it still goes)
        var hold = new double[n]; { double e = 3.2 / Math.Max(far, 0.004f); e = Hold * e * e * e * e / 16; for (int a = 0; a < rows.Count; a++) hold[rows[a].i] = free[rows[a].i] ? e / (own[a] * own[a]) : 0; for (int i = 0; i < n; i++) if (free[i] && hold[i] <= 0) hold[i] = e * 1e-5; }
        double[][] G = { new double[n], new double[n], new double[n] };       // the way each point goes (x, y, z)
        System.Threading.Tasks.Parallel.For(0, 3, ax =>
        {
            // least squares by conjugate gradients, starting from the cloth as it is
            double At(Vector3 p) => ax == 0 ? p.X : ax == 1 ? p.Y : p.Z;
            var d = G[ax]; var r = new double[n]; var z = new double[n]; var q = new double[n]; var dir = new double[n]; var diag = new double[n]; var tmp = new double[rows.Count];
            void Mul(Func<int, double> x) { for (int a = 0; a < rows.Count; a++) { var (i, js, cs) = rows[a]; double t = -own[a] * x(i); for (int b = 0; b < js.Length; b++) t += cs[b] * x(js[b]); tmp[a] = t; } }
            void Back(double[] o, double sign) { Array.Clear(o); for (int a = 0; a < rows.Count; a++) { var (i, js, cs) = rows[a]; double t = tmp[a] * sign; if (free[i]) o[i] -= own[a] * t; for (int b = 0; b < js.Length; b++) if (free[js[b]]) o[js[b]] += cs[b] * t; } }

            for (int a = 0; a < rows.Count; a++) { var (i, js, cs) = rows[a]; diag[i] += own[a] * own[a]; for (int b = 0; b < js.Length; b++) diag[js[b]] += cs[b] * cs[b]; }
            for (int i = 0; i < n; i++) if (free[i]) diag[i] += hold[i];
            Mul(i => At(X[i])); Back(r, -1); double rz = 0, first = 0;
            for (int i = 0; i < n; i++) if (free[i] && diag[i] > 0) { z[i] = dir[i] = r[i] / diag[i]; rz += r[i] * z[i]; }
            first = rz;
            for (int it = 0; it < Rounds && rz > first * 1e-12 && rz > 1e-24; it++)
            {
                Mul(i => dir[i]); Back(q, 1); double dq = 0; for (int i = 0; i < n; i++) if (free[i]) { q[i] += hold[i] * dir[i]; dq += dir[i] * q[i]; } if (dq <= 0) break;
                double al = rz / dq, nz = 0; for (int i = 0; i < n; i++) if (free[i] && diag[i] > 0) { d[i] += al * dir[i]; r[i] -= al * q[i]; z[i] = r[i] / diag[i]; nz += r[i] * z[i]; }
                double be = nz / rz; rz = nz; for (int i = 0; i < n; i++) if (free[i]) dir[i] = z[i] + be * dir[i];
            }
        });
        // straight onto that curve, not along it: cloth that slid with every dab would pull its pattern out of place. A hem also goes
        // sideways in its own curve, but not along itself
        var goal = new Vector3[n]; for (int i = 0; i < n; i++) { var g = new Vector3((float)G[0][i], (float)G[1][i], (float)G[2][i]); goal[i] = X[i] + (free[i] && float.IsFinite(g.LengthSquared()) ? g : default); }
        var face = new Vector3[n]; foreach (var (a, b, c) in turned) { var fn = Vector3.Cross(goal[b] - goal[a], goal[c] - goal[a]); face[a] += fn; face[b] += fn; face[c] += fn; }
        var move = new Vector3[n];
        for (int i = 0; i < n; i++)
        {
            if (!free[i]) continue;
            var g = goal[i] - X[i];
            if (hem.TryGetValue(i, out var hl)) { if (hl.Count != 2) continue; var al = goal[hl[0]] - goal[hl[1]]; if (al.LengthSquared() > 1e-12f) { al = Vector3.Normalize(al); g -= al * Vector3.Dot(g, al); } }
            else if (face[i].LengthSquared() > 1e-20f) { var fn = Vector3.Normalize(face[i]); g = fn * Vector3.Dot(g, fn); }
            g *= F[i]; float far1 = g.Length() / (far * Most); move[i] = g / MathF.Sqrt(1 + far1 * far1);       // (one dab: a quarter of the brush at most)
        }
        // a small piece wholly under the brush (a button, a bow): goes along with the cloth next to it, as one
        foreach (var l in loose)
        {
            var mid = l.Aggregate(Vector3.Zero, (a, i) => a + X[i]) / l.Count; Vector3 sum = default; float ws = 0;
            for (int i = 0; i < n; i++) if (free[i]) { float f = ShapeField.Fall((X[i] - mid).Length() / 0.015f); if (f > 0) { sum += move[i] * f; ws += f; } }
            if (ws > 0) foreach (int i in l) move[i] = sum / ws;
        }
        // never into the skin: what would come closer than a millimetre stays as far off as it was
        if (skin?.Invoke() is { Empty: false } sk)
            for (int i = 0; i < n; i++)
            {
                if (move[i].LengthSquared() < 1e-12f) continue;
                float Over(Vector3 p, out Vector3 sn) { var (d, _, at, nn) = sk.NearestDetail(p, 0.02f); sn = nn; return d >= 0.0199f ? 1f : Vector3.Dot(p - at, nn); }
                float was = Over(X[i], out _); if (was >= 1f) continue;
                float least = MathF.Min(was, KeepOver);
                for (int again = 0; again < 3; again++) { float now = Over(X[i] + move[i], out var on); if (now >= least - 1e-5f) break; move[i] += on * (least - now); }
            }
        var res = new List<(Vector3, Vector3)>(); float pad = (far + reach) * (far + reach);
        for (int i = 0; i < P.Count; i++)
            if (fall.ContainsKey(i)) res.Add((P[i], id.TryGetValue(i, out int j) ? move[j] : Vector3.Zero));
            else if (k.Hits(part[i]) && (P[i] - k.Center).LengthSquared() <= pad) res.Add((P[i], Vector3.Zero));
        return ShapeField.FromMoves(reach, res);
    }

    /// <summary>The pieces with no point standing still: nothing holds them, so they're taken out of free and listed.</summary>
    static void FloatPieces(int n, Dictionary<int, double>[] w, bool[] free, out List<List<int>> loose)
    {
        loose = new(); var seen = new bool[n]; var nb = new List<int>[n]; for (int i = 0; i < n; i++) nb[i] = new(); for (int i = 0; i < n; i++) foreach (int j in w[i].Keys) { nb[i].Add(j); nb[j].Add(i); }
        for (int s = 0; s < n; s++)
        {
            if (seen[s] || !free[s]) continue;
            var l = new List<int> { s }; seen[s] = true; bool held = false;
            for (int h = 0; h < l.Count; h++) foreach (int j in nb[l[h]]) { if (!free[j]) { held = true; continue; } if (!seen[j]) { seen[j] = true; l.Add(j); } }
            if (!held) { foreach (int i in l) free[i] = false; loose.Add(l); }
        }
    }
}

/// <summary>0.2.89: the shading of cloth that was smoothed: which way it faces now, and how much of that to take.</summary>
public sealed class Shade
{
    readonly Dictionary<(int part, int v), (Vector3 n, float w)> _at = new();
    readonly Dictionary<(int, int, int), List<(Vector3 p, Vector3 n, float w)>> _grid = new();
    const float Cell = 0.006f;
    static (int, int, int) In(Vector3 p) => ((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Y / Cell), (int)MathF.Floor(p.Z / Cell));
    public int Count => _at.Count;

    /// <summary>was: the points before any brush, P: as they are now, N: the shading as made, much: how much of each was smoothed (0 - 1).</summary>
    public static Shade? Make(IReadOnlyList<Vector3> was, IReadOnlyList<Vector3> P, IReadOnlyList<Vector3> N, IReadOnlyList<(int part, int v)> who, IReadOnlyList<(int a, int b, int c)> tris, float[] much)
    {
        if (!much.Any(x => x > 0.01f)) return null;
        // faces round each spot; a point takes the ones whose own shading there goes its way (a fold or a hem keeps its edge)
        var round = new Dictionary<(int, int, int), List<(int corner, Vector3 n)>>();
        (int, int, int) Key(int i) => ((int)MathF.Round(was[i].X * 5000), (int)MathF.Round(was[i].Y * 5000), (int)MathF.Round(was[i].Z * 5000));
        foreach (int i in Enumerable.Range(0, P.Count)) if (much[i] > 0.01f) round.TryAdd(Key(i), new());
        foreach (var (a, b, c) in tris)
        {
            var fn = Vector3.Cross(P[b] - P[a], P[c] - P[a]);
            foreach (int i in new[] { a, b, c }) if (round.TryGetValue(Key(i), out var l)) l.Add((i, fn));
        }
        var s = new Shade();
        for (int i = 0; i < P.Count; i++)
        {
            if (much[i] <= 0.01f) continue;
            var sum = Vector3.Zero; foreach (var (j, fn) in round[Key(i)]) if (Vector3.Dot(N[j], N[i]) > 0.5f) sum += Vector3.Dot(fn, N[j]) < 0 ? -fn : fn;
            if (sum.LengthSquared() < 1e-20f) continue; sum = Vector3.Normalize(sum); if (Vector3.Dot(sum, N[i]) < 0.2f) continue;
            s._at[who[i]] = (sum, much[i]); var g = In(was[i]); (s._grid.TryGetValue(g, out var gl) ? gl : s._grid[g] = new()).Add((was[i], sum, much[i]));
        }
        return s;
    }

    /// <summary>How the shading at a point turns. part, v: on the finest model; others go by where they are (q, before any brush).</summary>
    public Quaternion Turn(int part, int v, bool finest, Vector3 q, Vector3 n)
    {
        Vector3 to; float w;
        if (finest) { if (!_at.TryGetValue((part, v), out var h)) return Quaternion.Identity; (to, w) = h; }
        else
        {
            Vector3 sum = default; float ws = 0, ww = 0; var c = In(q);
            for (int x = -1; x <= 1; x++) for (int y = -1; y <= 1; y++) for (int z = -1; z <= 1; z++)
                if (_grid.TryGetValue((c.Item1 + x, c.Item2 + y, c.Item3 + z), out var l))
                    foreach (var (p, pn, pw) in l) { float d2 = (p - q).LengthSquared(); if (d2 > Cell * Cell || Vector3.Dot(pn, n) < 0.3f) continue; float f = 1 / (d2 + 1e-8f); sum += pn * f; ww += pw * f; ws += f; }
            if (ws <= 0) return Quaternion.Identity; to = sum / ws; w = ww / ws;
        }
        if (n.LengthSquared() < 1e-9f) return Quaternion.Identity;
        n = Vector3.Normalize(n); to = Vector3.Normalize(Vector3.Lerp(n, to, Math.Clamp(w, 0, 1)));
        return Quaternion.Normalize(new Quaternion(Vector3.Cross(n, to), 1 + Vector3.Dot(n, to)));
    }
}
