// 0.2.15: long hair held the way hair mods that follow the body well are held.
//
// The game's side hair skeleton (h0182) has three bones a side, all above the chest, with a flat wall in front of the chest that
// turns with the body, shapes on the shoulders and the head, and a firm hold. A strand blends all three bones down to its ends, so
// a tail swings as one piece and keeps the curve it was made with, instead of each stretch of it sagging by itself into the chest.
//
// Hair down the back gets the same from another of the game's skeletons (h0170): three bones from high on the back of the head down
// and out behind the body, kept off the shoulders, arms and back. Hair that is long both ways gets a skeleton of its own: the side
// hair's, with the others' bones and their physics added (the back hair's, and the ones it came with).
//
// Which hair gets that is worked out per loose piece (hair models are many strands that share no points): the ones that hang in
// front, the ones that hang behind, and the rest, which keep the weights they were made with. The Groups brush puts right what
// was sorted wrong.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

namespace Tailor.Core;

/// <summary>What a piece of the hair does when it's held: as it was made, hangs in front, hangs behind, or stays on the head.</summary>
public enum HairGroup : byte { AsMade, Front, Back, Head }

public sealed class HeldHair
{
    /// <summary>The game's side hair skeleton: every race has it, with the same bones.</summary>
    public const int Skel = 182;
    const string Ex = "j_ex_h0182_";
    static readonly string[] Side = { "sidehair_a01_", "sidehair_a02_", "sidehair_a03_" };
    /// <summary>The game's long back hair skeleton (every race has it too).</summary>
    public const int BackSkel = 170;
    const string ExBack = "j_ex_h0170_";
    static readonly string[] Back = { ExBack + "ke_b", ExBack + "ke_c", ExBack + "ke_d" };
    const string Neck = Ex + "backhair_a01_c", Kao = "j_kao";

    // how a held strand is shared out, from its top down: u = how far below the first bone, in lengths of the three bones
    // together (0 = level with the first, 1 = with the last); then the head's share and each bone's. Measured on a hair that
    // follows the body well, and tried in game on a twintail (2026-12-12).
    static readonly float[][] Shares =
    {
        new[] { -0.29f, 1f, 0f, 0f, 0f },        new[] { -0.01f, .80f, .17f, .03f, 0f },  new[] { 0.33f, .47f, .33f, .18f, .02f },
        new[] { 0.53f, .29f, .36f, .28f, .07f }, new[] { 0.73f, .13f, .38f, .39f, .10f }, new[] { 0.94f, .01f, .33f, .50f, .16f },
        new[] { 1.35f, 0f, .26f, .50f, .24f },   new[] { 1.75f, 0f, .21f, .47f, .32f },   new[] { 2.16f, 0f, .14f, .40f, .46f },
        new[] { 2.57f, 0f, .09f, .34f, .57f },
    };
    // the same behind, down its own three bones (measured on a long hair that behaves well in game)
    static readonly float[][] BackShares =
    {
        new[] { -0.02f, 1.00f, 0.00f, 0.00f, 0.00f }, new[] { 0.11f, 0.97f, 0.03f, 0.00f, 0.00f }, new[] { 0.25f, 0.88f, 0.11f, 0.01f, 0.00f },
        new[] { 0.39f, 0.67f, 0.29f, 0.04f, 0.00f }, new[] { 0.53f, 0.42f, 0.47f, 0.10f, 0.01f }, new[] { 0.67f, 0.26f, 0.54f, 0.17f, 0.03f },
        new[] { 0.81f, 0.03f, 0.53f, 0.31f, 0.13f }, new[] { 0.94f, 0.00f, 0.38f, 0.36f, 0.26f }, new[] { 1.08f, 0.00f, 0.24f, 0.34f, 0.42f },
        new[] { 1.22f, 0.00f, 0.16f, 0.30f, 0.54f }, new[] { 1.36f, 0.00f, 0.11f, 0.25f, 0.64f }, new[] { 1.50f, 0.00f, 0.06f, 0.18f, 0.76f },
        new[] { 1.64f, 0.00f, 0.02f, 0.11f, 0.87f }, new[] { 1.78f, 0.00f, 0.01f, 0.06f, 0.93f }, new[] { 1.91f, 0.00f, 0.00f, 0.04f, 0.96f },
    };

    // and a tail tied up high: it bends from its tie down, and its ends keep some of the head (the middle of two that behave well)
    static readonly float[][] TailShares =
    {
        new[] { -0.58f, 1.00f, 0.00f, 0.00f, 0.00f }, new[] { -0.30f, 0.72f, 0.26f, 0.02f, 0.00f }, new[] { -0.02f, 0.51f, 0.38f, 0.11f, 0.00f },
        new[] { 0.25f, 0.34f, 0.35f, 0.29f, 0.02f }, new[] { 0.53f, 0.24f, 0.25f, 0.48f, 0.03f }, new[] { 0.81f, 0.17f, 0.07f, 0.70f, 0.06f },
        new[] { 1.08f, 0.21f, 0.01f, 0.64f, 0.14f }, new[] { 1.36f, 0.26f, 0.00f, 0.52f, 0.22f }, new[] { 1.64f, 0.27f, 0.00f, 0.48f, 0.25f },
    };
    const float TailTop = -0.58f, TailBend = 0.53f;                     // on BackShares' scale: where a tail's table starts, and its middle bone

    readonly HairRig _rig;
    bool _tail; float _tieU;                                            // the hair behind is a tail, tied this high
    readonly float _top, _span, _zSplit, _beside, _behind, _backTop, _backSpan;

