// Tailor 0.2.3 / 0.2.4 - collision shapes for hair from YOUR body, so hair rests on it instead of passing through. A game
// hairstyle's physics knows nothing of a bigger chest or butt (most have no shapes at all), so long hair went straight through.
// Fitted to the body Tailor has loaded - first bent to your character's race the way the game bends it (most races wear the
// Midlander body, reshaped) - and hung on the bones that move those parts, so each shape moves with your bounce:
//   breasts      a ball each, on the breast bones (0.2.3)
//   upper chest  a capsule across the slope between collarbones and breasts, on the upper spine (0.2.4)
//   upper back   a capsule across the shoulder blades, on the upper spine (0.2.4)
//   butt         a ball each, on the butt bones when the body has them (0.2.4)
//   arms         a capsule along each upper arm and forearm, on that arm bone (0.2.22: hair held in front went through them)
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Tailor.Core;

/// <summary>One shape: a ball (Bone, Offset in its space, Radius), or a capsule (two ends, each on a bone). Center/Center2:
/// where it sits at rest, in model space.</summary>
public sealed record BodyShape(string Name, string Bone, Vector3 Offset, float Radius, Vector3 Center,
                               string? Bone2 = null, Vector3 Offset2 = default, Vector3 Center2 = default)
{
    public bool IsCapsule => Bone2 != null;
    /// <summary>The part of the body it keeps hair off, for notes.</summary>
    public string Part => Name.StartsWith("tlr_mune_c") ? "upper chest" : Name.StartsWith("tlr_mune_") ? "chest"
                        : Name.StartsWith("tlr_sebo") ? "upper back" : Name.StartsWith("tlr_shiri_") ? "butt" : Name.StartsWith("tlr_ude_") ? "arms" : Name;
    /// <summary>How far a point is from the shape's surface (below 0: inside it), at rest.</summary>
    public float Distance(Vector3 p)
    {
        if (!IsCapsule) return (p - Center).Length() - Radius;
        var ab = Center2 - Center;
        float t = Math.Clamp(Vector3.Dot(p - Center, ab) / MathF.Max(ab.LengthSquared(), 1e-9f), 0f, 1f);
        return (p - (Center + ab * t)).Length() - Radius;
    }
}

/// <summary>The body's points and weights, bent to a race (BodyShapes fits to these).</summary>
public sealed class BodyPoints
{
    public readonly List<Vector3> P = new();
    public readonly List<Dictionary<string, float>> W = new();

    /// <summary>chain: the race bend (BodyShapes.RaceChain), or null/empty to keep the body as it is.</summary>
    public static BodyPoints Of(BodySurface body, Dictionary<string, Affine>? chain = null)
    {
        var r = new BodyPoints();
        for (int i = 0; i < body.P.Count; i++)
        {
            var p = body.P[i];
            if (chain is { Count: > 0 }) p = PbdFile.Deform(p, body.W[i].Select(kv => (kv.Key, kv.Value)), chain);
            r.P.Add(p);
            r.W.Add(body.W[i]);
        }
        return r;
    }
}

public static class BodyShapes
{
    public const float Margin = 0.006f;      // over the skin: a top's thickness, roughly (the hair's own bones have a radius too)

    /// <summary>Tailor's body shapes (any version): taken off and put on again whenever the hair is rebuilt.</summary>
    public static bool IsOurs(string name) => name.StartsWith("tlr_mune_", StringComparison.Ordinal) || name.StartsWith("tlr_sebo", StringComparison.Ordinal)
                                           || name.StartsWith("tlr_shiri_", StringComparison.Ordinal) || name.StartsWith("tlr_ude_", StringComparison.Ordinal);

    /// <summary>The bend that puts a body made for bodyRace onto a character of race (the game's own race shapes, human.pbd):
    /// null when they're the same race, or the file doesn't link them (then the body is used as it is).</summary>
    public static Dictionary<string, Affine>? RaceChain(byte[]? pbd, string bodyRace, string race)
    {
        if (pbd == null || bodyRace == race || bodyRace.Length != 5 || race.Length != 5) return null;
        if (!ushort.TryParse(bodyRace.AsSpan(1), out var from) || !ushort.TryParse(race.AsSpan(1), out var to)) return null;
        try { var c = new PbdFile(pbd).Chain(to, from); return c is { Count: > 0 } ? c : null; }
        catch { return null; }
    }

