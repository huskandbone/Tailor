// Tailor 0.4.0 - jewellery as whole pieces. A piercing is often several parts of a model (its metal, its stone, an enamel), and one part of a
// model can hold several piercings. Here a piece is everything that belongs together: it moves, turns, rides the skin and is switched as one.
// A piece Tailor put on carries a mark of its own on all its parts (atrx_t<tag>j<n>), which is also what its switch in Penumbra turns off, so it's
// known again when the outfit is opened later. A body's own jewellery is told apart by its tags and by what touches.
// 0.4.4: a whole group (all hips) has one mark, atrx_t<tag>g<n>: one switch and one thing to move, but each single piece in it is whole by itself and
// sits in the skin by itself. The numbers are shared with the single ones' (j): no two marks of a file have the same.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;

namespace Tailor.Core;

public static class Jewels
{
    static readonly Regex MarkName = new(@"^atrx_t([a-z0-9]+)([jg])(\d+)$", RegexOptions.IgnoreCase);
    public static string Mark(string tag, int n, bool group = false) => $"atrx_t{tag}{(group ? 'g' : 'j')}{n}";
    /// <summary>The mark of a whole group.</summary>
    public static bool IsGroup(string mark) => MarkName.Match(mark) is { Success: true } x && x.Groups[2].Value is "g" or "G";
    public static bool IsMark(string attribute) => MarkName.IsMatch(attribute);
    public static string Retagged(string mark, string tag) => Mark(tag, NumberOf(mark), IsGroup(mark));
    /// <summary>All marks named for this tag (they're in a file of another mod now). Whether anything changed.</summary>
    public static bool Retag(MdlFile m, string tag)
    {
        bool any = false; for (int i = 0; i < m.AttributeNames.Count; i++) if (IsMark(m.AttributeNames[i]) && Retagged(m.AttributeNames[i], tag) is var to && to != m.AttributeNames[i]) { m.RenameAttribute(i, to); any = true; }
        return any;
    }
    public static int NumberOf(string mark) => int.TryParse(MarkName.Match(mark).Groups[3].Value, out int n) ? n : 0;

    /// <summary>Two marks out of the same file.</summary>
    public static bool SameTag(string a, string b) => MarkName.Match(a) is { Success: true } x && MarkName.Match(b) is { Success: true } y && x.Groups[1].Value.Equals(y.Groups[1].Value, StringComparison.OrdinalIgnoreCase);

    /// <summary>What the game takes for one model: the materials it loads, and the names a part's switches fit in.</summary>
    public const int MostMaterials = 10, MostAttributes = 32;

    /// <summary>0.4.4: where a model's materials go: the ones the outfit itself is drawn with, the ones only piercings are, and the places of names nothing is
    /// drawn with (a leftover of its maker's, or of a piercing that was taken off): a new one can have those. Free: how many more the game takes.</summary>
    public sealed record Slots(int Outfit, int Piercings, IReadOnlyList<int> Unused, int Free);
    public static Slots SlotsOf(MdlFile m)
    {
        var drawn = DrawnMaterials(m); var own = Enumerable.Range(0, m.Meshes.Count).Where(mi => !(HasMark(m, mi) && Subs(m, mi).All(s => m.AttributesOf(m.Submeshes[s].AttributeMask).Any(IsMark)))).Select(mi => (int)m.Meshes[mi].MaterialIndex).Where(drawn.Contains).ToHashSet();
        var unused = Enumerable.Range(0, Math.Min(m.MaterialNames.Count, MostMaterials)).Where(i => !drawn.Contains(i)).ToList(); return new(own.Count, drawn.Count - own.Count, unused, unused.Count + Math.Max(0, MostMaterials - m.MaterialNames.Count));
    }