    HeldHair(HairRig rig)
    {
        _rig = rig;
        var a1 = rig.Bones[Ex + Side[0] + "l"].Head;
        var a3 = rig.Bones[Ex + Side[2] + "l"].Head;
        _top = a1.Y;
        _beside = MathF.Abs(rig.Bones[Ex + Side[1] + "l"].Head.X) * 0.92f;
        _span = MathF.Max(a1.Y - a3.Y, 0.03f);
        _behind = rig.Bones[Back[0]].Head.Z;
        _backTop = rig.Bones[Back[0]].Head.Y;
        _backSpan = MathF.Max(_backTop - rig.Bones[Back[2]].Head.Y, 0.06f);
        // between the side hair's bones and the back hair's: in front of it a strand hangs down the front
        _zSplit = (a1.Z + rig.Bones[Neck].Head.Z) / 2f;
    }

    /// <summary>The hair on these bones can be held (the side hair skeleton's and the back hair's).</summary>
    public static HeldHair? On(HairRig? rig) =>
        rig != null && new[] { "l", "r" }.All(s => Side.All(b => rig.Bones.ContainsKey(Ex + b + s))) && rig.Bones.ContainsKey(Neck) && Back.All(rig.Bones.ContainsKey)
            ? new HeldHair(rig) : null;

    /// <summary>A hair with a fair amount hanging down, in front or behind: holding it is the best start. (Before its skeleton is loaded:
    /// told from the head bone.)</summary>
    public static bool Suits(IReadOnlyList<Vector3> rigPoints, HairRig rig)
    {
        if (!rig.KaoKnown || rigPoints.Count == 0) return false;
        var kao = rig.KaoRest.Translation;
        return rigPoints.Count(p => p.Y < kao.Y - 0.15f) >= rigPoints.Count * 0.05f;
    }

    /// <summary>One mesh of the hair, read for sorting.</summary>
    public sealed class Part
    {
        public int Mesh, No;                                            // the mesh, and its part number
        public Vector3[] P = Array.Empty<Vector3>();                    // in the piece's own (edited) space: where strokes are
        public Vector3[] Rig = Array.Empty<Vector3>();                  // bent into your race
        public Dictionary<string, float>[] Own = Array.Empty<Dictionary<string, float>>();
        public int[] Tris = Array.Empty<int>();
        /// <summary>The answer: each point's group, and which side of the head its piece is on (-1 right, 0 middle, 1 left).</summary>
        public HairGroup[] Group = Array.Empty<HairGroup>();
        public sbyte[] SideOf = Array.Empty<sbyte>();
        internal int[] Piece = Array.Empty<int>();
        /// <summary>0.2.30: a point left as made that lies against held hair goes with it this much (0 to 1), on that hair's side -
        /// so layered strands don't pull apart and show a line between them.</summary>
        public float[] Follow = Array.Empty<float>();
        internal sbyte[] FollowSide = Array.Empty<sbyte>();
        internal float[] Bangs = Array.Empty<float>();                  // 0.2.89: how much each point of the bangs sways
    }

    sealed class Piece
    {
        public Part Part = null!;
        public readonly List<int> V = new();
        public float Low = float.MaxValue;
        public HairGroup Group;
        public bool Split;                                              // hangs both in front and behind: told point by point
    }

    float U(float y) => (_top - y) / _span;

    /// <summary>0.2.80: no strand of this hair hangs down, so there's nothing to hold: short hair (ShortHeld). Told as Sort tells
    /// it, on the hair as it was made; rig: with the held hair's bones.</summary>
    public static bool NothingHangs(MdlFile m, HairRig rig)
    {
        if (On(rig) is not { } h) return false;
        foreach (int mi in m.LodMeshes(0))
        {
            var me = m.Meshes[mi];
            if (m.Element(mi, VUsage.Position) is not { } pe || me.VertexCount == 0 || me.BoneTableIndex >= m.BoneTables.Count || m.WeightSlots(mi) <= 0) continue;
            var table = m.BoneTables[me.BoneTableIndex];
            for (int v = 0; v < me.VertexCount; v++)
            {
                var p = m.ReadVec(mi, pe, v);
                var w = new Dictionary<string, float>();
                if (rig.ToRig != null)
                    foreach (var (sl, x) in m.ReadWeights(mi, v))
                        if (x > 0 && sl < table.Count) w[m.BoneNames[table[sl]]] = w.GetValueOrDefault(m.BoneNames[table[sl]]) + x / 255f;
                if (h.U(rig.Point(new Vector3(p.X, p.Y, p.Z), w).Y) >= Hangs) return false;
            }
        }
        return true;
    }
    /// <summary>0.3.0: some of these points (on your head) are on a strand that hangs.</summary>
    public bool Hang(IEnumerable<Vector3> rigPoints) => rigPoints.Any(p => U(p.Y) >= Hangs);
    const float Hangs = 1.4f;                                           // a strand that ends lower than this hangs

    /// <summary>0.2.22: only the front is held; the rest stays as it was made (HairSettings.HeldFrontOnly).</summary>
    public bool FrontOnly;

    /// <summary>0.2.89: bangs made to stay with the head sway at their ends, as short hair's front does (HairSettings.HeldBangs;
    /// 0: as they were made).</summary>
    public float Bangs;
    ShortHeld? _bangs;
    const float BangsTo = 35f, BangsNone = 60f;                         // how far round from the front they reach, fading out (degrees)

