// Tailor 0.2.92 - Held (large breasts): the front locks of held hair tilted forward to sit over a big chest instead of in it. Keep off my
// body's balls were too small for a big bust (about 8 mm into the skin all round on the body mods measured, none at all on one whose
// breasts ride the spine bones; Dec 20, 2026). Moving each point onto the chest by itself tore the layers apart in game, so the shape is
// kept and the front swings forward from beside the ears, by an angle - ChestTilt. Fit to my chest works the angle out from your chest as
// the game draws it: the body you wear, bent to your race, with the sizes the game gives your bones (the bust slider, Customize+).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Tailor.Core;

public sealed class ChestDrape
{
    public const float Cell = 0.005f;
    readonly BodySurface _body;
    readonly Dictionary<string, Affine>? _chain;
    readonly IReadOnlyDictionary<string, Matrix4x4> _shape;
    readonly float _top;
    readonly object _lock = new();
    float _x0, _y0; int _nx, _ny; float[]? _z;
    float _curtainFor = float.NaN; float[]? _curtain;

    /// <summary>body: the body you wear; chain: its bend to your race (null: none); shape: each bone's change from its rest place as the game
    /// draws you (BodyShapeRead; empty: none); top: the neck's height - the chest is below it.</summary>
    public ChestDrape(BodySurface body, Dictionary<string, Affine>? chain, IReadOnlyDictionary<string, Matrix4x4> shape, float top)
    { _body = body; _chain = chain; _shape = shape; _top = top; }

    static bool IsArm(string b) => b.StartsWith("j_ude", StringComparison.Ordinal) || b.StartsWith("j_te", StringComparison.Ordinal) || b.StartsWith("n_hte", StringComparison.Ordinal)
        || b.StartsWith("j_oya", StringComparison.Ordinal) || b.StartsWith("j_hito", StringComparison.Ordinal) || b.StartsWith("j_naka", StringComparison.Ordinal)
        || b.StartsWith("j_kusu", StringComparison.Ordinal) || b.StartsWith("j_ko_", StringComparison.Ordinal) || b.StartsWith("iv_ude", StringComparison.Ordinal);

    /// <summary>A body point where the game draws it: its weights' share of each bone's change.</summary>
    public static Vector3 Shaped(Vector3 p, IReadOnlyDictionary<string, float> w, IReadOnlyDictionary<string, Matrix4x4> shape)
    {
        if (shape.Count == 0) return p;
        float t = 0, used = 0; var acc = Vector3.Zero;
        foreach (var (b, x) in w)
        {
            t += x;
            if (shape.TryGetValue(b, out var d)) { acc += Vector3.Transform(p, d) * x; used += x; }
        }
        return t <= 0 || used <= 0 ? p : (acc + p * (t - used)) / t;
    }

