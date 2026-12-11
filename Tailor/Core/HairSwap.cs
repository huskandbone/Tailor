// Tailor 0.2.1 - a hairstyle made for one race, put on another.
//
// What the game's own files show (read from a real install, see the notes):
//  * A hair model's materials are found by the race and hairstyle written in the material's own NAME, so a model moved
//    to another race keeps finding the mod's materials. Nothing to copy there.
//  * The hair's extra bones live in a small skeleton file per race and skeleton number; the game's table (EST) says
//    which number a race's hairstyle loads. Women's races share bone names per number, men's races share theirs, the
//    two differ. So: same sex -> point the new race at the same number (the game's own bones and physics for that
//    race). Other sex, or a number that race doesn't have -> the swap brings a copy of the bones and the physics.
//  * That skeleton file's first bone is j_kao at the race's own head position, so a copy gets the new race's.
//  * Cat ears are part of the cat races' hair models (the part hats hide, "atr_top", on the ear bones). Other races'
//    hair has none, so a swap onto a cat race is earless unless the game's ears are added, and a swap from one drops them.
//
// The move itself: the game's racial deformer (the same one that fits a hat made for one race on another), then a
// head fit: every point near the head goes back to the gap it had from the old race's head, measured on the new one.
// On the game's own hairstyles that takes "the scalp shows through" points from dozens to about none.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Tailor.Core;

public sealed class HairSwapOptions
{
    public string ToRace = "";          // "c1801"
    public int ToHair;                  // the hairstyle number it takes there
    public bool FitHead = true;
    public bool AddEars;                // onto a cat race: add the game's own ears (0.2.4: cat to cat across men and women: swap the hair's own for them)
    public bool KeepEars;               // from a cat race onto another: leave the ears on (they stop moving)
}

public sealed class HairSwapSource
{
    public string Race = "";            // "c0201"
    public int Hair;
    public byte[] Model = Array.Empty<byte>();
    public int Skel;                    // the skeleton number the hair loads now (the mod's EST edit, else the game's table); 0: none
    public byte[]? Sklb, Phyb;          // the mod's own skeleton / physics files for that number, when it ships them
}

public sealed class HairSwapOut
{
    public byte[] Model = Array.Empty<byte>();
    public int Skel;                    // the skeleton number for the new race (0: nothing to load)
    public bool NeedsEst;               // the game's table doesn't already give that number
    public byte[]? Sklb, Phyb;          // copies to ship at that number (null: the game's own files are used)
    public int Points, Near, PokesBent, PokesFitted, EarsRemoved, EarsAdded;
    public int Turned;                  // 0.2.4: points whose normals were turned with the hair
    public float MaxMove, FitMove;      // metres
    public bool Fitted;
    public List<string> Rebound = new();    // bones the new race doesn't have, and what took them over
    public string Physics = "";
    public List<string> Notes = new();
}

public static class HairSwap
{
    public const string PbdPath = "chara/xls/bonedeformer/human.pbd";
    public static readonly string[] Races = { "c0101", "c0201", "c0301", "c0401", "c0501", "c0601", "c0701", "c0801", "c0901", "c1001", "c1101", "c1201", "c1301", "c1401", "c1501", "c1601", "c1701", "c1801" };
    static readonly int[] FaceIds = { 1, 2, 3, 4, 5, 6, 7, 8, 101, 102, 103, 104, 201, 202, 203, 204 };
    const float NearHead = 0.06f, FullFit = 0.03f, MaxFit = 0.03f, Poke = 0.001f;

    public static string RaceName(string code)
    {
        var n = Est.Names(code);
        if (n == null) return code;
        string race = n.Value.race switch { "Miqote" => "Miqo'te", "AuRa" => "Au Ra", _ => n.Value.race };
        return $"{race} {(n.Value.gender == "Male" ? "men" : "women")}";
    }
    public static bool IsCat(string race) => race is "c0701" or "c0801";
    public static bool SameSex(string a, string b) => Est.Names(a)?.gender == Est.Names(b)?.gender;
    public static string ModelPath(string race, int hair) => $"chara/human/{race}/obj/hair/h{hair:D4}/model/{race}h{hair:D4}_hir.mdl";
    public static string BaseSkeletonPath(string race) => $"chara/human/{race}/skeleton/base/b0001/skl_{race}b0001.sklb";
    public static string FacePath(string race, int face) => $"chara/human/{race}/obj/face/f{face:D4}/model/{race}f{face:D4}_fac.mdl";

    /// <summary>The hairstyle numbers a race has in the game (the ones a character of that race can wear).</summary>
    public static List<int> HairsOf(string race, Func<string, bool> exists)
    {
        var res = new List<int>();
        for (int i = 1; i < 400; i++) if (exists(ModelPath(race, i))) res.Add(i);
        return res;
    }

    static List<SkelBone>? Bones(byte[]? sklb)
    {
        if (sklb == null || !SklbFile.IsSklb(sklb)) return null;
        try { return HkSkeleton.Bones(HkTagFile.Read(SklbFile.Read(sklb).Havok)); } catch { return null; }
    }

