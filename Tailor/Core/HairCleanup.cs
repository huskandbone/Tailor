// Tailor - Husk & Bone
// 0.2.25: the clean-up pass over a hair's weights, from the rules well-moving hairs follow (measured 2026-12-12 to 12-16):
// long hair's front is free of the head by the upper chest, the back's tips ride their bones completely, each strand stays
// on its own side, and short hair keeps its crown on the head with only the ends sway. Plus the look at a hair that
// suggests which bones suit it (HairAdvice).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Tailor.Core;

/// <summary>Which clean-up rules are on (a hair's settings).</summary>
public sealed class HairClean
{
    public bool Front, Back, Sides, Short;
    public bool Any => Front || Back || Sides || Short;
    public HairClean Clone() => (HairClean)MemberwiseClone();
    public string Key => (Front ? "f" : "") + (Back ? "b" : "") + (Sides ? "s" : "") + (Short ? "h" : "");
}

/// <summary>How much of the hair sways (rides anything but the head), by area and height, before and after the clean-up.</summary>
public sealed class HairCleanStats
{
    // [area 0 front / 1 side / 2 back, band 0 top / 1 middle / 2 low]
    public readonly double[,] Before = new double[3, 3], After = new double[3, 3];
    public readonly int[,] Count = new int[3, 3];
    public int Changed;
    public void Add(int area, int band, float before, float after, bool changed)
    {
        Before[area, band] += before; After[area, band] += after; Count[area, band]++;
        if (changed) Changed++;
    }
    public (float before, float after)? Share(int area, int band) =>
        Count[area, band] < 20 ? null : ((float)(Before[area, band] / Count[area, band]), (float)(After[area, band] / Count[area, band]));
}

public static class HairCleanup
{
    const float Side = 0.04f;    // in front of / behind the head bone by this much: front / back (as PhybTune.AreaOf)

    static float Smooth(float t) { t = Math.Clamp(t, 0f, 1f); return t * t * (3f - 2f * t); }
    static float Lerp(float a, float b, float t) => a + (b - a) * Math.Clamp(t, 0f, 1f);

    /// <summary>0 front, 1 side, 2 back.</summary>
    public static int Area(Vector3 p, Vector3 kao) => p.Z > kao.Z + Side ? 0 : p.Z < kao.Z - Side ? 2 : 1;
    /// <summary>0 above the chin, 1 chin to the upper chest, 2 below.</summary>
    public static int Band(float d) => d < 0.06f ? 0 : d < 0.22f ? 1 : 2;

    /// <summary>The most of a point that may stay on the head, long hair (d: how far below the head bone).</summary>
    public static float LongHeadMax(int area, float d) => area switch
    {
        0 => 1f - Smooth((d - 0.08f) / 0.17f),      // front: free by the upper chest (a well-moving example: 0% there)
        2 => 1f - Smooth((d - 0.12f) / 0.23f),      // back: tips riding their bones completely (all the long examples)
        _ => 1f - Smooth((d - 0.10f) / 0.20f),
    };

    /// <summary>The most of a point that may sway, short hair (two short examples): the crown none, brow to chin a little,
    /// the ends from the chin to the neck about 60% at the back, 50% at the sides and 40% in front.</summary>
    public static float ShortSwayMax(int area, float d)
    {
        float end = area == 0 ? 0.4f : area == 2 ? 0.6f : 0.5f;
        // a cap, loose enough that the two examples come out (nearly) as they are
        if (d < -0.08f) return 0.08f;
        if (d < 0.02f) return Lerp(0.08f, 0.2f, (d + 0.08f) / 0.10f);
        return Lerp(0.2f, end + 0.1f, (d - 0.02f) / 0.08f);
    }

    static bool IsHead(string b) => b == "j_kao";

