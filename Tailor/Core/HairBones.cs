// Tailor - new hair bones for hair that has none (0.1.18). The hair's own shape says where its locks hang: chains of bones are laid down the
// middle of each lock, from where it leaves the head to its tip. Then three files make them real in the game:
//   - a skeleton for the hairstyle (j_ex_hNNNN_tl* bones under the head bone), in the format of a game hair skeleton
//   - its physics file (one chain per lock, the head, neck and shoulders to collide with)
//   - the EST edit that tells the game to load that skeleton with this hairstyle
// The hair is then weighted to the new bones (Made fresh: stiff at each lock's root, freer towards its end).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Tailor.Core;

public sealed class HairBoneSettings
{
    public int Chains;                 // locks; 0 = as many as the hair needs
    public int Bones;                  // bones per lock; 0 = about one every 8 cm
    public float StartCm;              // where the locks start to swing, from just above the head bone (+ higher)
    public float Swing = 0.5f;         // 0 stiff .. 1 loose (bounce and how far it may swing)
    public float Hold = 0.35f;         // 0 hangs freely .. 1 keeps its modelled shape
    public float Weight = 0.6f;        // how heavy it hangs (gravity)
    public bool Collide = true;        // kept off the head, neck and shoulders
    /// <summary>0.2.3: kept off your chest too - a ball on each breast fitted to your body (BodyShapes), riding the breast bone.</summary>
    public bool Chest;                 // 0.2.3 "Keep off my body" (0.2.4: chest, upper chest, upper back, butt - was just the chest)
    /// <summary>0.1.19: the locks are placed by hand (HairLock), not worked out from the hair's shape.</summary>
    public bool Manual;
    /// <summary>0.1.25: the hair goes on a game hairstyle's skeleton (GameSkel, its number) - its bones and physics as the game
    /// has them, loaded by the EST edit alone (no skeleton or physics file of the hair's own), as some hair mods do.</summary>
    public bool Game;
    public int GameSkel;
    public bool OnGame => Game && GameSkel > 0;
    /// <summary>0.2.15: on the game's side hair skeleton (HeldHair.Skel), long front hair held the way that skeleton is meant to be used.</summary>
    public bool Held;
    public bool OnHeld => Game && Held;
    /// <summary>0.2.80: the skeleton short hair is held on (ShortHeld); 0 = Tailor picks it.</summary>
    public int ShortSkel;
    public HairBoneSettings Clone()
    {
        var c = (HairBoneSettings)MemberwiseClone();
        c.Front = Front.Clone(); c.Back = Back.Clone();
        return c;
    }
    /// <summary>What changes where the bones go (the rest only changes the physics file).</summary>
    public string PlanKey => string.Create(CultureInfo.InvariantCulture, $"{Chains}|{Bones}|{StartCm:F2}|{Manual}") + (OnGame ? $"|g{GameSkel}" : "");
    public string Key => string.Create(CultureInfo.InvariantCulture, $"{PlanKey}|{Swing:F2}|{Hold:F2}|{Weight:F2}|{Collide}") + (Like > 0 ? $"|like{Like}" : "") + (Tuned ? "|" + TuneKey : "");
    /// <summary>0.1.29, how it moves: changes on top of the physics the bones have (a game hairstyle's, or the hair's own).
    /// 1 = as it is. Bounce: how long it keeps swinging. Swing: how far each bone may swing. Heavy: how hard it's pulled down.
    /// Wind: how much the wind moves it. Shape: how strongly it springs back to the shape it was made in.</summary>
    public float TuneBounce = 1f, TuneSwing = 1f, TuneHeavy = 1f, TuneWind = 1f, TuneShape = 1f;
    /// <summary>0.2.22: the same five again for the locks that hang in front of you / behind you only, on top of the ones above
    /// (1 = as the ones above make it). Which locks: where each lock's last bone sits (PhybTune.Area).</summary>
    public MoveTune Front = new(), Back = new();
    public bool Tuned => TuneBounce != 1f || TuneSwing != 1f || TuneHeavy != 1f || TuneWind != 1f || TuneShape != 1f || Chest || Front.Any || Back.Any;
    public string TuneKey => string.Create(CultureInfo.InvariantCulture, $"t{TuneBounce:F2}/{TuneSwing:F2}/{TuneHeavy:F2}/{TuneWind:F2}/{TuneShape:F2}") + (Chest ? "/chest" : "")
                             + (Front.Any ? "/f" + Front.Key : "") + (Back.Any ? "/b" + Back.Key : "");
    public void ResetTune() { TuneBounce = TuneSwing = TuneHeavy = TuneWind = TuneShape = 1f; Front = new(); Back = new(); }
    /// <summary>0.1.27: your own bones get the physics of a game hairstyle's skeleton (its number; 0 = Tailor's sliders) - its
    /// collision shapes (what keeps its hair off your head and body), how loose, heavy and springy each of its locks is; each of
    /// your locks takes after the game lock it came from (Start from a game skeleton), else the one nearest it.</summary>
    public int Like;
}

/// <summary>0.1.19: a lock of new bones placed by hand. Its points are where its bones go; how much of the hair
/// round it rides it, how far round, and how loose it swings are its own.</summary>
public sealed class HairLock
{
    public const int MaxBones = 10, MaxLocks = 16;
    /// <summary>Rig space: each bone's head down the lock (the first is the lock's root), then where the last bone ends.</summary>
    public List<Vector3> Points = new();
    public float Follow = 1f;          // the hair near it rides it this much (1 = as made fresh, 0 = stays on the head)
    public float ReachCm = 6f;         // hair this far from it (or nearer) rides it; further out stays on the head
    public float Swing = 0.5f;         // its physics: 0 stiff .. 1 loose
    /// <summary>0.1.24: where each point sits once posed (rig space; null = where the hair was made) - the bones rest there in
    /// the skeleton and the hair riding them is reshaped to match. Moved a point at a time.</summary>
    public List<Vector3>? Pose;
    /// <summary>0.1.27: the game lock it was copied from (its chain in that skeleton's physics; -1 none) - its physics takes after it.</summary>
    public int Like = -1;
    public int Bones => Math.Max(0, Points.Count - 1);
    public bool Posed => Pose != null && Pose.Count == Points.Count;
    public List<Vector3> PosedPoints() => new List<Vector3>(Posed ? Pose! : Points);
    public float Length
    {
        get { float l = 0; for (int i = 1; i < Points.Count; i++) l += Vector3.Distance(Points[i - 1], Points[i]); return l; }
    }
    public HairLock Clone() => new()
    {
        Points = new List<Vector3>(Points), Follow = Follow, ReachCm = ReachCm, Swing = Swing, Pose = Pose == null ? null : new List<Vector3>(Pose), Like = Like,
    };
    public string Key => string.Create(CultureInfo.InvariantCulture,
        $"{Follow:F2}/{ReachCm:F1}/{Swing:F2}/{string.Join(";", Points.Select(V))}/P{(Posed ? string.Join(";", Pose!.Select(V)) : "")}") + (Like >= 0 ? $"/L{Like}" : "");
    static string V(Vector3 p) => string.Create(CultureInfo.InvariantCulture, $"{p.X:F4},{p.Y:F4},{p.Z:F4}");

    /// <summary>The same lock with n bones, evenly spaced along it (its root and end stay).</summary>
    public void Resample(int n)
    {
        n = Math.Clamp(n, 1, MaxBones);
        if (Points.Count < 2 || n == Bones) return;
        var line = Points.ToList();
        float len = Length;
        if (len < 1e-5f) return;
        // posed: the posed line sampled at the same shares of its own length
        var pl = Posed ? Pose!.ToList() : null;
        Points = Enumerable.Range(0, n + 1).Select(k => HairBonePlan.Along(line, len * k / n)).ToList();
        Pose = null;
        if (pl != null)
        {
            float plen = 0;
            for (int i = 1; i < pl.Count; i++) plen += Vector3.Distance(pl[i - 1], pl[i]);
            Pose = Enumerable.Range(0, n + 1).Select(k => HairBonePlan.Along(pl, plen * k / n)).ToList();
        }
    }

    /// <summary>0.2.3 "Edit these locks": Auto's locks as hand-placed ones, each where Auto put it.</summary>
    public static List<HairLock> FromPlan(HairBonePlan plan, float swing) =>
        plan.Chains.Select(c => new HairLock { Points = new List<Vector3>(c.Points), Swing = swing }).ToList();

    public static float LengthOf(IReadOnlyList<Vector3> pts) { float l = 0; for (int i = 1; i < pts.Count; i++) l += Vector3.Distance(pts[i - 1], pts[i]); return l; }

    /// <summary>0.2.3: the lock cut to `len` metres along the line it had (from its root); each bone keeps its share of the way
    /// down, so full length gives the lock back exactly. Posed points the same share of the posed line. Longer than it was = as it was.</summary>
    public void TrimFrom(IReadOnlyList<Vector3> fullPoints, IReadOnlyList<Vector3>? fullPose, float len)
    {
        if (fullPoints.Count < 2) return;
        var line = fullPoints.ToList();
        float total = LengthOf(line);
        if (total < 1e-5f) return;
        float f = Math.Clamp(len, 0.01f, total) / total;
        Points = Cut(line, f);
        Pose = fullPose != null && fullPose.Count == fullPoints.Count ? Cut(fullPose.ToList(), f) : null;
    }

    static List<Vector3> Cut(List<Vector3> line, float f)
    {
        if (f >= 0.9999f) return line.ToList();
        var at = new List<float> { 0 };
        for (int i = 1; i < line.Count; i++) at.Add(at[i - 1] + Vector3.Distance(line[i - 1], line[i]));
        return at.Select(a => HairBonePlan.Along(line, a * f)).ToList();
    }