    /// <summary>How much each point of the bangs sways. A strand goes by where it ends itself (at that place across it: a sheet can be
    /// longer at its sides), so a straight fringe over the eyes sways at its ends with longer pieces beside it. Then neighbours are
    /// evened out, so layers stay together, and a clip or bow goes with the hair it sits on, as one.</summary>
    void FindBangs(IReadOnlyList<Part> parts, List<Piece> all)
    {
        _bangs = null; foreach (var part in parts) part.Bangs = Array.Empty<float>();
        if (Bangs <= 0f) return;
        bool Stiff(Part part, int v) => part.Piece[v] >= 0 && part.Own[v].GetValueOrDefault(Kao) > 0.95f && ShortHeld.Off(_rig, part.Rig[v]) < BangsNone;
        // 0.2.90: a section a mashup brought with a sway of its own keeps just that, the strands of it made stiff too
        var sways = parts.Where(q => q.Own.Any(w => w != null && w.Any(x => x.Value > 0f && MashBones.Brought.IsMatch(x.Key)))).Select(q => q.Mesh).ToHashSet();
        var mine = all.Where(x => x.Group == HairGroup.AsMade && !x.Split && !sways.Contains(x.Part.Mesh)).Select(x => (x.Part, V: x.V.Where(v => Stiff(x.Part, v)).ToList())).Where(x => x.V.Count > 0).ToList();
        _bangs = ShortHeld.Bangs(_rig, mine.SelectMany(x => x.V.Select(v => x.Part.Rig[v])).ToList()); if (_bangs == null) return;
        foreach (var part in parts) part.Bangs = new float[part.P.Length];
        const float across = 0.01f, even = 0.012f, near = 0.03f, strand = 0.04f;
        var cells = new Dictionary<(int, int, int), List<(Vector3 p, float s)>>();
        static (int, int, int) Cell(Vector3 p) => ((int)MathF.Floor(p.X / near), (int)MathF.Floor(p.Y / near), (int)MathF.Floor(p.Z / near));
        foreach (var (part, vs) in mine)
        {
            if (vs.Max(v => part.Rig[v].Y) - vs.Min(v => part.Rig[v].Y) < strand) continue;        // a clip, a bow, a bit of a tip
            var low = new Dictionary<int, float>();
            foreach (int v in vs) { int c = (int)MathF.Floor(part.Rig[v].X / across); low[c] = MathF.Min(low.GetValueOrDefault(c, float.MaxValue), part.Rig[v].Y); }
            float LowAt(int c) => MathF.Min(low.GetValueOrDefault(c, float.MaxValue), MathF.Min(low.GetValueOrDefault(c - 1, float.MaxValue), low.GetValueOrDefault(c + 1, float.MaxValue)));
            foreach (int v in vs)
            {
                var p = part.Rig[v]; float s = _bangs.SwayAt(p, LowAt((int)MathF.Floor(p.X / across)));
                var k = Cell(p); if (!cells.TryGetValue(k, out var l)) cells[k] = l = new(); l.Add((p, s));
            }
        }
        float Around(Vector3 p, float r)
        {
            var (x, y, z) = Cell(p); double sum = 0, tot = 0;
            for (int a = -1; a <= 1; a++) for (int b = -1; b <= 1; b++) for (int c = -1; c <= 1; c++)
                if (cells.TryGetValue((x + a, y + b, z + c), out var l))
                    foreach (var (q, s) in l) { float d = 1f - (q - p).LengthSquared() / (r * r); if (d > 0f) { sum += s * d * d; tot += d * d; } }
            return tot > 0 ? (float)(sum / tot) : 0f;
        }
        System.Threading.Tasks.Parallel.ForEach(mine, x =>
        {
            foreach (int v in x.V) x.Part.Bangs[v] = Around(x.Part.Rig[v], even) is var s && s > 0f ? s : Around(x.Part.Rig[v], near);
            if (x.V.Max(v => x.Part.Rig[v].Y) - x.V.Min(v => x.Part.Rig[v].Y) >= strand) return;
            float one = x.V.Average(v => x.Part.Bangs[v]); foreach (int v in x.V) x.Part.Bangs[v] = one;
        });
    }

    /// <summary>A point's weights as it was made; bangs: what they leave on the head sways with the front bone, more toward their
    /// ends. Bangs their maker gave a sway of their own keep it.</summary>
    Dictionary<string, float> AsMade(Part part, int v)
    {
        var p = part.Rig[v]; var w = Hair.Retarget(part.Own[v], _rig, p, null, out _);      // bones you don't have: their plain stand-in, else the head
        if (_bangs == null || v >= part.Bangs.Length || part.Bangs[v] <= 0f || part.Group[v] != HairGroup.AsMade) return w;
        float head = w.GetValueOrDefault(Kao), f = Math.Clamp(part.Bangs[v] * Bangs, 0f, 1f) * (1f - Ease((ShortHeld.Off(_rig, p) - BangsTo) / (BangsNone - BangsTo)));
        if (f <= 0.002f) return w;
        return new Dictionary<string, float>(w, StringComparer.Ordinal) { [Kao] = head * (1f - f), [_bangs.Front] = w.GetValueOrDefault(_bangs.Front) + head * f };
    }