    /// <summary>What stops one more piece with this many new materials and these names from going on, in plain words ("" when it fits).</summary>
    /// <param name="others">The other looks it could have, with their materials.</param>
    public static string Full(MdlFile m, int materials, IReadOnlyList<string> attributes, IReadOnlyList<(string look, string[] materials)>? others = null)
    {
        int names = attributes.Count(a => !m.AttributeNames.Contains(a));
        if (m.AttributeNames.Count + names > MostAttributes) return $"this outfit's model has all its {MostAttributes} on/off names in use, and it needs one of its own. Take another piercing off to make room.";
        if (materials == 0 || SlotsOf(m) is var s && materials <= s.Free) return "";
        var drawn = DrawnMaterials(m); var there = m.MaterialNames.Where((_, i) => drawn.Contains(i)).ToHashSet(StringComparer.OrdinalIgnoreCase); var fit = others?.Where(o => o.materials.All(there.Contains)).Select(o => o.look).ToList() ?? new();
        string Uses(int n) => n == 0 ? "none" : n.ToString();
        return $"it needs {materials} more material{(materials == 1 ? "" : "s")}, and the game takes {MostMaterials} for one outfit. This one uses {Uses(s.Outfit)} itself, and its piercings use {Uses(s.Piercings)}. "
            + (fit.Count > 0 ? $"{(fit.Count == 1 ? fit[0] : string.Join(", ", fit.Take(fit.Count - 1)) + " or " + fit[^1])} would fit: {(fit.Count == 1 ? "that look needs" : "those looks need")} nothing new." : (others?.Count > 0 ? "None of its other looks fits without a new one either. " : "") + (s.Piercings > 0 ? "Take another piercing off, or give one a look that another has, to make room." : "There's no room for it on this outfit."));
    }

    static Vector3 V3(Vector4 v) => new(v.X, v.Y, v.Z);

    /// <summary>The mark of a piece Tailor put on, when all of this mesh is one's ("" otherwise).</summary>
    public static string MarkOf(MdlFile m, int mesh)
    {
        var me = m.Meshes[mesh]; string mark = "";
        for (int s = me.SubMeshIndex; s < me.SubMeshIndex + me.SubMeshCount && s < m.Submeshes.Count; s++)
        {
            var on = m.AttributesOf(m.Submeshes[s].AttributeMask).FirstOrDefault(IsMark); if (on == null || mark.Length > 0 && on != mark) return "";
            mark = on;
        }
        return mark;
    }

    /// <summary>The pieces Tailor put on this model: each one's mark, and its parts (numbers in the first level of detail, lowest first).</summary>
    public static List<(string mark, int[] parts)> On(MdlFile m) =>
        m.LodMeshes(0).Select((mi, k) => (k, mi, mark: MarkOf(m, mi))).Where(x => x.mark.Length > 0 && !Empty(m, x.mi)).GroupBy(x => x.mark)
            .Select(g => (g.Key, g.Select(x => x.k).ToArray())).OrderBy(g => g.Item2[0]).ToList();

    /// <summary>For each part that belongs to a piece with a part before it: that first part. What's done to the first is done to all.</summary>
    public static Dictionary<int, int> Leads(MdlFile m) => On(m).SelectMany(p => p.parts.Skip(1).Select(k => (k, p.parts[0]))).ToDictionary(x => x.k, x => x.Item2);