    /// <summary>The front of the body seen from ahead: per cell (x across, y up), the furthest forward the skin comes (NaN: none).</summary>
    void Build()
    {
        var pts = BodyPoints.Of(_body, _chain);
        int n = pts.P.Count;
        var P = new Vector3[n]; var arm = new bool[n];
        float lo = float.MaxValue;
        for (int i = 0; i < n; i++)
        {
            var w = pts.W[i]; float t = w.Values.Sum();
            P[i] = Shaped(pts.P[i], w, _shape);
            arm[i] = t > 0 && w.Where(k => IsArm(k.Key)).Sum(k => k.Value) / t > 0.5f;
            if (Reach.Ok(P[i])) lo = MathF.Min(lo, P[i].Y);
        }
        _x0 = -0.3f; _nx = (int)(0.6f / Cell) + 1;
        _y0 = lo == float.MaxValue ? _top - 1f : MathF.Max(lo, _top - 5f); _ny = Math.Max(1, (int)((_top - _y0) / Cell) + 1);
        var z = new float[_nx * _ny]; Array.Fill(z, float.NaN);
        foreach (var (a, b, c) in _body.Tris)
        {
            if (a >= n || b >= n || c >= n || arm[a] || arm[b] || arm[c] || !Reach.Ok(P[a], P[b], P[c])) continue;
            Vector3 pa = P[a], pb = P[b], pc = P[c];
            if (pa.Y > _top && pb.Y > _top && pc.Y > _top) continue;
            float len = MathF.Max((pa - pb).Length(), MathF.Max((pb - pc).Length(), (pc - pa).Length()));
            int k = Math.Clamp((int)MathF.Ceiling(len / (Cell * 0.7f)), 1, 64);
            for (int i = 0; i <= k; i++)
                for (int j = 0; j <= k - i; j++)
                {
                    float u = i / (float)k, v = j / (float)k;
                    var q = pa + (pb - pa) * u + (pc - pa) * v;
                    int cx = (int)MathF.Round((q.X - _x0) / Cell), cy = (int)MathF.Round((q.Y - _y0) / Cell);
                    if (cx < 0 || cx >= _nx || cy < 0 || cy >= _ny) continue;
                    ref float cz = ref z[cy * _nx + cx];
                    if (float.IsNaN(cz) || q.Z > cz) cz = q.Z;
                }
        }
        _z = z;
    }

    /// <summary>The surface the hair hangs on: the chest, then from its fullest point straight down (follow 0) or easing back to the body
    /// (follow 1: about 56 degrees), and a centimetre either way across, so a lock at the bust's edge clears it too.</summary>
    float[] Curtain(float follow)
    {
        if (_curtain != null && _curtainFor == follow) return _curtain;
        var z = _z!; var c = new float[z.Length];
        float drop = follow * 1.5f * Cell;
        for (int x = 0; x < _nx; x++)
        {
            float run = float.NaN;
            for (int y = _ny - 1; y >= 0; y--)
            {
                float here = z[y * _nx + x];
                run = float.IsNaN(run) ? here : float.IsNaN(here) ? run - drop : MathF.Max(here, run - drop);
                c[y * _nx + x] = run;
            }
        }
        var w = new float[c.Length];
        for (int y = 0; y < _ny; y++)
            for (int x = 0; x < _nx; x++)
            {
                float best = float.NaN;
                for (int dx = -2; dx <= 2; dx++)
                {
                    int xx = x + dx; if (xx < 0 || xx >= _nx) continue;
                    float o = c[y * _nx + xx]; if (!float.IsNaN(o) && (float.IsNaN(best) || o > best)) best = o;
                }
                w[y * _nx + x] = best;
            }
        _curtainFor = follow; return _curtain = w;
    }

    /// <summary>How far forward the hair must be at (x, y) to clear the chest by nothing (NaN: no body there, or above the neck).</summary>
    public float ClearAt(float x, float y, float follow)
    {
        lock (_lock)
        {
            if (_z == null) Build();
            if (y > _top) return float.NaN;
            int cx = (int)MathF.Round((x - _x0) / Cell), cy = (int)MathF.Round((y - _y0) / Cell);
            if (cx < 0 || cx >= _nx) return float.NaN;
            cy = Math.Clamp(cy, 0, _ny - 1);
            return Curtain(follow)[cy * _nx + cx];
        }
    }

    /// <summary>The tilt (radians) the front needs to clear the chest by gap: per front point in it, the least tilt that brings it clear; the
    /// 98th in a hundred, so a stray point doesn't decide. 0: nothing in it.</summary>
    public float Needed(IEnumerable<Vector3> front, ChestTilt tilt, float gap)
    {
        var need = new List<float>();
        bool Clear(Vector3 p) { float c = ClearAt(p.X, p.Y, 0f); return float.IsNaN(c) || p.Z >= c + gap; }
        foreach (var p in front)
        {
            float c0 = ClearAt(p.X, p.Y, 0f);
            if (float.IsNaN(c0) || p.Z >= c0 + gap || c0 + gap - p.Z > 0.15f) continue;
            if (!Clear(p + tilt.Move(p, ChestTilt.Most))) { need.Add(ChestTilt.Most); continue; }
            float lo = 0, hi = ChestTilt.Most;
            for (int i = 0; i < 16; i++) { float mid = (lo + hi) / 2; if (Clear(p + tilt.Move(p, mid))) hi = mid; else lo = mid; }
            need.Add(hi);
        }
        if (need.Count == 0) return 0f;
        need.Sort();
        return need[(int)((need.Count - 1) * 0.98f)];
    }
}