    /// <summary>The same lock on the other side of the head (midX: the head's middle; x is your left).</summary>
    public HairLock Mirrored(float midX)
    {
        var c = Clone();
        c.Points = Points.Select(p => new Vector3(2f * midX - p.X, p.Y, p.Z)).ToList();
        if (c.Pose != null) c.Pose = c.Pose.Select(p => new Vector3(2f * midX - p.X, p.Y, p.Z)).ToList();
        return c;
    }

    public HairLockSave ToSave() => new()
    {
        P = Points.SelectMany(p => new[] { p.X, p.Y, p.Z }).ToArray(), Follow = Follow, Reach = ReachCm, Swing = Swing,
        Q = Posed ? Pose!.SelectMany(p => new[] { p.X, p.Y, p.Z }).ToArray() : null, L = Like,
    };

    public static HairLock FromSave(HairLockSave s)
    {
        var l = new HairLock { Follow = Math.Clamp(s.Follow, 0f, 1f), ReachCm = Math.Clamp(s.Reach, 0.5f, 30f), Swing = Math.Clamp(s.Swing, 0f, 1f), Like = Math.Max(-1, s.L) };
        for (int i = 0; s.P != null && i + 2 < s.P.Length; i += 3) l.Points.Add(new Vector3(s.P[i], s.P[i + 1], s.P[i + 2]));
        if (s.Q != null && s.Q.Length == 3 * l.Points.Count)
        {
            l.Pose = new List<Vector3>();
            for (int i = 0; i + 2 < s.Q.Length; i += 3) l.Pose.Add(new Vector3(s.Q[i], s.Q[i + 1], s.Q[i + 2]));
        }
        return l;
    }

    /// <summary>A new lock from a spot on the hair (rig space; pts: the hair's points as shown): its root in the middle of the hair
    /// there, then down the middle of the hair below it, a centimetre at a time, to where the lock ends. Hair that doesn't hang
    /// below the spot gets a short lock straight down, to drag into place. bones: 0 = about one every 8 cm.</summary>
    public static HairLock At(IReadOnlyList<Vector3> pts, Vector3 at, int bones, HairLock? like = null)
    {
        const float R = 0.03f, Slice = 0.0075f, Step = 0.01f;
        var l = like?.Clone() ?? new HairLock();
        l.Pose = null;
        // the root: the middle of the hair within 2 cm of the spot
        var near = pts.Where(p => Vector3.DistanceSquared(p, at) < 0.02f * 0.02f).ToList();
        var c = near.Count >= 5 ? new Vector3(Median(near.Select(p => p.X)), at.Y, Median(near.Select(p => p.Z))) : at;
        var line = new List<Vector3> { c };
        // the hair round the spot's column, top to bottom (only what's near enough to be this lock)
        var col = pts.Where(p => p.Y < c.Y && new Vector2(p.X - c.X, p.Z - c.Z).LengthSquared() < 0.25f * 0.25f).OrderByDescending(p => p.Y).ToList();
        var drift = Vector2.Zero;
        int lo = 0;
        for (float y = c.Y - Step; y > c.Y - 1.6f && line.Count < 200; y -= Step)
        {
            var prev = line[^1];
            var guess = new Vector2(prev.X, prev.Z) + drift;
            while (lo < col.Count && col[lo].Y > y + Slice) lo++;
            var xs = new List<float>(); var zs = new List<float>();
            for (int i = lo; i < col.Count && col[i].Y > y - Slice; i++)
                if (new Vector2(col[i].X - guess.X, col[i].Z - guess.Y).LengthSquared() < R * R) { xs.Add(col[i].X); zs.Add(col[i].Z); }
            if (xs.Count < 3) break;
            var next = new Vector2(Median(xs), Median(zs));
            var step = next - new Vector2(prev.X, prev.Z);
            if (step.Length() > 0.015f) next = new Vector2(prev.X, prev.Z) + Vector2.Normalize(step) * 0.015f;   // no jumping to another lock
            drift = Vector2.Lerp(drift, next - new Vector2(prev.X, prev.Z), 0.5f);
            line.Add(new Vector3(next.X, y, next.Y));
        }
        for (int pass = 0; pass < 2 && line.Count > 2; pass++)
        {
            var sm = new List<Vector3>(line);
            for (int i = 1; i < line.Count - 1; i++) { var a = line[i - 1] * 0.25f + line[i] * 0.5f + line[i + 1] * 0.25f; sm[i] = new Vector3(a.X, line[i].Y, a.Z); }
            line = sm;
        }
        float len = 0;
        for (int i = 1; i < line.Count; i++) len += Vector3.Distance(line[i - 1], line[i]);
        if (len < 0.03f) { line = new List<Vector3> { c, c - new Vector3(0, 0.08f, 0) }; len = 0.08f; }
        int n = bones > 0 ? Math.Clamp(bones, 1, MaxBones) : Math.Clamp((int)MathF.Round(len / 0.08f), 2, 7);
        l.Points = Enumerable.Range(0, n + 1).Select(k => HairBonePlan.Along(line, len * k / n)).ToList();
        return l;
    }

    static float Median(IEnumerable<float> v)
    {
        var a = v.ToList();
        a.Sort();
        return a.Count == 0 ? 0f : a[a.Count / 2];
    }
}

/// <summary>A hand-placed lock as kept in Tailor's settings (per hair): x, y, z per point.</summary>
public sealed class HairLockSave
{
    public float[] P = Array.Empty<float>();
    public float Follow = 1f, Reach = 6f, Swing = 0.5f;
    public float[]? Q;                   // 0.1.24: where its points sit once posed (null: where the hair was made)
    public int L = -1;                   // 0.1.27: the game lock it was copied from
}

/// <summary>0.2.22: how lively one area's locks are, on top of the whole hair's (1 = no change).</summary>
public sealed class MoveTune
{
    public float Bounce = 1f, Swing = 1f, Heavy = 1f, Wind = 1f, Shape = 1f;
    public bool Any => Bounce != 1f || Swing != 1f || Heavy != 1f || Wind != 1f || Shape != 1f;
    public string Key => string.Create(CultureInfo.InvariantCulture, $"{Bounce:F2}/{Swing:F2}/{Heavy:F2}/{Wind:F2}/{Shape:F2}");
    public MoveTune Clone() => (MoveTune)MemberwiseClone();
}

public sealed class HairChainPlan
{
    public string Zone = "";               // f, fl, l, bl, b, br, r, fr (+ a number when two share a place)
    public float Angle;                    // degrees round the head: 0 front, + your left
    public List<Vector3> Points = new();   // rig space: each bone's head, then the tip
    public List<string> Names = new();     // one per bone
    public float Length;
    /// <summary>0.1.19, a hand-placed lock's own: how much the hair rides it, how far round (metres, 0 = no limit), how loose it
    /// swings (below 0: the settings'), and which lock it is.</summary>
    public float Follow = 1f, Reach, Swing = -1f;
    public int Lock = -1;
    public int Like = -1;                  // 0.1.27: the game lock its physics takes after (-1: the nearest)
    /// <summary>0.1.24: where its points sit once posed (null: where the hair was made) - the bones' rest in the skeleton.</summary>
    public List<Vector3>? Posed;
    public List<Vector3> PosePoints => Posed ?? Points;
}

public sealed class HairBonePlan
{
    public string Set = "";                // the hair skeleton's number, "0123"
    public List<HairChainPlan> Chains = new();
    public Matrix4x4 Kao = Matrix4x4.Identity;     // the head bone at rest (rig space)
    public Vector3 HeadCenter;
    public float HeadRadius;
    public float RootY;
    public string Note = "";
    public bool Manual;                    // 0.1.19: from locks placed by hand
    public int BoneCount => Chains.Sum(c => c.Names.Count);
    /// <summary>Bones Tailor added to a hair skeleton (j_ex_h0123_tl...).</summary>
    public static readonly Regex Ours = new(@"^j_ex_h\d{4}_tl", RegexOptions.Compiled);
    public static Action<string>? Debug;

    static string ZoneOf(float a)
    {
        float u = MathF.Abs(a);
        string side = a >= 0 ? "l" : "r";
        if (u <= 22.5f) return "f";
        if (u <= 67.5f) return "f" + side;
        if (u <= 112.5f) return side;
        if (u <= 157.5f) return "b" + side;
        return "b";
    }