    /// <summary>Every shape the body allows (rest: the bones' rest places in model space, as read from your character).
    /// why: what couldn't be fitted, and why.</summary>
    public static List<BodyShape> Fit(BodyPoints body, IReadOnlyDictionary<string, Matrix4x4> rest, out string why, float margin = Margin)
    {
        var res = new List<BodyShape>();
        var notes = new List<string>();
        var breasts = Breasts(body, rest, out var w1, margin);
        if (breasts.Count == 2) res.AddRange(breasts); else notes.Add("chest: " + w1);
        var uc = UpperChest(body, rest, breasts, margin, out var w2);
        if (uc.Count > 0) res.AddRange(uc); else notes.Add("upper chest: " + w2);
        var ub = UpperBack(body, rest, margin, out var w3);
        if (ub.Count > 0) res.AddRange(ub); else notes.Add("upper back: " + w3);
        var butt = Butt(body, rest, out var w4, margin);
        if (butt.Count == 2) res.AddRange(butt); else if (w4.Length > 0) notes.Add("butt: " + w4);
        var arms = Arms(body, rest, out var w5, margin);
        if (arms.Count > 0) res.AddRange(arms); else notes.Add("arms: " + w5);
        why = string.Join("; ", notes);
        return res;
    }

    /// <summary>0.2.22: a capsule along each upper arm (j_ude_a to the elbow) and forearm (j_ude_b to the wrist), on that bone so it
    /// moves with the arm: as thick as the arm's skin around it (the thinner third, so it doesn't stick out where the arm is flat),
    /// its ends kept off the joints. Hair held in front of you (the game's side hair) has nothing else to keep it out of your arms.
    /// Every one the body allows; none when the body has no arm weights.</summary>
    public static List<BodyShape> Arms(BodyPoints body, IReadOnlyDictionary<string, Matrix4x4> rest, out string why, float margin = Margin)
    {
        why = "";
        var res = new List<BodyShape>();
        foreach (var side in new[] { "l", "r" })
            foreach (var (part, bone, next) in new[] { ("a", $"j_ude_a_{side}", $"j_ude_b_{side}"), ("b", $"j_ude_b_{side}", $"j_te_{side}") })
            {
                if (!rest.TryGetValue(bone, out var r0) || !rest.TryGetValue(next, out var r1)) { why = $"your skeleton has no {bone}"; continue; }
                Vector3 a = r0.Translation, b = r1.Translation, ab = b - a;
                float len = ab.Length();
                if (len < 0.05f) { why = $"{bone} is too short"; continue; }
                var d = new List<float>();
                for (int i = 0; i < body.P.Count; i++)
                {
                    if (Share(body.W[i], bone) < 0.6f) continue;
                    var p = body.P[i];
                    float t = Vector3.Dot(p - a, ab) / (len * len);
                    if (t < 0.15f || t > 0.85f) continue;
                    d.Add((p - (a + ab * t)).Length());
                }
                if (d.Count < 30) { why = "the body has (almost) no arm weights"; continue; }
                d.Sort();
                float radius = d[d.Count / 3] - margin / 2f;
                if (radius < 0.015f || radius > 0.08f) { why = $"the fitted {(part == "a" ? "upper arm" : "forearm")} looked wrong ({radius * 100:F0} cm)"; continue; }
                // the ends a radius in from the joints, so the elbow bends without the two capsules crossing much
                float inset = MathF.Min(radius, len * 0.25f) / len;
                Vector3 c0 = a + ab * inset, c1 = b - ab * inset;
                Matrix4x4.Invert(r0, out var inv);
                res.Add(new BodyShape($"tlr_ude_{part}_{side}", bone, Vector3.Transform(c0, inv), radius, c0, bone, Vector3.Transform(c1, inv), c1));
            }
        if (res.Count > 0) why = "";
        return res;
    }

    static float Share(Dictionary<string, float> w, params string[] bones)
    {
        float t = 0, b = 0;
        foreach (var kv in w) { t += kv.Value; if (Array.IndexOf(bones, kv.Key) >= 0) b += kv.Value; }
        return t > 0 ? b / t : 0;
    }