    /// <summary>0.2.26: before the front is held, the front strands hand their head (j_kao) share to the front hair
    /// bones as they hang down: from 22 cm below the hair's top, fully by 34 cm, each to its own side (the way
    /// a well-moving example's front is weighted). Without it the top of the held front stays half on the head and the
    /// front swings stiffly - the step that made a tried front right (Dec 16, 2026). In the model's own
    /// space: p as read from the file, top = the highest point of its first level of detail. Only for a mesh whose
    /// bones include a front hair bone.</summary>
    public static Dictionary<string, float> FreeFront(Dictionary<string, float> w, Vector3 p, float top, bool hasL, bool hasR)
    {
        const float Start = 0.22f, Fade = 0.12f;
        if (p.Z <= 0.04f || (!hasL && !hasR) || !w.TryGetValue("j_kao", out float kao) || kao <= 0f) return w;
        float t = Math.Clamp((top - p.Y - Start) / Fade, 0f, 1f);
        t = t * t * (3 - 2 * t);
        if (t <= 0f) return w;
        float wl = hasL ? w.GetValueOrDefault("j_kami_f_l") : 0f, wr = hasR ? w.GetValueOrDefault("j_kami_f_r") : 0f;
        if (wl + wr <= 0f) { if (p.X >= 0 && hasL) wl = 1; else if (hasR) wr = 1; else wl = 1; }
        float give = kao * t, gl = give * wl / (wl + wr);
        var d = new Dictionary<string, float>(w);
        d["j_kao"] = kao - give;
        if (gl > 0) d["j_kami_f_l"] = d.GetValueOrDefault("j_kami_f_l") + gl;
        if (give - gl > 0) d["j_kami_f_r"] = d.GetValueOrDefault("j_kami_f_r") + give - gl;
        foreach (var k in d.Where(kv => kv.Value <= 1e-6f).Select(kv => kv.Key).ToList()) d.Remove(k);
        return d;
    }

    /// <summary>Sorts one level of detail's parts; strokes = the Groups brush's, in order.</summary>
    public void Sort(IReadOnlyList<Part> parts, IReadOnlyList<Stroke> strokes)
    {
        var all = new List<Piece>();
        foreach (var part in parts) all.AddRange(PiecesOf(part));
        float sheet = parts.Sum(x => x.P.Length) * 0.2f;                // one piece with this much of the hair is many strands in one
        const float hangs = Hangs;
        foreach (var pc in all)
        {
            if (U(pc.Low) < hangs) continue;
            var low = pc.V.Where(v => U(pc.Part.Rig[v].Y) > 0.6f).ToList();
            int front = low.Count(v => pc.Part.Rig[v].Z >= _zSplit);
            pc.Split = pc.V.Count >= sheet && front >= low.Count * 0.15f && front <= low.Count * 0.85f && Wide(pc, low);
            pc.Group = front * 2 >= low.Count ? HairGroup.Front : HairGroup.Back;
        }
        // bows, ties and short strands on hair that hangs in front go with it: the ones lying right on it, and the ones beside
        // the head (clear of the bangs) that hang along it
        var on = new HashSet<(int, int, int)>();
        var by = new HashSet<(int, int, int)>();
        const float onIt = 0.012f, byIt = 0.02f;
        static (int, int, int) Cell(Vector3 p, float c) => ((int)MathF.Floor(p.X / c), (int)MathF.Floor(p.Y / c), (int)MathF.Floor(p.Z / c));
        static void Fill(HashSet<(int, int, int)> to, Vector3 p, float c)
        {
            var (x, y, z) = Cell(p, c);
            for (int i = -1; i <= 1; i++) for (int j = -1; j <= 1; j++) for (int k = -1; k <= 1; k++) to.Add((x + i, y + j, z + k));
        }
        foreach (var pc in all)
            if (pc.Group == HairGroup.Front && !pc.Split)
                foreach (int v in pc.V) { Fill(on, pc.Part.Rig[v], onIt); Fill(by, pc.Part.Rig[v], byIt); }
        if (on.Count > 0)
            foreach (var pc in all)
            {
                if (U(pc.Low) >= hangs) continue;
                bool Near(HashSet<(int, int, int)> cells, float c, float share) => pc.V.Count(v => cells.Contains(Cell(pc.Part.Rig[v], c))) >= pc.V.Count * share;
                if (MathF.Abs(pc.V.Average(v => pc.Part.Rig[v].X)) > _beside ? Near(by, byIt, 0.5f) : U(pc.V.Average(v => pc.Part.Rig[v].Y)) > 0.3f && Near(on, onIt, 0.6f))
                    pc.Group = HairGroup.Front;
            }
        // and behind: the ones behind the back of the head that lie along hair that's held there
        var back = new HashSet<(int, int, int)>();
        foreach (var pc in all)
            if (pc.Group == HairGroup.Back && !pc.Split)
                foreach (int v in pc.V) Fill(back, pc.Part.Rig[v], byIt);
        if (back.Count > 0)
            foreach (var pc in all)
                if (pc.Group == HairGroup.AsMade && U(pc.Low) < hangs && pc.V.Average(v => pc.Part.Rig[v].Z) < _behind
                    && pc.V.Count(v => back.Contains(Cell(pc.Part.Rig[v], byIt))) >= pc.V.Count * 0.5f)
                    pc.Group = HairGroup.Back;
        if (FrontOnly)
            foreach (var pc in all)
                if (pc.Group != HairGroup.Front && !pc.Split) pc.Group = HairGroup.AsMade;
        foreach (var k in strokes)
            foreach (var pc in all)
                if (k.Hits(pc.Part.No) && pc.V.Any(v => (pc.Part.P[v] - k.Center).LengthSquared() <= k.Radius * k.Radius)) { pc.Group = k.Group; pc.Split = false; }
        FindTail(all);
        foreach (var pc in all)
        {
            float x = pc.V.Average(v => pc.Part.Rig[v].X);
            sbyte side = MathF.Abs(x) < 0.02f || pc.Split ? (sbyte)0 : (sbyte)MathF.Sign(x);
            foreach (int v in pc.V)
            {
                pc.Part.SideOf[v] = side;
                pc.Part.Group[v] = !pc.Split ? pc.Group : pc.Part.Rig[v].Z >= _zSplit ? HairGroup.Front : HairGroup.Back;
            }
            if (pc.Split) foreach (int v in pc.V) pc.Part.Piece[v] = -1;   // told by Weights to blend over the split
        }
        FindBangs(parts, all);
        Stick(parts);
    }