    /// <summary>Chains down the hair. pts: the hair's points (LOD 0) in rig space; kao: the head bone at rest.</summary>
    public static HairBonePlan Make(IReadOnlyList<Vector3> pts, Matrix4x4 kao, int set, HairBoneSettings s)
    {
        var plan = new HairBonePlan { Set = Math.Clamp(set, 0, 9999).ToString("D4"), Kao = kao };
        var K = kao.Translation;
        float yRoot = K.Y + 0.015f + s.StartCm / 100f;
        plan.RootY = yRoot;
        var C = plan.FindHead(pts);

        // the hair hanging below the roots, by angle round the head (deeper hanging counts more)
        var hang = new List<(Vector3 p, float a, float w)>();
        foreach (var p in pts)
        {
            if (p.Y >= yRoot) continue;
            float a = MathF.Atan2(p.X - C.X, p.Z - C.Y) * 180f / MathF.PI;
            hang.Add((p, a, MathF.Max(0.005f, yRoot - p.Y)));
        }
        if (hang.Count < 40) { plan.Note = "This hair doesn't hang below your head - there's nothing for new bones to swing."; return plan; }
        const int NB = 72;
        static int Bin(float a) => ((int)MathF.Floor((a + 180f) / 5f) % NB + NB) % NB;
        var hist = new double[NB];
        foreach (var (_, a, w) in hang) hist[Bin(a)] += w;
        double max = hist.Max(), total = hist.Sum();
        var occ = hist.Select(x => x > max * 0.01).ToArray();

        // runs of occupied angles round the head (gaps up to 10 degrees bridged): each is one hanging part
        var clusters = new List<List<int>>();
        int start = Array.FindIndex(occ, o => !o);
        if (start < 0)
        {
            int light = Array.IndexOf(hist, hist.Min());
            clusters.Add(Enumerable.Range(1, NB).Select(i => (light + i) % NB).ToList());
        }
        else
        {
            List<int>? cur = null;
            var gap = new List<int>();
            for (int i = 1; i <= NB; i++)
            {
                int b = (start + i) % NB;
                if (occ[b])
                {
                    if (cur == null) { cur = new List<int>(); clusters.Add(cur); }
                    else cur.AddRange(gap);
                    gap.Clear();
                    cur.Add(b);
                }
                else if (cur != null)
                {
                    gap.Add(b);
                    if (gap.Count > 2) { cur = null; gap.Clear(); }
                }
            }
        }
        double W(List<int> c) => c.Sum(b => hist[b]);
        Debug?.Invoke($"centre ({C.X:F3}, {C.Y:F3}) roots at {yRoot:F3}, {hang.Count} hanging; bins " + string.Join(" ", hist.Select((x, i) => x > max * 0.01 ? $"{i * 5 - 180}:{x / max:F2}" : "")).Trim()
                      + "; clusters " + string.Join(" | ", clusters.Select(c => $"{c[0] * 5 - 180}..{c[^1] * 5 - 175} ({W(c) / total:P0})")));
        clusters = clusters.Where(c => W(c) >= total * 0.03).ToList();
        if (clusters.Count == 0) { plan.Note = "Couldn't find where this hair hangs."; return plan; }

        // how many locks per part: by how wide it is (one every ~40 degrees), or the number asked for spread by width
        var per = new int[clusters.Count];
        if (s.Chains <= 0)
        {
            for (int i = 0; i < clusters.Count; i++) per[i] = Math.Clamp((int)MathF.Round(clusters[i].Count * 5f / 40f), 1, 6);
            while (per.Sum() > 12) { int i = Array.IndexOf(per, per.Max()); per[i]--; }
        }
        else
        {
            var order = Enumerable.Range(0, clusters.Count).OrderByDescending(i => W(clusters[i])).ToList();
            int want = Math.Clamp(s.Chains, 1, 16);
            foreach (int i in order.Take(want)) per[i] = 1;
            int left = want - per.Sum();
            while (left > 0)
            {
                // the next lock goes where the locks are widest apart
                int i = Enumerable.Range(0, clusters.Count).Where(j => per[j] > 0).OrderByDescending(j => clusters[j].Count / (double)per[j]).First();
                per[i]++;
                left--;
            }
        }

        // each lock: an equal share of its part's hair (by weight), its middle line down to its end
        var locks = new List<(List<int> bins, float angle)>();
        for (int ci = 0; ci < clusters.Count; ci++)
        {
            int k = per[ci];
            if (k <= 0) continue;
            var bins = clusters[ci];
            double cw = W(bins), acc = 0;
            var parts = Enumerable.Range(0, k).Select(_ => new List<int>()).ToList();
            foreach (int b in bins)
            {
                double mid = (acc + hist[b] / 2) / Math.Max(cw, 1e-9);
                acc += hist[b];
                parts[Math.Clamp((int)(mid * k), 0, k - 1)].Add(b);
            }
            foreach (var part in parts.Where(p => p.Count > 0))
            {
                double sx = 0, sy = 0;
                foreach (int b in part) { double a = ((b + 0.5) * 5.0 - 180.0) * Math.PI / 180.0; sx += Math.Sin(a) * hist[b]; sy += Math.Cos(a) * hist[b]; }
                locks.Add((part, (float)(Math.Atan2(sx, sy) * 180.0 / Math.PI)));
            }
        }
        foreach (var (bins, angle) in locks.OrderBy(l => l.angle))
        {
            var inBins = new HashSet<int>(bins);
            var lp = hang.Where(x => inBins.Contains(Bin(x.a))).Select(x => x.p).ToList();
            if (lp.Count < 20) continue;
            var line = MiddleLine(lp, yRoot);
            if (line.Count < 2) continue;
            float len = 0;
            for (int i = 1; i < line.Count; i++) len += Vector3.Distance(line[i - 1], line[i]);
            if (len < 0.04f) continue;
            int n = s.Bones > 0 ? Math.Clamp(s.Bones, 1, 12) : Math.Clamp((int)MathF.Round(len / 0.08f), 2, 7);
            var ch = new HairChainPlan { Zone = ZoneOf(angle), Angle = angle, Length = len };
            for (int k = 0; k <= n; k++) ch.Points.Add(Along(line, len * k / n));
            plan.Chains.Add(ch);
        }
        if (plan.Chains.Count == 0) { plan.Note = "The hair's hanging parts are too short or too thin for bones."; return plan; }
        plan.Name();
        return plan;
    }

    /// <summary>The head (rig space): the middle of the hair above the roots seen from above, and how high the hair goes there.
    /// Returns that middle (x, z).</summary>
    Vector2 FindHead(IReadOnlyList<Vector3> pts)
    {
        var K = Kao.Translation;
        double cx = 0, cz = 0;
        int nc = 0;
        foreach (var p in pts) if (p.Y >= RootY) { cx += p.X; cz += p.Z; nc++; }
        var C = nc > 20 ? new Vector2((float)(cx / nc), (float)(cz / nc)) : new Vector2(K.X, K.Z - 0.03f);
        float top = float.MinValue;
        foreach (var p in pts) if (Vector2.Distance(new Vector2(p.X, p.Z), C) < 0.05f) top = MathF.Max(top, p.Y);
        float yTop = top > K.Y + 0.08f && top < K.Y + 0.35f ? top : K.Y + 0.17f;
        float h = yTop - K.Y;
        HeadCenter = new Vector3(C.X, K.Y + 0.45f * h, C.Y);
        HeadRadius = Math.Clamp(0.38f * h, 0.04f, 0.11f);
        return C;
    }

    /// <summary>Names: the place round the head (numbered where two share one), then a, b, c... down the lock.</summary>
    void Name()
    {
        foreach (var g in Chains.GroupBy(c => c.Zone).ToList())
        {
            var list = g.OrderBy(c => c.Angle).ToList();
            for (int i = 0; i < list.Count; i++) if (list.Count > 1) list[i].Zone += (i + 1).ToString(CultureInfo.InvariantCulture);
        }
        foreach (var ch in Chains)
        {
            ch.Names.Clear();
            for (int k = 0; k < ch.Points.Count - 1; k++) ch.Names.Add($"j_ex_h{Set}_tl{ch.Zone}_{(char)('a' + k)}");
        }
    }

    /// <summary>0.1.19: chains where the locks were put (pts: the hair's points, for the head's size; kao: the head bone at rest).
    /// The chains keep the locks' order (Lock = its number).</summary>
    public static HairBonePlan FromLocks(IReadOnlyList<Vector3> pts, Matrix4x4 kao, int set, HairBoneSettings s, IReadOnlyList<HairLock> locks)
    {
        var plan = new HairBonePlan { Set = Math.Clamp(set, 0, 9999).ToString("D4"), Kao = kao, Manual = true };
        plan.RootY = kao.Translation.Y + 0.015f + s.StartCm / 100f;
        var C = plan.FindHead(pts);
        for (int li = 0; li < locks.Count && plan.Chains.Count < HairLock.MaxLocks; li++)
        {
            var l = locks[li];
            if (l.Bones > HairLock.MaxBones) { l = l.Clone(); l.Resample(HairLock.MaxBones); }
            // points closer than 5 mm to the one before are dropped (a bone needs a length) - and their posed ones with them
            var p = new List<Vector3>();
            var posed = l.Posed ? new List<Vector3>() : null;
            for (int i = 0; i < l.Points.Count; i++)
                if (p.Count == 0 || Vector3.Distance(p[^1], l.Points[i]) >= 0.005f) { p.Add(l.Points[i]); posed?.Add(l.Pose![i]); }
            if (p.Count < 2) continue;
            // a posed bone needs a length too
            if (posed != null && Enumerable.Range(1, posed.Count - 1).Any(i => Vector3.Distance(posed[i - 1], posed[i]) < 0.003f)) posed = null;
            var root = p[0];
            float a = MathF.Atan2(root.X - C.X, root.Z - C.Y) * 180f / MathF.PI;
            float len = 0;
            for (int i = 1; i < p.Count; i++) len += Vector3.Distance(p[i - 1], p[i]);
            plan.Chains.Add(new HairChainPlan
            {
                Zone = ZoneOf(a), Angle = a, Points = p, Length = len, Lock = li,
                Follow = Math.Clamp(l.Follow, 0f, 1f), Reach = Math.Clamp(l.ReachCm, 0.5f, 30f) / 100f, Swing = Math.Clamp(l.Swing, 0f, 1f), Like = l.Like,
                Posed = posed,
            });
        }
        if (plan.Chains.Count == 0) { plan.Note = "No locks yet - press Add a lock, then click the hair in the body view where the lock starts."; return plan; }
        plan.Name();
        return plan;
    }

    /// <summary>The middle of a lock, every centimetre from the roots down to its lowest point (median across, smoothed).</summary>
    static List<Vector3> MiddleLine(List<Vector3> lp, float yRoot)
    {
        float yMin = lp.Min(p => p.Y);
        var sorted = lp.OrderByDescending(p => p.Y).ToList();
        var line = new List<Vector3>();
        int lo = 0;
        int steps = 0;      // 0.3.2: ten metres at most (a point far down went on for ever)
        for (float y = yRoot - 0.005f; y > yMin - 0.005f && steps < 1000; y -= 0.01f, steps++)
        {
            float hi = y + 0.0125f, low = y - 0.0125f;
            while (lo < sorted.Count && sorted[lo].Y > hi) lo++;
            var xs = new List<float>(); var zs = new List<float>();
            for (int i = lo; i < sorted.Count && sorted[i].Y > low; i++) { xs.Add(sorted[i].X); zs.Add(sorted[i].Z); }
            if (xs.Count < 3) continue;
            xs.Sort(); zs.Sort();
            line.Add(new Vector3(xs[xs.Count / 2], MathF.Max(y, yMin), zs[zs.Count / 2]));
        }
        for (int pass = 0; pass < 2 && line.Count > 2; pass++)
        {
            var sm = new List<Vector3>(line);
            for (int i = 1; i < line.Count - 1; i++)
            {
                var a = line[i - 1] * 0.25f + line[i] * 0.5f + line[i + 1] * 0.25f;
                sm[i] = new Vector3(a.X, line[i].Y, a.Z);
            }
            line = sm;
        }
        return line;
    }

