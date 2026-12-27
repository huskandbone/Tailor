// Tailor 0.3.0 - hair added in a mashup made to sway: its strands sorted and shared out the way Held does it (HeldHair for hair that
// hangs, ShortHeld for hair that doesn't), on the game's own bones for that, brought under names of their own (MashBones) - so what
// the hair under it rides, now or later, isn't touched. Nothing here changes how Held works.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;

namespace Tailor.Core;

public static class AddedSway
{
    public const float MuchMin = 0.25f, MuchMax = 1.5f;

    public sealed class Result
    {
        /// <summary>The section's model with its new weights (null: it can't be done, Says says why).</summary>
        public MdlFile? Model; public List<MashBones.Kit> Kits = new(); public string Says = ""; public bool Long;
        /// <summary>How much its lowest points sway (0 to 1).</summary>
        public float Ends; public int Points, Lost;
    }

    /// <summary>One section on bones that sway. kit: a hair skeleton's files by number, for your race (null: the game hasn't got it).</summary>
    public static Result Make(MdlFile src, int mesh, IReadOnlyList<int>? tris, HairRig rig, Func<int, (byte[] sklb, byte[] phyb)?> kit, float much, CancellationToken ct = default)
    {
        static Result No(string why) => new() { Says = "It stays as it came: " + why };
        if (!rig.KaoKnown) return No("your head bone isn't read yet.");
        much = float.IsFinite(much) ? Math.Clamp(much, MuchMin, MuchMax) : 1f;
        var me = src.Meshes[mesh]; var pe = src.Element(mesh, VUsage.Position);
        if (pe == null || src.WeightSlots(mesh) <= 0 || me.BoneTableIndex >= src.BoneTables.Count) return No("it has no bones to change.");
        var idx = src.ReadIndices(mesh); var table = src.BoneTables[me.BoneTableIndex];
        var use = new List<int>(); foreach (int t in tris ?? Enumerable.Range(0, idx.Length / 3).ToList()) if (t >= 0 && 3 * t + 2 < idx.Length && idx[3 * t] < me.VertexCount && idx[3 * t + 1] < me.VertexCount && idx[3 * t + 2] < me.VertexCount) { use.Add(idx[3 * t]); use.Add(idx[3 * t + 1]); use.Add(idx[3 * t + 2]); }
        var at = new Dictionary<int, int>(); var vs = new List<int>(); foreach (int v in use) if (at.TryAdd(v, vs.Count)) vs.Add(v);
        if (vs.Count == 0) return No("there's nothing of it left.");
        var own = vs.Select(v => Weights(src, mesh, v, table)).ToArray(); var pos = vs.Select(v => { var p = src.ReadVec(mesh, pe, v); return new Vector3(p.X, p.Y, p.Z); }).ToArray();
        if (pos.Any(p => !float.IsFinite(p.X + p.Y + p.Z))) return No("the model has points that aren't numbers.");
        var part = new HeldHair.Part { Mesh = mesh, No = 0, P = pos, Rig = pos.Select((p, i) => rig.ToRig != null ? rig.Point(p, own[i]) : p).ToArray(), Own = own, Tris = use.Select(v => at[v]).ToArray() };
        ct.ThrowIfCancellationRequested();

        var res = new Result { Points = vs.Count }; Dictionary<string, float>[] news;
        MashBones.Kit Kit(int n, byte[] sk, byte[] ph) => new() { Skel = n, Sklb = sk, Phyb = ph };
        var kao = rig.KaoRest; HeldHair? held = null; HeldHair.Source? side = null, back = null;
        if (kit(HeldHair.Skel) is { } a && kit(HeldHair.BackSkel) is { } b)
        {
            side = new HeldHair.Source { Skel = HeldHair.Skel, Sklb = a.sklb, Phyb = a.phyb }; back = HeldHair.BackFor(src, b.sklb, b.phyb);
            var from = new List<HeldHair.Source> { side, back }; (int n, byte[] sk, byte[] ph)? bangs = null;
            foreach (int n in ShortHeld.Good) if (kit(n) is { } s && ShortHeld.Suits(GameHairSkeleton.Read(s.sklb, kao, PhybDoc.Read(s.phyb).Simulated()), n, rig)) { bangs = (n, s.sklb, s.phyb); break; }
            if (bangs is { } g) from.Add(new HeldHair.Source { Skel = g.n, Sklb = g.sk, Phyb = g.ph, ForBangs = true });
            held = HeldHair.On(rig.WithGame(HeldHair.Bones(from, kao), HeldHair.Skel));
            if (held != null && held.Hang(part.Rig))
            {
                res.Long = true; held.Bangs = bangs != null ? 1f : 0f; held.Sort(new[] { part }, Array.Empty<Stroke>());
                news = Enumerable.Range(0, vs.Count).Select(i => Share(held.Weights(part, i), much)).ToArray();
                res.Kits.AddRange(from.Select(s => Kit(s.Skel, s.Sklb, s.Phyb))); return Write(news);
            }
        }
        foreach (int n in ShortHeld.Good)
        {
            if (kit(n) is not { } s) continue; var bones = GameHairSkeleton.Read(s.sklb, kao, PhybDoc.Read(s.phyb).Simulated()); if (!ShortHeld.Suits(bones, n, rig)) continue;
            if (ShortHeld.On(rig.WithGame(bones, n, shortHeld: true), part.Rig) is not { } sh) continue;
            news = Enumerable.Range(0, vs.Count).Select(i => sh.Weights(part.Rig[i], own[i], much)).ToArray(); AsOne(part, news);
            res.Kits.Add(Kit(n, s.sklb, s.phyb)); return Write(news);
        }
        return No(held == null ? "the game's hair bones for this character couldn't be read." : "the game has no short hair bones that suit this character's head.");

        Result Write(Dictionary<string, float>[] w)
        {
            ct.ThrowIfCancellationRequested();
            if (!w.Any(x => x.Any(y => y.Value > 0.01f && HairRig.ExParts(y.Key) != null))) return No("it ends too high on the head for anything to sway.");
            var m = MdlFile.Read(src.Write()); res.Lost = GearEditor.WriteWeights(m, mesh, vs, w);
            if (res.Lost > 0) return No("that part already uses all the bones a part can have (64). Trim it, or add it in smaller sections.");
            var low = Enumerable.Range(0, vs.Count).OrderBy(i => part.Rig[i].Y).Take(Math.Max(1, vs.Count / 20)).ToList(); res.Ends = low.Average(i => w[i].Where(x => HairRig.IsSway(x.Key)).Sum(x => x.Value));
            res.Model = m; res.Says = (res.Long ? "On the game's long hair bones" : "On the game's short hair bones") + $"; its ends sway {res.Ends * 100:0}%."; return res;
        }
    }

