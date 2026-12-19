// 0.2.80: short hair held - ear length hair, bobs, anything where no strand hangs down (HeldHair holds the ones that do).
//
// The game's short hair skeletons have one bone each for the front, the left, the right and the back, all high on the head. Hair
// mods that move well on them keep the crown on the head and let only the last few centimetres go: how much a point sways follows
// how near it is to where the hair ends on that side of the head, not how high it is. So the ends are found all the way round,
// and the same shares suit hair that stops at the ears and hair that stops at the neck (measured on 31 short hairs that move well
// and 241 of the game's own, 2026-12-18).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Tailor.Core;

public sealed class ShortHeld
{
    /// <summary>The skeletons short hair that moves well is made on, best first. The first is there for every race, the same both sides.</summary>
    public static readonly int[] Good = { 164, 4, 145, 169, 158 };
    static readonly string[] Sides = { "f", "l", "r", "b" };
    static string Bone(int skel, string side) => $"j_ex_h{skel:D4}_ke_{side}";

    const float Start = 0.10f;                                          // nothing sways from here up (above the head bone)
    const int Sectors = 24;

    readonly HairRig _rig;
    readonly string _f, _l, _r, _b;
    readonly Vector3 _kao;
    readonly float _size;                                               // this race's head against the one it was measured on
    readonly float[] _ends = new float[Sectors];                        // how far below the head bone the hair ends, round the head
    readonly bool _any;

    ShortHeld(HairRig rig, IReadOnlyList<Vector3> hair, int skel = 0)
    {
        _rig = rig; if (skel == 0) skel = rig.HairSkel;
        (_f, _l, _r, _b) = (Bone(skel, "f"), Bone(skel, "l"), Bone(skel, "r"), Bone(skel, "b"));
        _kao = rig.KaoRest.Translation;
        _size = SizeOf(rig);
        _any = FindEnds(hair);
    }

    static float SizeOf(HairRig rig) =>
        rig.Bones.TryGetValue("j_kami_f_l", out var b) && MathF.Abs(b.Head.X - rig.KaoRest.Translation.X) is var x and > 0.03f ? Math.Clamp(x / 0.071f, 0.7f, 2f) : 1f;

    /// <summary>The short hair on these bones (hair: its points on your head); null: they aren't a short hair skeleton's.</summary>
    public static ShortHeld? On(HairRig? rig, IReadOnlyList<Vector3> hair) =>
        rig is { ShortHeld: true, KaoKnown: true } && Sides.All(s => rig.Bones.ContainsKey(Bone(rig.HairSkel, s))) ? new ShortHeld(rig, hair) : null;

    /// <summary>0.2.89: the bangs of long hair (HeldHair), on a short hairstyle's front bone beside the long hair's; hair: the bangs'
    /// points on your head. Null: the rig has no such bone.</summary>
    public static ShortHeld? Bangs(HairRig rig, IReadOnlyList<Vector3> hair) =>
        Good.FirstOrDefault(n => rig.Bones.ContainsKey(Bone(n, "f"))) is var n and > 0 ? new ShortHeld(rig, hair, n) : null;
    public static bool IsBangsBone(string bone) => Good.Any(n => bone == Bone(n, "f"));
    public string Front => _f;
    /// <summary>How far round from the front a point is (degrees).</summary>
    public static float Off(HairRig rig, Vector3 p) => MathF.Abs(AngleOf(p - rig.KaoRest.Translation)) * 180f / MathF.PI;

    /// <summary>A skeleton short hair can be held on: a bone its physics moves in front, behind and on each side, about where they
    /// should be (some hairstyles have one off to a side, for hair combed over).</summary>
    public static bool Suits(IReadOnlyList<GameHairBone> bones, int skel, HairRig rig)
    {
        var at = new Vector3[4];
        for (int i = 0; i < 4; i++)
        {
            var b = bones.FirstOrDefault(x => x.Name == Bone(skel, Sides[i]));
            if (b == null || !b.Moves || b.Parent != "j_kao") return false;
            at[i] = (b.Rest.Translation - rig.KaoRest.Translation) / SizeOf(rig);
        }
        return at[0].Z > 0.02f && MathF.Abs(at[0].X) < 0.04f && at[3].Z < -0.02f && MathF.Abs(at[3].X) < 0.03f
            && at[1].X > 0.03f && at[2].X < -0.03f && MathF.Abs(at[1].X + at[2].X) < 0.03f && at.All(p => p.Y is > 0.02f and < 0.17f);
    }

    /// <summary>Which of these to start on: the one the hair was made on, else the best one there is (0: none).</summary>
    public static int Best(MdlFile m, IReadOnlyCollection<int> have)
    {
        foreach (int n in HeldHair.AllSkels(m)) if (have.Contains(n)) return n;
        foreach (int n in Good) if (have.Contains(n)) return n;
        return have.Count > 0 ? have.Min() : 0;
    }