    /// <summary>Cleans one point's weights (p: the point on your head, in the rig's space). Returns the same dictionary when
    /// nothing changes.</summary>
    public static Dictionary<string, float> Apply(Dictionary<string, float> w, Vector3 p, HairRig rig, HairClean c, HairCleanStats? st = null)
    {
        var kao = rig.KaoRest.Translation;
        float d = kao.Y - p.Y;
        int area = Area(p, kao), band = Band(d);
        float total = w.Values.Sum();
        if (total <= 1e-6f) return w;
        float head0 = w.GetValueOrDefault("j_kao") / total;
        var r = new Dictionary<string, float>(w.Count, StringComparer.Ordinal);
        foreach (var kv in w) r[kv.Key] = kv.Value / total;
        bool ch = false;

        // each strand on its own side: hanging strands (below the chin, off the middle) leave the other side's bones
        if (c.Sides && d > 0.06f && MathF.Abs(p.X) > 0.03f)
        {
            float away = 0f;
            foreach (var b in r.Keys.ToList())
            {
                if (IsHead(b) || !rig.Bones.TryGetValue(b, out var rb)) continue;
                if (MathF.Abs(rb.Head.X) > 0.02f && MathF.Sign(rb.Head.X) != MathF.Sign(p.X)) { away += r[b]; r.Remove(b); }
            }
            if (away > 0)
            {
                var same = r.Keys.Where(b => !IsHead(b)).ToList();
                float s = same.Sum(b => r[b]);
                if (s > 1e-6f) foreach (var b in same) r[b] += away * r[b] / s;
                else r["j_kao"] = r.GetValueOrDefault("j_kao") + away;
                ch = true;
            }
        }

        float head = r.GetValueOrDefault("j_kao");
        float moving = 1f - head;
        if (c.Short)
        {
            // short: more than the ends may sway goes back to the head
            float max = ShortSwayMax(area, d);
            if (moving > max + 1e-4f)
            {
                float k = max / moving;
                foreach (var b in r.Keys.ToList()) if (!IsHead(b)) r[b] *= k;
                r["j_kao"] = 1f - max;
                ch = true;
            }
        }
        else if ((area == 0 && c.Front) || (area == 2 && c.Back) || (area == 1 && c.Front && c.Back))
        {
            // long: more of the head than this height allows goes onto the bones the point already rides
            float max = LongHeadMax(area, d);
            if (head > max + 1e-4f && moving > 1e-4f)
            {
                float k = (moving + head - max) / moving;
                foreach (var b in r.Keys.ToList()) if (!IsHead(b)) r[b] *= k;
                if (max <= 1e-4f) r.Remove("j_kao"); else r["j_kao"] = max;
                ch = true;
            }
        }
        st?.Add(area, band, 1f - head0, 1f - r.GetValueOrDefault("j_kao"), ch);
        if (!ch) return w;
        foreach (var b in r.Keys.ToList()) if (r[b] < 1e-4f) r.Remove(b);
        return r;
    }
}

/// <summary>A look at a hair as it is: how long it is, which bones it rides and how much of it sways where - and what that
/// suggests (rule, 2026-12-16: hair whose bones already move well is left as it is).</summary>
public sealed class HairAdvice
{
    public bool Long;
    public List<int> OwnSkels = new();
    public bool OwnLoaded;
    public bool BackRidesOwn;
    public float FrontSway = -1f, BackSway = -1f;      // how much of the front (chin to chest) / the back's tips sways; -1: none there
    public float FrontOnBody = -1f;                    // how much of the front rides the body's own front hair bones (they barely swing)
    public int Points;

    /// <summary>loaded: the hairstyle skeleton the hair's mod loads now (-1: not known).</summary>
    public static HairAdvice Look(MdlFile m, HairRig rig, int loaded)
    {
        var a = new HairAdvice();
        var kao = rig.KaoRest.Translation;
        a.OwnSkels = HeldHair.OwnSkels(m).ToList();
        a.OwnLoaded = a.OwnSkels.Count == 0 || a.OwnSkels.Contains(loaded);
        a.BackRidesOwn = HeldHair.BackRidesOwn(m, kao);
        var pts = Hair.RigPointsWeighted(m, rig);
        a.Points = pts.Count;
        int deep = 0; double fs = 0, fb = 0, bs = 0; int fn = 0, bn = 0;
        foreach (var (p, w) in pts)
        {
            float d = kao.Y - p.Y;
            if (d > 0.25f) deep++;
            float tot = w.Values.Sum();
            if (tot <= 1e-6f) continue;
            float sway = 1f - w.GetValueOrDefault("j_kao") / tot;
            int area = HairCleanup.Area(p, kao);
            if (area == 0 && d > 0.12f && d < 0.35f)
            {
                fs += sway; fn++;
                fb += w.Where(kv => kv.Key.StartsWith("j_kami_", StringComparison.Ordinal)).Sum(kv => kv.Value) / tot;
            }
            else if (area == 2 && d > 0.30f) { bs += sway; bn++; }
        }
        a.Long = deep >= Math.Max(100, pts.Count / 50);
        if (fn >= 50) { a.FrontSway = (float)(fs / fn); a.FrontOnBody = (float)(fb / fn); }
        if (bn >= 50) a.BackSway = (float)(bs / bn);
        return a;
    }

    /// <summary>Its front and back already ride bones that move, and its mod loads them: nothing to add.</summary>
    public bool MovesWell => Long && OwnSkels.Count > 0 && OwnLoaded && FrontSway is < 0 or >= 0.85f && BackSway is < 0 or >= 0.85f;

    /// <summary>The clean-up rules this hair needs (only where it's off).</summary>
    public HairClean Needs() => Long
        ? new HairClean { Front = FrontSway is >= 0 and < 0.85f, Back = BackSway is >= 0 and < 0.85f, Sides = FrontSway >= 0 }
        : new HairClean { Short = true };
}
