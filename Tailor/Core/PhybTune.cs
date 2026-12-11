// Tailor - how hair moves: changes on top of a physics file's own numbers (0.1.29). Nothing is invented: every chain
// keeps its shapes, links and limits, and only how lively it is changes.
using System;
using System.Collections.Generic;
using System.Linq;

namespace Tailor.Core;

public static class PhybTune
{
    /// <summary>A hair bone: an extra-skeleton hair bone, or one of the body's own.</summary>
    public static bool IsHairBone(string n) => n.StartsWith("j_ex_h", StringComparison.Ordinal) || n.StartsWith("j_kami", StringComparison.Ordinal);

    /// <summary>Changes every hair chain of the file (the ones with a bone that passes; default: hair bones). Returns how many.</summary>
    public static int Apply(PhybDoc doc, HairBoneSettings s, Func<string, bool>? bone = null, IReadOnlyList<BodyShape>? chest = null)
    {
        int n = 0;
        foreach (var sim in doc.Sims) n += Apply(sim, s, bone);
        // 0.2.3: kept off your chest - the shapes go on every simulator that moves hair
        if (s.Chest && chest is { Count: > 0 }) BodyShapes.AddTo(doc, chest, bone ?? IsHairBone);
        return n;
    }

    /// <summary>Bounce: the chain's damping divided by it (twice the bounce = half the damping; it settles more slowly).
    /// Swing: each bone's swing limit times it (at most half a turn). Heavy: how hard each bone is pulled down, times it.
    /// Wind: how much the wind moves each bone, times it. Shape: how strongly each bone springs back to its place, times it.</summary>
    public static int Apply(PhybSimDoc sim, HairBoneSettings s, Func<string, bool>? bone = null)
    {
        if (!s.Tuned) return 0;
        bone ??= IsHairBone;
        int n = 0;
        foreach (var ch in sim.Chains)
        {
            if (!ch.Nodes.Any(x => x.Bone.Length > 0 && bone(x.Bone))) continue;
            n++;
            ch.Dampening = Math.Clamp(ch.Dampening / Math.Max(0.1f, s.TuneBounce), 0f, 1f);
            foreach (var nd in ch.Nodes)
            {
                nd.ConeMax = Math.Clamp(nd.ConeMax * s.TuneSwing, 0f, MathF.PI);
                nd.Gravity *= s.TuneHeavy;
                nd.Wind *= s.TuneWind;
                nd.Attract = MathF.Max(0f, nd.Attract * s.TuneShape);
            }
        }
        return n;
    }
}