    public static Vector3 Along(List<Vector3> line, float d)
    {
        for (int i = 1; i < line.Count; i++)
        {
            float seg = Vector3.Distance(line[i - 1], line[i]);
            if (d <= seg || i == line.Count - 1) return seg < 1e-6f ? line[i] : Vector3.Lerp(line[i - 1], line[i], Math.Clamp(d / seg, 0f, 1f));
            d -= seg;
        }
        return line[^1];
    }

    /// <summary>Each bone at rest in rig space: its head where planned, its +X (the game's way) down to the next point, its +Y out
    /// from the head. (name, parent's name, rest matrix).</summary>
    public List<(string name, string parent, Matrix4x4 rest)> Frames(bool posed = false)
    {
        var res = new List<(string, string, Matrix4x4)>();
        foreach (var ch in Chains)
        {
            var Q = posed ? ch.PosePoints : ch.Points;
            var root = ch.Points[0];
            var outward = new Vector3(root.X - HeadCenter.X, 0, root.Z - HeadCenter.Z);
            outward = outward.LengthSquared() < 1e-8f ? -Vector3.UnitZ : Vector3.Normalize(outward);
            for (int k = 0; k < ch.Names.Count; k++)
            {
                var x = ch.Points[k + 1] - ch.Points[k];
                x = x.LengthSquared() < 1e-12f ? -Vector3.UnitY : Vector3.Normalize(x);
                var y = outward - x * Vector3.Dot(x, outward);
                if (y.LengthSquared() < 1e-6f) { y = Vector3.Cross(x, Vector3.UnitX); if (y.LengthSquared() < 1e-6f) y = Vector3.Cross(x, Vector3.UnitZ); }
                y = Vector3.Normalize(y);
                var z = Vector3.Cross(x, y);
                // posed (0.1.24): the same frame swung the shortest way onto the posed direction (no twist), at the posed point
                if (!ReferenceEquals(Q, ch.Points))
                {
                    var qx = Q[k + 1] - Q[k];
                    if (qx.LengthSquared() > 1e-12f)
                    {
                        qx = Vector3.Normalize(qx);
                        float dot = Math.Clamp(Vector3.Dot(x, qx), -1f, 1f);
                        if (dot < 0.99999f)
                        {
                            var axis = Vector3.Cross(x, qx);
                            if (axis.LengthSquared() < 1e-10f) axis = y;
                            var turn = Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Acos(dot));
                            x = qx; y = Vector3.Normalize(Vector3.Transform(y, turn)); z = Vector3.Cross(x, y);
                        }
                    }
                }
                var m = new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, Q[k].X, Q[k].Y, Q[k].Z, 1);
                res.Add((ch.Names[k], k == 0 ? "j_kao" : ch.Names[k - 1], m));
            }
        }
        return res;
    }
}

/// <summary>What the new hair files are built from: the hair's own skeleton and physics (bones are added to them), else a
/// game hair skeleton and physics of your race (copied for their format), else your race's body skeleton (its types only).</summary>
public sealed class HairBoneTemplates
{
    public byte[]? OwnSklb, OwnPhyb;
    public int OwnSkel = -1;                       // the skeleton number the hair loads now (-1: none)
    public byte[]? GameSklb, GamePhyb;
    public string GameFrom = "";                   // which game hair they came from
    public byte[]? BodySklb;
    /// <summary>0.2.3: the shapes from your body hair stays off (HairBoneSettings.Chest: breasts, upper chest, upper back, butt);
    /// null when there's no body to fit them to.</summary>
    public List<BodyShape>? ChestShapes;
    /// <summary>0.1.27: the physics your bones take after (a game hairstyle's, HairBoneSettings.Like), and where each of its locks
    /// starts on your head (rig space, by chain of its simulator with the most locks).</summary>
    public byte[]? LikePhyb;
    public List<Vector3>? LikeRoots;
    public string LikeFrom = "";
    public HairBoneTemplates With(byte[]? likePhyb, List<Vector3>? roots, string from)
    {
        var c = (HairBoneTemplates)MemberwiseClone();
        c.LikePhyb = likePhyb; c.LikeRoots = roots; c.LikeFrom = from;
        return c;
    }

    /// <summary>The files new hair bones are built from (game: a game path's bytes, or null). own*: the skeleton the hair loads
    /// now and its physics, if any. gameEst: the hairstyle's skeleton number comes from the game's own table (a hair you aren't
    /// wearing whose mod gives none) - then the new bones join that skeleton. Else the first of your race's game hair
    /// skeletons with physics is the pattern, and your body's skeleton is read too.</summary>
    public static HairBoneTemplates Load(string race, int set, int ownSkel, byte[]? ownSklb, byte[]? ownPhyb, bool gameEst,
                                         Func<string, byte[]?> game, Action<Exception>? warn = null)
    {
        var t = new HairBoneTemplates { OwnSkel = ownSkel };
        if (ownSkel > 0)
        {
            t.OwnSklb = ownSklb; t.OwnPhyb = ownPhyb;
            if (t.OwnSklb == null) t.OwnSkel = -1;
        }
        byte[]? Get(string gp) { try { return game(gp); } catch { return null; } }
        try
        {
            var est = Get(Est.HairPath);
            int raceNum = int.Parse(race.Substring(1));
            var table = est != null ? Est.Read(est) : new Dictionary<(int set, int race), int>();
            // a hair you aren't wearing whose hairstyle has a skeleton in the game: the new bones join that one (its bones stay)
            if (t.OwnSkel <= 0 && gameEst && table.TryGetValue((set, raceNum), out var gameSkel) && gameSkel > 0)
            {
                var sk = Get(Est.SkeletonPath(race, gameSkel));
                if (sk != null && SklbFile.IsSklb(sk)) { t.OwnSkel = gameSkel; t.OwnSklb = sk; t.OwnPhyb = Get(Est.PhysicsPath(race, gameSkel)); }
            }
            if (est != null)
            {
                // the game's hair skeletons for your race, the ones with physics first
                foreach (var skel in table.Where(kv => kv.Key.race == raceNum && kv.Value > 0).Select(kv => kv.Value).Distinct().OrderBy(x => x))
                {
                    var sk = Get(Est.SkeletonPath(race, skel));
                    if (sk == null || !SklbFile.IsSklb(sk)) continue;
                    var ph = Get(Est.PhysicsPath(race, skel));
                    bool sims = false;
                    try { sims = ph != null && PhybDoc.Read(ph).Sims.Count > 0; } catch { ph = null; }
                    if (t.GameSklb == null || (t.GamePhyb == null && sims)) { t.GameSklb = sk; t.GamePhyb = sims ? ph : null; t.GameFrom = $"the game's hair skeleton h{skel:D4}"; }
                    if (sims) break;
                }
            }
        }
        catch (Exception e) { warn?.Invoke(e); }
        t.BodySklb = Get($"chara/human/{race}/skeleton/base/b0001/skl_{race}b0001.sklb");
        return t;
    }
}

/// <summary>0.1.25: a bone of a game hairstyle's skeleton, at rest on your head (rig space).</summary>
public sealed class GameHairBone
{
    public string Name = "", Parent = "";
    public Matrix4x4 Rest = Matrix4x4.Identity;
    public bool Moves;                 // its physics moves it
}

/// <summary>0.1.28: how well a game hairstyle's skeleton suits a hair (GameHairSkeleton.Fit).</summary>
public struct HairFit
{
    public float Cover;        // of the hair that should sway, the share within reach of its locks (0 - 1)
    public float Used;         // of its locks' length, the share with hair near it (0 - 1)
    public float Score;        // Cover x (0.5 + 0.5 x Used): what the list is sorted by
    public int Locks;
    public bool Short;         // (nearly) nothing hangs below the head: Cover is over the whole hair
}

/// <summary>0.1.25: the game's hair skeletons, to put a hair on one (EST only).</summary>
public static class GameHairSkeleton
{
    /// <summary>A hair skeleton file's bones, placed on your head (kao: your head bone at rest, rig space); simulated: the bones
    /// its physics moves (null: unknown - all of them).</summary>
    public static List<GameHairBone> Read(byte[] sklb, Matrix4x4 kao, IReadOnlySet<string>? simulated)
    {
        var sk = SklbFile.Read(sklb);
        var bones = HkSkeleton.Bones(HkTagFile.Read(sk.Havok));
        var ms = HkSkeleton.ModelSpace(bones);
        int ki = bones.FindIndex(b => b.Name == "j_kao");
        if (ki < 0) throw new InvalidDataException("its skeleton has no head bone");
        if (!Matrix4x4.Invert(ms[ki], out var kinv)) throw new InvalidDataException("its head bone can't be read right");
        var res = new List<GameHairBone>();
        for (int i = 0; i < bones.Count; i++)
        {
            int pi = bones[i].Parent;
            res.Add(new GameHairBone
            {
                Name = bones[i].Name, Parent = pi >= 0 && pi < bones.Count ? bones[pi].Name : "",
                Rest = ms[i] * kinv * kao, Moves = simulated == null || simulated.Contains(bones[i].Name),
            });
        }
        return res;
    }

    /// <summary>0.1.27: the simulator a physics file's hair is in (the one with the most locks).</summary>
    public static PhybSimDoc? MainSim(PhybDoc doc) => doc.Sims.Where(x => x.Chains.Count > 0).OrderByDescending(x => x.Chains.Count).FirstOrDefault();