    /// <summary>The bones' share made more or less; what they leave (or take) is the head's.</summary>
    static Dictionary<string, float> Share(Dictionary<string, float> w, float much)
    {
        float sway = w.Where(x => HairRig.IsSway(x.Key)).Sum(x => x.Value), head = w.GetValueOrDefault("j_kao"); if (much == 1f || sway <= 1e-5f) return w;
        float to = Math.Min(sway * much, sway + head), f = to / sway; var r = new Dictionary<string, float>(StringComparer.Ordinal);
        foreach (var (b, x) in w) r[b] = HairRig.IsSway(b) ? x * f : x; r["j_kao"] = Math.Max(0f, head + sway - to); if (r["j_kao"] < 1e-5f) r.Remove("j_kao"); return r;
    }

    /// <summary>A clip, a bow or a scrap (under 4 cm tall, sharing no points with the rest) moves as one, so it isn't bent.</summary>
    static void AsOne(HeldHair.Part part, Dictionary<string, float>[] w)
    {
        int n = part.P.Length; var up = Enumerable.Range(0, n).ToArray(); int Top(int x) { while (up[x] != x) x = up[x] = up[up[x]]; return x; }
        for (int i = 0; i + 2 < part.Tris.Length; i += 3) { up[Top(part.Tris[i])] = Top(part.Tris[i + 1]); up[Top(part.Tris[i + 2])] = Top(part.Tris[i + 1]); }
        var same = new Dictionary<(int, int, int), int>(); for (int v = 0; v < n; v++) { var p = part.P[v] * 10000f; var k = ((int)MathF.Round(p.X), (int)MathF.Round(p.Y), (int)MathF.Round(p.Z)); if (same.TryGetValue(k, out int q)) up[Top(v)] = Top(q); else same[k] = v; }
        foreach (var g in Enumerable.Range(0, n).GroupBy(Top))
        {
            var l = g.ToList(); if (l.Max(v => part.Rig[v].Y) - l.Min(v => part.Rig[v].Y) >= 0.04f) continue;
            var one = new Dictionary<string, float>(StringComparer.Ordinal); foreach (int v in l) foreach (var (b, x) in w[v]) one[b] = one.GetValueOrDefault(b) + x / l.Count;
            foreach (int v in l) w[v] = one;
        }
    }

    static Dictionary<string, float> Weights(MdlFile m, int mi, int v, List<ushort> table)
    {
        var w = new Dictionary<string, float>(StringComparer.Ordinal); float tot = 0f;
        foreach (var (sl, x) in m.ReadWeights(mi, v)) if (x > 0 && sl < table.Count && table[sl] < m.BoneNames.Count) { var n = m.BoneNames[table[sl]]; w[n] = w.GetValueOrDefault(n) + x; tot += x; }
        if (tot <= 0f) return new(StringComparer.Ordinal) { ["j_kao"] = 1f };
        foreach (var k in w.Keys.ToList()) w[k] /= tot; return w;
    }
}