    /// <summary>A race's bare head from its first face model: the face skin, without the ears and horns that stick out.</summary>
    public static BodySurface? Head(string race, Func<string, byte[]?> game)
    {
        foreach (int id in FaceIds)
        {
            var d = game(FacePath(race, id));
            if (d == null) continue;
            try
            {
                var face = MdlFile.Read(d);
                var s = new BodySurface();
                var none = new Dictionary<string, float>();
                foreach (int mi in face.LodMeshes(0))
                {
                    var me = face.Meshes[mi];
                    string mat = me.MaterialIndex < face.MaterialNames.Count ? face.MaterialNames[me.MaterialIndex] : "";
                    if (!mat.Contains("_fac_a", StringComparison.OrdinalIgnoreCase)) continue;
                    var pe = face.Element(mi, VUsage.Position);
                    if (pe == null) continue;
                    int baseV = s.P.Count;
                    for (int v = 0; v < me.VertexCount; v++) { var p = face.ReadVec(mi, pe, v); s.P.Add(new Vector3(p.X, p.Y, p.Z)); s.W.Add(none); }
                    var idx = face.ReadIndices(mi);
                    void Tris(int from, int count)
                    {
                        for (int k = from; k + 2 < from + count && k + 2 < idx.Length; k += 3)
                        {
                            int a = idx[k], b = idx[k + 1], c = idx[k + 2];
                            if (a == b || b == c || a == c) continue;
                            s.Tris.Add((baseV + a, baseV + b, baseV + c)); s.TriSrc.Add(0);
                        }
                    }
                    if (me.SubMeshCount == 0) Tris(0, idx.Length);
                    for (int si = me.SubMeshIndex; si < me.SubMeshIndex + me.SubMeshCount && si < face.Submeshes.Count; si++)
                    {
                        var sub = face.Submeshes[si];
                        if (face.AttributesOf(sub.AttributeMask).Any(a => a is "atr_mim" or "atr_top" or "atr_hrn")) continue;
                        Tris((int)(sub.IndexOffset - me.StartIndex), (int)sub.IndexCount);
                    }
                }
                if (s.Tris.Count == 0) continue;
                s.Sources.Add("head");
                s.Build();
                return s;
            }
            catch (Exception) { }
        }
        return null;
    }

    /// <summary>A head to measure against. Its skin has open edges (the neck, and where the ears and horns were left
    /// out); a point whose nearest spot is on such an edge isn't really beside the head, so it is "unsure".</summary>
    public sealed class HeadProbe
    {
        public readonly BodySurface Skin;
        readonly HashSet<(int, int)> _open = new();
        readonly int[] _node;

        public HeadProbe(BodySurface skin)
        {
            Skin = skin;
            _node = new int[skin.P.Count];
            var key = new Dictionary<(int, int, int), int>();
            for (int i = 0; i < skin.P.Count; i++)
            {
                var k = ((int)MathF.Round(skin.P[i].X * 20000), (int)MathF.Round(skin.P[i].Y * 20000), (int)MathF.Round(skin.P[i].Z * 20000));
                if (!key.TryGetValue(k, out int id)) { id = key.Count; key[k] = id; }
                _node[i] = id;
            }
            var count = new Dictionary<(int, int), int>();
            foreach (var (a, b, c) in skin.Tris)
                foreach (var (x, y) in new[] { (a, b), (b, c), (c, a) })
                {
                    var e = Edge(x, y);
                    count[e] = count.GetValueOrDefault(e) + 1;
                }
            foreach (var kv in count) if (kv.Value == 1) _open.Add(kv.Key);
        }

        (int, int) Edge(int x, int y) { int a = _node[x], b = _node[y]; return a < b ? (a, b) : (b, a); }

        /// <summary>The gap from the head (minus inside it), the way out of the head there, and whether to trust it.</summary>
        public float Gap(Vector3 p, out Vector3 normal, out bool sure)
        {
            normal = Vector3.UnitY; sure = false;
            var (dist, tri, bar) = Skin.NearestTri(p, 0.5f);
            if (tri < 0 || float.IsInfinity(dist) || float.IsNaN(dist)) return float.PositiveInfinity;
            var (a, b, c) = Skin.Tris[tri];
            var at = Skin.P[a] * bar.X + Skin.P[b] * bar.Y + Skin.P[c] * bar.Z;
            var n = Skin.N.Count == Skin.P.Count ? Skin.N[a] * bar.X + Skin.N[b] * bar.Y + Skin.N[c] * bar.Z : Vector3.Cross(Skin.P[b] - Skin.P[a], Skin.P[c] - Skin.P[a]);
            if (n.LengthSquared() > 1e-12f) normal = Vector3.Normalize(n);
            const float On = 1e-3f;
            sure = !(bar.X < On && _open.Contains(Edge(b, c)) || bar.Y < On && _open.Contains(Edge(a, c)) || bar.Z < On && _open.Contains(Edge(a, b)));
            return Vector3.Dot(p - at, normal) >= 0 ? dist : -dist;
        }
    }

    public static HeadProbe? Probe(string race, Func<string, byte[]?> game) => Head(race, game) is { } h ? new HeadProbe(h) : null;

    static Dictionary<string, float> WeightsOf(MdlFile m, int mesh, int v)
    {
        var me = m.Meshes[mesh];
        var d = new Dictionary<string, float>();
        if (me.BoneTableIndex >= m.BoneTables.Count) return d;
        var table = m.BoneTables[me.BoneTableIndex];
        foreach (var (sl, w) in m.ReadWeights(mesh, v))
        {
            if (sl >= table.Count || w <= 0) continue;
            string bn = m.BoneNames[table[sl]];
            d[bn] = d.GetValueOrDefault(bn) + w / 255f;
        }
        return d;
    }

    static bool IsEarBone(string b) => b.StartsWith("j_mimi", StringComparison.Ordinal);