    /// <summary>0.1.27: each lock of a game skeleton's physics as a line on your head (rig space): its bones' heads in order, then
    /// where its last bone ends (the chain's last-bone offset, else as long as the bone before). other: bones of yours (j_kami...)
    /// a chain may use. Index = chain number; null for a chain with no bone found.</summary>
    public static List<List<Vector3>?> Lines(IReadOnlyList<GameHairBone> bones, PhybDoc doc, IReadOnlyDictionary<string, Vector3>? other = null)
    {
        var at = bones.ToDictionary(b => b.Name, b => b.Rest, StringComparer.Ordinal);
        var res = new List<List<Vector3>?>();
        var sim = MainSim(doc);
        if (sim == null) return res;
        foreach (var ch in sim.Chains)
        {
            var pts = new List<Vector3>();
            Matrix4x4? last = null;
            foreach (var n in ch.Nodes)
            {
                if (n.Bone.Length == 0) continue;
                if (at.TryGetValue(n.Bone, out var r)) { pts.Add(r.Translation); last = r; }
                else if (other != null && other.TryGetValue(n.Bone, out var o)) { pts.Add(o); last = Matrix4x4.CreateTranslation(o); }
            }
            if (pts.Count == 0) { res.Add(null); continue; }
            Vector3 end;
            if (last is { } lr && ch.LastBoneOffset.Length() > 1e-4f) end = Vector3.Transform(ch.LastBoneOffset, lr);
            else if (pts.Count >= 2) end = pts[^1] + (pts[^1] - pts[^2]);
            else end = pts[^1] + new Vector3(0, -0.06f, 0);
            pts.Add(end);
            res.Add(pts);
        }
        return res;
    }

    /// <summary>0.1.27: a game skeleton's locks as your own to edit - one per chain of its physics (at most 16 x 10 bones), each
    /// remembering the chain it came from so its physics takes after it.</summary>
    public static List<HairLock> Locks(IReadOnlyList<GameHairBone> bones, PhybDoc doc, IReadOnlyDictionary<string, Vector3>? other = null)
    {
        var res = new List<HairLock>();
        var lines = Lines(bones, doc, other);
        for (int c = 0; c < lines.Count && res.Count < HairLock.MaxLocks; c++)
        {
            if (lines[c] is not { Count: >= 2 } pts) continue;
            var lk = new HairLock { Points = pts, ReachCm = 12f, Like = c };
            if (lk.Bones > HairLock.MaxBones) lk.Resample(HairLock.MaxBones);
            res.Add(lk);
        }
        return res;
    }

    /// <summary>0.1.28: how well a game hairstyle's locks suit a hair, to pick the skeleton that fits best. pts: the hair's
    /// points (rig space); lines: the skeleton's locks on your head (Lines); kao: your head bone at rest.
    /// Cover = of the hair that hangs (below the head bone - the part that should sway; a short hair: all of it), the share
    /// within reach of some lock. Used = of the locks' length, the share with hair near it (bones out in thin air carry
    /// nothing, and tell of a hairstyle much longer or wider than this one). Score = Cover x (0.5 + 0.5 x Used).</summary>
    public static HairFit Fit(IReadOnlyList<Vector3> pts, IReadOnlyList<List<Vector3>?> lines, Vector3 kao, float reach = 0.07f)
    {
        var fit = new HairFit();
        var locks = lines.Where(l => l is { Count: >= 2 }).Select(l => l!).ToList();
        fit.Locks = locks.Count;
        if (pts.Count == 0 || locks.Count == 0) return fit;
        // a few thousand points say as much as all of them
        int step = Math.Max(1, pts.Count / 4000);
        float hangY = kao.Y + 0.015f;
        var sample = new List<Vector3>();
        for (int i = 0; i < pts.Count; i += step) sample.Add(pts[i]);
        var hang = sample.Where(v => v.Y < hangY).ToList();
        fit.Short = hang.Count < Math.Max(8, sample.Count / 20);
        var hair = fit.Short ? sample : hang;
        float r2 = reach * reach;
        int near = 0;
        foreach (var v in hair)
        {
            bool hit = false;
            foreach (var l in locks)
            {
                for (int k = 0; k + 1 < l.Count && !hit; k++) hit = SegDist2(v, l[k], l[k + 1]) <= r2;
                if (hit) break;
            }
            if (hit) near++;
        }
        fit.Cover = (float)near / hair.Count;
        // the locks, a dot every 2 cm: is there hair by it?
        int dots = 0, used = 0;
        foreach (var l in locks)
            for (int k = 0; k + 1 < l.Count; k++)
            {
                float len = Vector3.Distance(l[k], l[k + 1]);
                int n = Math.Max(1, (int)MathF.Ceiling(len / 0.02f));
                for (int j = 0; j < n; j++)
                {
                    var d = Vector3.Lerp(l[k], l[k + 1], (j + 0.5f) / n);
                    dots++;
                    foreach (var v in sample) if (Vector3.DistanceSquared(v, d) <= r2) { used++; break; }
                }
            }
        fit.Used = dots == 0 ? 0 : (float)used / dots;
        fit.Score = fit.Cover * (0.5f + 0.5f * fit.Used);
        return fit;
    }

    static float SegDist2(Vector3 p, Vector3 a, Vector3 b)
    {
        var ab = b - a;
        float d = Vector3.Dot(ab, ab);
        float t = d < 1e-12f ? 0 : Math.Clamp(Vector3.Dot(p - a, ab) / d, 0f, 1f);
        return Vector3.DistanceSquared(p, a + ab * t);
    }

    /// <summary>Your race's hair skeletons in the game's EST table: number, the hairstyles that load it, and how many of its bones
    /// its physics moves (read with get: game path -> bytes or null). Only the ones with moving bones.</summary>
    public static List<(int skel, List<int> sets, int moving)> List(byte[]? est, string race, Func<string, byte[]?> get)
    {
        var res = new List<(int, List<int>, int)>();
        if (est == null || race.Length < 5 || !int.TryParse(race.Substring(1), out int raceNum)) return res;
        var table = Est.Read(est);
        foreach (var g in table.Where(kv => kv.Key.race == raceNum && kv.Value > 0).GroupBy(kv => kv.Value).OrderBy(g => g.Key))
        {
            int moving = 0;
            try
            {
                var ph = get(Est.PhysicsPath(race, g.Key));
                if (ph != null) moving = PhybDoc.Read(ph).Simulated().Count(n => n.StartsWith("j_ex_h", StringComparison.Ordinal));
            }
            catch { }
            if (moving > 0) res.Add((g.Key, g.Select(kv => kv.Key.set).OrderBy(x => x).ToList(), moving));
        }
        return res;
    }
}

public sealed class HairBoneFiles
{
    public string Race = "";                       // c1801
    public int HairSet, Skel;
    public byte[] Sklb = Array.Empty<byte>(), Phyb = Array.Empty<byte>();
    public string SklbPath => Est.SkeletonPath(Race, Skel);
    public string PhybPath => Est.PhysicsPath(Race, Skel);
    public bool Added;                             // added to the hair's own skeleton (its EST entry stays)
    public bool NeedsEst => !Added;
    /// <summary>0.1.25: a game hairstyle's skeleton - the EST edit alone (no skeleton or physics file).</summary>
    public bool EstOnly;
    /// <summary>0.1.29: from a game hairstyle's skeleton (its number; 0 = not) - loaded as it is (EstOnly), or as the hair's own
    /// copy of it with its movement changed.</summary>
    public int GameSkel;
    /// <summary>0.2.15, held hair: this one is before its weights are made; this makes them for the bones a finished hair rides (HeldHair.Pick).</summary>
    public Func<IReadOnlySet<string>, HairBoneFiles>? HeldFor;
    public string HeldShort = "";
    /// <summary>0.2.80: nothing on this hair hangs down: it's held on a short hair skeleton (GameSkel, ShortHeld).</summary>
    public bool Short;
    /// <summary>0.1.29: only the physics file (the hair's own, its movement changed) - no skeleton, no EST edit.</summary>
    public bool PhybOnly;
    public List<string> Notes = new();
    public string Made = "";                       // what it was built from
    public int Bones;                              // new bones
    public HairBoneFiles Copy() => (HairBoneFiles)MemberwiseClone();
    public string BoneNoteShort => HeldShort.Length > 0 ? HeldShort : EstOnly ? $"on the game's hair skeleton h{Skel:D4} ({Bones} moving bones)"
                                 : PhybOnly ? $"its physics changed (skeleton h{Skel:D4})"
                                 : GameSkel > 0 ? $"on its own copy of the game's hair skeleton h{GameSkel:D4}, its movement changed"
                                 : $"{Bones} new hair bones in skeleton h{Skel:D4}";
}

/// <summary>Saving new hair bones into the hair's mod: the skeleton and physics files go beside the hair (or where the mod
/// already keeps them), and every option that brings the hair also brings them, with the EST edit that loads them.</summary>
public static class HairBoneSave
{
    static string Norm(string p) => p.Replace('\\', '/').TrimStart('/');