    static BodyShape On(string name, string bone, Matrix4x4 rest, Vector3 center, float radius)
    {
        Matrix4x4.Invert(rest, out var inv);
        return new BodyShape(name, bone, Vector3.Transform(center, inv), radius, center);
    }

    /// <summary>A ball per breast touching the front of the skin that mostly rides that breast, as round as the breast, on its
    /// breast bone - and no bigger than fits without sticking out past the skin around it (the gap between the breasts
    /// aside). Both or none.</summary>
    public static List<BodyShape> Breasts(BodyPoints body, IReadOnlyDictionary<string, Matrix4x4> rest, out string why, float margin = Margin)
    {
        why = "";
        var res = new List<BodyShape>();
        foreach (var (side, sx, jm, iv) in new[] { ("l", 1f, "j_mune_l", "iv_c_mune_l"), ("r", -1f, "j_mune_r", "iv_c_mune_r") })
        {
            if (!rest.TryGetValue(jm, out var bone)) { why = $"your skeleton has no {jm}"; return new List<BodyShape>(); }
            int n = 0;
            for (int i = 0; i < body.P.Count; i++) if (Share(body.W[i], jm, iv) >= 0.6f) n++;
            if (n < 30) { why = "the body has (almost) no breast weights"; return new List<BodyShape>(); }
            var b = Patch(body, "tlr_mune_" + side, jm, bone, (p, w) => Share(w, jm, iv) >= 0.6f, new Vector3(0.3f * sx, 0, 1f), 0.2f, margin, out var w1,
                          ignore: p => MathF.Abs(p.X) < 0.015f, minR: 0.02f);
            // sanity: a breast-sized ball, in front of the bone, on its own side
            if (b == null || b.Radius < 0.025f || b.Center.Z < bone.Translation.Z - 0.1f || b.Center.X * sx < -0.01f)
            { why = b == null ? w1 : $"the fitted breast looked wrong ({b.Radius * 100:F0} cm)"; return new List<BodyShape>(); }
            res.Add(b);
        }
        return res;
    }

    /// <summary>The front (front: true) or back outline of the body down its middle (|x| below halfWidth), every step metres
    /// from y0 to y1: per slice the point furthest out. Slices with no points are left out.</summary>
    static List<(float y, float z)> Outline(BodyPoints body, float y0, float y1, float halfWidth, bool front, float step = 0.006f)
    {
        var res = new List<(float, float)>();
        int n = (int)MathF.Ceiling((y1 - y0) / step);
        var best = new float[n + 1];
        var have = new bool[n + 1];
        for (int i = 0; i < body.P.Count; i++)
        {
            var p = body.P[i];
            if (MathF.Abs(p.X) > halfWidth || p.Y < y0 - step / 2 || p.Y > y1 + step / 2) continue;
            int k = Math.Clamp((int)MathF.Round((p.Y - y0) / step), 0, n);
            if (!have[k] || (front ? p.Z > best[k] : p.Z < best[k])) { best[k] = p.Z; have[k] = true; }
        }
        for (int k = 0; k <= n; k++) if (have[k]) res.Add((y0 + k * step, best[k]));
        return res;
    }

    /// <summary>The body's depth (front to back) down its middle at height y; 0 if it can't be read there.</summary>
    static float DepthAt(BodyPoints body, float y)
    {
        var f = Outline(body, y - 0.006f, y + 0.006f, 0.04f, true);
        var b = Outline(body, y - 0.006f, y + 0.006f, 0.04f, false);
        return f.Count > 0 && b.Count > 0 ? f.Max(o => o.z) - b.Min(o => o.z) : 0;
    }