    /// <summary>Points left as made that lie against held hair in front go with it: fully within 8 mm of a held point, fading out
    /// by 2.5 cm. Their weights then blend into the held hair's (Weights), which change smoothly with height, so layers move as one.</summary>
    static void Stick(IReadOnlyList<Part> parts)
    {
        const float full = 0.008f, none = 0.025f;
        var held = new Dictionary<(int, int, int), List<(Vector3 p, sbyte side)>>();
        static (int, int, int) Cell(Vector3 p) => ((int)MathF.Floor(p.X / none), (int)MathF.Floor(p.Y / none), (int)MathF.Floor(p.Z / none));
        foreach (var part in parts)
        {
            part.Follow = new float[part.P.Length]; part.FollowSide = new sbyte[part.P.Length];
            for (int v = 0; v < part.P.Length; v++)
                if (part.Group[v] == HairGroup.Front)
                {
                    var k = Cell(part.Rig[v]);
                    if (!held.TryGetValue(k, out var l)) held[k] = l = new();
                    l.Add((part.Rig[v], part.SideOf[v]));
                }
        }
        if (held.Count == 0) return;
        foreach (var part in parts)
            for (int v = 0; v < part.P.Length; v++)
            {
                if (part.Group[v] != HairGroup.AsMade || part.Piece[v] < 0) continue;
                var p = part.Rig[v]; var (x, y, z) = Cell(p);
                float best = none; sbyte side = 0;
                for (int i = -1; i <= 1; i++) for (int j = -1; j <= 1; j++) for (int k = -1; k <= 1; k++)
                    if (held.TryGetValue((x + i, y + j, z + k), out var l))
                        foreach (var (q, sd) in l) { float d = (q - p).Length(); if (d < best) { best = d; side = sd; } }
                if (best >= none) continue;
                part.Follow[v] = 1f - Ease((best - full) / (none - full));
                part.FollowSide[v] = side;
            }
    }

    float UBack(float y) => (_backTop - y) / _backSpan;

    /// <summary>The hair behind is a tail when it's clear of the head where loose hair would still lie on it, and starts higher than
    /// its first bone.</summary>
    void FindTail(List<Piece> all)
    {
        _tail = false;
        var c = _rig.KaoRest.Translation;
        var pts = all.Where(x => x.Group == HairGroup.Back && !x.Split && UBack(x.Low) > 1f).SelectMany(x => x.V.Select(v => x.Part.Rig[v])).ToList();
        var by = pts.Where(p => UBack(p.Y) is > 0f and < 0.5f).Select(p => MathF.Sqrt((p.X - c.X) * (p.X - c.X) + (p.Z - c.Z) * (p.Z - c.Z))).OrderBy(x => x).ToList();
        if (by.Count < 20) return;
        var high = pts.Select(p => UBack(p.Y)).OrderBy(x => x).ToList();
        _tieU = MathF.Max(high[high.Count / 50], TailTop);
        _tail = by[by.Count / 2] > 0.5f * _backSpan && _tieU < -0.05f;
    }

    static bool Wide(Piece pc, List<int> low)
    {
        float a = low.Min(v => pc.Part.Rig[v].Z), b = low.Max(v => pc.Part.Rig[v].Z);
        return b - a > 0.1f;
    }

    static List<Piece> PiecesOf(Part part)
    {
        int n = part.P.Length;
        part.Group = new HairGroup[n]; part.SideOf = new sbyte[n]; part.Piece = new int[n];
        var up = Enumerable.Range(0, n).ToArray();
        int Top(int x) { while (up[x] != x) x = up[x] = up[up[x]]; return x; }
        var t = part.Tris;
        for (int i = 0; i + 2 < t.Length; i += 3) { if (t[i] >= n || t[i + 1] >= n || t[i + 2] >= n) continue; up[Top(t[i])] = Top(t[i + 1]); up[Top(t[i + 2])] = Top(t[i + 1]); }
        // points split for their texture or shading sit on the same spot
        var at = new Dictionary<(int, int, int), int>();
        for (int v = 0; v < n; v++)
        {
            var k = ((int)MathF.Round(part.P[v].X * 10000), (int)MathF.Round(part.P[v].Y * 10000), (int)MathF.Round(part.P[v].Z * 10000));
            if (at.TryGetValue(k, out int q)) up[Top(v)] = Top(q); else at[k] = v;
        }
        var res = new Dictionary<int, Piece>();
        for (int v = 0; v < n; v++)
        {
            int r = Top(v);
            if (!res.TryGetValue(r, out var pc)) res[r] = pc = new Piece { Part = part };
            pc.V.Add(v);
            pc.Low = MathF.Min(pc.Low, part.Rig[v].Y);
        }
        return res.Values.ToList();
    }