    /// <summary>Every file to write (paths inside the mod folder): the skeleton, the physics, the option files changed.
    /// was (0.2.21): the mod before Tailor's bones - what earlier saves put in comes out first, so new bones replace them;
    /// f null: they only come out.</summary>
    public static Dictionary<string, byte[]> Files(string modRoot, string hairRel, HairBoneFiles? f, out string note, HairWas? was = null, string race = "", int set = 0)
    {
        var opts = new ModOptions(modRoot);
        var back = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var undone = was?.Undo(opts, race, set, back) ?? new HashSet<string>();
        if (f == null)
        {
            foreach (var file in undone) back[file] = opts.Bytes(file);
            note = "without Tailor's bones";
            return back;
        }
        var cs = opts.AllProviding(hairRel);
        if (cs.Count == 0) cs = new List<ModOptions.Container> { opts.Default()! };
        // beside the hair: the part of its path before "chara/" (an option's folder), else its folder
        string hr = Norm(hairRel);
        int at = hr.IndexOf("chara/", StringComparison.OrdinalIgnoreCase);
        string prefix = at >= 0 ? hr.Substring(0, at) : hr.LastIndexOf('/') is var sl && sl >= 0 ? hr.Substring(0, sl + 1) : "";
        var changed = new HashSet<string>(undone, StringComparer.OrdinalIgnoreCase);
        if (f.EstOnly)
        {
            // 0.1.25, a game hairstyle's skeleton: the EST edit that loads it is all
            foreach (var c in cs) changed.Add(opts.SetHairEst(c, f.Race, f.HairSet, f.Skel));
            var only = new Dictionary<string, byte[]>(back, StringComparer.OrdinalIgnoreCase);
            foreach (var file in changed) only[file] = opts.Bytes(file);
            note = f.BoneNoteShort + $", loaded for hairstyle {f.HairSet} by an EST edit in {string.Join(", ", cs.Select(c => c.Name))}";
            return only;
        }
        // 0.2.27: each save writes its skeleton and physics under a new file name. The game keeps a skeleton it has loaded
        // by its file's path and goes on using it after the file changes (redraws don't drop it): a save into the same file
        // name left the character on the old skeleton (Dec 16, 2026: the side hair bones the front rides were
        // missing in game, so the front hung stiff). The maker's own file isn't written over; an earlier save's file comes
        // out (HairWas.AddedSkeletons).
        string stamp = DateTime.Now.ToString("yyMMddHHmmssff");
        string Fresh(string rel) => rel.Insert(rel.LastIndexOf('.'), ".t" + stamp);
        string skRel = Fresh(prefix + f.SklbPath), phRel = Fresh(prefix + f.PhybPath);
        foreach (var c in cs)
        {
            if (!f.PhybOnly) changed.Add(opts.SetFile(c, f.SklbPath, skRel));
            changed.Add(opts.SetFile(c, f.PhybPath, phRel));
            if (f.NeedsEst && !f.PhybOnly) changed.Add(opts.SetHairEst(c, f.Race, f.HairSet, f.Skel));
        }
        var res = new Dictionary<string, byte[]>(back, StringComparer.OrdinalIgnoreCase) { [phRel] = f.Phyb };
        if (!f.PhybOnly) res[skRel] = f.Sklb;
        foreach (var file in changed) res[file] = opts.Bytes(file);
        note = f.BoneNoteShort + (f.NeedsEst ? $", loaded for hairstyle {f.HairSet} by an EST edit" : "") + $" in {string.Join(", ", cs.Select(c => c.Name))}";
        return res;
    }
}

public static class HairBoneBuilder
{
    static (Vector3 t, Quaternion r) Split(Matrix4x4 m)
    {
        if (!Matrix4x4.Decompose(m, out _, out var r, out var t)) r = Quaternion.Identity;
        return (t, Quaternion.Normalize(r));
    }

    /// <summary>0.1.27: the shapes a physics shape hangs on (capsules two, three-point planes three, the rest one).</summary>
    static IEnumerable<string> ShapeBones(byte[] b, int kind)
    {
        yield return PhybDoc.Str(b, 32);
        if (kind == 0 || kind == 3) yield return PhybDoc.Str(b, 64);
        if (kind == 3) yield return PhybDoc.Str(b, 96);
    }

    /// <summary>0.1.27: the planned locks' simulator with a game hairstyle's physics: its simulator's settings and collision list
    /// (the shapes they name copied into doc, unless it has one by that name - shapes on the game hair's own bones dropped, the
    /// node bits following), each lock's chain + node settings from the game lock it came from (else the nearest; nodes by how far
    /// down), its attracts carried over. Null when the file has no locks to copy.</summary>
    static PhybSimDoc? LikeOf(HairBoneTemplates t, PhybDoc doc, HairBonePlan plan, IEnumerable<string> ourBones, HairBoneFiles res, HairBoneSettings tune)
    {
        PhybDoc L;
        try { L = PhybDoc.Read(t.LikePhyb!); } catch (Exception e) { res.Notes.Add($"Couldn't read {t.LikeFrom}'s physics ({e.Message}) - Tailor's settings used."); return null; }
        var ls = GameHairSkeleton.MainSim(L);
        if (ls == null) { res.Notes.Add($"{t.LikeFrom}'s physics has no locks - Tailor's settings used."); return null; }
        var ours = ourBones.ToHashSet(StringComparer.Ordinal);
        // the game's shapes by name; one hanging on a bone of the game hair's own (not here) can't come
        var lists = new[] { (L.Capsules, doc.Capsules), (L.Ellipsoids, doc.Ellipsoids), (L.NormalPlanes, doc.NormalPlanes), (L.ThreePointPlanes, doc.ThreePointPlanes), (L.Spheres, doc.Spheres) };
        var have = doc.ShapeNames().ToHashSet(StringComparer.Ordinal);
        var shapeOk = new Dictionary<string, bool>(StringComparer.Ordinal);
        for (int kind = 0; kind < lists.Length; kind++)
            foreach (var b in lists[kind].Item1)
            {
                string n = PhybDoc.Str(b, 0);
                bool ok = ShapeBones(b, kind).All(x => !x.StartsWith("j_ex_h", StringComparison.Ordinal) || ours.Contains(x));
                shapeOk[n] = ok || have.Contains(n);
            }
        var keep = ls.Collisions.Select((c, i) => (c, i)).Where(x => shapeOk.GetValueOrDefault(x.c.Name, have.Contains(x.c.Name))).ToList();
        var dropped = ls.Collisions.Where(c => !shapeOk.GetValueOrDefault(c.Name, have.Contains(c.Name))).Select(c => c.Name).ToList();
        var need = keep.Select(x => x.c.Name).Concat(ls.Chains.SelectMany(c => c.Collisions).Select(c => c.Name))
                       .Concat(ls.CollisionConnectors.Select(c => c.Name)).ToHashSet(StringComparer.Ordinal);
        for (int kind = 0; kind < lists.Length; kind++)
            foreach (var b in lists[kind].Item1)
            {
                string n = PhybDoc.Str(b, 0);
                if (need.Contains(n) && shapeOk.GetValueOrDefault(n) && have.Add(n)) lists[kind].Item2.Add((byte[])b.Clone());
            }
        // a node's collision bits name the simulator's list: re-numbered for the shapes kept
        uint Bits(uint f)
        {
            uint r = 0;
            for (int k = 0; k < keep.Count; k++) if (keep[k].i < 32 && (f & (1u << keep[k].i)) != 0) r |= 1u << k;
            return r;
        }
        var sim = new PhybSimDoc
        {
            Gravity = ls.Gravity, Wind = ls.Wind, ConstraintLoop = ls.ConstraintLoop, CollisionLoop = ls.CollisionLoop,
            Flags = ls.Flags, Group = ls.Group, Pad = ls.Pad,
            Collisions = keep.Select(x => new PhybColl(x.c.Name, x.c.Type)).ToList(),
        };
        var roots = t.LikeRoots;
        var from = new List<(int src, int ours, int nodes)>();
        for (int ci = 0; ci < plan.Chains.Count; ci++)
        {
            var ch = plan.Chains[ci];
            int src = ch.Like >= 0 && ch.Like < ls.Chains.Count ? ch.Like : -1;
            if (src < 0)
            {
                // the game lock that starts nearest this one (else the first)
                float best = float.MaxValue;
                for (int c = 0; c < ls.Chains.Count; c++)
                {
                    if (roots == null || c >= roots.Count) break;
                    float d = Vector3.DistanceSquared(roots[c], ch.PosePoints[0]);
                    if (d < best) { best = d; src = c; }
                }
                if (src < 0) src = 0;
            }
            var sc = ls.Chains[src];
            int n = ch.Names.Count;
            var c2 = new PhybChainDoc
            {
                Dampening = sc.Dampening, MaxSpeed = sc.MaxSpeed, Friction = sc.Friction, CollisionDampening = sc.CollisionDampening,
                Repulsion = sc.Repulsion, Type = sc.Type,
                Collisions = sc.Collisions.Where(c => have.Contains(c.Name)).Select(c => new PhybColl(c.Name, c.Type)).ToList(),
                LastBoneOffset = new Vector3(Vector3.Distance(ch.PosePoints[n], ch.PosePoints[n - 1]), 0, 0),
            };
            int m = sc.Nodes.Count;
            for (int k = 0; k <= n; k++)
            {
                // our nodes (each bone, then the tip) take after the game lock's at the same share of the way down
                var sn = sc.Nodes[m <= 1 ? 0 : (int)MathF.Round((float)k / Math.Max(1, n) * (m - 1))];
                c2.Nodes.Add(new PhybNodeDoc
                {
                    Bone = k < n ? ch.Names[k] : "",
                    Radius = sn.Radius, Attract = sn.Attract, Wind = sn.Wind, Gravity = sn.Gravity, ConeMax = sn.ConeMax,
                    ConeAxis = sn.ConeAxis, PlaneNormal = sn.PlaneNormal, CollisionFlag = Bits(sn.CollisionFlag), ContinuousFlag = Bits(sn.ContinuousFlag),
                });
            }
            sim.Chains.Add(c2);
            from.Add((src, ci, n + 1));
        }
        // the rest of its physics, onto the locks that took after its locks: attracts (a node pulled toward a spot on a bone),
        // pins, springs and connectors between locks, post alignments (0.1.28: the last four used to be left behind)
        var links = Carry(ls, sim, from, bone => !bone.StartsWith("j_ex_h", StringComparison.Ordinal) || ours.Contains(bone), have.Contains, Bits);
        var extra = new List<string>();
        if (sim.Attracts.Count > 0) extra.Add($"{sim.Attracts.Count} pull{(sim.Attracts.Count == 1 ? "" : "s")} toward the body");
        if (sim.Springs.Count > 0) extra.Add($"{sim.Springs.Count} spring{(sim.Springs.Count == 1 ? "" : "s")} between locks");
        if (sim.Connectors.Count > 0) extra.Add($"{sim.Connectors.Count} link{(sim.Connectors.Count == 1 ? "" : "s")} between locks");
        if (sim.Pins.Count > 0) extra.Add($"{sim.Pins.Count} pin{(sim.Pins.Count == 1 ? "" : "s")}");
        if (sim.PostAlignments.Count > 0) extra.Add($"{sim.PostAlignments.Count} alignment{(sim.PostAlignments.Count == 1 ? "" : "s")}");
        res.Notes.Add($"Physics like {t.LikeFrom}: {keep.Count} collision shapes" + (dropped.Count > 0 ? $" ({dropped.Count} on its own hair bones left out)" : "") +
                      ", each lock's settings from its lock" + (extra.Count > 0 ? ", " + string.Join(", ", extra) : "") +
                      (links.skipped > 0 ? $" ({links.skipped} link{(links.skipped == 1 ? "" : "s")} between its locks left out: your locks don't pair up one-to-one with them)" : "") + ".");
        var tips = plan.Chains.Where(c => c.Names.Count > 0).ToDictionary(c => c.Names[^1], c => c.PosePoints[^1], StringComparer.Ordinal);
        float faceZ = plan.Kao.Translation.Z;
        PhybTune.Apply(sim, tune, _ => true, n => tips.TryGetValue(n, out var p) ? PhybTune.AreaOf(p.Z, faceZ) : PhybTune.AreaByName(n));
        return sim;
    }