    static float AngleOf(Vector3 q) => MathF.Atan2(q.X, q.Z);           // 0 in front, + to the left, +-pi behind

    bool FindEnds(IReadOnlyList<Vector3> hair)
    {
        var by = new List<float>[Sectors];
        for (int i = 0; i < Sectors; i++) by[i] = new();
        foreach (var p in hair)
        {
            var q = p - _kao;
            int s = (int)MathF.Floor((AngleOf(q) / MathF.Tau + 1f) * Sectors) % Sectors;
            for (int d = -1; d <= 1; d++) by[(s + d + Sectors) % Sectors].Add(-q.Y / _size);
        }
        var raw = by.Select(l => { if (l.Count < 15) return float.NaN; l.Sort(); return l[l.Count - 1 - l.Count * 3 / 100]; }).ToArray();
        if (raw.All(float.IsNaN)) return false;
        for (int i = 0; i < Sectors; i++)                               // nothing there (shaved, or open at the face): as its nearest neighbour
            for (int d = 0; d <= Sectors / 2; d++)
            {
                float a = raw[(i + d) % Sectors], b = raw[(i - d + Sectors) % Sectors];
                if (float.IsNaN(a) && float.IsNaN(b)) continue;
                _ends[i] = float.IsNaN(a) ? b : float.IsNaN(b) ? a : (a + b) / 2f;
                break;
            }
        return true;
    }

    static float Ease(float t) { t = Math.Clamp(t, 0f, 1f); return t * t * (3f - 2f * t); }
    static float Lerp(float a, float b, float t) => a + (b - a) * Math.Clamp(t, 0f, 1f);
    // front, side, behind -> by how far round from the front (degrees)
    static float Round(float deg, float front, float side, float back) => deg < 90f ? Lerp(front, side, (deg - 30f) / 45f) : Lerp(side, back, (deg - 105f) / 35f);

    /// <summary>How much a point sways (0 to 1): p on your head.</summary>
    public float SwayAt(Vector3 p)
    {
        if (!_any) return 0f;
        var q = (p - _kao) / _size;
        float ang = AngleOf(q), deg = MathF.Abs(ang) * 180f / MathF.PI;
        float at = (ang / MathF.Tau + 1f) * Sectors - 0.5f;
        int i = (int)MathF.Floor(at);
        return Sway(q, deg, Lerp(_ends[i % Sectors], _ends[(i + 1) % Sectors], at - i));
    }

    /// <summary>0.2.89: the same for a strand that ends at this height (on your head).</summary>
    public float SwayAt(Vector3 p, float low)
    {
        var q = (p - _kao) / _size;
        return Sway(q, MathF.Abs(AngleOf(q)) * 180f / MathF.PI, (_kao.Y - low) / _size);
    }

    static float Sway(Vector3 q, float deg, float end)
    {
        float span = end + Start;
        if (span < 0.02f) return 0f;
        float t = Math.Clamp((Start - q.Y) / span, 0f, 1f);
        float tip = Round(deg, Lerp(0.45f, 0.60f, (end - 0.06f) / 0.06f), 0.60f, 0.78f);
        // hair that ends at the ears is a little stiffer, and a stub doesn't sway at all
        tip *= Lerp(0.75f, 1f, (end + 0.02f) / 0.08f) * Ease((span - 0.02f) / 0.05f);
        return tip * MathF.Pow(t, Round(deg, 3f, 2f, 1.8f));
    }

    static bool IsHair(string b) => b == "j_kao" || b.StartsWith("j_kami", StringComparison.Ordinal) || b.StartsWith("j_ex_h", StringComparison.Ordinal);

    /// <summary>A point's weights: own = as it was made (what's on ears, the neck and the like stays there). much: the Ends sway slider.</summary>
    public Dictionary<string, float> Weights(Vector3 p, Dictionary<string, float> own, float much)
    {
        own = Hair.Retarget(own, _rig, p, null, out _);
        float total = own.Values.Sum();
        var r = new Dictionary<string, float>(StringComparer.Ordinal);
        float kept = 0f;
        if (total > 1e-6f)
            foreach (var (b, x) in own) if (!IsHair(b)) { r[b] = x / total; kept += x / total; }
        float hair = MathF.Max(0f, 1f - kept), sway = Math.Clamp(SwayAt(p) * much, 0f, 1f);
        float ang = AngleOf(p - _kao), deg = MathF.Abs(ang) * 180f / MathF.PI;
        float front = 1f - Ease((deg - 5f) / 50f), back = Ease((deg - 100f) / 50f), side = 1f - front - back;
        void Put(string b, float x) { if (x > 0.002f) r[b] = r.GetValueOrDefault(b) + x; }
        Put(_f, hair * sway * front); Put(_b, hair * sway * back); Put(ang >= 0f ? _l : _r, hair * sway * side);
        float left = 1f - r.Values.Sum();
        if (left > 1e-5f) r["j_kao"] = left;
        return r;
    }
}