    /// <summary>0.4.2: the names on a piece's parts that aren't Tailor's own: what the outfit's maker turns it on and off by. They go along when the
    /// piece is put on in another look, or on the other side.</summary>
    public static string[] TagsOf(MdlFile m, IEnumerable<int> parts)
    {
        var lod = m.LodMeshes(0).ToList(); return parts.Where(p => p < lod.Count).SelectMany(p => Subs(m, lod[p])).SelectMany(s => m.AttributesOf(m.Submeshes[s].AttributeMask)).Where(n => !PartSwitches.IsName(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
    /// <summary>The names a piece goes on with: its mark first.</summary>
    public static string[] Names(string mark, IEnumerable<string> tags) => tags.Where(t => !PartSwitches.IsName(t)).Prepend(mark).ToArray();

    // ------------------------------------------------------------------ together and apart in the file
    /// <summary>For saving: the pieces' parts of one material go in one part of the model, each still with a mark of its own; pieces taken out
    /// (their triangles folded away) leave the file, with the materials and marks only they used.</summary>
    public static byte[] Packed(byte[] model)
    {
        var m = MdlFile.Read(model); if (!m.LodMeshes(0).Any(mi => HasMark(m, mi))) return model;
        var mats = UsedMaterials(m); var lod = m.LodMeshes(0).ToList(); var gone = new List<int>(); var src = MdlFile.Read(model); string why;
        foreach (int mi in lod) if (MarkOf(m, mi).Length > 0 && Empty(src, mi)) gone.Add(mi);
        var groups = new List<List<int>>();
        foreach (int mi in lod.Where(mi => !gone.Contains(mi) && MarkOf(src, mi).Length > 0).OrderBy(mi => NumberOf(MarkOf(src, mi))))
            if (groups.FirstOrDefault(g => src.Meshes[g[0]].MaterialIndex == src.Meshes[mi].MaterialIndex && MdlFile.SameLayout(src, g[0], src, mi)) is { } g) g.Add(mi); else groups.Add(new() { mi });
        // (and at the end of the file, after the outfit's own parts: those keep their numbers)
        bool mixed = lod.FindIndex(mi => MarkOf(src, mi).Length > 0) < lod.FindLastIndex(mi => !HasMark(src, mi));
        foreach (var g in groups.SelectMany(g => g.Count == 1 || MdlPoints(src, g) <= ushort.MaxValue ? new List<List<int>> { g } : g.Select(x => new List<int> { x })).Where(g => g.Count > 1 || mixed))
        {
            var parts = g.SelectMany(mi => PartsOf(src, mi)).ToList();
            // too many bones or points for one part: as they are
            if (m.AppendMesh(parts, out _, src.MaterialNames[src.Meshes[g[0]].MaterialIndex]) >= 0) gone.AddRange(g);
        }
        if (gone.Count == 0 || !m.TakeOut(gone, out why)) return gone.Count == 0 ? model : throw new MdlException("the pieces couldn't be put together: " + (m.CanRebuildData(out why) ? "" : why));
        // (0.4.4: a name in between the outfit's own stays: those keep their places, which is what other plugins know them by)
        var now = UsedMaterials(m); int lastOwn = Enumerable.Range(0, m.Meshes.Count).Where(mi => !HasMark(m, mi)).Select(mi => (int)m.Meshes[mi].MaterialIndex).DefaultIfEmpty(-1).Max(); var kept = m.MaterialNames.Take(lastOwn + 1).ToHashSet();
        m.DropUnused(n => IsMark(n) || mats.Contains(n) && !now.Contains(n) && !kept.Contains(n));
        return m.Write();
    }
    /// <summary>A mesh as parts for a new one: whole, or one by one where its parts have other names on them.</summary>
    static IEnumerable<MdlFile.MeshPart> PartsOf(MdlFile m, int mesh)
    {
        var subs = Subs(m, mesh).ToList(); string[] Names(int s) => m.AttributesOf(m.Submeshes[s].AttributeMask).ToArray(); if (subs.All(s => m.Submeshes[s].AttributeMask == m.Submeshes[subs[0]].AttributeMask)) return new[] { new MdlFile.MeshPart(m, mesh, null, Names(subs[0])) };
        return subs.Where(s => m.Submeshes[s].IndexCount >= 3).Select(s => { int from = (int)(m.Submeshes[s].IndexOffset - m.Meshes[mesh].StartIndex) / 3, to = from + (int)m.Submeshes[s].IndexCount / 3; return new MdlFile.MeshPart(m, mesh, t => t >= from && t < to, Names(s)); });
    }

    /// <summary>For editing: a part of the model that holds several pieces is taken apart, so each piece has parts of its own (at the end, a piece's
    /// parts side by side). The same file always comes apart the same way.</summary>
    public static byte[] Apart(byte[] model)
    {
        var m = MdlFile.Read(model); var src = MdlFile.Read(model);
        var several = m.LodMeshes(0).Where(mi => HasMark(m, mi) && MarkOf(m, mi).Length == 0 && Subs(m, mi).All(s => m.AttributesOf(m.Submeshes[s].AttributeMask).Any(IsMark))).ToList();
        if (several.Count == 0) return model;
        var all = several.SelectMany(mi => Subs(src, mi).Select(s => (mi, s, attrs: src.AttributesOf(src.Submeshes[s].AttributeMask).ToArray()))).OrderBy(x => NumberOf(x.attrs.First(IsMark))).ThenBy(x => x.mi).ThenBy(x => x.s).ToList();
        // (0.4.4: a group's single pieces of one material stay together. One mark each: as they always came apart, projects have those numbers)
        var had = new HashSet<(int, string)>();
        foreach (var (mi, s, attrs) in all)
        {
            if (attrs.First(IsMark) is var mark && IsGroup(mark))
            {
                if (!had.Add((mi, mark))) continue; var of = all.Where(x => x.mi == mi && x.attrs.Contains(mark) && src.Submeshes[x.s].IndexCount >= 3).Select(x => { int a = (int)(src.Submeshes[x.s].IndexOffset - src.Meshes[mi].StartIndex) / 3, b = a + (int)src.Submeshes[x.s].IndexCount / 3; return new MdlFile.MeshPart(src, mi, t => t >= a && t < b, x.attrs); }).ToList();
                if (of.Count > 0 && m.AppendMesh(of, out _, src.MaterialNames[src.Meshes[mi].MaterialIndex]) < 0) return model; continue;
            }
            var sm = src.Submeshes[s]; if (sm.IndexCount < 3) continue; int from = (int)(sm.IndexOffset - src.Meshes[mi].StartIndex) / 3, to = from + (int)sm.IndexCount / 3;
            if (m.AppendMesh(src, mi, t => t >= from && t < to, attrs, out _, src.MaterialNames[src.Meshes[mi].MaterialIndex]) < 0) return model;
        }
        return m.TakeOut(several, out _) ? m.Write() : model;
    }

    static int MdlPoints(MdlFile m, IEnumerable<int> meshes) => meshes.Sum(mi => m.Meshes[mi].VertexCount);
    static IEnumerable<int> Subs(MdlFile m, int mesh) => Enumerable.Range(m.Meshes[mesh].SubMeshIndex, m.Meshes[mesh].SubMeshCount).Where(s => s < m.Submeshes.Count);
    static bool HasMark(MdlFile m, int mesh) => Subs(m, mesh).Any(s => m.AttributesOf(m.Submeshes[s].AttributeMask).Any(IsMark));
    static bool Empty(MdlFile m, int mesh) { var i = m.ReadIndices(mesh); for (int k = 0; k + 2 < i.Length; k += 3) if (i[k] != i[k + 1] && i[k + 1] != i[k + 2] && i[k] != i[k + 2]) return false; return true; }
    /// <summary>The materials that some triangle of the model is drawn with.</summary>
    public static HashSet<string> UsedMaterials(MdlFile m) => Enumerable.Range(0, m.Meshes.Count).Where(mi => m.LodOf(mi) >= 0 && !Empty(m, mi) && m.Meshes[mi].MaterialIndex < m.MaterialNames.Count).Select(mi => m.MaterialNames[m.Meshes[mi].MaterialIndex]).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>0.4.4: the materials (by number) something of the model is drawn with, or could be: a part that's switched off counts, one only a shape key
    /// opens does, and so does every mesh outside the levels of detail. What's left is a name and nothing else.</summary>
    public static HashSet<int> DrawnMaterials(MdlFile m) => Enumerable.Range(0, m.Meshes.Count).Where(mi => m.LodOf(mi) < 0 || !Empty(m, mi) || Shaped(m, mi)).Select(mi => (int)m.Meshes[mi].MaterialIndex).ToHashSet();
    static bool Shaped(MdlFile m, int mesh) => Enumerable.Range(0, m.Shapes.Count).Any(s => m.ShapeCorners(s, mesh).Count > 0);
    /// <summary>A part with nothing to draw until a shape key opens it.</summary>
    public static bool OnlyByShape(MdlFile m, int mesh) => m.LodOf(mesh) >= 0 && Empty(m, mesh) && Shaped(m, mesh);

    // ------------------------------------------------------------------ whole pieces
    /// <summary>A piece on a model: its points, by mesh.</summary>
    public sealed class Whole
    {
        public string Key = ""; public bool Marked; public readonly List<(int mesh, int v)> At = new(); public readonly List<Vector3> P = new();
        public Vector3 Lo => P.Aggregate(Vector3.Min); public Vector3 Hi => P.Aggregate(Vector3.Max);
    }

    /// <summary>Jewellery among these meshes: Tailor's own pieces, and the body's own.</summary>
    public static bool Is(MdlFile m, int mesh) => MarkOf(m, mesh).Length > 0 || BodySurface.IsJewellery(m, mesh);

    /// <summary>The whole pieces among these meshes. Without a mark: what touches and hangs on the same tags (a stud's metal and its stone), whatever
    /// material each bit has.</summary>
    public static List<Whole> Pieces(MdlFile m, IEnumerable<int> meshes)
    {
        var res = new List<Whole>(); var loose = new Dictionary<string, List<Whole>>(); var groups = new Dictionary<string, List<int>>();
        foreach (int mi in meshes)
        {
            var pe = m.Element(mi, VUsage.Position); if (pe == null || !Is(m, mi)) continue;
            string mark = MarkOf(m, mi); if (IsGroup(mark)) { if (!groups.TryGetValue(mark, out var g)) groups[mark] = g = new(); g.Add(mi); continue; }
            Whole? one = mark.Length > 0 ? res.FirstOrDefault(w => w.Key == mark) : null;
            if (mark.Length > 0 && one == null) res.Add(one = new Whole { Key = mark, Marked = true });
            foreach (int s in Subs(m, mi))
            {
                var sm = m.Submeshes[s]; int from = (int)(sm.IndexOffset - m.Meshes[mi].StartIndex) / 3;
                string key = one != null ? "" : string.Join("+", m.AttributesOf(sm.AttributeMask).OrderBy(a => a, StringComparer.Ordinal));
                foreach (var b in LooseBits.Of(m, mi, Enumerable.Range(from, (int)sm.IndexCount / 3)))
                {
                    var w = one ?? new Whole { Key = key }; foreach (int v in b.Points) { w.At.Add((mi, v)); w.P.Add(V3(m.ReadVec(mi, pe, v))); }
                    if (one == null) (loose.TryGetValue(key, out var l) ? l : loose[key] = new()).Add(w);
                }
            }
        }
        // a group: each of its single pieces is whole by itself, all with the one mark
        foreach (var (mark, of) in groups)
        {
            var bits = of.SelectMany(mi => LooseBits.Of(m, mi).Select(b => (mi, b.Points, p: (IReadOnlyList<Vector3>)b.Points.Select(v => V3(m.ReadVec(mi, m.Element(mi, VUsage.Position)!, v))).ToList()))).ToList();
            foreach (var one in Joined(bits.Select(b => b.p).ToList(), Piercings.SamePiece)) { var w = new Whole { Key = mark, Marked = true }; foreach (int i in one) { w.At.AddRange(bits[i].Points.Select(v => (bits[i].mi, v))); w.P.AddRange(bits[i].p); } res.Add(w); }
        }
        foreach (var l in loose.Values)
        {
            var g = Joined(l.Select(w => (IReadOnlyList<Vector3>)w.P).ToList(), Touches);
            foreach (var one in g) { var w = l[one[0]]; foreach (int i in one.Skip(1)) { w.At.AddRange(l[i].At); w.P.AddRange(l[i].P); } res.Add(w); }
        }
        return res.Where(w => w.P.Count > 0).ToList();
    }

    /// <summary>Bits nearer than this touch (metres).</summary>
    public const float Touches = 0.0015f;

    /// <summary>Which of these clouds of points hang together: joined where they come nearer than near, straight or through others.</summary>
    public static List<int[]> Joined(IReadOnlyList<IReadOnlyList<Vector3>> sets, float near)
    {
        var up = Enumerable.Range(0, sets.Count).ToArray(); int Root(int i) { while (up[i] != i) i = up[i] = up[up[i]]; return i; }
        var grid = new Dictionary<(int, int, int), List<(int set, Vector3 p)>>(); (int, int, int) C(Vector3 p) => ((int)MathF.Floor(p.X / near), (int)MathF.Floor(p.Y / near), (int)MathF.Floor(p.Z / near));
        for (int i = 0; i < sets.Count; i++)
            foreach (var p in sets[i])
            {
                var (x, y, z) = C(p); bool have = false;
                for (int a = -1; a <= 1; a++) for (int b = -1; b <= 1; b++) for (int c = -1; c <= 1; c++)
                    if (grid.TryGetValue((x + a, y + b, z + c), out var l)) foreach (var (o, q) in l)
                    {
                        if (o == i) { have |= a == 0 && b == 0 && c == 0 && (q - p).LengthSquared() < near * near * 0.01f; continue; }
                        if (Root(o) != Root(i) && (q - p).LengthSquared() < near * near) up[Root(i)] = Root(o);
                    }
                if (!have) (grid.TryGetValue((x, y, z), out var at) ? at : grid[(x, y, z)] = new()).Add((i, p));
            }
        return Enumerable.Range(0, sets.Count).GroupBy(Root).Select(g => g.ToArray()).ToList();
    }

    /// <summary>How near two clouds of points come (up to most).</summary>
    public static float Gap(IReadOnlyList<Vector3> a, IReadOnlyList<Vector3> b, float most, out Vector3 at)
    {
        at = default; if (a.Count == 0 || b.Count == 0) return most; var room = new Vector3(most);
        var lo = b.Aggregate(Vector3.Min) - room; var hi = b.Aggregate(Vector3.Max) + room; float best = most * most; var near = a.Where(p => p.X >= lo.X && p.Y >= lo.Y && p.Z >= lo.Z && p.X <= hi.X && p.Y <= hi.Y && p.Z <= hi.Z).ToList();
        if (near.Count == 0) return most;
        lo = near.Aggregate(Vector3.Min) - room; hi = near.Aggregate(Vector3.Max) + room; var to = b.Where(p => p.X >= lo.X && p.Y >= lo.Y && p.Z >= lo.Z && p.X <= hi.X && p.Y <= hi.Y && p.Z <= hi.Z).ToList();
        foreach (var p in near) foreach (var q in to) { float d = (p - q).LengthSquared(); if (d < best) { best = d; at = (p + q) / 2; } }
        return MathF.Sqrt(best);
    }

    /// <summary>How deep a point is in a skin (under 0) or how far over it (NaN: no skin near).</summary>
    public static float Depth(BodySurface skin, Vector3 p, out Vector3 on, out Vector3 way)
    {
        var (d, _, at, n) = skin.NearestDetail(p, 0.05f); on = at; way = n; return d >= 0.049f ? float.NaN : Vector3.Dot(p - at, n);
    }

    /// <summary>What each piece hangs from: a dangle isn't in the skin itself but on another piece that is. -1: it's in (or on) the skin.</summary>
    /// <param name="skin">The skin they were made on.</param>
    public static int[] HangsFrom(IReadOnlyList<Whole> pieces, BodySurface skin)
    {
        var low = pieces.Select(w => w.P.Select(p => Depth(skin, p, out _, out _)).Where(d => !float.IsNaN(d)).DefaultIfEmpty(1).Min()).ToArray();
        var tags = pieces.Select(w => w.Key.Split('+').ToHashSet()).ToArray(); var res = new int[pieces.Count];
        for (int i = 0; i < res.Length; i++)
        {
            res[i] = -1; if (low[i] < -InSkin) continue; (int same, float gap) best = (-1, 0);
            for (int j = 0; j < res.Length; j++)
            {
                if (j == i || low[j] >= -InSkin) continue; float gap = Gap(pieces[i].P, pieces[j].P, 0.0025f, out _); if (gap >= 0.0025f) continue;
                int same = tags[i].Count(tags[j].Contains); if (res[i] < 0 || same > best.same || same == best.same && gap < best.gap) { best = (same, gap); res[i] = j; }
            }
        }
        return res;
    }
    /// <summary>A piece that goes at least this deep is in the skin; one that doesn't lies on it or hangs.</summary>
    public const float InSkin = 0.0007f;

    // ------------------------------------------------------------------ what they ride
    /// <summary>Gives each piece Tailor put on the skin's weights where it goes in, the same for all its points, so it stays whole when the body
    /// moves. 0.4.5: a dangle has those of the skin it lies on, from its hook down (Down): with its hook's all the way it went into the belly at every
    /// bend. The piece it hangs from goes the same way, or the two come apart. A piece that rides its spot already is left as it is, to the byte. Returns the pieces changed.</summary>
    /// <param name="skins">The skins it may lie on, the one it's drawn on first.</param>
    public static int Ride(MdlFile m, IReadOnlyList<BodySurface> skins)
    {
        var pieces = Pieces(m, m.LodMeshes(0).Where(mi => MarkOf(m, mi).Length > 0)); if (pieces.Count == 0) return 0;
        var use = skins.Where(s => !s.Empty).ToList(); if (use.Count == 0) return 0; int changed = 0;
        var on = pieces.Select(w => use.FirstOrDefault(s => w.P.Any(p => s.NearestDetail(p, 0.004f).dist < 0.004f)) ?? use[0]).ToArray();
        var host = Enumerable.Repeat(-1, pieces.Count).ToArray(); foreach (var s in on.Distinct()) { var h = HangsFrom(pieces, s); for (int i = 0; i < host.Length; i++) if (on[i] == s) host[i] = h[i]; }
        for (int i = 0; i < pieces.Count; i++)
        {
            var w = pieces[host[i] >= 0 ? host[i] : i]; var to = SpotWeights(w.P, on[host[i] >= 0 ? host[i] : i]); if (to.Count == 0) continue;
            // a dangle, and the piece it hangs from: both off the same skin, so they stay hooked in each other
            if ((host[i] >= 0 || Array.IndexOf(host, i) >= 0) && Down(pieces[i].P, on[host[i] >= 0 ? host[i] : i], to) is { } down) { if (Hang(m, pieces[i], down)) changed++; continue; }
            // its maker's weights stay where they're the spot's own already
            bool same = true; var mean = new Dictionary<string, float>();
            foreach (var g in pieces[i].At.GroupBy(a => a.mesh))
            {
                var t = m.BoneTables[m.Meshes[g.Key].BoneTableIndex];
                foreach (var (_, v) in g)
                {
                    var have = new Dictionary<string, float>(); foreach (var (slot, x) in m.ReadWeights(g.Key, v)) if (x > 0 && slot < t.Count) have[m.BoneNames[t[slot]]] = have.GetValueOrDefault(m.BoneNames[t[slot]]) + x / 255f;
                    foreach (var (b, x) in have) mean[b] = mean.GetValueOrDefault(b) + x / pieces[i].At.Count;
                    if (have.Keys.Union(to.Keys).Any(b => MathF.Abs(have.GetValueOrDefault(b) - to.GetValueOrDefault(b)) > 0.12f)) { same = false; break; }
                }
                if (!same) break;
            }
            if (mean.Keys.Union(to.Keys).Any(b => MathF.Abs(mean.GetValueOrDefault(b) - to.GetValueOrDefault(b)) > 0.05f)) same = false;
            if (same) continue; changed++;
            foreach (var g in pieces[i].At.GroupBy(a => a.mesh)) { var vs = g.Select(a => a.v).ToList(); GearEditor.WriteWeights(m, g.Key, vs, vs.Select(_ => to).ToList()); }
        }
        return changed;
    }

    /// <summary>How far apart a dangle's skin is looked at; further off than Lies it hangs free; so far past the skin's edge its change is carried on.</summary>
    const float RowStep = 0.002f, Lies = 0.008f, PastEdge = 0.025f;
    /// <summary>A share of a bone under this doesn't count. Small on purpose: 1% of a bend at the waist is already as much as the air under a charm. For the same
    /// reason it has the skin's weights from its very top: blending from its hook's over the first few millimetres puts that end in the skin.</summary>
    const float Crumb = 0.002f;

    /// <summary>The weights for a dangle by height: those of the skin right behind it. All points of one height have the same, so it doesn't twist. Where the
    /// skin ends (a top's, at the waist: the rest of it is on the legs) they go on changing as they did above that. Null: it hangs free, or is so short that
    /// its hook's do.</summary>
    /// <param name="hook">The weights of the piece it hangs from.</param>
    public static Func<float, Dictionary<string, float>>? Down(IReadOnlyList<Vector3> pts, BodySurface skin, Dictionary<string, float> hook)
    {
        float top = pts.Max(p => p.Y), low = pts.Min(p => p.Y); if (top - low < 2 * RowStep) return null;
        int rows = (int)MathF.Ceiling((top - low) / RowStep) + 1; float step = (top - low) / (rows - 1); var mid = (pts.Min(p => p.X) + pts.Max(p => p.X)) / 2;
        var at = new List<(float y, Dictionary<string, float> w)>(); Vector3? first = null;
        for (int r = 0; r < rows; r++)
        {
            float y = top - r * step; var near = pts.Where(p => MathF.Abs(p.Y - y) <= step).ToList(); if (near.Count == 0) continue;
            var q = new Vector3(mid, y, near.Average(p => p.Z)); var (d, w, on, n) = skin.NearestDetail(q, 0.05f);
            // past an edge (the nearest skin isn't behind it), off the skin, or round a bend from where it hangs
            if (d > Lies || MathF.Abs(Vector3.Dot(q - on, n)) < d - 0.0005f) continue;
            first ??= n; if (Vector3.Dot(first.Value, n) < 0.5f) break;
            at.Add((y, Follow.Clean(w, Crumb)));
        }
        if (at.Count < 2) return null;
        if (at[0].y < top - Lies) at.Insert(0, (top, hook));
        // the change just above the edge, over about a centimetre
        var end = at[^1]; var above = at.LastOrDefault(a => a.y >= end.y + 0.01f); if (above.w == null) above = at[0];
        Dictionary<string, float> Mix(Dictionary<string, float> a, Dictionary<string, float> b, float t) => Follow.Clean(a.Keys.Union(b.Keys).ToDictionary(k => k, k => MathF.Max(0, a.GetValueOrDefault(k) * (1 - t) + b.GetValueOrDefault(k) * t)), Crumb);
        Dictionary<string, float> Skin(float y)
        {
            if (y >= at[0].y) return at[0].w;
            if (y <= end.y) return above.y - end.y < 0.004f ? end.w : Mix(above.w, end.w, 1 + MathF.Min(end.y - y, PastEdge) / (above.y - end.y));
            int i = at.FindIndex(a => a.y <= y); return Mix(at[i - 1].w, at[i].w, (at[i - 1].y - y) / (at[i - 1].y - at[i].y));
        }
        return Skin;
    }

    /// <summary>Gives a dangle its weights by height. False: it has them already.</summary>
    static bool Hang(MdlFile m, Whole piece, Func<float, Dictionary<string, float>> down)
    {
        var to = piece.P.Select(p => down(p.Y)).ToList(); bool same = true;
        for (int k = 0; k < to.Count && same; k++)
        {
            var (mesh, v) = piece.At[k]; var t = m.BoneTables[m.Meshes[mesh].BoneTableIndex]; var have = new Dictionary<string, float>();
            foreach (var (slot, x) in m.ReadWeights(mesh, v)) if (x > 0 && slot < t.Count) have[m.BoneNames[t[slot]]] = have.GetValueOrDefault(m.BoneNames[t[slot]]) + x / 255f;
            same = have.Keys.Union(to[k].Keys).All(b => MathF.Abs(have.GetValueOrDefault(b) - to[k].GetValueOrDefault(b)) <= 0.01f);
        }
        if (same) return false;
        foreach (var g in Enumerable.Range(0, to.Count).GroupBy(k => piece.At[k].mesh)) GearEditor.WriteWeights(m, g.Key, g.Select(k => piece.At[k].v).ToList(), g.Select(k => to[k]).ToList());
        return true;
    }

    /// <summary>The skin's weights at the spot a piece goes in: where it's deepest, or where it comes nearest.</summary>
    public static Dictionary<string, float> SpotWeights(IReadOnlyList<Vector3> pts, BodySurface skin)
    {
        float best = float.MaxValue; var at = Vector3.Zero;
        // the middle of what's in the skin: a stud's deepest point alone can be on its rim
        var sum = Vector3.Zero; int n = 0;
        foreach (var p in pts) { float d = Depth(skin, p, out var on, out _); if (float.IsNaN(d)) continue; if (d < 0) { sum += on; n++; } float a = (p - on).Length(); if (n == 0 && a < best) { best = a; at = on; } }
        if (n > 0) at = sum / n; else if (best == float.MaxValue) return new();
        return Follow.Clean(skin.Nearest(at, 0.05f).w);
    }
}