    /// <summary>A sorted point's weights.</summary>
    public Dictionary<string, float> Weights(Part part, int v)
    {
        var p = part.Rig[v];
        if (part.Piece[v] < 0)
        {
            float f = Ease((p.Z - _zSplit + 0.03f) / 0.06f);            // one sheet round the head: eased from behind to in front
            var r = new Dictionary<string, float>(StringComparer.Ordinal);
            Add(r, FrontAt(p, 0), f); Add(r, FrontOnly ? AsMade(part, v) : BackAt(p), 1f - f);
            return r;
        }
        return part.Group[v] switch
        {
            HairGroup.Front => FrontAt(p, part.SideOf[v]),
            HairGroup.Back => BackAt(p),
            HairGroup.Head => new Dictionary<string, float>(StringComparer.Ordinal) { [Kao] = 1f },
            _ when v < part.Follow.Length && part.Follow[v] > 0.001f => Stuck(part, v),
            _ => AsMade(part, v),
        };
    }

    /// <summary>A point as made that lies against held hair: its own weights blended into the held hair's at that spot.</summary>
    Dictionary<string, float> Stuck(Part part, int v)
    {
        var p = part.Rig[v]; float f = part.Follow[v];
        var r = new Dictionary<string, float>(StringComparer.Ordinal);
        Add(r, FrontAt(p, part.FollowSide[v]), f);
        Add(r, AsMade(part, v), 1f - f);
        return r;
    }

    static void Add(Dictionary<string, float> to, Dictionary<string, float> w, float f)
    {
        if (f <= 0f) return;
        foreach (var (b, x) in w) to[b] = to.GetValueOrDefault(b) + x * f;
    }

    static float Ease(float t) { t = Math.Clamp(t, 0f, 1f); return t * t * (3f - 2f * t); }

    static (float head, float a, float b, float c) At(float[][] S, float u)
    {
        int i = 0;
        while (i + 2 < S.Length && u > S[i + 1][0]) i++;
        float t = Math.Clamp((u - S[i][0]) / (S[i + 1][0] - S[i][0]), 0f, 1f);
        float M(int k) => S[i][k] * (1f - t) + S[i + 1][k] * t;
        return (M(1), M(2), M(3), M(4));
    }

    Dictionary<string, float> FrontAt(Vector3 p, int side)
    {
        var (h, a, b, c) = At(Shares, U(p.Y));
        float left = side > 0 ? 1f : side < 0 ? 0f : Ease((p.X + 0.03f) / 0.06f);
        var r = new Dictionary<string, float>(StringComparer.Ordinal);
        void Put(string bone, float x) { if (x > 0.002f) r[bone] = r.GetValueOrDefault(bone) + x; }
        Put(Kao, h);
        foreach (var (s, f) in new[] { ("l", left), ("r", 1f - left) })
        {
            Put(Ex + Side[0] + s, a * f); Put(Ex + Side[1] + s, b * f); Put(Ex + Side[2] + s, c * f);
        }
        return r;
    }

    Dictionary<string, float> BackAt(Vector3 p)
    {
        float u = UBack(p.Y);
        if (_tail && u < TailBend) u = TailTop + (u - _tieU) * (TailBend - TailTop) / (TailBend - _tieU);   // from its own tie down
        var (h, a, b, c) = At(_tail ? TailShares : BackShares, u);
        var r = new Dictionary<string, float>(StringComparer.Ordinal);
        foreach (var (bone, x) in new[] { (Kao, h), (Back[0], a), (Back[1], b), (Back[2], c) }) if (x > 0.002f) r[bone] = x;
        return r;
    }

    // ------------------------------------------------------------------ the skeletons
    /// <summary>A hair skeleton held hair can take bones from: the side hair's, the back hair's, and the ones the hair came on.</summary>
    public sealed class Source
    {
        public int Skel;
        public byte[] Sklb = Array.Empty<byte>(), Phyb = Array.Empty<byte>();
        /// <summary>The physics aren't the game's any more: they need a file of their own.</summary>
        public bool Changed;
        /// <summary>0.2.89: a short hairstyle's, for the bangs.</summary>
        public bool ForBangs;
        /// <summary>0.2.90: the bones an earlier mashup brought, from the hair's own skeleton: those alone.</summary>
        public bool Mashed;
        public bool Takes(string bone) => MashBones.Brought.IsMatch(bone) ? Mashed : Mashed ? false : Skel == BackSkel ? Back.Contains(bone)
            : bone.StartsWith($"j_ex_h{Skel:D4}_", StringComparison.Ordinal) && !HairBonePlan.Ours.IsMatch(bone);
        internal string Says => Mashed ? "the bones its sections came with" : Skel == HeldHair.Skel ? "the game's side hair bones" : Skel == BackSkel ? "the game's back hair bones" + (Changed ? " (keeping its shape)" : "") : ForBangs ? $"a short hairstyle's for the bangs (h{Skel:D4})" : $"bones it came with (h{Skel:D4})";
    }

    /// <summary>0.2.17: the hair skeletons a hair's own bones are from, by their names (a mashup can have several), besides the two
    /// it's held with. What the maker did with them is kept.</summary>
    public static List<int> OwnSkels(MdlFile m) =>
        m.BoneNames.Where(n => !HairBonePlan.Ours.IsMatch(n) && !MashBones.Brought.IsMatch(n)).Select(HairRig.ExParts).Where(x => x != null)
            .Select(x => int.TryParse(x!.Value.num, out int n) ? n : 0).Where(n => n > 0 && n != Skel && n != BackSkel).Distinct().OrderBy(n => n).ToList();