/// <summary>0.2.93: each front lock keeps its shape and swings forward as a whole, about a line across the head through your ears,
/// on every hair - like hair resting on a big chest. Moving each point
/// onto the chest by itself tore the layers apart in game. Hair above that line (bangs, the crown) stays put; just under it the swing eases
/// in over 5 cm, so the lock bends there instead of creasing.</summary>
public sealed class ChestTilt
{
    public const float Most = 45f * MathF.PI / 180f;
    readonly float _y0, _z0;
    public Vector3 Pivot => new(0, _y0, _z0);
    /// <summary>pivot: where the line crosses the middle of your head (only its height and depth count).</summary>
    public ChestTilt(Vector3 pivot) { _y0 = pivot.Y; _z0 = pivot.Z; }

    /// <summary>The line through your ears: your race's ear bones at rest; without them, 4 cm above your head bone.</summary>
    public static ChestTilt For(HairRig rig) =>
        new(rig.BodyRest.TryGetValue("j_mimi_l", out var l) && rig.BodyRest.TryGetValue("j_mimi_r", out var r)
            ? (l.Translation + r.Translation) / 2 : rig.KaoRest.Translation + new Vector3(0, 0.04f, 0));

    /// <summary>How much of the swing each point of a part gets: the front all of it, and hair joined to the front a little less each step
    /// along the mesh (x0.9, about 20 points), so where a front lock meets hair that stays, it bends instead of tearing.</summary>
    public static float[] Shares(bool[] front, int n, int[]? tris)
    {
        var s = new float[n];
        for (int v = 0; v < n && v < front.Length; v++) if (front[v]) s[v] = 1f;
        if (tris is not { Length: > 2 }) return s;
        var nb = new List<int>?[n];
        for (int t = 0; t + 2 < tris.Length; t += 3)
            for (int e = 0; e < 3; e++)
            {
                int a = tris[t + e], b = tris[t + (e + 1) % 3];
                if (a < 0 || b < 0 || a >= n || b >= n || a == b) continue;
                (nb[a] ??= new()).Add(b); (nb[b] ??= new()).Add(a);
            }
        var next = new float[n];
        for (int it = 0; it < 40; it++)
        {
            bool changed = false;
            for (int v = 0; v < n; v++)
            {
                float best = s[v];
                if (nb[v] is { } l) foreach (int o in l) best = MathF.Max(best, s[o] * 0.9f);
                next[v] = best; if (best - s[v] > 1e-4f) changed = true;
            }
            (s, next) = (next, s);
            if (!changed) break;
        }
        for (int v = 0; v < n; v++) if (s[v] < 0.02f) s[v] = 0f;
        return s;
    }

    /// <summary>How far a point goes for a tilt of angle radians forward.</summary>
    public Vector3 Move(Vector3 p, float angle)
    {
        float h = _y0 - p.Y;
        if (h <= 0 || angle <= 0) return Vector3.Zero;
        float t = Math.Clamp(h / 0.05f, 0f, 1f), a = angle * t * t * (3f - 2f * t);
        float dy = p.Y - _y0, dz = p.Z - _z0, c = MathF.Cos(a), s = MathF.Sin(a);
        return new Vector3(0, dy * c + dz * s - dy, dz * c - dy * s - dz);
    }
}