    /// <summary>The triangles of a hair mesh that are a cat race's ears: every part marked the way the game marks its
    /// ears (atr_top) that really sits on the ear bones, plus any triangle whose three corners are mostly on them.</summary>
    static List<int> EarTriangles(MdlFile m, int mesh, ushort[] idx)
    {
        var me = m.Meshes[mesh];
        var res = new List<int>();
        if (me.BoneTableIndex >= m.BoneTables.Count || !m.BoneTables[me.BoneTableIndex].Any(b => IsEarBone(m.BoneNames[b]))) return res;
        var ear = new bool[me.VertexCount];
        var some = new bool[me.VertexCount];
        for (int v = 0; v < me.VertexCount; v++)
        {
            var w = WeightsOf(m, mesh, v);
            float tot = w.Values.Sum(), e = w.Where(kv => IsEarBone(kv.Key)).Sum(kv => kv.Value);
            ear[v] = tot > 0 && e / tot >= 0.5f;
            some[v] = e > 0;
        }
        var got = new HashSet<int>();
        for (int si = me.SubMeshIndex; si < me.SubMeshIndex + me.SubMeshCount && si < m.Submeshes.Count; si++)
        {
            var sub = m.Submeshes[si];
            if (!m.AttributesOf(sub.AttributeMask).Contains("atr_top")) continue;
            int from = (int)(sub.IndexOffset - me.StartIndex), to = from + (int)sub.IndexCount;
            if (from < 0 || to > idx.Length) continue;
            int on = 0, all = 0;
            for (int k = from; k < to; k++) { all++; if (some[idx[k]]) on++; }
            if (all == 0 || on * 10 < all * 3) continue;
            for (int k = from; k + 2 < to; k += 3) if (idx[k] != idx[k + 1]) got.Add(k / 3);
        }
        for (int k = 0; k + 2 < idx.Length; k += 3)
            if (idx[k] != idx[k + 1] && ear[idx[k]] && ear[idx[k + 1]] && ear[idx[k + 2]]) got.Add(k / 3);
        res.AddRange(got.OrderBy(x => x));
        return res;
    }