    /// <summary>0.1.28: the parts of a game simulator that hang on its chains by number, carried onto ours. from: for each of
    /// our chains, the game chain it took after and how many nodes ours has. A record on one game chain (attract, pin, post
    /// alignment) goes onto every chain of ours that took after it; one between two game chains (spring, connector) only when
    /// each end has exactly one chain of ours (a copy of the skeleton's locks) - else it's left out and counted. Node numbers
    /// go by how far down the chain. boneOk: a bone it hangs on is here; shapeOk: a collision shape it names is here; bits:
    /// collision bits re-numbered for the shapes kept.</summary>
    public static (int carried, int skipped) Carry(PhybSimDoc game, PhybSimDoc ours, IReadOnlyList<(int src, int ours, int nodes)> from,
                                                   Func<string, bool> boneOk, Func<string, bool> shapeOk, Func<uint, uint> bits)
    {
        int carried = 0, skipped = 0;
        var by = from.GroupBy(f => f.src).ToDictionary(g => g.Key, g => g.ToList());
        int Nodes(int ch) => ch >= 0 && ch < game.Chains.Count ? game.Chains[ch].Nodes.Count : 0;
        short Node(short n, int srcNodes, int ourNodes) =>
            (short)(srcNodes <= 1 || ourNodes <= 1 ? 0 : Math.Clamp((int)MathF.Round((float)n / (srcNodes - 1) * (ourNodes - 1)), 0, ourNodes - 1));
        // one chain: attract (bone 0, chain 44, node 46), pin (the same), post alignment (shape 0, chain 32, node 34)
        void One(List<byte[]> src, List<byte[]> dst, int size, int chainAt, Func<string, bool> nameOk)
        {
            foreach (var a in src)
            {
                if (a.Length < size) continue;
                short sch = BitConverter.ToInt16(a, chainAt), snode = BitConverter.ToInt16(a, chainAt + 2);
                if (!nameOk(PhybDoc.Str(a, 0)) || !by.TryGetValue(sch, out var list)) continue;
                foreach (var (_, oc, nodes) in list)
                {
                    var b = (byte[])a.Clone();
                    BitConverter.TryWriteBytes(b.AsSpan(chainAt), (short)oc);
                    BitConverter.TryWriteBytes(b.AsSpan(chainAt + 2), Node(snode, Nodes(sch), nodes));
                    dst.Add(b);
                    carried++;
                }
            }
        }
        // two chains: spring, connector (chains 0 / 2, nodes 4 / 6; a connector's collision bits 24 / 28)
        void Two(List<byte[]> src, List<byte[]> dst, int size, bool flags)
        {
            foreach (var a in src)
            {
                if (a.Length < size) continue;
                short c1 = BitConverter.ToInt16(a, 0), c2 = BitConverter.ToInt16(a, 2), n1 = BitConverter.ToInt16(a, 4), n2 = BitConverter.ToInt16(a, 6);
                if (!by.TryGetValue(c1, out var l1) || !by.TryGetValue(c2, out var l2)) continue;
                var pairs = new List<((int src, int ours, int nodes) a, (int src, int ours, int nodes) b)>();
                if (c1 == c2) foreach (var x in l1) pairs.Add((x, x));              // within one lock: on each of ours from it
                else if (l1.Count == 1 && l2.Count == 1) pairs.Add((l1[0], l2[0]));
                else { skipped++; continue; }
                foreach (var (x, y) in pairs)
                {
                    var b = (byte[])a.Clone();
                    BitConverter.TryWriteBytes(b.AsSpan(0), (short)x.ours);
                    BitConverter.TryWriteBytes(b.AsSpan(2), (short)y.ours);
                    BitConverter.TryWriteBytes(b.AsSpan(4), Node(n1, Nodes(c1), x.nodes));
                    BitConverter.TryWriteBytes(b.AsSpan(6), Node(n2, Nodes(c2), y.nodes));
                    if (flags)
                    {
                        BitConverter.TryWriteBytes(b.AsSpan(24), bits(BitConverter.ToUInt32(a, 24)));
                        BitConverter.TryWriteBytes(b.AsSpan(28), bits(BitConverter.ToUInt32(a, 28)));
                    }
                    dst.Add(b);
                    carried++;
                }
            }
        }
        One(game.Attracts, ours.Attracts, 52, 44, boneOk);
        One(game.Pins, ours.Pins, 48, 44, boneOk);
        One(game.PostAlignments, ours.PostAlignments, 36, 32, shapeOk);
        Two(game.Springs, ours.Springs, 16, false);
        Two(game.Connectors, ours.Connectors, 32, true);
        // the shapes its connectors collide with come along when any connector did
        if (ours.Connectors.Count > 0)
            foreach (var c in game.CollisionConnectors)
                if (shapeOk(c.Name) && ours.CollisionConnectors.All(x => x.Name != c.Name)) ours.CollisionConnectors.Add(new PhybColl(c.Name, c.Type));
        return (carried, skipped);
    }

    static SkelBone Bone(string name, int parent, Matrix4x4 local)
    {
        var (t, r) = Split(local);
        return new SkelBone { Name = name, Parent = parent, T = t, R = r };
    }

    /// <summary>The skeleton and physics files for the planned bones. kao: your head bone at rest (the plan's rig space).</summary>
    public static HairBoneFiles Build(HairBonePlan plan, HairBoneSettings s, string race, int hairSet, HairBoneTemplates t)
    {
        if (plan.Chains.Count == 0) throw new InvalidDataException(plan.Note.Length > 0 ? plan.Note : "No locks to put bones in.");
        var res = new HairBoneFiles { Race = race, HairSet = hairSet, Bones = plan.BoneCount };
        var frames = plan.Frames(posed: true);     // 0.1.24: the bones rest where the locks were posed
        if (!Matrix4x4.Invert(plan.Kao, out var kaoInv)) throw new InvalidDataException("Your head bone can't be read right.");
        var rest = frames.ToDictionary(f => f.name, f => f.rest, StringComparer.Ordinal);
        Matrix4x4 LocalOf(string name, string parent) =>
            rest[name] * (parent == "j_kao" ? kaoInv : Matrix4x4.Invert(rest[parent], out var pi) ? pi : Matrix4x4.Identity);

        // ---- the skeleton
        bool added = false;
        if (t.OwnSklb != null && t.OwnSkel > 0)
        {
            try
            {
                var sk = SklbFile.Read(t.OwnSklb);
                var hk = HkTagFile.Read(sk.Havok);
                var bones = HkSkeleton.Bones(hk);
                int kao = bones.FindIndex(b => b.Name == "j_kao");
                if (kao < 0) throw new InvalidDataException("its skeleton has no head bone");
                // bones Tailor added before go, then the new ones (0.2.90: a mashup's brought bones can come after them, and stay)
                var now = new int[bones.Count]; int keep = 0;
                for (int i = 0; i < bones.Count; i++) now[i] = HairBonePlan.Ours.IsMatch(bones[i].Name) ? -1 : keep++;
                for (int i = 0; i < bones.Count; i++)
                    if (now[i] >= 0 && bones[i].Parent >= 0 && (bones[i].Parent = now[bones[i].Parent]) < 0) throw new InvalidDataException("its own bones hang on the ones Tailor added");
                bones = bones.Where((_, i) => now[i] >= 0).ToList();
                kao = now[kao];
                var index = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < bones.Count; i++) index.TryAdd(bones[i].Name, i);
                foreach (var (name, parent, _) in frames)
                {
                    if (index.ContainsKey(name)) throw new InvalidDataException($"it already has a bone called {name}");
                    int pi = parent == "j_kao" ? kao : index[parent];
                    bones.Add(Bone(name, pi, LocalOf(name, parent)));
                    index[name] = bones.Count - 1;
                }
                foreach (var l in sk.Layers) { var left = l.Bones.Where(b => b < now.Length && now[b] >= 0).Select(b => (short)now[b]).ToList(); l.Bones.Clear(); l.Bones.AddRange(left); }
                sk.Havok = HkSkeleton.Rewrite(hk, bones);
                res.Sklb = sk.Write();
                res.Skel = t.OwnSkel;
                res.Added = added = true;
                res.Made = $"added to the hair's own skeleton (h{t.OwnSkel:D4}, {keep} bones of its own)";
            }
            catch (Exception e) { res.Notes.Add($"Couldn't add to the hair's own skeleton ({e.Message}) - made a new one."); }
        }
        if (!added)
        {
            res.Skel = hairSet;
            byte[]? tpl = t.GameSklb ?? t.BodySklb;
            if (tpl == null) throw new InvalidDataException("No skeleton file to copy the format from.");
            var sk = SklbFile.Read(tpl);
            var hk = HkTagFile.Read(sk.Havok);
            var tbones = HkSkeleton.Bones(hk);
            var bones = new List<SkelBone> { Bone("j_kao", -1, plan.Kao) };
            var index = new Dictionary<string, int>(StringComparer.Ordinal) { ["j_kao"] = 0 };
            foreach (var (name, parent, _) in frames)
            {
                bones.Add(Bone(name, index[parent], LocalOf(name, parent)));
                index[name] = bones.Count - 1;
            }
            string skName = HkSkeleton.Find(hk)?["name"] as string ?? "skeleton";
            sk.Havok = HkSkeleton.Fresh(hk, skName, bones);
            if (t.GameSklb != null)
            {
                // the game hair's layers, by bone name (only the head bone carries over)
                foreach (var l in sk.Layers)
                    l.Bones = l.Bones.Where(b => b >= 0 && b < tbones.Count && index.ContainsKey(tbones[b].Name)).Select(b => (short)index[tbones[b].Name]).ToList();
                if (sk.ConnectBone >= 0 && sk.ConnectBone < tbones.Count && tbones[sk.ConnectBone].Name != "j_kao")
                    res.Notes.Add($"The game's hair skeleton joins at {tbones[sk.ConnectBone].Name}; this one joins at the head bone.");
                res.Made = "a new skeleton in the format of " + (t.GameFrom.Length > 0 ? t.GameFrom : "a game hair skeleton");
            }
            else
            {
                sk.Layers.Clear();
                for (int i = 0x18; i + 4 <= Math.Min(sk.RawHeader.Length, 0x28); i++) sk.RawHeader[i] = 0;   // no animation mappings
                res.Made = "a new skeleton (no game hair skeleton to copy for your race - made from your body's)";
                res.Notes.Add("Made without a game hair skeleton to copy - if the hair misbehaves in game, that is the first thing to suspect.");
            }
            sk.ConnectBone = 0;
            res.Sklb = sk.Write();
        }