    /// <summary>A ball touching the skin of one patch from inside: as curved as the patch (least squares), no bigger than maxR
    /// (under half the body's depth there, so it can't reach the other side), placed on the patch's outermost skin near its
    /// middle, then shrunk wherever it would stick out past the skin by more than `allowed` (front, back, sides, arms).
    /// outward: roughly which way the patch faces. Null if the patch has too little skin, or no ball fits.</summary>
    static BodyShape? Patch(BodyPoints body, string name, string bone, Matrix4x4 boneRest, Func<Vector3, Dictionary<string, float>, bool> inPatch,
                            Vector3 outward, float maxR, float margin, out string why, Func<Vector3, bool>? ignore = null, float minR = 0.025f)
    {
        why = "";
        var pts = new List<Vector3>();
        for (int i = 0; i < body.P.Count; i++) if (inPatch(body.P[i], body.W[i])) pts.Add(body.P[i]);
        if (pts.Count < 20) { why = "too little skin there"; return null; }
        var mid = Vector3.Zero; foreach (var p in pts) mid += p; mid /= pts.Count;
        outward = Vector3.Normalize(outward);
        float r = maxR; var n = outward;
        if (Fit(pts, out var c0, out float r0) && Vector3.Dot(mid - c0, outward) > 0)
        {
            r = Math.Clamp(r0, minR, maxR);
            var nn = Vector3.Normalize(mid - c0);
            if (Vector3.Dot(nn, outward) > 0.5f) n = nn;             // the patch's own facing, if it's sensible
        }
        // the skin it touches: the patch's outermost point near its middle
        var near = pts.Where(p => (p - mid - n * Vector3.Dot(p - mid, n)).Length() < 0.02f).ToList();
        if (near.Count == 0) near = pts;
        var touch = near.OrderByDescending(p => Vector3.Dot(p, n)).First();
        // the biggest ball (up to r) that touches the skin there and sticks out past it nowhere by more than `allowed` -
        // a smaller ball curves away from the skin sooner, so it fits hollows (the collarbones) a big one would poke out of
        float allowed = margin + 0.004f;
        Vector3 center = default; float rr = 0;
        for (float rt = r; rt >= minR; rt -= 0.004f)
        {
            var c = touch - n * rt;
            float rad = rt + margin, worst = 0;
            for (int i = 0; i < body.P.Count && worst <= allowed; i++)
            {
                if (ignore != null && ignore(body.P[i])) continue;
                var d = body.P[i] - c;
                if (MathF.Abs(d.X) > rad || MathF.Abs(d.Y) > rad || MathF.Abs(d.Z) > rad) continue;
                worst = MathF.Max(worst, rad - d.Length());
            }
            if (worst <= allowed) { center = c; rr = rad; break; }
        }
        if (rr == 0) { why = "no room for a shape inside the body there"; return null; }
        return On(name, bone, boneRest, center, rr);
    }

    /// <summary>A ball each side of the upper chest (collarbones down to the top of the breasts), on the upper spine.</summary>
    static List<BodyShape> UpperChest(BodyPoints body, IReadOnlyDictionary<string, Matrix4x4> rest, List<BodyShape> breasts, float margin, out string why)
    {
        why = "";
        var res = new List<BodyShape>();
        if (!rest.TryGetValue("j_sebo_c", out var sebo) || !rest.TryGetValue("j_kubi", out var kubi)) { why = "your skeleton has no upper spine or neck"; return res; }
        float top = rest.TryGetValue("j_sako_l", out var sako) ? (sako.Translation.Y + kubi.Translation.Y) / 2 : kubi.Translation.Y - 0.04f;
        float bottom = breasts.Count == 2 ? breasts.Max(b => b.Center.Y + 0.4f * b.Radius) : sebo.Translation.Y - 0.02f;
        if (top - bottom < 0.04f) { why = "there's (almost) no chest between your collarbones and breasts"; return res; }
        float depth = DepthAt(body, (top + bottom) / 2);
        if (depth < 0.08f) { why = "the body's front couldn't be read there"; return res; }
        float spineZ = sebo.Translation.Z;
        foreach (var (side, sx) in new[] { ("l", 1f), ("r", -1f) })
        {
            var b = Patch(body, "tlr_mune_c" + side, "j_sebo_c", sebo,
                (p, w) => p.X * sx > 0.01f && p.X * sx < 0.09f && p.Y > bottom && p.Y < top && p.Z > spineZ
                          && Share(w, "j_mune_l", "j_mune_r", "iv_c_mune_l", "iv_c_mune_r") < 0.3f && Share(w, "j_ude_a_l", "j_ude_a_r") < 0.3f,
                new Vector3(0.25f * sx, 0.5f, 0.85f), MathF.Min(0.08f, 0.42f * depth), margin, out var w1);
            if (b == null) { why = w1; return new List<BodyShape>(); }
            res.Add(b);
        }
        return res;
    }