    /// <summary>The swap. `game` reads one of the game's own files (null when it has none); `modHas` says whether the
    /// mod itself puts a file at a game path (a free skeleton number for a copy; ears from a material it doesn't replace).</summary>
    public static HairSwapOut Make(HairSwapSource s, HairSwapOptions o, Func<string, byte[]?> game, Func<string, bool>? modHas = null)
    {
        var res = new HairSwapOut();
        if (Est.Names(s.Race) == null || Est.Names(o.ToRace) == null) throw new InvalidOperationException("That isn't a race Tailor knows.");
        if (s.Race == o.ToRace) throw new InvalidOperationException("That's the race the hairstyle is already made for.");
        ushort a = ushort.Parse(s.Race[1..]), b = ushort.Parse(o.ToRace[1..]);
        var pbdBytes = game(PbdPath) ?? throw new InvalidOperationException("Couldn't read the game's race shapes (human.pbd).");
        var chain = new PbdFile(pbdBytes).Between(a, b) ?? throw new InvalidOperationException("The game has no way from one of those races to the other.");
        var baseA = Bones(game(BaseSkeletonPath(s.Race))) ?? throw new InvalidOperationException($"Couldn't read the skeleton of {RaceName(s.Race)}.");
        var baseB = Bones(game(BaseSkeletonPath(o.ToRace))) ?? throw new InvalidOperationException($"Couldn't read the skeleton of {RaceName(o.ToRace)}.");
        var m = MdlFile.Read(s.Model);

        // ---- bones and physics for the new race
        var ex = m.BoneNames.Where(n => n.StartsWith("j_ex_", StringComparison.Ordinal)).ToList();
        var estTable = game(Est.HairPath) is { } eb ? Est.Read(eb) : new Dictionary<(int, int), int>();
        int gameSkelB = estTable.TryGetValue((o.ToHair, b), out int gs) ? gs : 0;
        var hairBonesB = new HashSet<string>(StringComparer.Ordinal);
        List<SkelBone>? srcHairBones = null;
        if (ex.Count == 0 || s.Skel <= 0)
        {
            res.Physics = ex.Count == 0 ? "This hairstyle has no moving bones of its own, so there was nothing to carry over."
                                        : "This hairstyle's own bones aren't loaded on the race it was made for either, so nothing was carried over.";
        }
        else
        {
            var srcSklb = s.Sklb ?? game(Est.SkeletonPath(s.Race, s.Skel));
            srcHairBones = Bones(srcSklb);
            var own = s.Sklb == null ? Bones(game(Est.SkeletonPath(o.ToRace, s.Skel))) : null;
            if (own != null && ex.All(n => own.Any(x => x.Name == n)))
            {
                res.Skel = s.Skel;
                res.NeedsEst = gameSkelB != s.Skel;
                foreach (var x in own) hairBonesB.Add(x.Name);
                res.Physics = $"It moves on the game's own bones and physics for {RaceName(o.ToRace)} (hair skeleton {s.Skel}), the same ones it used before.";
            }
            else if (srcSklb != null && srcHairBones != null)
            {
                int n = 600 + o.ToHair;
                bool Used(int k) => game(Est.SkeletonPath(o.ToRace, k)) != null || estTable.Any(e => e.Key.Item2 == b && e.Value == k) || (modHas?.Invoke(Est.SkeletonPath(o.ToRace, k)) ?? false);
                while (Used(n) && n < 9999) n++;
                res.Skel = n;
                res.NeedsEst = true;
                res.Sklb = CopySkeleton(srcSklb, srcHairBones, baseB, chain, b);
                res.Phyb = s.Phyb ?? game(Est.PhysicsPath(s.Race, s.Skel));
                foreach (var x in srcHairBones) hairBonesB.Add(x.Name);
                res.Physics = (SameSex(s.Race, o.ToRace) ? $"{RaceName(o.ToRace)} have no bones of that kind in the game" : "Men's and women's hair bones differ in the game")
                            + $", so the swap brings a copy of the hairstyle's own bones{(res.Phyb != null ? " and physics" : "")} (as hair skeleton {n})."
                            + (res.Phyb == null ? " It found no physics file to copy, so the hair won't sway." : "");
            }
            else res.Physics = "The hairstyle's bone file couldn't be read, so its bones weren't carried over: the hair won't sway on the new race.";
        }

        // ---- ears: a cat race's hair carries them (every race has ear bones, for earrings, but only cats have the ears)
        bool targetHasEars = IsCat(o.ToRace);
        // 0.2.4: cat to cat across men and women: the hair's ears can be swapped for the game's own ears of the new one's
        // (men's and women's differ), instead of being reshaped
        bool earsForSex = targetHasEars && IsCat(s.Race) && !SameSex(s.Race, o.ToRace) && o.AddEars;
        var earTris = new Dictionary<int, List<int>>();
        for (int mi = 0; mi < m.Meshes.Count; mi++)
        {
            if (m.LodOf(mi) < 0) continue;
            var idx = m.ReadIndices(mi);
            var e = EarTriangles(m, mi, idx);
            if (e.Count == 0) continue;
            earTris[mi] = e;
            if ((!targetHasEars && !o.KeepEars) || earsForSex)
            {
                foreach (int t in e) { idx[3 * t + 1] = idx[3 * t]; idx[3 * t + 2] = idx[3 * t]; }
                m.WriteIndices(mi, idx);
                if (m.LodOf(mi) == 0) res.EarsRemoved += e.Count;
            }
        }
        bool hasEars = earTris.Keys.Any(mi => m.LodOf(mi) == 0) && (targetHasEars || o.KeepEars) && !earsForSex;

        // ---- the move: the game's race shapes, then the fit to the new head
        HeadProbe? headA = null, headB = null;
        if (o.FitHead)
        {
            headA = Probe(s.Race, game); headB = Probe(o.ToRace, game);
            if (headA == null || headB == null) res.Notes.Add("Couldn't read one of the two heads, so the hair was only reshaped the game's way, not fitted to the new head.");
        }
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        for (int lod = 0; lod < 3; lod++)
        {
            var meshes = Enumerable.Range(0, m.Meshes.Count).Where(mi => m.LodOf(mi) == lod && m.Element(mi, VUsage.Position) != null).ToList();
            if (meshes.Count == 0) continue;
            var p0 = new List<Vector3>(); var p1 = new List<Vector3>(); var w4 = new List<float>();
            var first = new Dictionary<int, int>();
            foreach (int mi in meshes)
            {
                first[mi] = p0.Count;
                var pe = m.Element(mi, VUsage.Position)!;
                for (int v = 0; v < m.Meshes[mi].VertexCount; v++)
                {
                    var p = m.ReadVec(mi, pe, v);
                    var q = new Vector3(p.X, p.Y, p.Z);
                    p0.Add(q); w4.Add(p.W);
                    p1.Add(PbdFile.Deform(q, WeightsOf(m, mi, v).Select(kv => (kv.Key, kv.Value)), chain, "j_kao"));
                }
            }
            var p2 = p1.ToArray();
            if (headA != null && headB != null) FitToHead(m, meshes, first, p0, p1, p2, headA, headB, lod == 0 ? res : null);
            // 0.2.4: shading follows the reshaped hair - each point's normal, tangent and flow turned the way its triangles turned
            foreach (int mi in meshes)
            {
                int f = first[mi], n = m.Meshes[mi].VertexCount;
                res.Turned += TurnDirections(m, mi, p0.GetRange(f, n), new ArraySegment<Vector3>(p2, f, n));
            }
            foreach (int mi in meshes)
            {
                var pe = m.Element(mi, VUsage.Position)!;
                int f = first[mi];
                for (int v = 0; v < m.Meshes[mi].VertexCount; v++)
                {
                    var q = p2[f + v];
                    m.WriteVec(mi, pe, v, new Vector4(q, w4[f + v]));
                    lo = Vector3.Min(lo, q); hi = Vector3.Max(hi, q);
                    if (lod == 0) res.MaxMove = MathF.Max(res.MaxMove, (q - p0[f + v]).Length());
                }
            }
            if (lod == 0) res.Points = p0.Count;
        }
        res.Fitted = headA != null && headB != null;

        // ---- bones the new race doesn't have hand their points to the nearest bone it does
        var okB = new HashSet<string>(baseB.Select(x => x.Name), StringComparer.Ordinal);
        okB.UnionWith(hairBonesB);
        var used = new HashSet<int>(m.BoneTables.SelectMany(t => t.Select(x => (int)x)));
        var swap = new Dictionary<int, int>();
        foreach (int bi in used)
        {
            string name = m.BoneNames[bi];
            if (okB.Contains(name)) continue;
            string to = "j_kao";
            var line = (IReadOnlyList<SkelBone>?)(name.StartsWith("j_ex_", StringComparison.Ordinal) ? srcHairBones : baseA) ?? baseA;
            int at = -1;
            for (int i = 0; i < line.Count; i++) if (line[i].Name == name) { at = i; break; }
            for (int guard = 0; at >= 0 && guard < 64; guard++)
            {
                at = line[at].Parent;
                if (at >= 0 && okB.Contains(line[at].Name)) { to = line[at].Name; break; }
            }
            swap[bi] = m.AddBone(to);
            res.Rebound.Add($"{name} -> {to}");
        }
        if (swap.Count > 0)
            foreach (var t in m.BoneTables)
                for (int k = 0; k < t.Count; k++) if (swap.TryGetValue(t[k], out int nb)) t[k] = (ushort)nb;
        if (swap.Count > 0) m.Dirty = true;

        // ---- the game's ears, onto a cat race
        if (o.AddEars && targetHasEars && !hasEars)
        {
            string why = "that race's own hairstyles have no ears to copy";
            foreach (int id in new[] { o.ToHair }.Concat(Enumerable.Range(1, 220)).Distinct())
            {
                var d = game(ModelPath(o.ToRace, id));
                if (d == null) continue;
                MdlFile donor;
                try { donor = MdlFile.Read(d); } catch { continue; }
                int added = 0;
                foreach (int dm in donor.LodMeshes(0).ToList())
                {
                    string mat = donor.Meshes[dm].MaterialIndex < donor.MaterialNames.Count ? donor.MaterialNames[donor.Meshes[dm].MaterialIndex] : "";
                    if (modHas != null && MaterialPath(mat) is { } mp && modHas(mp)) continue;   // the mod's own texture would show on the ears
                    var ears = new HashSet<int>(EarTriangles(donor, dm, donor.ReadIndices(dm)));
                    if (ears.Count == 0) continue;
                    int nm = m.AppendMesh(donor, dm, t => ears.Contains(t), new[] { "atr_top" }, out why);
                    if (nm < 0) break;
                    added += ears.Count;
                    var pe = m.Element(nm, VUsage.Position);
                    if (pe != null)
                        for (int v = 0; v < m.Meshes[nm].VertexCount; v++) { var p = m.ReadVec(nm, pe, v); var q = new Vector3(p.X, p.Y, p.Z); lo = Vector3.Min(lo, q); hi = Vector3.Max(hi, q); }
                }
                if (added > 0) { res.EarsAdded = added; break; }
                if (why.Length > 0 && why != "that race's own hairstyles have no ears to copy") break;
            }
            if (res.EarsAdded == 0) res.Notes.Add($"The game's ears couldn't be added ({why}), so this one is earless.");
        }

        if (lo.X <= hi.X) m.GrowBoxes(lo, hi);
        res.Model = m.Write();
        return res;
    }

