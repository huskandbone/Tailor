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
    public static int Apply(PhybDoc doc, HairBoneSettings s, Func<string, bool>? bone = null, IReadOnlyList<BodyShape>? chest = null,
                            Func<string, int>? area = null, Func<string, bool>? shapesOn = null)
    {
        int n = 0;
        foreach (var sim in doc.Sims) n += Apply(sim, s, bone, area);
        // 0.2.3: kept off your chest - the shapes go on every simulator that moves hair (0.2.22: shapesOn - only the locks with
        // such a bone; held hair keeps the maker's own locks as they were made)
        if (s.Chest && chest is { Count: > 0 }) BodyShapes.AddTo(doc, chest, shapesOn ?? bone ?? IsHairBone);
        return n;
    }

    /// <summary>Bounce: the chain's damping divided by it (twice the bounce = half the damping; it settles more slowly).
    /// Swing: each bone's swing limit times it (at most half a turn). Heavy: how hard each bone is pulled down, times it.
    /// Wind: how much the wind moves each bone, times it. Shape: how strongly each bone springs back to its place, times it.</summary>
    /// <summary>0.2.22: area: which way a lock hangs, from its last bone (1 = in front of you, -1 = behind, 0 = to the side or not
    /// known); its own Front / Back changes go on top. Default: told by the bone's name (AreaByName).</summary>
    public static int Apply(PhybSimDoc sim, HairBoneSettings s, Func<string, bool>? bone = null, Func<string, int>? area = null)
    {
        if (!s.Tuned) return 0;
        bone ??= IsHairBone;
        area ??= AreaByName;
        int n = 0;
        foreach (var ch in sim.Chains)
        {
            if (!ch.Nodes.Any(x => x.Bone.Length > 0 && bone(x.Bone))) continue;
            n++;
            Scale(ch, s.TuneBounce, s.TuneSwing, s.TuneHeavy, s.TuneWind, s.TuneShape);
            if (!s.Front.Any && !s.Back.Any) continue;
            var last = ch.Nodes.LastOrDefault(x => x.Bone.Length > 0)?.Bone;
            int a = last == null ? 0 : area(last);
            var t = a > 0 ? s.Front : a < 0 ? s.Back : null;
            if (t is { Any: true }) Scale(ch, t.Bounce, t.Swing, t.Heavy, t.Wind, t.Shape);
        }
        return n;
    }

    static void Scale(PhybChainDoc ch, float bounce, float swing, float heavy, float wind, float shape)
    {
        ch.Dampening = Math.Clamp(ch.Dampening / Math.Max(0.1f, bounce), 0f, 1f);
        foreach (var nd in ch.Nodes)
        {
            nd.ConeMax = Math.Clamp(nd.ConeMax * swing, 0f, MathF.PI);
            nd.Gravity *= heavy;
            nd.Wind *= wind;
            nd.Attract = MathF.Max(0f, nd.Attract * shape);
        }
    }

    /// <summary>0.2.22: in front of you (1) when a bone sits 4 cm or more ahead of the head bone, behind (-1) 4 cm or more behind it,
    /// else to the side (0). z: rig space, + = the way you face.</summary>
    public static int AreaOf(float z, float headZ) => z >= headZ + 0.04f ? 1 : z <= headZ - 0.04f ? -1 : 0;

    /// <summary>0.2.22: which way a bone hangs from its name alone, when where it sits isn't known: the game's side hair and the
    /// body's front hair bones hang in front; the body's back hair bones and the game's long back hair behind.</summary>
    public static int AreaByName(string n) =>
        n.Contains("sidehair", StringComparison.Ordinal) || n.StartsWith("j_kami_f", StringComparison.Ordinal) || n.Contains("_ke_f", StringComparison.Ordinal) ? 1
        : n.StartsWith("j_kami_a", StringComparison.Ordinal) || n.StartsWith("j_kami_b", StringComparison.Ordinal) || n.Contains("backhair", StringComparison.Ordinal)
          || n.StartsWith("j_ex_h0170_", StringComparison.Ordinal) ? -1 : 0;
}