    /// <summary>A ball each side of the upper back (the shoulder blades - most hair down the back rests there), on the upper spine.</summary>
    static List<BodyShape> UpperBack(BodyPoints body, IReadOnlyDictionary<string, Matrix4x4> rest, float margin, out string why)
    {
        why = "";
        var res = new List<BodyShape>();
        if (!rest.TryGetValue("j_sebo_c", out var sebo) || !rest.TryGetValue("j_sebo_b", out var mid)) { why = "your skeleton has no spine"; return res; }
        float top = rest.TryGetValue("j_sako_l", out var sako) ? sako.Translation.Y + 0.01f : sebo.Translation.Y + 0.03f;
        float bottom = mid.Translation.Y + 0.3f * (sebo.Translation.Y - mid.Translation.Y);
        float depth = DepthAt(body, (top + bottom) / 2);
        if (depth < 0.08f) { why = "the body's back couldn't be read there"; return res; }
        float spineZ = sebo.Translation.Z;
        foreach (var (side, sx) in new[] { ("l", 1f), ("r", -1f) })
        {
            var b = Patch(body, "tlr_sebo_" + side, "j_sebo_c", sebo,
                (p, w) => p.X * sx > 0.01f && p.X * sx < 0.10f && p.Y > bottom && p.Y < top && p.Z < spineZ && Share(w, "j_ude_a_l", "j_ude_a_r") < 0.3f,
                new Vector3(0.2f * sx, 0.1f, -1f), MathF.Min(0.09f, 0.42f * depth), margin, out var w1);
            if (b == null) { why = w1; return new List<BodyShape>(); }
            res.Add(b);
        }
        return res;
    }

    /// <summary>A ball per buttock touching the back of the skin that mostly rides the butt bones (YAS bodies), on those bones,
    /// no bigger than fits without sticking out past the skin around it (the cleft aside). Both or none; a body without butt
    /// bones has none (why stays empty: nothing to fit, nothing wrong).</summary>
    static List<BodyShape> Butt(BodyPoints body, IReadOnlyDictionary<string, Matrix4x4> rest, out string why, float margin = Margin)
    {
        why = "";
        var res = new List<BodyShape>();
        if (!rest.TryGetValue("j_kosi", out var kosi)) return res;
        foreach (var (side, sx) in new[] { ("l", 1f), ("r", -1f) })
        {
            string[] bones = { "iv_shiri_" + side, "ya_shiri_phys_" + side, "j_shiri_" + side };
            string? bone = bones.FirstOrDefault(rest.ContainsKey);
            if (bone == null) return new List<BodyShape>();
            int n = 0;
            for (int i = 0; i < body.P.Count; i++) if (body.P[i].Z < kosi.Translation.Z && Share(body.W[i], bones) >= 0.5f) n++;
            if (n < 30) { why = "the body has (almost) no butt weights"; return new List<BodyShape>(); }
            var b = Patch(body, "tlr_shiri_" + side, bone, rest[bone], (p, w) => p.Z < kosi.Translation.Z && Share(w, bones) >= 0.5f,
                          new Vector3(0.3f * sx, 0, -1f), 0.2f, margin, out var w1, ignore: p => MathF.Abs(p.X) < 0.015f, minR: 0.03f);
            if (b == null || b.Radius < 0.035f || b.Center.Z > kosi.Translation.Z || b.Center.X * sx < -0.01f)
            { why = b == null ? w1 : "the fitted butt looked wrong"; return new List<BodyShape>(); }
            res.Add(b);
        }
        return res;
    }