    /// <summary>The game path a hair material name stands for ("/mt_c0801h0107_hir_a.mtrl" -> chara/human/c0801/obj/hair/h0107/material/v0001/...).</summary>
    /// <summary>0.2.4: each point's normal, tangent and flow turned the way the triangles round it turned when its points moved
    /// (before -> after, one per point of the mesh), so the shading follows the reshaped hair. Returns how many points turned.</summary>
    public static int TurnDirections(MdlFile m, int mi, IReadOnlyList<Vector3> before, IReadOnlyList<Vector3> after)
    {
        var dirEls = m.Meshes[mi].Elements.Where(el => (el.Usage == (byte)VUsage.Normal || el.Usage == (byte)VUsage.Binormal || el.Usage == (byte)VUsage.Flow)
                                                      && (el.Type == 2 || el.Type == 3 || el.Type == 14 || el.Type == 8)).ToList();
        int n = m.Meshes[mi].VertexCount;
        if (dirEls.Count == 0 || before.Count != n || after.Count != n) return 0;
        var idx = m.ReadIndices(mi);
        var acc = new Quaternion[n];
        var have = new bool[n];
        // a triangle's frame: its longest edge, its normal, and the third axis (slivers and specks give none - too noisy)
        static Matrix4x4 Frame(Vector3 a, Vector3 b, Vector3 c, out float area)
        {
            var e1 = b - a; var e2 = c - a; var e3 = c - b;
            var nn = Vector3.Cross(e1, e2); area = nn.Length() / 2;
            var x = e1;
            if (e2.LengthSquared() > x.LengthSquared()) x = e2;
            if (e3.LengthSquared() > x.LengthSquared()) x = e3;
            if (x.LengthSquared() < 1e-10f || area < 1e-10f || area < 0.02f * x.LengthSquared()) { area = 0; return default; }
            x = Vector3.Normalize(x); var y = Vector3.Normalize(nn); var z = Vector3.Cross(x, y);
            return new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
        }
        for (int t = 0; t + 2 < idx.Length; t += 3)
        {
            int a = idx[t], b = idx[t + 1], c = idx[t + 2];
            if (a >= n || b >= n || c >= n || a == b || b == c || a == c) continue;
            var f0 = Frame(before[a], before[b], before[c], out float ar0);
            var f1 = Frame(after[a], after[b], after[c], out _);
            if (ar0 <= 0 || f1.M44 == 0) continue;
            // the turn that takes the old triangle's frame to the new one's (rows are the frames' axes)
            var turn = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(Matrix4x4.Transpose(f0) * f1));
            foreach (int v in new[] { a, b, c })
            {
                var q = turn;
                if (have[v] && Quaternion.Dot(acc[v], q) < 0) q = Quaternion.Negate(q);
                acc[v] = have[v] ? acc[v] + q * ar0 : q * ar0;
                have[v] = true;
            }
        }
        // points with only slivers round them take the turn of the points they share triangles with
        for (int pass = 0; pass < 6; pass++)
        {
            bool any = false;
            var add = new Quaternion[n]; var got = new bool[n];
            for (int t = 0; t + 2 < idx.Length; t += 3)
            {
                int a = idx[t], b = idx[t + 1], c = idx[t + 2];
                if (a >= n || b >= n || c >= n) continue;
                foreach (var (to, from) in new[] { (a, b), (a, c), (b, a), (b, c), (c, a), (c, b) })
                {
                    if (have[to] || !have[from]) continue;
                    var q = Quaternion.Normalize(acc[from]);
                    if (got[to] && Quaternion.Dot(add[to], q) < 0) q = Quaternion.Negate(q);
                    add[to] = got[to] ? add[to] + q : q; got[to] = true;
                }
            }
            for (int v = 0; v < n; v++) if (got[v]) { acc[v] = add[v]; have[v] = true; any = true; }
            if (!any) break;
        }
        // points in no triangle at all (never drawn): the mesh's turn on average
        Quaternion avg = default; bool any0 = false;
        for (int v = 0; v < n; v++)
        {
            if (!have[v]) continue;
            var q = Quaternion.Normalize(acc[v]);
            if (any0 && Quaternion.Dot(avg, q) < 0) q = Quaternion.Negate(q);
            avg = any0 ? avg + q : q; any0 = true;
        }
        if (any0) for (int v = 0; v < n; v++) if (!have[v]) { acc[v] = avg; have[v] = true; }
        int turned = 0;
        for (int v = 0; v < n; v++)
        {
            if (!have[v] || acc[v].Length() < 1e-12f) continue;
            var q = Quaternion.Normalize(acc[v]);
            if (MathF.Abs(q.W) > 0.99999f) continue;                 // (practically) no turn
            turned++;
            foreach (var de in dirEls)
            {
                var d4 = m.ReadVec(mi, de, v);
                var d = de.Type == 8 ? new Vector3(d4.X, d4.Y, d4.Z) * 2 - Vector3.One : new Vector3(d4.X, d4.Y, d4.Z);
                if (d.LengthSquared() < 1e-12f) continue;
                float len = d.Length();
                var r = Vector3.Transform(d / len, q) * len;
                m.WriteVec(mi, de, v, de.Type == 8 ? new Vector4((r + Vector3.One) / 2, d4.W) : new Vector4(r, d4.W));
            }
        }
        if (turned > 0) m.Dirty = true;
        return turned;
    }

    public static string? MaterialPath(string name)
    {
        var mm = System.Text.RegularExpressions.Regex.Match(name, @"^/?mt_(c\d{4})h(\d{4})_");
        return mm.Success ? $"chara/human/{mm.Groups[1].Value}/obj/hair/h{mm.Groups[2].Value}/material/v0001/{name.TrimStart('/')}" : null;
    }

    /// <summary>Near-head points go back to the gap they had from the old head, measured on the new one. Points on the
    /// same spot move together and the move is evened out along the hair, so nothing tears.</summary>
    static void FitToHead(MdlFile m, List<int> meshes, Dictionary<int, int> first, List<Vector3> p0, List<Vector3> p1, Vector3[] p2,
                          HeadProbe headA, HeadProbe headB, HairSwapOut? stats)
    {
        int n = p0.Count;
        // points on one spot are one node
        var nodeOf = new int[n];
        var key = new Dictionary<(int, int, int), int>();
        int nodes = 0;
        for (int i = 0; i < n; i++)
        {
            var k = ((int)MathF.Round(p0[i].X * 20000), (int)MathF.Round(p0[i].Y * 20000), (int)MathF.Round(p0[i].Z * 20000));
            if (!key.TryGetValue(k, out int id)) { id = nodes++; key[k] = id; }
            nodeOf[i] = id;
        }
        var rep = new int[nodes];
        for (int i = n - 1; i >= 0; i--) rep[nodeOf[i]] = i;
        var nb = new HashSet<int>[nodes];
        foreach (int mi in meshes)
        {
            var idx = m.ReadIndices(mi);
            int f = first[mi];
            for (int k = 0; k + 2 < idx.Length; k += 3)
                for (int j = 0; j < 3; j++)
                {
                    int x = nodeOf[f + idx[k + j]], y = nodeOf[f + idx[k + (j + 1) % 3]];
                    if (x == y) continue;
                    (nb[x] ??= new HashSet<int>()).Add(y);
                    (nb[y] ??= new HashSet<int>()).Add(x);
                }
        }
        var delta = new Vector3[nodes];
        var ok = new bool[nodes];
        var dA = new float[nodes];
        var count = new bool[nodes];        // near the head, outside it, and measured for sure on both heads
        int near = 0, pokes = 0;
        for (int k = 0; k < nodes; k++)
        {
            int i = rep[k];
            dA[k] = headA.Gap(p0[i], out _, out bool sureA);
            float gap = MathF.Abs(dA[k]);
            if (float.IsInfinity(gap) || gap >= NearHead) { ok[k] = true; continue; }
            near++;
            float dB = headB.Gap(p1[i], out var normal, out bool sureB);
            float corr = dA[k] - dB;
            if (!sureA || !sureB || float.IsInfinity(dB) || MathF.Abs(corr) > MaxFit) continue;   // an unsure spot: filled from its neighbours below
            count[k] = dA[k] >= -Poke;
            if (count[k] && dB < -Poke) pokes++;
            delta[k] = normal * (corr * Math.Clamp((NearHead - gap) / (NearHead - FullFit), 0f, 1f));
            ok[k] = true;
        }
        for (int round = 0; round < 12; round++)
        {
            bool any = false;
            var add = new List<(int, Vector3)>();
            for (int k = 0; k < nodes; k++)
            {
                if (ok[k] || nb[k] == null) continue;
                Vector3 sum = Vector3.Zero; int c = 0;
                foreach (int y in nb[k]) if (ok[y]) { sum += delta[y]; c++; }
                if (c > 0) add.Add((k, sum / c));
            }
            foreach (var (k, d) in add) { delta[k] = d; ok[k] = true; any = true; }
            if (!any) break;
        }
        for (int pass = 0; pass < 2; pass++)
        {
            var next = (Vector3[])delta.Clone();
            for (int k = 0; k < nodes; k++)
            {
                if (nb[k] == null || nb[k].Count == 0) continue;
                Vector3 sum = Vector3.Zero;
                foreach (int y in nb[k]) sum += delta[y];
                next[k] = delta[k] * 0.5f + sum / nb[k].Count * 0.5f;
            }
            delta = next;
        }
        for (int i = 0; i < n; i++) p2[i] = p1[i] + delta[nodeOf[i]];
        // last: a point that was outside the old head and still ends up under the new scalp is lifted just clear of it
        for (int pass = 0; pass < 2; pass++)
        {
            bool any = false;
            for (int k = 0; k < nodes; k++)
            {
                if (!count[k]) continue;
                float g = headB.Gap(p1[rep[k]] + delta[k], out var normal, out bool sure);
                if (!sure || g >= 0) continue;
                delta[k] += normal * (-g + MathF.Min(MathF.Max(dA[k], 0), 0.0005f));
                any = true;
            }
            if (!any) break;
            for (int i = 0; i < n; i++) p2[i] = p1[i] + delta[nodeOf[i]];
        }
        if (stats == null) return;
        int after = 0; float most = 0;
        for (int k = 0; k < nodes; k++)
        {
            most = MathF.Max(most, delta[k].Length());
            if (count[k] && headB.Gap(p2[rep[k]], out _, out bool sure) < -Poke && sure) after++;
        }
        stats.Near = near; stats.PokesBent = pokes; stats.PokesFitted = after; stats.FitMove = most;
    }

    /// <summary>The hairstyle's own bone file, made over for another race: the head bone it hangs from takes that race's
    /// place, the hair bones move the way the hair's points did.</summary>
    static byte[] CopySkeleton(byte[] sklb, List<SkelBone> bones, List<SkelBone> baseB, Dictionary<string, Affine> chain, ushort raceB)
    {
        var file = SklbFile.Read(sklb);
        var tag = HkTagFile.Read(file.Havok);
        var world = HkSkeleton.ModelSpace(bones);
        var worldB = HkSkeleton.ModelSpace(baseB);
        var bend = chain.TryGetValue("j_kao", out var k) ? k : Affine.Identity;
        var nw = new Matrix4x4[bones.Count];
        for (int i = 0; i < bones.Count; i++)
        {
            int inB = bones[i].Parent < 0 || bones[i].Name.StartsWith("j_", StringComparison.Ordinal) && !bones[i].Name.StartsWith("j_ex_", StringComparison.Ordinal) ? baseB.FindIndex(x => x.Name == bones[i].Name) : -1;
            if (inB >= 0) { nw[i] = worldB[inB]; continue; }
            var mtx = world[i];
            var moved = (chain.TryGetValue(bones[i].Name, out var own) ? own : bend).Apply(mtx.Translation);
            mtx.Translation = moved;
            nw[i] = mtx;
        }
        var res = new List<SkelBone>();
        for (int i = 0; i < bones.Count; i++)
        {
            var local = nw[i];
            int p = bones[i].Parent;
            if (p >= 0 && p < bones.Count && Matrix4x4.Invert(nw[p], out var inv)) local = nw[i] * inv;
            var nbone = new SkelBone { Name = bones[i].Name, Parent = bones[i].Parent, T = bones[i].T, R = bones[i].R, S = bones[i].S };
            if (Matrix4x4.Decompose(local, out var sc, out var rot, out var tr)) { nbone.T = tr; nbone.R = rot; nbone.S = sc; }
            else nbone.T = local.Translation;
            res.Add(nbone);
        }
        file.Havok = HkSkeleton.Rewrite(tag, res);
        file.CharacterId = raceB;
        return file.Write();
    }
}