/// <summary>0.2.92: your body's bones as the game draws them, against their rest places: the sizes the game gives them (the bust slider,
/// Customize+). Only sizes are taken - never the pose you're in. A bone's place follows its parent's size when the game's does
/// (Customize+ can do either: told per bone from where the game has it).</summary>
public static class BodyShapeRead
{
    public readonly record struct Qs(Vector3 T, Quaternion R, Vector3 S);

    /// <summary>names/parent: the body skeleton's bones (parents first); rest: each bone's rest place against its parent; live: each
    /// bone's place in model space as drawn now. Per bone that changed: a matrix taking a point from rest to the shape drawn.</summary>
    public static Dictionary<string, Matrix4x4> Changes(IReadOnlyList<string> names, IReadOnlyList<int> parent, IReadOnlyList<Qs> rest, IReadOnlyList<Qs> live, out string note)
    {
        int n = names.Count;
        var res = new Dictionary<string, Matrix4x4>(StringComparer.Ordinal);
        note = "";
        if (n == 0 || parent.Count < n || rest.Count < n || live.Count < n) return res;
        float k = live[0].S.X is var r0 && r0 > 1e-4f ? r0 : 1f;           // the whole character's size (its height) isn't a shape
        var tS = new Vector3[n]; var rS = new Quaternion[n]; var sS = new Vector3[n];
        var tR = new Vector3[n]; var rR = new Quaternion[n]; var sR = new Vector3[n];
        float breast = 0; int breasts = 0;
        for (int i = 0; i < n; i++)
        {
            int p = parent[i];
            var loc = rest[i];
            var lr = Quaternion.Normalize(loc.R.LengthSquared() > 1e-12f ? loc.R : Quaternion.Identity);
            var sl = live[i].S / k;
            sS[i] = Round(sl);
            if (p < 0 || p >= i)
            {
                tR[i] = loc.T; rR[i] = lr; sR[i] = loc.S;
                tS[i] = loc.T; rS[i] = lr;
            }
            else
            {
                sR[i] = sR[p] * loc.S;
                tR[i] = tR[p] + Vector3.Transform(sR[p] * loc.T, rR[p]); rR[i] = rR[p] * lr;
                // where the game has this bone from its parent, in the parent's turn: its rest offset, or that offset grown with the parent
                var lp = live[p]; var lpr = Quaternion.Normalize(lp.R.LengthSquared() > 1e-12f ? lp.R : Quaternion.Identity);
                var u = Vector3.Transform((live[i].T - lp.T) / k, Quaternion.Conjugate(lpr));
                Vector3 a = loc.T * sR[p], b = loc.T * sS[p];
                var off = (u - b).LengthSquared() < (u - a).LengthSquared() - 1e-10f ? b : a;
                tS[i] = tS[p] + Vector3.Transform(off, rS[p]); rS[i] = rS[p] * lr;
            }
            bool changed = (sS[i] - sR[i]).Length() > 0.004f || (tS[i] - tR[i]).Length() > 0.0005f;
            if (!changed) continue;
            Matrix4x4.Invert(GizmoMath.Qs(tR[i], rR[i], sR[i]), out var inv);
            res[names[i]] = inv * GizmoMath.Qs(tS[i], rS[i], sS[i]);
            if (names[i] is "j_mune_l" or "j_mune_r") { breast += (sS[i].X + sS[i].Y + sS[i].Z) / 3f; breasts++; }
        }
        note = res.Count == 0 ? "Your body as the game draws it: the same as the body's own." :
               $"Your body as the game draws it: {res.Count} bone(s) a different size" + (breasts > 0 ? $", the bust x{breast / breasts:0.00}" : "") + " (the bust slider, Customize+).";
        return res;
    }

    static Vector3 Round(Vector3 s) => new(MathF.Abs(s.X - 1) < 0.002f ? 1 : s.X, MathF.Abs(s.Y - 1) < 0.002f ? 1 : s.Y, MathF.Abs(s.Z - 1) < 0.002f ? 1 : s.Z);
}