    /// <summary>Least-squares sphere through points (|p|^2 = 2 c.p + k), then a few steps that make it fit the points' distances.</summary>
    public static bool Fit(IReadOnlyList<Vector3> pts, out Vector3 center, out float radius)
    {
        center = default; radius = 0;
        var a = new double[4, 5];
        foreach (var p in pts)
        {
            double[] row = { 2 * p.X, 2 * p.Y, 2 * p.Z, 1, (double)p.X * p.X + (double)p.Y * p.Y + (double)p.Z * p.Z };
            for (int i = 0; i < 4; i++) for (int j = 0; j < 5; j++) a[i, j] += row[i] * row[j];
        }
        for (int c = 0; c < 4; c++)
        {
            int piv = c;
            for (int r = c + 1; r < 4; r++) if (Math.Abs(a[r, c]) > Math.Abs(a[piv, c])) piv = r;
            if (Math.Abs(a[piv, c]) < 1e-12) return false;
            if (piv != c) for (int j = 0; j < 5; j++) (a[c, j], a[piv, j]) = (a[piv, j], a[c, j]);
            for (int r = 0; r < 4; r++)
            {
                if (r == c) continue;
                double f = a[r, c] / a[c, c];
                for (int j = c; j < 5; j++) a[r, j] -= f * a[c, j];
            }
        }
        var cc = new Vector3((float)(a[0, 4] / a[0, 0]), (float)(a[1, 4] / a[1, 1]), (float)(a[2, 4] / a[2, 2]));
        double k = a[3, 4] / a[3, 3];
        double r2 = k + (double)cc.X * cc.X + (double)cc.Y * cc.Y + (double)cc.Z * cc.Z;
        if (r2 <= 0) return false;
        float rr = (float)Math.Sqrt(r2);
        // geometric refinement: move the centre so the points sit at one distance from it
        for (int it = 0; it < 20; it++)
        {
            float mean = 0; var grad = Vector3.Zero;
            foreach (var p in pts) mean += (p - cc).Length();
            mean /= pts.Count;
            foreach (var p in pts)
            {
                var d = p - cc; float l = d.Length();
                if (l > 1e-6f) grad += d / l * (l - mean);
            }
            cc += grad / pts.Count;
            rr = mean;
        }
        center = cc; radius = rr;
        return float.IsFinite(rr) && rr > 0;
    }

    /// <summary>Takes shapes off a simulator's list; each bone's on/off bits move with the shapes after them.</summary>
    public static void DropCollisions(PhybSimDoc sim, Predicate<PhybColl> drop)
    {
        var keep = new List<int>();
        for (int i = 0; i < sim.Collisions.Count; i++) if (!drop(sim.Collisions[i])) keep.Add(i);
        if (keep.Count == sim.Collisions.Count) return;
        uint Bits(uint f)
        {
            uint r = 0;
            for (int k = 0; k < keep.Count; k++) if (keep[k] < 32 && (f & (1u << keep[k])) != 0) r |= 1u << k;
            return r;
        }
        foreach (var ch in sim.Chains)
            foreach (var nd in ch.Nodes) { nd.CollisionFlag = Bits(nd.CollisionFlag); nd.ContinuousFlag = Bits(nd.ContinuousFlag); }
        sim.Collisions = keep.Select(i => sim.Collisions[i]).ToList();
    }

    /// <summary>Adds the shapes to a hair physics file and to each simulator that moves hair bones (bone: which bones are
    /// hair), so every hair bone below a lock's root keeps outside them (Tailor's shapes from before are replaced). Returns
    /// how many simulators got them.</summary>
    public static int AddTo(PhybDoc doc, IReadOnlyList<BodyShape> shapes, Func<string, bool> bone)
    {
        if (shapes.Count == 0) return 0;
        doc.Spheres.RemoveAll(b => IsOurs(PhybDoc.Str(b, 0)));
        doc.Capsules.RemoveAll(b => IsOurs(PhybDoc.Str(b, 0)));
        foreach (var s in shapes)
        {
            if (s.IsCapsule) doc.Capsules.Add(PhybDoc.Capsule(s.Name, s.Bone, s.Bone2!, s.Offset, s.Offset2, s.Radius));
            else doc.Spheres.Add(PhybDoc.Sphere(s.Name, s.Bone, s.Offset, s.Radius));
        }
        int n = 0;
        foreach (var sim in doc.Sims)
        {
            if (!sim.Chains.Any(ch => ch.Nodes.Any(x => x.Bone.Length > 0 && bone(x.Bone)))) continue;
            DropCollisions(sim, c => IsOurs(c.Name));
            if (sim.Collisions.Count + shapes.Count > 32) continue;       // every bit of the shapes' mask is taken
            uint bits = 0;
            foreach (var s in shapes) { bits |= 1u << sim.Collisions.Count; sim.Collisions.Add(new PhybColl(s.Name, 1)); }
            foreach (var ch in sim.Chains)
            {
                if (!ch.Nodes.Any(x => x.Bone.Length > 0 && bone(x.Bone))) continue;
                for (int k = 1; k < ch.Nodes.Count; k++) ch.Nodes[k].CollisionFlag |= bits;   // not the lock's root
            }
            sim.Flags |= 0x02;
            n++;
        }
        return n;
    }
}