/// <summary>Everything a swap writes into the mod: the new files and the option files that bring them.</summary>
public sealed class HairSwapPlan
{
    public Dictionary<string, byte[]> Files = new(StringComparer.OrdinalIgnoreCase);   // path inside the mod -> content
    public Dictionary<string, string> Expect = new(StringComparer.OrdinalIgnoreCase);  // option files as they were read (sha)
    public List<string> Options = new();        // the options that carry the swap
    public List<string> Skipped = new();        // options that already have their own version for that race and hairstyle
    public List<HairSwapOut> Results = new();
    public string ToRace = "";
    public int ToHair;
}

public static class HairSwapSave
{
    public const string Folder = "tailor_swap";
    static string Norm(string p) => p.Replace('\\', '/').TrimStart('/');

    /// <summary>The swap for every option of the mod that brings the hairstyle's model: the new race's model goes in the
    /// same option, beside nothing of the mod's own (its files live under tailor_swap/), so every toggle of the mod keeps
    /// working and nothing the mod maker shipped is overwritten.</summary>
    public static HairSwapPlan Plan(string modRoot, string fromRace, int fromHair, HairSwapOptions o, Func<string, byte[]?> game, Func<byte[], string> sha)
    {
        var opts = new ModOptions(modRoot);
        var plan = new HairSwapPlan { ToRace = o.ToRace, ToHair = o.ToHair };
        string srcGame = HairSwap.ModelPath(fromRace, fromHair), tgtGame = HairSwap.ModelPath(o.ToRace, o.ToHair);
        bool Ours(string rel) => Norm(rel).StartsWith(Folder + "/", StringComparison.OrdinalIgnoreCase);
        string? In(ModOptions.Container c, string gamePath)
        {
            if (c.Node["Files"] is not System.Text.Json.Nodes.JsonObject files) return null;
            foreach (var kv in files)
                if (string.Equals(Norm(kv.Key), gamePath, StringComparison.OrdinalIgnoreCase) && kv.Value is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var r) && r.Length > 0)
                    return Norm(r);
            return null;
        }
        int? EstIn(ModOptions.Container c)
        {
            if (c.Node["Manipulations"] is not System.Text.Json.Nodes.JsonArray arr) return null;
            foreach (var n in arr)
                if (Est.IsHairEst(n, fromRace, fromHair) && n?["Manipulation"]?["Entry"] is System.Text.Json.Nodes.JsonValue e && e.TryGetValue<int>(out int k)) return k;
            return null;
        }
        var table = game(Est.HairPath) is { } eb ? Est.Read(eb) : new Dictionary<(int, int), int>();
        int gameSkel = table.TryGetValue((fromHair, int.Parse(fromRace[1..])), out int g0) ? g0 : 0;
        bool ModHas(string path) => opts.FileFor(path) is { } r && !Ours(r);
        byte[]? ModFile(string gamePath) => opts.FileFor(gamePath) is { } r && !Ours(r) && System.IO.File.Exists(System.IO.Path.Combine(modRoot, r)) ? System.IO.File.ReadAllBytes(System.IO.Path.Combine(modRoot, r)) : null;
        var done = new Dictionary<string, HairSwapOut>(StringComparer.OrdinalIgnoreCase);
        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int nth = 0;
        foreach (var c in opts.Containers().ToList())
        {
            var rel = In(c, srcGame);
            if (rel == null) continue;
            if (In(c, tgtGame) is { } has && !Ours(has)) { plan.Skipped.Add(c.Name); continue; }
            string full = System.IO.Path.Combine(modRoot, rel);
            if (!System.IO.File.Exists(full)) continue;
            int skel = EstIn(c) ?? opts.HairEst(fromRace, fromHair) ?? gameSkel;
            string cacheKey = rel + "|" + skel;
            if (!done.TryGetValue(cacheKey, out var res))
            {
                var src = new HairSwapSource
                {
                    Race = fromRace, Hair = fromHair, Model = System.IO.File.ReadAllBytes(full), Skel = skel,
                    Sklb = skel > 0 ? ModFile(Est.SkeletonPath(fromRace, skel)) : null, Phyb = skel > 0 ? ModFile(Est.PhysicsPath(fromRace, skel)) : null,
                };
                res = HairSwap.Make(src, o, game, ModHas);
                done[cacheKey] = res;
                plan.Results.Add(res);
            }
            int at = rel.IndexOf("chara/", StringComparison.OrdinalIgnoreCase);
            string prefix = at > 0 ? rel.Substring(0, at) : $"f{++nth}/";
            string Out(string gamePath) => $"{Folder}/{prefix}{gamePath}";
            plan.Files[Out(tgtGame)] = res.Model;
            changed.Add(opts.SetFile(c, tgtGame, Out(tgtGame)));
            if (res.Sklb != null) { string p = Est.SkeletonPath(o.ToRace, res.Skel); plan.Files[Out(p)] = res.Sklb; changed.Add(opts.SetFile(c, p, Out(p))); }
            if (res.Phyb != null && res.Sklb != null) { string p = Est.PhysicsPath(o.ToRace, res.Skel); plan.Files[Out(p)] = res.Phyb; changed.Add(opts.SetFile(c, p, Out(p))); }
            if (res.NeedsEst && res.Skel > 0) changed.Add(opts.SetHairEst(c, o.ToRace, o.ToHair, res.Skel));
            plan.Options.Add(c.Name);
        }
        if (plan.Options.Count == 0)
            throw new InvalidOperationException(plan.Skipped.Count > 0
                ? $"This mod already has its own version for {HairSwap.RaceName(o.ToRace)}, hairstyle {o.ToHair}. Pick another hairstyle number to put the swap on."
                : "Couldn't find this hairstyle's model in the mod's options.");
        foreach (var f in changed)
        {
            string path = System.IO.Path.Combine(modRoot, f);
            if (System.IO.File.Exists(path)) plan.Expect[f] = sha(System.IO.File.ReadAllBytes(path));
            plan.Files[f] = opts.Bytes(f);
        }
        return plan;
    }
}