    /// <summary>0.2.67: every hairstyle skeleton a model's bones are from (the game's side and back hair's too).</summary>
    public static List<int> AllSkels(MdlFile m) =>
        m.BoneNames.Where(n => !HairBonePlan.Ours.IsMatch(n) && !MashBones.Brought.IsMatch(n)).Select(HairRig.ExParts).Where(x => x != null)
            .Select(x => int.TryParse(x!.Value.num, out int n) ? n : 0).Where(n => n > 0).Distinct().OrderBy(n => n).ToList();

    /// <summary>0.2.23: the hair hanging well below the head behind it rides bones of its own hairstyle skeletons (not the side hair's or
    /// the back hair's) almost fully: it already sways the way its maker meant, so Held leaves it be (Only the front). Hair still partly
    /// on the head down there (a third of Cvnty Ombre Pigtailz's tails) is stiff, and Held does it better. kao: the head bone at rest.</summary>
    public static bool BackRidesOwn(MdlFile m, Vector3 kao)
    {
        var own = OwnSkels(m).Select(n => $"j_ex_h{n:D4}_").ToList();
        if (own.Count == 0) return false;
        int behind = 0, rides = 0;
        foreach (int mi in m.LodMeshes(0))
        {
            var pe = m.Element(mi, VUsage.Position);
            if (pe == null) continue;
            var table = m.BoneTables[m.Meshes[mi].BoneTableIndex];
            for (int v = 0; v < m.Meshes[mi].VertexCount; v++)
            {
                var p = m.ReadVec(mi, pe, v);
                if (p.Z > kao.Z - 0.04f || p.Y > kao.Y - 0.25f) continue;        // behind the head and hanging well below it
                behind++;
                int on = 0, all = 0;
                foreach (var (sl, w) in m.ReadWeights(mi, v))
                {
                    all += w;
                    if (sl < table.Count && m.BoneNames[table[sl]] is var b && own.Any(o => b.StartsWith(o, StringComparison.Ordinal)) && !HairBonePlan.Ours.IsMatch(b)) on += w;
                }
                if (all > 0 && on * 10 >= all * 8) rides++;
            }
        }
        return behind >= 200 && rides >= behind * 0.4f;
    }

    /// <summary>0.2.19: hair made for the back hair's bones (or the same ones mirrored, h0175). Those lean out behind and sink under
    /// nearly their full weight with nothing holding their shape, and hair made for them is drawn standing off to allow for it.</summary>
    public static bool MadeForBack(MdlFile m) => m.BoneNames.Any(n => n.StartsWith(ExBack + "ke_", StringComparison.Ordinal) || n.StartsWith("j_ex_h0175_ke_", StringComparison.Ordinal));

    /// <summary>The back hair's skeleton for this hair. Hair made for it gets the game's physics; any other was drawn where it
    /// should hang, and sank into the back on those: it gets bones that keep its shape.</summary>
    public static Source BackFor(MdlFile? hair, byte[] sklb, byte[] phyb) =>
        hair != null && MadeForBack(hair) ? new Source { Skel = BackSkel, Sklb = sklb, Phyb = phyb }
                                          : new Source { Skel = BackSkel, Sklb = sklb, Phyb = KeepShape(phyb), Changed = true };

    // how the game's h0160 holds the hair down the back (seen in game on a long loose hair that stays off the body):
    // each bone's hold and weight from the top down, then the spine's pull on it
    static readonly (float hold, float weight, float spine)[] Keeps = { (0f, 1f, 0f), (0.030f, 0.10f, 0.010f), (0.001f, 0.30f, 0.005f), (0f, 0.50f, 0.005f) };
    const float KeepDamp = 0.15f;

    static byte[] KeepShape(byte[] phyb)
    {
        var doc = PhybDoc.Read(phyb);
        var sim = doc.Sims.Find(x => x.Chains.Any(c => c.Nodes.Count > 0 && c.Nodes[0].Bone == Back[0]))
                  ?? throw new InvalidDataException("the game's back hair bones have no physics");
        int ci = sim.Chains.FindIndex(c => c.Nodes.Count > 0 && c.Nodes[0].Bone == Back[0]);
        var chain = sim.Chains[ci];
        chain.Dampening = KeepDamp;
        for (int i = 0; i < chain.Nodes.Count && i < Keeps.Length; i++) { chain.Nodes[i].Attract = Keeps[i].hold; chain.Nodes[i].Gravity = Keeps[i].weight; }
        foreach (var a in sim.Attracts)
            if (BitConverter.ToInt16(a, 44) == ci && BitConverter.ToInt16(a, 46) is var n and >= 0 && n < Keeps.Length)
                BitConverter.TryWriteBytes(a.AsSpan(48), Keeps[n].spine);
        return doc.Write();
    }

    /// <summary>Every bone held hair can ride, at rest on your head.</summary>
    public static List<GameHairBone> Bones(IReadOnlyList<Source> from, Matrix4x4 kao) =>
        from.SelectMany(s => GameHairSkeleton.Read(s.Sklb, kao, PhybDoc.Read(s.Phyb).Simulated()).Where(b => s.Takes(b.Name))).ToList();