        // ---- the physics
        PhybDoc doc;
        PhybSimDoc? like = null;
        var keepOut = new HashSet<string>(StringComparer.Ordinal);    // shapes the hair's simulators keep hair outside of
        bool copied = true;                                            // the format (and colliders) come from a physics file of the game's
        if (added && t.OwnPhyb != null && PhybDoc.Read(t.OwnPhyb).Version != 0)
        {
            doc = PhybDoc.Read(t.OwnPhyb);
            keepOut.UnionWith(doc.Sims.SelectMany(x => x.Collisions).Where(c => c.Type == 1).Select(c => c.Name));
            // a simulator Tailor made before goes, with the shapes only it used
            doc.Sims.RemoveAll(sm => sm.Chains.Count > 0 && sm.Chains.All(c => c.Nodes.Where(n => n.Bone.Length > 0).All(n => HairBonePlan.Ours.IsMatch(n.Bone))));
            foreach (var l in new[] { doc.Capsules, doc.Spheres }) l.RemoveAll(b => PhybDoc.Str(b, 0).StartsWith("tlr_", StringComparison.Ordinal));
            like = doc.Sims.FirstOrDefault();
        }
        else if (t.GamePhyb != null && PhybDoc.Read(t.GamePhyb).Version != 0)
        {
            var g = PhybDoc.Read(t.GamePhyb);
            like = g.Sims.FirstOrDefault();
            doc = new PhybDoc { Version = g.Version, DataType = g.DataType };
            if (s.Collide && t.LikePhyb == null)
            {
                // the game hair's own colliders that its simulators keep hair outside of (head, neck, shoulders...)
                var outside = g.Sims.SelectMany(x => x.Collisions).Where(c => c.Type == 1).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
                foreach (var (src, dst) in new[] { (g.Capsules, doc.Capsules), (g.Ellipsoids, doc.Ellipsoids), (g.NormalPlanes, doc.NormalPlanes), (g.ThreePointPlanes, doc.ThreePointPlanes), (g.Spheres, doc.Spheres) })
                    dst.AddRange(src.Where(b => outside.Contains(PhybDoc.Str(b, 0))));
            }
        }
        else
        {
            doc = new PhybDoc { Version = 0x01000001, DataType = 2 };
            copied = false;
            res.Notes.Add("Made without a game hair physics file to copy.");
        }
        // 0.1.27: physics like a game hairstyle's - its shapes, its simulator, each lock's settings after the game lock it came from
        var ourBones = frames.Select(f => f.name).ToList();
        if (added && t.OwnSklb != null)
            try { ourBones.AddRange(HkSkeleton.Bones(HkTagFile.Read(SklbFile.Read(t.OwnSklb).Havok)).Select(b => b.Name)); } catch { }
        if (t.LikePhyb != null && LikeOf(t, doc, plan, ourBones, res, s) is { } likeSim)
        {
            doc.Sims.Add(likeSim);
            AddChest(doc, s, t, res);
            res.Phyb = doc.Write();
            return res;
        }
        var mine = new List<string>();
        if (s.Collide)
        {
            // the head (on the head bone, so it's in this skeleton too)
            var hc = Vector3.Transform(plan.HeadCenter, kaoInv);
            doc.Spheres.Add(PhybDoc.Sphere("tlr_head", "j_kao", hc, plan.HeadRadius));
            mine.Add("tlr_head");
            if (!copied)
            {
                // nothing to copy: the neck, shoulders and upper back from the body's bones
                doc.Capsules.Add(PhybDoc.Capsule("tlr_neck", "j_kubi", "j_kubi", new Vector3(0.1f, 0, 0), Vector3.Zero, 0.05f));
                doc.Capsules.Add(PhybDoc.Capsule("tlr_sako_l", "j_sebo_c", "j_sako_l", new Vector3(0.09f, 0, 0), new Vector3(0.07f, 0, 0), 0.06f));
                doc.Capsules.Add(PhybDoc.Capsule("tlr_sako_r", "j_sebo_c", "j_sako_r", new Vector3(0.09f, 0, 0), new Vector3(0.07f, 0, 0), 0.06f));
                doc.Capsules.Add(PhybDoc.Capsule("tlr_back", "j_sebo_b", "j_sebo_c", Vector3.Zero, new Vector3(0.05f, 0, 0), 0.09f));
                mine.AddRange(new[] { "tlr_neck", "tlr_sako_l", "tlr_sako_r", "tlr_back" });
            }
        }
        var sim = new PhybSimDoc();
        if (like != null)
        {
            sim.Gravity = like.Gravity; sim.Wind = like.Wind; sim.ConstraintLoop = like.ConstraintLoop; sim.CollisionLoop = like.CollisionLoop;
            sim.Flags = (byte)(like.Flags | 0x01); sim.Group = like.Group; sim.Pad = like.Pad;
        }
        else sim.Group = 4;    // the body physics' group for the back hair
        if (s.Collide)
        {
            var names = doc.ShapeNames().Where(n => !n.StartsWith("tlr_", StringComparison.Ordinal) || mine.Contains(n)).Distinct().Take(32).ToList();
            if (keepOut.Count > 0)   // the hair's own: only the shapes its simulators keep hair outside of, and ours
                names = names.Where(n => mine.Contains(n) || keepOut.Contains(n)).ToList();
            sim.Collisions = names.Select(n => new PhybColl(n, 1)).ToList();
            sim.Flags |= 0x02;
        }
        uint mask = sim.Collisions.Count >= 32 ? uint.MaxValue : (1u << sim.Collisions.Count) - 1;
        foreach (var ch in plan.Chains)
        {
            // a hand-placed lock swings as loose as its own Swing says (0.1.19)
            float swing = ch.Swing >= 0 ? ch.Swing : s.Swing;
            float damp = 0.25f - 0.2f * swing, cone = (20f + 40f * swing) * MathF.PI / 180f;
            int n = ch.Names.Count;
            var c = new PhybChainDoc
            {
                Dampening = damp, MaxSpeed = 4f, Repulsion = 1f, Type = 0,
                LastBoneOffset = new Vector3(Vector3.Distance(ch.PosePoints[n], ch.PosePoints[n - 1]), 0, 0),
            };
            for (int k = 0; k < n; k++)
            {
                float down = n > 1 ? (float)k / n : 0f;
                c.Nodes.Add(new PhybNodeDoc
                {
                    Bone = ch.Names[k],
                    Radius = k == 0 ? 0.02f : 0.025f,
                    Attract = k == 0 ? 0f : 0.08f * s.Hold * (1f - 0.6f * down),
                    Wind = k == 0 ? 0f : 0.0002f + 0.003f * down,
                    Gravity = k == 0 ? 0f : s.Weight,
                    ConeMax = cone, ConeAxis = Vector3.UnitX,
                    CollisionFlag = k == 0 ? 0u : mask,
                });
            }
            c.Nodes.Add(new PhybNodeDoc
            {
                Radius = 0.025f, Attract = 0.01f * s.Hold, Wind = 0.005f, Gravity = s.Weight * 0.8f,
                ConeMax = MathF.PI, ConeAxis = Vector3.UnitX, CollisionFlag = mask,
            });
            sim.Chains.Add(c);
        }
        doc.Sims.Add(sim);
        AddChest(doc, s, t, res);
        res.Phyb = doc.Write();
        return res;
    }

    /// <summary>0.2.3: the body shapes, for every simulator that moves hair (the hair's own locks too, when it keeps them).</summary>
    static void AddChest(PhybDoc doc, HairBoneSettings s, HairBoneTemplates t, HairBoneFiles res)
    {
        if (!s.Chest) return;
        if (t.ChestShapes is not { Count: > 0 } shapes) { res.Notes.Add("Keep off my body needs your body (My body tab) - left out."); return; }
        if (BodyShapes.AddTo(doc, shapes, n => PhybTune.IsHairBone(n) || HairBonePlan.Ours.IsMatch(n)) == 0)
            res.Notes.Add("Keep off my body: the hair's physics has no room for more shapes - left out.");
    }
}