    /// <summary>The files for a hair that rides these bones: one skeleton's - the game's as it is (the EST edit alone); several's - one
    /// of its own that holds them all. tune: changes to the physics (null = as the game has it).</summary>
    public static HairBoneFiles Files(string race, int hairSet, IReadOnlyList<Source> from, IReadOnlySet<string> rides, Action<PhybDoc>? tune)
    {
        var use = from.Where(s => rides.Any(s.Takes)).ToList();
        if (use.Count == 0) use.Add(from[0]);
        string made = "on " + string.Join(" and ", use.Select(s => s.Says)) + (use.Count > 1 ? ", in a skeleton of its own" : "");
        var f = new HairBoneFiles { Race = race, HairSet = hairSet, GameSkel = Skel, Made = made, HeldShort = made, Skel = use[0].Skel,
                                    Bones = use.Sum(s => PhybDoc.Read(s.Phyb).Simulated().Count(s.Takes)) };
        if (use.Count == 1 && tune == null && !use[0].Changed) { f.EstOnly = true; return f; }
        var (sklb, doc) = Join(use);
        tune?.Invoke(doc);
        f.Skel = hairSet; f.Sklb = sklb; f.Phyb = doc.Write();
        return f;
    }

    /// <summary>The files a finished hair needs, by the bones it rides.</summary>
    public static HairBoneFiles Pick(HairBoneFiles f, byte[] mdl) => f.HeldFor?.Invoke(Rides(MdlFile.Read(mdl))) ?? f;

    /// <summary>The bones any point of a model is on.</summary>
    public static HashSet<string> Rides(MdlFile m)
    {
        var res = new HashSet<string>(StringComparer.Ordinal);
        for (int mi = 0; mi < m.Meshes.Count; mi++)
        {
            var me = m.Meshes[mi];
            if (me.BoneTableIndex >= m.BoneTables.Count) continue;
            var t = m.BoneTables[me.BoneTableIndex];
            var on = new bool[t.Count];
            for (int v = 0; v < me.VertexCount; v++)
                foreach (var (sl, w) in m.ReadWeights(mi, v))
                    if (w > 0 && sl < on.Length) on[sl] = true;
            for (int i = 0; i < on.Length; i++) if (on[i] && t[i] < m.BoneNames.Count) res.Add(m.BoneNames[t[i]]);
        }
        return res;
    }

    /// <summary>The first skeleton with the others' bones added, and the physics that move them with the shapes they use.</summary>
    static (byte[] sklb, PhybDoc phys) Join(IReadOnlyList<Source> from)
    {
        var doc = PhybDoc.Read(from[0].Phyb);
        if (from.Count == 1) return (from[0].Sklb, doc);
        var sk = SklbFile.Read(from[0].Sklb);
        var hk = HkTagFile.Read(sk.Havok);
        var bones = HkSkeleton.Bones(hk);
        foreach (var s in from.Skip(1))
        {
            var other = HkSkeleton.Bones(HkTagFile.Read(SklbFile.Read(s.Sklb).Havok));
            foreach (var b in other.Where(b => s.Takes(b.Name)))
            {
                if (bones.Any(x => x.Name == b.Name)) throw new InvalidDataException($"{b.Name} is in the skeleton already");
                string parent = b.Parent >= 0 ? other[b.Parent].Name : "";
                int pi = bones.FindIndex(x => x.Name == parent);
                if (pi < 0) throw new InvalidDataException($"{b.Name} (hair skeleton h{s.Skel:D4}) has nothing to hang on");
                bones.Add(new SkelBone { Name = b.Name, Parent = pi, T = b.T, R = b.R });
            }
            AddPhysics(doc, PhybDoc.Read(s.Phyb), s);
        }
        sk.Havok = HkSkeleton.Rewrite(hk, bones);
        return (sk.Write(), doc);
    }

    static void AddPhysics(PhybDoc to, PhybDoc add, Source s)
    {
        var sims = add.Sims.Where(x => x.Chains.Any(c => c.Nodes.Any(n => s.Takes(n.Bone)))).ToList();
        var uses = sims.SelectMany(x => x.Collisions.Concat(x.CollisionConnectors).Concat(x.Chains.SelectMany(c => c.Collisions))).ToList();
        var names = uses.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        var have = to.ShapeNames().ToHashSet(StringComparer.Ordinal);
        foreach (var (src, dst) in new[] { (add.Capsules, to.Capsules), (add.Ellipsoids, to.Ellipsoids), (add.NormalPlanes, to.NormalPlanes), (add.ThreePointPlanes, to.ThreePointPlanes), (add.Spheres, to.Spheres) })
            foreach (var shape in src)
            {
                string n = PhybDoc.Str(shape, 0);
                if (!names.Contains(n) || dst.Any(x => x.AsSpan().SequenceEqual(shape))) continue;      // the same shape is there already
                var put = shape;
                if (have.Contains(n))
                {
                    // another shape has that name: this one goes in under a name of its own
                    string n2 = $"h{s.Skel:D4}_{n}";
                    if (n2.Length > 31) n2 = n2[..31];
                    if (have.Contains(n2)) throw new InvalidDataException($"two shapes called {n2}");
                    put = (byte[])shape.Clone();
                    Array.Clear(put, 0, 32);
                    PhybDoc.Name(put, 0, n2);
                    foreach (var c in uses.Where(c => c.Name == n)) c.Name = n2;
                    n = n2;
                }
                have.Add(n);
                dst.Add(put);
            }
        to.Sims.AddRange(sims);
    }
}
